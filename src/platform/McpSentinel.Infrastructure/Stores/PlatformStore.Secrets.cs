using McpSentinel.Application.Secrets;
using McpSentinel.Domain.Ops;
using McpSentinel.Domain.Registry;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : ISecretRepository
{
    public async Task<IReadOnlyList<Secret>> ListSecretsAsync(SecretScope scope, Guid? projectId, CancellationToken ct) =>
        await db.Secrets.AsNoTracking().Where(s => s.Scope == scope && s.ProjectId == projectId).ToListAsync(ct);

    public Task<Secret?> FindSecretAsync(SecretScope scope, Guid? projectId, string name, CancellationToken ct) =>
        db.Secrets.SingleOrDefaultAsync(s => s.Scope == scope && s.ProjectId == projectId && s.Name == name, ct);

    public void AddSecret(Secret secret) => db.Secrets.Add(secret);

    public void RemoveSecret(Secret secret) => db.Secrets.Remove(secret);

    public void AddBinding(SecretBinding binding) => db.SecretBindings.Add(binding);

    public Task<int> CountActiveBindingsAsync(SecretScope scope, Guid? projectId, string name, CancellationToken ct)
    {
        var active = db.SecretBindings.Where(b => b.SecretName == name && b.InvalidatedUtc == null);
        return scope == SecretScope.Global
            ? active.CountAsync(b => b.TargetType == SecretBindingTarget.ModelProvider, ct)
            : (from b in active
               where b.TargetType == SecretBindingTarget.ServerEnvironment
               join e in db.ServerEnvironments on b.TargetId equals e.Id
               join s in db.McpServers on e.ServerId equals s.Id
               where s.ProjectId == projectId
               select b).CountAsync(ct);
    }

    public async Task<IReadOnlyList<SecretBinding>> ActiveBindingsAsync(SecretBindingTarget target, Guid targetId, CancellationToken ct) =>
        await db.SecretBindings.Where(b => b.TargetType == target && b.TargetId == targetId && b.InvalidatedUtc == null).ToListAsync(ct);

    public async Task<Guid?> ProjectOfServerEnvironmentAsync(Guid serverEnvironmentId, CancellationToken ct) =>
        await (from e in db.ServerEnvironments
               where e.Id == serverEnvironmentId
               join s in db.McpServers on e.ServerId equals s.Id
               select (Guid?)s.ProjectId).SingleOrDefaultAsync(ct);
}
