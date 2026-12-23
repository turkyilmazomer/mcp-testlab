using McpSentinel.Application.Common;
using McpSentinel.Application.Secrets;
using McpSentinel.Contracts.Workers;
using McpSentinel.Domain.Common;
using McpSentinel.Domain.Execution;
using McpSentinel.Domain.Ops;
using McpSentinel.Domain.Registry;

namespace McpSentinel.Application.Workers;

/// <summary>
/// The single-flight token broker for delegated OAuth credentials (ADR-022, M9.2). The refresh credential stays in the
/// platform's secret store and is never released to a job. A worker asks for an access token: it gets the cached one, or —
/// only if nobody is refreshing — a short grant together with the credential, refreshes through its own egress policy
/// (the Api never contacts the server, ADR-004) and completes the grant with the new access token and the rotated
/// credential, which becomes the secret's next version in the same transaction. A server that rotates refresh tokens
/// therefore never sees one presented twice, however many workers run the environment.
/// </summary>
public sealed partial class WorkerProtocolService
{
    /// <summary>How long one worker may hold the right to refresh.</summary>
    public static readonly TimeSpan RefreshGrantLifetime = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan MaxAccessTokenCache = TimeSpan.FromHours(12);

    public Task<OAuthTokenResponse> OAuthTokenAsync(string clientId, Guid jobId, string secretName, LeaseRequest request, CancellationToken ct) =>
        ConcurrencyRetry.RunAsync(unitOfWork, () => OAuthTokenOnceAsync(clientId, jobId, secretName, request, ct), attempts: 1);

    private async Task<OAuthTokenResponse> OAuthTokenOnceAsync(string clientId, Guid jobId, string secretName, LeaseRequest request, CancellationToken ct)
    {
        var (job, _) = await RequireLeaseAsync(clientId, jobId, request.LeaseToken, ct);
        var (environment, projectId, secret) = await OAuthTargetAsync(job, secretName, ct);
        var credential = await secrets.ResolveForServerEnvironmentAsync(environment.Id, secretName, ct);   // binding and host checked
        var now = Now();
        var state = await oauthTokens.GetAsync(environment.Id, secretName, ct);
        if (state is null)
        {
            state = OAuthTokenState.Create(environment.Id, secretName, secret.Version);
            oauthTokens.Add(state);
        }

        state.Track(secret.Version);
        if (state.InvalidReason is { } reason)
            throw new ConflictException("oauth-sign-in-invalid",
                $"The OAuth sign-in in secret '{secretName}' is no longer valid ({reason}): sign in again (sentinel auth login, then auth export) and store the new credential.");
        if (state.HasAccessToken(now))
        {
            var token = protector.Unprotect(AccessIdentity(projectId, secretName), state.AccessTokenCiphertext!);
            await unitOfWork.SaveChangesAsync(ct);   // a new state or a reset by a new secret version
            return new OAuthTokenResponse(token, state.AccessTokenExpiresUtc, null, null);
        }

        if (state.RefreshInFlight(now))
            throw new ConflictException("token-refresh-in-progress", "Another worker is refreshing this token; ask again in a second.");
        var grant = state.Grant(now, RefreshGrantLifetime);
        try
        {
            await unitOfWork.SaveChangesAsync(ct);   // rowversion / unique key: of two workers asking at once, one wins the grant
        }
        catch (Exception ex) when (ex is ConcurrencyConflictException or DuplicateKeyException)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException("token-refresh-in-progress", "Another worker is refreshing this token; ask again in a second.");
        }

