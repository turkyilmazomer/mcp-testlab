using McpSentinel.Application.Executions;
using McpSentinel.Domain.Execution;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : IResultStore
{
    public async Task<IReadOnlyList<Guid>> FinalizingExecutionsAsync(int limit, CancellationToken ct) =>
        await db.Executions.Where(e => e.Status == ExecutionStatus.Finalizing).OrderBy(e => e.CreatedUtc).Select(e => e.Id).Take(limit).ToListAsync(ct);

    async Task<Execution> IResultStore.GetExecutionAsync(Guid executionId, CancellationToken ct) =>
        await db.Executions.SingleAsync(e => e.Id == executionId, ct);

    public async Task<IReadOnlyList<ExecutionItem>> ItemsAsync(Guid executionId, CancellationToken ct) =>
        await db.ExecutionItems.AsNoTracking().Where(i => i.ExecutionId == executionId).ToListAsync(ct);

    public async Task<ExecutionItem?> ItemAsync(Guid executionId, string scenario, int targetOrdinal, int trialIndex, CancellationToken ct) =>
        await (from i in db.ExecutionItems.AsNoTracking()
               join s in db.ExecutionScenarios on i.ScenarioId equals s.Id
               join t in db.ExecutionTargets on i.TargetId equals t.Id
               where i.ExecutionId == executionId && s.ExecutionId == executionId && s.Key == scenario && t.Ordinal == targetOrdinal && i.TrialIndex == trialIndex
               select i).SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyDictionary<long, int>> AttemptCountsAsync(Guid executionId, CancellationToken ct) =>
        await (from a in db.Attempts.AsNoTracking()
               join i in db.ExecutionItems on a.ExecutionItemId equals i.Id
               where i.ExecutionId == executionId
               group a by a.ExecutionItemId into g
               select new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);

    public async Task<IReadOnlyList<(Attempt Attempt, string Worker)>> AttemptsAsync(long itemId, CancellationToken ct) =>
        (await (from a in db.Attempts.AsNoTracking()
                join w in db.Workers on a.WorkerId equals w.Id
                where a.ExecutionItemId == itemId
                orderby a.AttemptNumber
                select new { a, w.InstanceName }).ToListAsync(ct)).Select(x => (x.a, x.InstanceName)).ToList();

    public async Task<IReadOnlyList<AssertionResult>> AssertionResultsAsync(long attemptId, CancellationToken ct) =>
        await db.AssertionResults.AsNoTracking().Where(r => r.AttemptId == attemptId).OrderBy(r => r.Id).ToListAsync(ct);

    public async Task<IReadOnlyList<AssertionResult>> CompletedAssertionResultsAsync(Guid executionId, CancellationToken ct) =>
        await (from r in db.AssertionResults.AsNoTracking()
               join a in db.Attempts on r.AttemptId equals a.Id
               where a.Status == AttemptStatus.Completed
               join i in db.ExecutionItems on r.ExecutionItemId equals i.Id
               where i.ExecutionId == executionId
               orderby r.Id
               select r).ToListAsync(ct);

    public async Task<IReadOnlyDictionary<long, ExecutionArtifact>> EvidenceAsync(IReadOnlyCollection<long> itemIds, CancellationToken ct)
    {
        var rows = await (from a in db.Attempts.AsNoTracking()
                          where itemIds.Contains(a.ExecutionItemId) && a.Status == AttemptStatus.Completed
                          join x in db.ExecutionArtifacts.AsNoTracking() on a.Id equals x.AttemptId
                          where x.Kind == "item-evaluation"
                          select new { a.ExecutionItemId, x }).ToListAsync(ct);
        return rows.ToDictionary(r => r.ExecutionItemId, r => r.x);
    }

    public void Add(ScenarioResult result) => db.ScenarioResults.Add(result);

    public void Add(MetricValue value) => db.MetricValues.Add(value);

    public async Task<IReadOnlyList<ScenarioResult>> ScenarioResultsAsync(Guid executionId, int revision, CancellationToken ct) =>
        await db.ScenarioResults.AsNoTracking().Where(r => r.ExecutionId == executionId && r.EvaluationRevision == revision).ToListAsync(ct);

    public async Task<IReadOnlyList<MetricValue>> MetricValuesAsync(Guid executionId, int revision, CancellationToken ct) =>
        await db.MetricValues.AsNoTracking().Where(v => v.ExecutionId == executionId && v.EvaluationRevision == revision).ToListAsync(ct);
}
