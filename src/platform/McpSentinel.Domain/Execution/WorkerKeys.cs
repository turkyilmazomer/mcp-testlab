using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Execution;

/// <summary>
/// A worker key (SECURITY §3.2): how a worker authenticates when there is no identity provider for client credentials.
/// Issued by a Platform Admin for named pools; only the 12-character prefix and the SHA-256 of the key are stored.
/// <see cref="Name"/> is the worker client name the protocol binds workers and jobs to.
/// </summary>
public sealed class WorkerKey : Entity
{
    private WorkerKey() { }

    public string Name { get; private set; } = "";
    public string KeyPrefix { get; private set; } = "";
    public byte[] KeyHash { get; private set; } = [];

    /// <summary>Comma-separated pool keys the key may serve, or "*" for every pool.</summary>
    public string Pools { get; private set; } = "";

    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? RevokedUtc { get; private set; }
    public DateTime? LastUsedUtc { get; private set; }

    public static WorkerKey Create(string name, string prefix, byte[] hash, IReadOnlyCollection<string> pools, Guid createdBy, DateTime nowUtc)
    {
        if (prefix.Length != 12) throw new DomainException("invalid-prefix", "Key prefixes are 12 characters.");
        if (hash.Length != 32) throw new DomainException("invalid-hash", "Key hashes are SHA-256.");
        if (pools.Count == 0) throw new DomainException("pools-required", "Name the worker pools the key may serve (or * for all).");
        foreach (var pool in pools)
            if (pool != "*") Guard.Key(pool, "Pool");
        return new WorkerKey
        {
            Name = Guard.Key(name, "Key name"), KeyPrefix = prefix, KeyHash = hash, Pools = string.Join(',', pools.Distinct().Order(StringComparer.Ordinal)),
            CreatedByUserId = createdBy, CreatedUtc = Guard.Utc(nowUtc),
        };
    }

    public IReadOnlyList<string> PoolList => Pools.Split(',', StringSplitOptions.RemoveEmptyEntries);

    public bool IsUsable => RevokedUtc is null;

    public bool MayServe(string pool) => PoolList.Contains("*") || PoolList.Contains(pool);

    public void Revoke(DateTime nowUtc) => RevokedUtc ??= Guard.Utc(nowUtc);

    public void MarkUsed(DateTime nowUtc) => LastUsedUtc = Guard.Utc(nowUtc);
}