        return new OAuthTokenResponse(null, null, grant, credential);
    }

    public async Task OAuthTokenCompleteAsync(string clientId, Guid jobId, string secretName, OAuthTokenCompletion request, CancellationToken ct)
    {
        var (job, _) = await RequireLeaseAsync(clientId, jobId, request.LeaseToken, ct);
        var (environment, projectId, secret) = await OAuthTargetAsync(job, secretName, ct);
        var state = await oauthTokens.GetAsync(environment.Id, secretName, ct);
        if (state is null || !state.Holds(request.GrantId))
            throw new ConflictException("oauth-grant-stale", "This refresh grant is no longer current.");
        var now = Now();
        if (request.Error is { } error)
        {
            state.Invalidate(request.GrantId, error);
            await audit.RecordAsync("oauth.sign-in-invalid", "secret", secretName, projectId, new { environment = environment.Id, error },
                actor: Actor(clientId), ct: ct);
            await unitOfWork.SaveChangesAsync(ct);
            return;
        }

        if (string.IsNullOrEmpty(request.AccessToken)) throw new RequestValidationException("access-token-required", "A completed refresh carries the access token.");
        if (request.RotatedCredential is { } rotated)
        {
            if (rotated.Length > SecretService.MaxValueLength || System.Text.Json.Nodes.JsonNode.Parse(rotated)?["refreshToken"] is null)
                throw new RequestValidationException("invalid-credential", "The rotated credential is not a delegated OAuth credential.");
            var (ciphertext, keyId) = protector.Protect(new SecretIdentity(SecretScope.Project, projectId, secretName), rotated);
            secret.Rotate(ciphertext, keyId, now);
            await audit.RecordAsync("secret.rotated", "secret", secretName, projectId, new { scope = "project", secret.Version, secret.KeyId, reason = "oauth-refresh-token-rotation" },
                actor: Actor(clientId), ct: ct);
        }

        // Cached only while it is useful and never longer than a working day; never in a log or an audit event.
        var expires = request.ExpiresUtc is { } e && e > now ? (e - now > MaxAccessTokenCache ? now + MaxAccessTokenCache : DateTime.SpecifyKind(e, DateTimeKind.Utc)) : (DateTime?)null;
        var cached = expires is null ? null : protector.Protect(AccessIdentity(projectId, secretName), request.AccessToken).Ciphertext;
        state.Refreshed(request.GrantId, cached, expires, secret.Version, now);
        await audit.RecordAsync("oauth.token-refreshed", "secret", secretName, projectId,
            new { environment = environment.Id, rotated = request.RotatedCredential is not null, secret.Version }, actor: Actor(clientId), ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>The job's server environment, which must name this secret as its delegated OAuth credential.</summary>
    private async Task<(ServerEnvironment Environment, Guid ProjectId, Secret Secret)> OAuthTargetAsync(Job job, string secretName, CancellationToken ct)
    {
        var environmentId = job.Type == JobType.ScenarioGeneration ? (Guid?)null
            : job.ExecutionId is { } executionId ? (await store.GetExecutionAsync(executionId, ct)).ServerEnvironmentId
            : (await catalog.DiscoveryOfJobAsync(job.Id, ct))?.ServerEnvironmentId;
        if (environmentId is not { } id) throw new AccessDeniedException("oauth-not-for-job", "This job does not connect to a server.");
        var environment = await store.GetServerEnvironmentAsync(id, ct);
        if (OAuthSecretName(environment.AuthConfig) != secretName)
            throw new AccessDeniedException("oauth-not-for-job", $"'{secretName}' is not the OAuth credential of this job's server environment.");
        var projectId = await secretRepository.ProjectOfServerEnvironmentAsync(environment.Id, ct)
                        ?? throw new InvalidOperationException("A server environment without a project.");
        var secret = await secretRepository.FindSecretAsync(SecretScope.Project, projectId, secretName, ct)
                     ?? throw new NotFoundException("secret-not-found", $"Secret '{secretName}' no longer exists.");
        return (environment, projectId, secret);
    }

    /// <summary>The cached access token is encrypted under its own purpose: it never decrypts as the secret, nor the reverse.</summary>
    private static SecretIdentity AccessIdentity(Guid projectId, string secretName) => new(SecretScope.Project, projectId, secretName + ".oauth-access-token");
}
