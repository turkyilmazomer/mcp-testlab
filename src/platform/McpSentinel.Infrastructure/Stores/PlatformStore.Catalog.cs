using McpSentinel.Application.Registry;
using McpSentinel.Domain.Registry;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : ICatalogStore
{
    public void Add(Discovery discovery) => db.Discoveries.Add(discovery);

    public Task<Discovery?> GetDiscoveryAsync(Guid projectId, Guid discoveryId, CancellationToken ct) =>
        db.Discoveries.SingleOrDefaultAsync(d => d.ProjectId == projectId && d.Id == discoveryId, ct);

    public Task<Discovery?> DiscoveryOfJobAsync(Guid jobId, CancellationToken ct) => db.Discoveries.SingleOrDefaultAsync(d => d.JobId == jobId, ct);

    public async Task<IReadOnlyList<Discovery>> ListDiscoveriesAsync(Guid serverId, int limit, CancellationToken ct) =>
        await (from d in db.Discoveries.AsNoTracking()
               join se in db.ServerEnvironments on d.ServerEnvironmentId equals se.Id
               where se.ServerId == serverId
               orderby d.CreatedUtc descending
               select d).Take(limit).ToListAsync(ct);

    public async Task<Guid?> PreviousSnapshotAsync(Guid serverEnvironmentId, DateTime beforeUtc, CancellationToken ct) =>
        await db.Discoveries.AsNoTracking()
            .Where(d => d.ServerEnvironmentId == serverEnvironmentId && d.Status == DiscoveryStatus.Completed && d.CreatedUtc < beforeUtc)
            .OrderByDescending(d => d.CreatedUtc).Select(d => d.SnapshotId).FirstOrDefaultAsync(ct);

    public Task<ToolCatalogSnapshot?> FindSnapshotAsync(Guid serverId, byte[] contentHash, CancellationToken ct) =>
        db.ToolCatalogSnapshots.Include(s => s.Tools).SingleOrDefaultAsync(s => s.ServerId == serverId && s.ContentHash == contentHash, ct);

    public Task<ToolCatalogSnapshot?> GetSnapshotAsync(Guid snapshotId, CancellationToken ct) =>
        db.ToolCatalogSnapshots.Include(s => s.Tools).SingleOrDefaultAsync(s => s.Id == snapshotId, ct);

    public void Add(ToolCatalogSnapshot snapshot) => db.ToolCatalogSnapshots.Add(snapshot);

    public async Task<IReadOnlyList<ToolDefinitionContent>> DefinitionsAsync(IReadOnlyCollection<byte[]> hashes, CancellationToken ct) =>
        hashes.Count == 0 ? [] : await db.ToolDefinitionContents.AsNoTracking().Where(d => hashes.Contains(d.DefinitionHash)).ToListAsync(ct);

    public void Add(ToolDefinitionContent definition) => db.ToolDefinitionContents.Add(definition);

    public Task<CatalogDiffRecord?> FindDiffAsync(Guid fromSnapshotId, Guid toSnapshotId, CancellationToken ct) =>
        db.CatalogDiffs.AsNoTracking().SingleOrDefaultAsync(d => d.FromSnapshotId == fromSnapshotId && d.ToSnapshotId == toSnapshotId, ct);

    public Task<CatalogDiffRecord?> DiffIntoAsync(Guid toSnapshotId, CancellationToken ct) =>
        db.CatalogDiffs.AsNoTracking().Where(d => d.ToSnapshotId == toSnapshotId).OrderByDescending(d => d.CreatedUtc).FirstOrDefaultAsync(ct);

    public void Add(CatalogDiffRecord diff) => db.CatalogDiffs.Add(diff);

    public async Task<IReadOnlyList<ServerVersion>> VersionsAsync(Guid serverId, CancellationToken ct) =>
        await db.ServerVersions.AsNoTracking().Where(v => v.ServerId == serverId).ToListAsync(ct);

    public Task<ServerVersion?> GetVersionAsync(Guid versionId, CancellationToken ct) =>
        db.ServerVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == versionId, ct);

    public void Add(ServerVersion version) => db.ServerVersions.Add(version);

    public async Task<(string Server, string Environment)> ServerEnvironmentKeysAsync(Guid serverEnvironmentId, CancellationToken ct)
    {
        var row = await (from se in db.ServerEnvironments.AsNoTracking()
                         where se.Id == serverEnvironmentId
                         join s in db.McpServers on se.ServerId equals s.Id
                         join pe in db.ProjectEnvironments on se.ProjectEnvironmentId equals pe.Id
                         select new { Server = s.Key, Environment = pe.Key }).SingleAsync(ct);
        return (row.Server, row.Environment);
    }
}
