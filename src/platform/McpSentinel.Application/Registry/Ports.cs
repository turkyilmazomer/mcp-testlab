using McpSentinel.Domain.Registry;

namespace McpSentinel.Application.Registry;

public interface IRegistryStore
{
    Task<IReadOnlyList<McpServer>> ListServersAsync(Guid projectId, CancellationToken ct);

    Task<McpServer?> FindServerAsync(Guid projectId, string serverKey, CancellationToken ct);

    Task<McpServer?> GetServerAsync(Guid serverId, CancellationToken ct);

    void AddServer(McpServer server);

    Task<IReadOnlyList<ServerEnvironment>> ServerEnvironmentsAsync(Guid serverId, CancellationToken ct);

    Task<ServerEnvironment?> FindServerEnvironmentAsync(Guid serverId, Guid projectEnvironmentId, CancellationToken ct);

    Task<ServerEnvironment?> GetServerEnvironmentAsync(Guid serverEnvironmentId, CancellationToken ct);

    void AddServerEnvironment(ServerEnvironment environment);

    /// <summary>The last check of each environment that has one. Tracked.</summary>
    Task<IReadOnlyDictionary<Guid, ServerCheck>> ServerChecksAsync(IReadOnlyCollection<Guid> serverEnvironmentIds, CancellationToken ct);

    void AddServerCheck(ServerCheck check);

    Task<IReadOnlyList<ToolPolicy>> ToolPoliciesAsync(Guid serverEnvironmentId, CancellationToken ct);

    Task<ToolPolicy?> FindToolPolicyAsync(Guid serverEnvironmentId, string toolName, CancellationToken ct);

    void AddToolPolicy(ToolPolicy policy);

    Task<IReadOnlyList<SecretBinding>> SecretBindingsAsync(SecretBindingTarget target, Guid targetId, bool activeOnly, CancellationToken ct);

    /// <summary>What has used a server as test history (scenarios, suites, datasets, runs, generation, release decisions).</summary>
    Task<ServerUsage> ServerUsageAsync(Guid serverId, CancellationToken ct);

    /// <summary>
    /// Marks a server and what exists only for it (environments, tool policies, secret bindings, OAuth token state,
    /// discoveries, catalog snapshots, versions and diffs) for deletion at the next save. Only for an unused server.
    /// </summary>
    /// <summary>Deletes the server and everything that names it (runs, results, tests, datasets, discoveries) when the unit of work is saved; the audit log stays.</summary>
    void RemoveServer(McpServer server);
}

/// <summary>Discoveries, catalog snapshots (content-addressed tool definitions), catalog diffs and server versions.</summary>
public interface ICatalogStore
{
    void Add(Discovery discovery);

    /// <summary>Tracked.</summary>
    Task<Discovery?> GetDiscoveryAsync(Guid projectId, Guid discoveryId, CancellationToken ct);

    /// <summary>Tracked.</summary>
    Task<Discovery?> DiscoveryOfJobAsync(Guid jobId, CancellationToken ct);

    /// <summary>Newest first.</summary>
    Task<IReadOnlyList<Discovery>> ListDiscoveriesAsync(Guid serverId, int limit, CancellationToken ct);

    /// <summary>The snapshot of the latest completed discovery of the environment before <paramref name="beforeUtc"/>.</summary>
    Task<Guid?> PreviousSnapshotAsync(Guid serverEnvironmentId, DateTime beforeUtc, CancellationToken ct);

    Task<ToolCatalogSnapshot?> FindSnapshotAsync(Guid serverId, byte[] contentHash, CancellationToken ct);

    /// <summary>With its tools.</summary>
    Task<ToolCatalogSnapshot?> GetSnapshotAsync(Guid snapshotId, CancellationToken ct);

    void Add(ToolCatalogSnapshot snapshot);

    Task<IReadOnlyList<ToolDefinitionContent>> DefinitionsAsync(IReadOnlyCollection<byte[]> hashes, CancellationToken ct);

    void Add(ToolDefinitionContent definition);

    Task<CatalogDiffRecord?> FindDiffAsync(Guid fromSnapshotId, Guid toSnapshotId, CancellationToken ct);

    /// <summary>The diff that ends at the snapshot, the most recent first.</summary>
    Task<CatalogDiffRecord?> DiffIntoAsync(Guid toSnapshotId, CancellationToken ct);

    void Add(CatalogDiffRecord diff);

    Task<IReadOnlyList<ServerVersion>> VersionsAsync(Guid serverId, CancellationToken ct);

    Task<ServerVersion?> GetVersionAsync(Guid versionId, CancellationToken ct);

    void Add(ServerVersion version);
}

/// <summary>Counts of a server's test history; any of them keeps the server from being deleted (archive it instead).</summary>
public sealed record ServerUsage(int Scenarios, int Suites, int Datasets, int Executions, int GenerationRequests, int ReleaseAssessments, int RunningDiscoveries, int RunningSignIns = 0,
    int RunningExecutions = 0, int RunningGenerations = 0)
{
    public bool HasHistory => Scenarios + Suites + Datasets + Executions + GenerationRequests + ReleaseAssessments > 0;
}
