using McpSentinel.Application.Common;
using McpSentinel.Domain.Audit;
using McpSentinel.Domain.Common;
using McpSentinel.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

/// <summary>
/// The Application ports over the one request-scoped DbContext (ADR-002), one partial file per module. All ports of a
/// request share the context, so a use case spanning modules is one transaction.
/// </summary>
internal sealed partial class PlatformStore(SentinelDbContext db) : IUnitOfWork
{
    public async Task SaveChangesAsync(CancellationToken ct)
    {
        try
        {
            var audit = db.ChangeTracker.Entries<AuditEvent>().Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();
            if (audit.Count == 0 && !PurgePending) await db.SaveChangesAsync(ct);
            else await SaveWithAuditChainAsync(audit, ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException("The row changed since it was read.", ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            throw new DuplicateKeyException("A row with the same unique key already exists.", ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 51000 })
        {
            // An immutability trigger: the domain refuses such changes, so the row was frozen by a concurrent request
            // (e.g. a dataset draft published while an entry was being added).
            throw new ConcurrencyConflictException("The row was frozen since it was read.", ex);
        }
    }

    public void DiscardChanges()
    {
        db.ChangeTracker.Clear();
        PurgeDone();
    }

    public void ExpectVersion(VersionedAggregate entity, byte[] rowVersion) =>
        db.Entry(entity).Property(e => e.RowVersion).OriginalValue = rowVersion;
}
