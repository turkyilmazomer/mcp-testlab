using McpSentinel.Application.Executions;
using McpSentinel.Domain.Execution;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : ITriageStore
{
    public void Add(FailureTriage triage) => db.FailureTriage.Add(triage);

    public Task<FailureTriage?> GetTriageAsync(Guid projectId, Guid triageId, CancellationToken ct) =>
        db.FailureTriage.SingleOrDefaultAsync(t => t.ProjectId == projectId && t.Id == triageId, ct);

    public Task<FailureTriage?> ActiveTriageAsync(Guid projectId, string scenarioKey, string? targetKey, CancellationToken ct) =>
        db.FailureTriage.SingleOrDefaultAsync(t => t.ProjectId == projectId && t.ScenarioKey == scenarioKey && t.TargetKey == targetKey && t.Active, ct);

    public async Task<IReadOnlyList<FailureTriage>> TriageAsync(Guid projectId, string? scenarioKey, bool activeOnly, CancellationToken ct) =>
        await db.FailureTriage.AsNoTracking()
            .Where(t => t.ProjectId == projectId && (scenarioKey == null || t.ScenarioKey == scenarioKey) && (!activeOnly || t.Active))
            .OrderByDescending(t => t.TriagedUtc).Take(500).ToListAsync(ct);

    public async Task<IReadOnlyDictionary<long, (Guid Execution, string Scenario, int Target, int TrialIndex)>> ItemAddressesAsync(
        IReadOnlyCollection<long> itemIds, CancellationToken ct)
    {
        var rows = await (from i in db.ExecutionItems
                          where itemIds.Contains(i.Id)
                          join s in db.ExecutionScenarios on i.ScenarioId equals s.Id
                          join t in db.ExecutionTargets on i.TargetId equals t.Id
                          select new { i.Id, i.ExecutionId, s.Key, t.Ordinal, i.TrialIndex }).ToListAsync(ct);
        return rows.ToDictionary(r => r.Id, r => (r.ExecutionId, r.Key, r.Ordinal, r.TrialIndex));
    }
}
