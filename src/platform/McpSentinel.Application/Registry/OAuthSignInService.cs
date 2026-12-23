using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Application.Executions;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Secrets;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Workers;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Execution;
using McpSentinel.Domain.Ops;
using McpSentinel.Domain.Registry;

namespace McpSentinel.Application.Registry;

public interface IOAuthSignInStore
{
    void Add(OAuthSignIn signIn);

    Task<OAuthSignIn?> GetOAuthSignInAsync(Guid projectId, Guid signInId, CancellationToken ct);

    Task<OAuthSignIn?> OAuthSignInOfJobAsync(Guid jobId, CancellationToken ct);

    Task<OAuthSignIn?> FindOAuthSignInByStateAsync(byte[] stateHash, CancellationToken ct);
}

/// <summary>
/// A delegated OAuth sign-in started from the dashboard (ADR-022): "Sign in to the server" sends the person to the MCP
/// server's own sign-in page, and the credential it returns becomes the environment's secret, bound to it. Nothing to
/// type, no JSON to copy. The steps that talk to the authorization server run as jobs on the environment's worker pool
/// (ADR-004); the browser comes back to <c>/bff/oauth/callback</c>, and only the person who started the sign-in can
/// finish it (the redirect itself carries no session: SameSite=Strict).
/// </summary>
public sealed class OAuthSignInService(
    IOAuthSignInStore signIns, IRegistryStore registry, IExecutionStore executions, ISecretRepository secrets, ISecretProtector protector,
    IWorkspaceStore workspace, ServerRegistryService servers, ProjectService projects, IUnitOfWork unitOfWork, TimeProvider clock, Audit.AuditLog audit)
{
    public const string CallbackPath = "/bff/oauth/callback";

    /// <summary>
    /// The cookie that ties a sign-in to the browser that started it. The callback arrives without a session (cross-site
    /// redirect, SameSite=Strict), so without it anyone holding the sign-in address could finish the sign-in with their
    /// own account at the authorization server — a viewer in the owner's place, or a victim the starter sent the link to.
    /// </summary>
    public const string BrowserCookie = "sentinel-oauth-sign-in";

    /// <summary>Starts a sign-in: a worker finds the authorization server; poll until it is awaiting the person.</summary>
    public async Task<OAuthSignInDto> StartAsync(Caller caller, ProjectRef project, string serverKey, string environmentKey, Uri platformBase, CancellationToken ct)
    {
        var (p, server, environment) = await servers.RequireServerEnvironmentAsync(project, serverKey, environmentKey, active: true, ct);
        var auth = JsonNode.Parse(environment.AuthConfig)!.AsObject();
        if (auth["type"]?.GetValue<string>() != "oauth")
            throw new RequestValidationException("not-oauth", $"'{serverKey}/{environmentKey}' does not sign in with OAuth: choose \"OAuth sign-in\" in its connection first.");
        var url = JsonNode.Parse(environment.EndpointConfig)?["url"]?.GetValue<string>()
                  ?? throw new RequestValidationException("no-url", $"'{serverKey}/{environmentKey}' has no address.");
        var pool = await servers.PoolOfAsync(environment, $"the sign-in to '{serverKey}/{environmentKey}'", ct);
        var secretName = SecretNameOf(auth) ?? ServerRegistryService.OAuthSecretName(serverKey, environmentKey);
        await RequireOwnSecretAsync(p.Id, environment.Id, secretName, ct);

        var now = clock.GetUtcNow().UtcDateTime;
        var job = Job.ForOAuthSignIn(p.Id, pool.Id, now);
        executions.Add(job);
        var scopes = (auth["scopes"]?.AsArray() ?? []).Select(s => s!.GetValue<string>());
        var signIn = OAuthSignIn.Start(p.Id, environment.Id, caller.UserId, job.Id, url, scopes, new Uri(platformBase, CallbackPath).ToString(), secretName, now);
        signIns.Add(signIn);
        await audit.RecordAsync("oauth.sign-in-started", "server-environment", $"{serverKey}/{environmentKey}", p.Id, new { signIn = signIn.Id, secret = secretName }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return ToDto(signIn, server.Key, environmentKey, forStarter: true);
    }

    /// <summary>The value of <see cref="BrowserCookie"/> for a sign-in: only this platform can make it, and only for that sign-in.</summary>
    public string BrowserToken(Guid projectId, Guid signInId) =>
        Convert.ToBase64String(protector.Protect(BrowserIdentity(projectId, signInId), signInId.ToString("N")).Ciphertext).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private bool SameBrowser(OAuthSignIn signIn, string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 2048) return false;
        try
        {
            var padded = token.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - padded.Length % 4) % 4);
            return protector.Unprotect(BrowserIdentity(signIn.ProjectId, signIn.Id), Convert.FromBase64String(padded)) == signIn.Id.ToString("N");
        }
        catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    public async Task<Guid> ProjectIdAsync(ProjectRef project, CancellationToken ct) => (await projects.RequireAsync(project, ct)).Id;

    public async Task<OAuthSignInDto> GetAsync(Caller caller, ProjectRef project, Guid signInId, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var signIn = await signIns.GetOAuthSignInAsync(p.Id, signInId, ct) ?? throw new NotFoundException("oauth-sign-in-not-found", "No such sign-in.");
        if (signIn.IsExpired(clock.GetUtcNow().UtcDateTime))
        {
            signIn.Fail("The sign-in was not finished within 15 minutes; start it again.", clock.GetUtcNow().UtcDateTime);
            await unitOfWork.SaveChangesAsync(ct);
        }

        var (serverKey, environmentKey) = await KeysAsync(p, signIn, ct);
        // The sign-in address carries the state: only the person who started the sign-in gets it.
        return ToDto(signIn, serverKey, environmentKey, forStarter: signIn.RequestedByUserId == caller.UserId);
    }

    /// <summary>
    /// The browser comes back from the authorization server. The state finds the sign-in (only its hash is stored); the
    /// code is kept encrypted until the person who started the sign-in confirms it on the dashboard. Returns the project
    /// and sign-in to land on, or null for an unknown state (nothing is revealed to the caller).
    /// </summary>
    public async Task<(string ProjectKey, Guid SignInId)?> CallbackAsync(IReadOnlyDictionary<string, string> query, string? browserToken, CancellationToken ct)
    {
        if (!query.TryGetValue("state", out var state) || state.Length is 0 or > 512) return null;
        var signIn = await signIns.FindOAuthSignInByStateAsync(OAuthSignIn.HashState(state), ct);
        if (signIn is null) return null;
        // Another browser than the one that started the sign-in: nothing is stored and nothing is revealed. The person who
        // started it can still finish in their own browser.
        if (!SameBrowser(signIn, browserToken)) return null;
        var project = (await workspace.GetProjectAsync(signIn.ProjectId, ct))!.Key;
        var now = clock.GetUtcNow().UtcDateTime;
        if (signIn.Status != OAuthSignInStatus.AwaitingUser) return (project, signIn.Id);   // a reload of the callback: nothing changes
        if (signIn.IsExpired(now)) signIn.Fail("The sign-in was not finished within 15 minutes; start it again.", now);
        else if (query.TryGetValue("error", out var refused))
            signIn.Fail($"The server's sign-in page answered: {Trim(refused)}{(query.TryGetValue("error_description", out var d) ? " — " + Trim(d) : "")}", now);
        else if (!query.TryGetValue("code", out var code) || code.Length is 0 or > 4096) signIn.Fail("The sign-in page sent no code back.", now);
        else signIn.CodeReturned(protector.Protect(CodeIdentity(signIn), code).Ciphertext, query.GetValueOrDefault("iss"));
        await unitOfWork.SaveChangesAsync(ct);
        return (project, signIn.Id);
    }

    /// <summary>The person who started the sign-in confirms the return: a worker exchanges the code for the credential.</summary>
    public async Task<OAuthSignInDto> ConfirmAsync(Caller caller, ProjectRef project, Guid signInId, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var signIn = await signIns.GetOAuthSignInAsync(p.Id, signInId, ct) ?? throw new NotFoundException("oauth-sign-in-not-found", "No such sign-in.");
        var (serverKey, environmentKey) = await KeysAsync(p, signIn, ct);
        if (signIn.Status != OAuthSignInStatus.CodeReceived) return ToDto(signIn, serverKey, environmentKey);   // already confirmed, or failed
        if (signIn.RequestedByUserId != caller.UserId)
            throw new AccessDeniedException("not-your-sign-in", "Only the person who started this sign-in can finish it.");
        var environment = await registry.GetServerEnvironmentAsync(signIn.ServerEnvironmentId, ct) ?? throw new NotFoundException("server-environment-not-found", "The environment is gone.");
        var job = Job.ForOAuthSignIn(p.Id, (await servers.PoolOfAsync(environment, "the sign-in", ct)).Id, clock.GetUtcNow().UtcDateTime);
        executions.Add(job);
        signIn.Exchange(caller.UserId, job.Id);
        await unitOfWork.SaveChangesAsync(ct);
        return ToDto(signIn, serverKey, environmentKey);
    }

    /// <summary>What a worker needs for the current step (claim time, under the lease).</summary>
    public JobOAuthSignIn StepFor(OAuthSignIn signIn, string? clientId)
    {
        if (signIn.Status == OAuthSignInStatus.Preparing)
            return new JobOAuthSignIn("prepare", signIn.Resource, signIn.ScopeList, clientId, signIn.RedirectUri);
        if (signIn.Status != OAuthSignInStatus.Exchanging)
            throw new ConflictException("oauth-sign-in-state", "This sign-in has no step to run.");
        return new JobOAuthSignIn("exchange", signIn.Resource, signIn.ScopeList, signIn.ClientId, signIn.RedirectUri)
        {
            Code = protector.Unprotect(CodeIdentity(signIn), signIn.CodeCiphertext!), CodeVerifier = protector.Unprotect(VerifierIdentity(signIn), signIn.VerifierCiphertext!),
            ReturnedIssuer = signIn.ReturnedIssuer, Issuer = signIn.Issuer, TokenEndpoint = signIn.TokenEndpoint, IssuerInResponse = signIn.IssuerInResponse,
        };
    }

    /// <summary>
    /// A worker's answer for the current step. prepare: the sign-in address (the verifier is stored encrypted, the state
    /// as a hash). exchange: the credential becomes the environment's secret (new version when it exists) and is bound to
    /// the environment's host, all in one transaction.
    /// </summary>
    public async Task RecordAsync(OAuthSignIn signIn, OAuthSignInResultRequest result, Audit.AuditActor worker, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (result.Error is { } error)
        {
            signIn.Fail(error, now);
            await audit.RecordAsync("oauth.sign-in-failed", "oauth-sign-in", signIn.Id.ToString(), signIn.ProjectId, new { error = Trim(error) }, actor: worker, ct: ct);
            return;
        }

        if (signIn.Status == OAuthSignInStatus.Preparing)
        {
            if (result is not { AuthorizationUrl: { } url, State: { } state, CodeVerifier: { } verifier, ClientId: { } clientId, Issuer: { } issuer, TokenEndpoint: { } tokenEndpoint }
                || !Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps && !address.IsLoopback)
            {
                signIn.Fail("The worker returned no usable sign-in address (it must be https).", now);
                return;
            }

            signIn.Prepared(url, state, protector.Protect(VerifierIdentity(signIn), verifier).Ciphertext, clientId, issuer, tokenEndpoint, result.IssuerInResponse);
            return;
        }

        if (signIn.Status != OAuthSignInStatus.Exchanging) return;   // a repeat
        if (result.Credential is not { Length: > 0 and <= SecretService.MaxValueLength } credential)
        {
            signIn.Fail("The worker returned no credential.", now);
            return;
        }

        var environment = await registry.GetServerEnvironmentAsync(signIn.ServerEnvironmentId, ct) ?? throw new InvalidOperationException("The environment is gone.");
        try
        {
            await RequireOwnSecretAsync(signIn.ProjectId, environment.Id, signIn.SecretName, ct);   // checked again: the secret may have appeared since the start
        }
        catch (ConflictException ex)
        {
            signIn.Fail(ex.Message, now);
            return;
        }

        var identity = new SecretIdentity(SecretScope.Project, signIn.ProjectId, signIn.SecretName);
        var (ciphertext, keyId) = protector.Protect(identity, credential);
        var secret = await secrets.FindSecretAsync(SecretScope.Project, signIn.ProjectId, signIn.SecretName, ct);
        var created = secret is null;
        if (secret is null)
        {
            secret = Secret.Create(SecretScope.Project, signIn.ProjectId, signIn.SecretName, ciphertext, keyId, "OAuth sign-in from the dashboard", now);
            secrets.AddSecret(secret);
        }
        else
        {
            secret.Rotate(ciphertext, keyId, now);
        }

        var bound = (await secrets.ActiveBindingsAsync(SecretBindingTarget.ServerEnvironment, environment.Id, ct)).Any(b => b.SecretName == signIn.SecretName);
        if (!bound)
            secrets.AddBinding(SecretBinding.Bind(signIn.SecretName, SecretBindingTarget.ServerEnvironment, environment.Id, environment.EndpointHost, signIn.RequestedByUserId, now));
        signIn.Complete(now);
        await audit.RecordAsync(created ? "secret.created" : "secret.rotated", "secret", signIn.SecretName, signIn.ProjectId,
            new { scope = "project", secret.Version, secret.KeyId, reason = "oauth-sign-in" }, actor: worker, ct: ct);
        if (!bound)
            await audit.RecordAsync("secret.bound", "server-environment", environment.Id.ToString(), signIn.ProjectId,
                new { secret = signIn.SecretName, host = environment.EndpointHost, reason = "oauth-sign-in" }, actor: worker, ct: ct);
        await audit.RecordAsync("oauth.sign-in-completed", "oauth-sign-in", signIn.Id.ToString(), signIn.ProjectId, new { secret = signIn.SecretName }, actor: worker, ct: ct);
    }

    /// <summary>The secret named by <c>auth.refreshToken: ${secret:NAME}</c>, if any.</summary>
    /// <summary>
    /// A sign-in writes its credential into a secret: a new one, or the one already bound to this environment. It never
    /// overwrites another existing secret of the project — otherwise naming any secret in the connection (which needs no
    /// right to bind secrets) would have the next sign-in replace it, and two environments whose default names collide
    /// would break each other's credential.
    /// </summary>
    private async Task RequireOwnSecretAsync(Guid projectId, Guid environmentId, string secretName, CancellationToken ct)
    {
        if (await secrets.FindSecretAsync(SecretScope.Project, projectId, secretName, ct) is null) return;
        if ((await secrets.ActiveBindingsAsync(SecretBindingTarget.ServerEnvironment, environmentId, ct)).Any(b => b.SecretName == secretName)) return;
        throw new ConflictException("oauth-secret-taken",
            $"The secret '{secretName}' already exists and is not this environment's credential, so a sign-in will not overwrite it. Choose another secret name in the environment's connection.");
    }

    internal static string? SecretNameOf(JsonObject auth) =>
        auth["refreshToken"]?.GetValue<string>() is { } reference && System.Text.RegularExpressions.Regex.Match(reference, @"^\$\{secret:([A-Za-z0-9_]+)\}$") is { Success: true } m
            ? m.Groups[1].Value : null;

    private async Task<(string Server, string Environment)> KeysAsync(Domain.Workspace.Project p, OAuthSignIn signIn, CancellationToken ct)
    {
        var environment = await registry.GetServerEnvironmentAsync(signIn.ServerEnvironmentId, ct);
        var server = environment is null ? null : (await registry.ListServersAsync(p.Id, ct)).SingleOrDefault(s => s.Id == environment.ServerId);
        return (server?.Key ?? "", environment is null ? "" : p.Environments.Single(e => e.Id == environment.ProjectEnvironmentId).Key);
    }

    private static SecretIdentity CodeIdentity(OAuthSignIn signIn) => new(SecretScope.Project, signIn.ProjectId, $"oauth-sign-in.{signIn.Id:N}.code");

    private static SecretIdentity VerifierIdentity(OAuthSignIn signIn) => new(SecretScope.Project, signIn.ProjectId, $"oauth-sign-in.{signIn.Id:N}.verifier");

    private static string Trim(string value) => value.Length > 300 ? value[..300] : value;

    private static OAuthSignInDto ToDto(OAuthSignIn s, string server, string environment, bool forStarter = false) => new(s.Id, server, environment, ApiEnum.Format(s.Status),
        forStarter && s.Status == OAuthSignInStatus.AwaitingUser ? s.AuthorizationUrl : null, s.SecretName, s.Error, s.CreatedUtc, s.CompletedUtc);

    private static SecretIdentity BrowserIdentity(Guid projectId, Guid signInId) => new(SecretScope.Project, projectId, $"oauth-sign-in.{signInId:N}.browser");
}
