using System.Text.Json.Nodes;
using McpSentinel.Application.Executions;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : IRetentionStore
{
    public async Task<IReadOnlySet<Guid>> HeldExecutionsAsync(CancellationToken ct)
    {
        var held = new HashSet<Guid>();
        held.UnionWith(await db.Baselines.AsNoTracking().Where(b => b.Active).Select(b => b.ExecutionId).ToListAsync(ct));
        held.UnionWith(await db.Executions.AsNoTracking().Where(e => e.LegalHold).Select(e => e.Id).ToListAsync(ct));
        // A sign-off's evidence names its runs (and the runs they superseded) in the stored readiness snapshot.
        foreach (var evidence in await db.ReleaseAssessments.AsNoTracking().Select(a => a.Evidence).ToListAsync(ct))
        {
            var node = JsonNode.Parse(evidence);
            foreach (var run in node?["runs"] as JsonArray ?? [])
                if (Guid.TryParse(run?["execution"]?.GetValue<string>(), out var id)) held.Add(id);
            foreach (var id in node?["superseded"] as JsonArray ?? [])
                if (Guid.TryParse(id?.GetValue<string>(), out var g)) held.Add(g);
            foreach (var run in node?["runs"] as JsonArray ?? [])
                if (Guid.TryParse(run?["regression"]?["baselineExecution"]?.GetValue<string>(), out var b)) held.Add(b);
        }

        return held;
    }

    public async Task<IReadOnlyList<Domain.Execution.ExecutionArtifact>> RawEvidenceAsync(DateTime beforeUtc, IReadOnlySet<Guid> held, int batch, CancellationToken ct)
    {
        var heldIds = held.ToList();
        return await db.ExecutionArtifacts
            .Where(a => a.RawRemovedUtc == null && db.Attempts.Any(t => t.Id == a.AttemptId && db.ExecutionItems.Any(i => i.Id == t.ExecutionItemId
                && db.Executions.Any(e => e.Id == i.ExecutionId && e.CompletedUtc != null && e.CompletedUtc < beforeUtc && !heldIds.Contains(e.Id)))))
            .OrderBy(a => a.Id).Take(batch).ToListAsync(ct);
    }

    public Task<int> PurgeArtifactsAsync(DateTime beforeUtc, IReadOnlySet<Guid> held, int batch, CancellationToken ct)
    {
        var heldIds = held.ToList();
        return db.ExecutionArtifacts
            .Where(a => db.Attempts.Any(t => t.Id == a.AttemptId && db.ExecutionItems.Any(i => i.Id == t.ExecutionItemId
                && db.Executions.Any(e => e.Id == i.ExecutionId && e.CompletedUtc != null && e.CompletedUtc < beforeUtc && !heldIds.Contains(e.Id)))))
            .OrderBy(a => a.Id).Take(batch).ExecuteDeleteAsync(ct);
    }

    public Task<int> PurgeAssertionResultsAsync(DateTime beforeUtc, IReadOnlySet<Guid> held, int batch, CancellationToken ct)
    {
        var heldIds = held.ToList();
        return db.AssertionResults
            .Where(r => db.ExecutionItems.Any(i => i.Id == r.ExecutionItemId
                && db.Executions.Any(e => e.Id == i.ExecutionId && e.CompletedUtc != null && e.CompletedUtc < beforeUtc && !heldIds.Contains(e.Id))))
            .OrderBy(r => r.Id).Take(batch).ExecuteDeleteAsync(ct);
    }
}
