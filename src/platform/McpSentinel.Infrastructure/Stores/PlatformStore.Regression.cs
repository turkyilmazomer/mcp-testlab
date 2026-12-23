using McpSentinel.Application.Executions;
using McpSentinel.Domain.Execution;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : IRegressionStore
{
    public void Add(Baseline baseline) => db.Baselines.Add(baseline);

    public void Add(RegressionComparison comparison) => db.RegressionComparisons.Add(comparison);

    public Task<Baseline?> ActiveBaselineAsync(Guid datasetId, string tag, CancellationToken ct) =>
        db.Baselines.SingleOrDefaultAsync(b => b.DatasetId == datasetId && b.Tag == tag && b.Active, ct);

    public async Task<IReadOnlyList<Baseline>> BaselinesAsync(Guid datasetId, CancellationToken ct) =>
        await db.Baselines.AsNoTracking().Where(b => b.DatasetId == datasetId).OrderByDescending(b => b.PromotedUtc).ToListAsync(ct);

    public async Task<IReadOnlyList<RegressionComparison>> ComparisonsAsync(Guid executionId, CancellationToken ct) =>
        await db.RegressionComparisons.AsNoTracking().Include(c => c.Findings).Where(c => c.ExecutionId == executionId)
            .OrderByDescending(c => c.EvaluationRevision).ThenByDescending(c => c.CreatedUtc).ToListAsync(ct);

    public async Task<IReadOnlyList<Execution>> CompletedDatasetExecutionsAsync(Guid datasetId, int limit, CancellationToken ct) =>
        await (from e in db.Executions.AsNoTracking()
               join v in db.DatasetVersions on e.DatasetVersionId equals v.Id
               where v.DatasetId == datasetId && e.Status == ExecutionStatus.Completed
               orderby e.CompletedUtc descending
               select e).Take(limit).ToListAsync(ct);

    public async Task<Guid?> DatasetOfExecutionAsync(Guid executionId, CancellationToken ct) =>
        await (from e in db.Executions
               where e.Id == executionId && e.DatasetVersionId != null
               join v in db.DatasetVersions on e.DatasetVersionId equals v.Id
               select (Guid?)v.DatasetId).SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<string>> ObservedCatalogHashesAsync(Guid executionId, CancellationToken ct) =>
        await (from a in db.Attempts
               where a.Status == AttemptStatus.Completed && a.ObservedCatalogHash != null
               join i in db.ExecutionItems on a.ExecutionItemId equals i.Id
               where i.ExecutionId == executionId
               select a.ObservedCatalogHash!).Distinct().ToListAsync(ct);

    public async Task<IReadOnlyList<string>> WorkerVersionsAsync(Guid executionId, CancellationToken ct) =>
        await (from a in db.Attempts
               where a.Status == AttemptStatus.Completed
               join i in db.ExecutionItems on a.ExecutionItemId equals i.Id
               where i.ExecutionId == executionId
               join w in db.Workers on a.WorkerId equals w.Id
               select w.Version).Distinct().OrderBy(v => v).ToListAsync(ct);
}
