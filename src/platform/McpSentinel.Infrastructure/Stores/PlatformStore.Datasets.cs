using McpSentinel.Application.Datasets;
using McpSentinel.Application.Scenarios;
using McpSentinel.Domain.Datasets;
using McpSentinel.Domain.Scenarios;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : IDatasetStore, ISuiteStore
{
    private readonly List<Guid> datasetsToPurge = [];

    public void RemoveDataset(GoldenDataset dataset)
    {
        db.Entry(dataset).State = EntityState.Detached;
        datasetsToPurge.Add(dataset.Id);
    }

    public Task<int> UnfinishedRunsOfDatasetAsync(Guid datasetId, CancellationToken ct) =>
        db.Executions.CountAsync(e => db.DatasetVersions.Any(v => v.Id == e.DatasetVersionId && v.DatasetId == datasetId)
            && (e.Status == Domain.Execution.ExecutionStatus.Pending || e.Status == Domain.Execution.ExecutionStatus.Running || e.Status == Domain.Execution.ExecutionStatus.Finalizing), ct);

    public Task<int> RunsOfDatasetAsync(Guid datasetId, CancellationToken ct) =>
        db.Executions.CountAsync(e => db.DatasetVersions.Any(v => v.Id == e.DatasetVersionId && v.DatasetId == datasetId), ct);

    public void Add(GoldenDataset dataset) => db.GoldenDatasets.Add(dataset);

    public void Add(DatasetVersion version) => db.DatasetVersions.Add(version);

    public Task<GoldenDataset?> FindDatasetAsync(Guid projectId, string key, CancellationToken ct) =>
        db.GoldenDatasets.SingleOrDefaultAsync(d => d.ProjectId == projectId && d.Key == key, ct);

    public async Task<IReadOnlyList<GoldenDataset>> ListDatasetsAsync(Guid projectId, CancellationToken ct) =>
        await db.GoldenDatasets.AsNoTracking().Where(d => d.ProjectId == projectId).OrderBy(d => d.Key).ToListAsync(ct);

    public async Task<IReadOnlyList<DatasetVersion>> DatasetVersionsAsync(Guid datasetId, CancellationToken ct) =>
        await db.DatasetVersions.AsNoTracking().Include(v => v.Entries).Where(v => v.DatasetId == datasetId).OrderByDescending(v => v.VersionNumber).ToListAsync(ct);

    public Task<DatasetVersion?> DatasetVersionAsync(Guid datasetId, int number, CancellationToken ct) =>
        db.DatasetVersions.Include(v => v.Entries).SingleOrDefaultAsync(v => v.DatasetId == datasetId && v.VersionNumber == number, ct);

    public void Add(TestSuite suite) => db.TestSuites.Add(suite);

    public void Remove(TestSuite suite) => db.TestSuites.Remove(suite);

    public Task<TestSuite?> FindSuiteAsync(Guid projectId, string key, CancellationToken ct) =>
        db.TestSuites.Include(s => s.Entries).SingleOrDefaultAsync(s => s.ProjectId == projectId && s.Key == key, ct);

    public async Task<IReadOnlyList<TestSuite>> ListSuitesAsync(Guid projectId, CancellationToken ct) =>
        await db.TestSuites.AsNoTracking().Include(s => s.Entries).Where(s => s.ProjectId == projectId).OrderBy(s => s.Key).ToListAsync(ct);

    public async Task<IReadOnlyList<Scenario>> ScenariosByIdAsync(IReadOnlyCollection<Guid> scenarioIds, CancellationToken ct)
    {
        var ids = scenarioIds.Distinct().ToList();
        return await db.Scenarios.AsNoTracking().Where(s => ids.Contains(s.Id)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ScenarioVersion>> ScenarioVersionsByIdAsync(IReadOnlyCollection<Guid> versionIds, CancellationToken ct)
    {
        var ids = versionIds.Distinct().ToList();
        return await db.ScenarioVersions.AsNoTracking().Where(v => ids.Contains(v.Id)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ScenarioApproval>> ApprovalsAsync(IReadOnlyCollection<Guid> versionIds, CancellationToken ct)
    {
        var ids = versionIds.Distinct().ToList();
        return await db.ScenarioApprovals.AsNoTracking().Where(a => ids.Contains(a.ScenarioVersionId) && a.Decision == ApprovalDecision.Approved).ToListAsync(ct);
    }
}
