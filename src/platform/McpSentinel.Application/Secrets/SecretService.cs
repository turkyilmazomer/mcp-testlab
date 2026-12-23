using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Models;
using McpSentinel.Application.Registry;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Secrets;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Ops;
using McpSentinel.Domain.Registry;

namespace McpSentinel.Application.Secrets;

/// <summary>
/// The built-in secret store (ADR-012, SECURITY §6): write-only values, project secrets for MCP server credentials and
/// global secrets for model provider credentials, bound to a target and its host before they can be used.
/// </summary>
public sealed class SecretService(ISecretRepository repository, ISecretProtector protector, IRegistryStore registry, IModelStore models,
    ProjectService projects, IUnitOfWork unitOfWork, TimeProvider clock, Audit.AuditLog audit)
{
    public const int MaxValueLength = 8192;

    public async Task<IReadOnlyList<SecretDto>> ListAsync(ProjectRef? project, CancellationToken ct) =>
        [.. (await repository.ListSecretsAsync(ScopeOf(project), project?.Id, ct)).OrderBy(s => s.Name, StringComparer.Ordinal).Select(ToDto)];

    /// <summary>Creates the secret or rotates its value (new version). The value is never returned.</summary>
    public async Task<(SecretDto Secret, bool Created)> PutAsync(ProjectRef? project, string name, PutSecretRequest request, CancellationToken ct)
    {
        if (project is not null) await projects.RequireActiveAsync(project, ct);
        Secret.ValidName(name);
        if (string.IsNullOrEmpty(request.Value) || request.Value.Length > MaxValueLength)
            throw new RequestValidationException("invalid-secret-value", $"A secret value has 1–{MaxValueLength} characters.");

        var identity = new SecretIdentity(ScopeOf(project), project?.Id, name);
        var (ciphertext, keyId) = protector.Protect(identity, request.Value);
        var now = clock.GetUtcNow().UtcDateTime;
        var secret = await repository.FindSecretAsync(identity.Scope, project?.Id, name, ct);
        var created = secret is null;
        if (secret is null)
        {
            secret = Secret.Create(identity.Scope, project?.Id, name, ciphertext, keyId, request.Description, now);
            repository.AddSecret(secret);
        }
        else
        {
            secret.Rotate(ciphertext, keyId, now);
            secret.Redescribe(request.Description);
        }

        // Never the value: name, version and the encrypting key id only.
        await audit.RecordAsync(created ? "secret.created" : "secret.rotated", "secret", name, project?.Id,
            new { scope = ApiEnum.Format(identity.Scope), secret.Version, secret.KeyId }, ct: ct);
        await SaveAsync("secret-exists", "The secret was just created by someone else; retry to rotate it.", ct);
        return (ToDto(secret), created);
    }

    /// <summary>A secret in use by an active binding cannot be deleted: unbind first, so nothing fails silently later.</summary>
    public async Task DeleteAsync(ProjectRef? project, string name, CancellationToken ct)
    {
        var secret = await RequireSecretAsync(ScopeOf(project), project?.Id, name, ct);
        if (await repository.CountActiveBindingsAsync(secret.Scope, project?.Id, name, ct) > 0)
            throw new ConflictException("secret-in-use", $"'{name}' is bound to a target; remove the binding first.");
        repository.RemoveSecret(secret);
        await audit.RecordAsync("secret.deleted", "secret", name, project?.Id, new { scope = ApiEnum.Format(secret.Scope), secret.Version }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>Binds a project secret to a server environment and its current endpoint host.</summary>
    public async Task<SecretBindingDto> BindServerEnvironmentAsync(Caller caller, ProjectRef project, string serverKey, string environmentKey, BindSecretRequest request,
        CancellationToken ct)
    {
        var serverEnvironment = await RequireServerEnvironmentAsync(project, serverKey, environmentKey, ct);
        await RequireSecretAsync(SecretScope.Project, project.Id, request.SecretName, ct);
        var binding = SecretBinding.Bind(request.SecretName, SecretBindingTarget.ServerEnvironment, serverEnvironment.Id, serverEnvironment.EndpointHost,
            caller.UserId, clock.GetUtcNow().UtcDateTime);
        repository.AddBinding(binding);
        await audit.RecordAsync("secret.bound", "server-environment", $"{serverKey}/{environmentKey}", project.Id,
            new { secret = request.SecretName, binding.BoundHost }, ct: ct);
        await SaveAsync("already-bound", $"'{request.SecretName}' is already bound to this server environment.", ct);
        return ToDto(binding);
    }

    public async Task UnbindServerEnvironmentAsync(ProjectRef project, string serverKey, string environmentKey, string secretName, CancellationToken ct)
    {
        var serverEnvironment = await RequireServerEnvironmentAsync(project, serverKey, environmentKey, ct);
        await audit.RecordAsync("secret.unbound", "server-environment", $"{serverKey}/{environmentKey}", project.Id, new { secret = secretName }, ct: ct);
        await InvalidateAsync(SecretBindingTarget.ServerEnvironment, serverEnvironment.Id, secretName, ct);
    }

    /// <summary>Binds the provider's credential (a global secret named by the provider) to the provider's endpoint host.</summary>
    public async Task<SecretBindingDto> BindProviderCredentialAsync(Caller caller, string providerKey, CancellationToken ct)
    {
        var provider = await models.FindProviderAsync(providerKey, ct) ?? throw new NotFoundException("provider-not-found", $"No provider '{providerKey}'.");
        var name = provider.CredentialSecretName
                   ?? throw new RequestValidationException("no-credential", $"Provider '{providerKey}' names no credential secret.");
        await RequireSecretAsync(SecretScope.Global, null, name, ct);
        var binding = SecretBinding.Bind(name, SecretBindingTarget.ModelProvider, provider.Id, provider.EndpointHost, caller.UserId, clock.GetUtcNow().UtcDateTime);
        repository.AddBinding(binding);
        await audit.RecordAsync("secret.bound", "model-provider", providerKey, null, new { secret = name, binding.BoundHost }, ct: ct);
        await SaveAsync("already-bound", $"'{name}' is already bound to this provider.", ct);
        return ToDto(binding);
    }

    public async Task<IReadOnlyList<SecretBindingDto>> ListProviderBindingsAsync(string providerKey, CancellationToken ct)
    {
        var provider = await models.FindProviderAsync(providerKey, ct) ?? throw new NotFoundException("provider-not-found", $"No provider '{providerKey}'.");
        return [.. (await registry.SecretBindingsAsync(SecretBindingTarget.ModelProvider, provider.Id, activeOnly: false, ct))
            .OrderByDescending(b => b.BoundUtc).Select(ToDto)];
    }

    public async Task UnbindProviderCredentialAsync(string providerKey, CancellationToken ct)
    {
        var provider = await models.FindProviderAsync(providerKey, ct) ?? throw new NotFoundException("provider-not-found", $"No provider '{providerKey}'.");
        var active = await repository.ActiveBindingsAsync(SecretBindingTarget.ModelProvider, provider.Id, ct);
        if (active.Count == 0) throw new NotFoundException("binding-not-found", "The provider credential is not bound.");
        foreach (var b in active) b.Invalidate(clock.GetUtcNow().UtcDateTime);
        await audit.RecordAsync("secret.unbound", "model-provider", providerKey, null, new { secrets = active.Select(b => b.SecretName) }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    private async Task InvalidateAsync(SecretBindingTarget target, Guid targetId, string secretName, CancellationToken ct)
    {
        var binding = (await repository.ActiveBindingsAsync(target, targetId, ct)).SingleOrDefault(b => b.SecretName == secretName)
                      ?? throw new NotFoundException("binding-not-found", $"'{secretName}' is not bound here.");
        binding.Invalidate(clock.GetUtcNow().UtcDateTime);
        await unitOfWork.SaveChangesAsync(ct);
    }

    private async Task<ServerEnvironment> RequireServerEnvironmentAsync(ProjectRef project, string serverKey, string environmentKey, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var server = await registry.FindServerAsync(p.Id, serverKey, ct) ?? throw new NotFoundException("server-not-found", $"No server '{serverKey}'.");
        var environment = p.Environments.SingleOrDefault(e => e.Key == environmentKey)
                          ?? throw new NotFoundException("environment-not-found", $"No environment '{environmentKey}'.");
        return await registry.FindServerEnvironmentAsync(server.Id, environment.Id, ct)
               ?? throw new NotFoundException("server-environment-not-found", $"Server '{serverKey}' has no '{environmentKey}' environment.");
    }

    private async Task<Secret> RequireSecretAsync(SecretScope scope, Guid? projectId, string name, CancellationToken ct) =>
        await repository.FindSecretAsync(scope, projectId, Secret.ValidName(name), ct)
        ?? throw new NotFoundException("secret-not-found", $"No {(scope == SecretScope.Project ? "project" : "global")} secret '{name}'.");

    private async Task SaveAsync(string duplicateCode, string duplicateMessage, CancellationToken ct)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException(duplicateCode, duplicateMessage);
        }
    }

    private static SecretScope ScopeOf(ProjectRef? project) => project is null ? SecretScope.Global : SecretScope.Project;

    private static SecretDto ToDto(Secret s) => new(s.Name, ApiEnum.Format(s.Scope), s.Version, s.Description, s.CreatedUtc, s.RotatedUtc);

    private static SecretBindingDto ToDto(SecretBinding b) => new(b.SecretName, b.BoundHost, b.BoundByUserId, b.BoundUtc, b.InvalidatedUtc);
}

/// <summary>
/// Turns a bound secret into its value for one target. Lease-scoped delivery to workers (M4) calls this; nothing else
/// reads values. Refused unless an active binding exists and its host is the target's current host.
/// </summary>
public sealed class SecretResolver(ISecretRepository repository, ISecretProtector protector, IRegistryStore registry, IModelStore models)
{
    public async Task<string> ResolveForServerEnvironmentAsync(Guid serverEnvironmentId, string secretName, CancellationToken ct)
    {
        var target = await registry.GetServerEnvironmentAsync(serverEnvironmentId, ct)
                     ?? throw new NotFoundException("server-environment-not-found", "No such server environment.");
        RequireBound(await repository.ActiveBindingsAsync(SecretBindingTarget.ServerEnvironment, target.Id, ct), secretName, target.EndpointHost);
        var projectId = await repository.ProjectOfServerEnvironmentAsync(target.Id, ct);
        return await DecryptAsync(new SecretIdentity(SecretScope.Project, projectId, secretName), ct);
    }

    public async Task<string> ResolveProviderCredentialAsync(Guid providerId, CancellationToken ct)
    {
        var provider = await models.GetProviderAsync(providerId, ct) ?? throw new NotFoundException("provider-not-found", "No such provider.");
        var name = provider.CredentialSecretName ?? throw new AccessDeniedException("secret-not-bound", "The provider names no credential.");
        RequireBound(await repository.ActiveBindingsAsync(SecretBindingTarget.ModelProvider, provider.Id, ct), name, provider.EndpointHost);
        return await DecryptAsync(new SecretIdentity(SecretScope.Global, null, name), ct);
    }

    private static void RequireBound(IReadOnlyList<SecretBinding> active, string secretName, string currentHost)
    {
        var binding = active.SingleOrDefault(b => b.SecretName == secretName)
                      ?? throw new AccessDeniedException("secret-not-bound", $"'{secretName}' is not bound to this target.");
        // Defence in depth: a host change invalidates bindings, but a stale binding must never send a credential elsewhere.
        if (!string.Equals(binding.BoundHost, currentHost, StringComparison.Ordinal))
            throw new AccessDeniedException("secret-host-mismatch", $"'{secretName}' is bound to {binding.BoundHost}, not {currentHost}.");
    }

    private async Task<string> DecryptAsync(SecretIdentity identity, CancellationToken ct)
    {
        var secret = await repository.FindSecretAsync(identity.Scope, identity.ProjectId, identity.Name, ct)
                     ?? throw new NotFoundException("secret-not-found", $"Secret '{identity.Name}' no longer exists.");
        return protector.Unprotect(identity, secret.Ciphertext);
    }
}
