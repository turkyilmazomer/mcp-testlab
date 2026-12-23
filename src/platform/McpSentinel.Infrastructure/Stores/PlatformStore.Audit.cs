using McpSentinel.Application.Audit;
using McpSentinel.Domain.Audit;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : IAuditStore
{
    /// <summary>Serializes chain writers: transaction-owned, so it is released exactly at commit or rollback.</summary>
    private const string ChainLock = """
        DECLARE @result int;
        EXEC @result = sp_getapplock @Resource = N'mcp-sentinel/audit-chain', @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 15000;
        IF @result < 0 THROW 51010, N'The audit chain lock was not granted in time.', 1;
        """;

    public void Add(AuditEvent auditEvent) => db.AuditEvents.Add(auditEvent);

    public async Task<IReadOnlyList<AuditEvent>> QueryAsync(AuditFilter f, long? beforeSequence, int limit, CancellationToken ct)
    {
        var q = db.AuditEvents.AsNoTracking();
        if (beforeSequence is { } before) q = q.Where(e => e.ChainSequence < before);
        if (f.ActorId is { } actor) q = q.Where(e => e.ActorId == actor || e.OnBehalfOfUserId.ToString() == actor);
        if (f.ProjectId is { } project) q = q.Where(e => e.ProjectId == project);
        if (f.EntityType is { } type) q = q.Where(e => e.EntityType == type);
        if (f.EntityId is { } id) q = q.Where(e => e.EntityId == id);
        if (f.Action is { } action) q = q.Where(e => e.Action == action);
        if (f.FromUtc is { } from) q = q.Where(e => e.OccurredUtc >= from);
        if (f.ToUtc is { } to) q = q.Where(e => e.OccurredUtc < to);
        return await q.OrderByDescending(e => e.ChainSequence).Take(limit).ToListAsync(ct);
    }

    public IAsyncEnumerable<AuditEvent> ChainAsync(CancellationToken ct) =>
        db.AuditEvents.AsNoTracking().OrderBy(e => e.ChainSequence).AsAsyncEnumerable();

    /// <summary>
    /// Saves a unit of work that contains audit events: under the chain lock, read the head of the chain, seal the new
    /// events after it, and store them with the business changes (a deleted server's or project's purge included) in one transaction. A transient failure retries the
    /// whole unit (the events are sealed again against the then-current head).
    /// </summary>
    private async Task SaveWithAuditChainAsync(IReadOnlyList<AuditEvent> pending, CancellationToken ct)
    {
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await db.Database.ExecuteSqlRawAsync(ChainLock, token);
            await PurgeAsync(token);
            var head = await db.AuditEvents.AsNoTracking().OrderByDescending(e => e.ChainSequence)
                .Select(e => new { e.ChainSequence, e.Hash }).FirstOrDefaultAsync(token);
            var (sequence, previous) = (head?.ChainSequence ?? 0, head?.Hash);
            foreach (var e in pending)
            {
                e.Seal(++sequence, previous);
                previous = e.Hash;
            }

            await db.SaveChangesAsync(acceptAllChangesOnSuccess: false, token);
            await transaction.CommitAsync(token);
        }, ct);
        db.ChangeTracker.AcceptAllChanges();
        PurgeDone();
    }
}
