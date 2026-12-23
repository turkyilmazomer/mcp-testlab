using McpSentinel.Application.Executions;
using McpSentinel.Domain.Execution;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : IExecutionStore
{
    public async Task<IReadOnlyList<WorkerPool>> ListPoolsAsync(CancellationToken ct) => await db.WorkerPools.AsNoTracking().ToListAsync(ct);

    public Task<WorkerPool?> FindPoolAsync(string key, CancellationToken ct) => db.WorkerPools.SingleOrDefaultAsync(p => p.Key == key, ct);

    public Task<WorkerPool?> GetPoolAsync(Guid poolId, CancellationToken ct) => db.WorkerPools.SingleOrDefaultAsync(p => p.Id == poolId, ct);

    public void AddPool(WorkerPool pool) => db.WorkerPools.Add(pool);

    public async Task<IReadOnlyList<(Worker Worker, string Pool, int RunningJobs)>> ListWorkersAsync(DateTime seenSinceUtc, CancellationToken ct)
    {
        var rows = await (from w in db.Workers.AsNoTracking()
                          join p in db.WorkerPools.AsNoTracking() on w.PoolId equals p.Id
                          where w.LastHeartbeatUtc >= seenSinceUtc && w.Status != WorkerStatus.Retired
                          select new { Worker = w, Pool = p.Key, Running = db.Jobs.Count(j => j.LeaseWorkerId == w.Id && j.Status == JobStatus.Running) })
            .ToListAsync(ct);
        return [.. rows.Select(r => (r.Worker, r.Pool, r.Running))];
    }

    public Task<Worker?> FindWorkerAsync(Guid workerId, CancellationToken ct) => db.Workers.SingleOrDefaultAsync(w => w.Id == workerId, ct);

    public async Task<IReadOnlyList<Domain.Ops.NetworkAllowRule>> NetworkRulesAsync(Guid? poolId, CancellationToken ct) =>
        await db.NetworkAllowRules.AsNoTracking().Where(r => poolId == null || r.WorkerPoolId == null || r.WorkerPoolId == poolId).ToListAsync(ct);

    public Task<Domain.Ops.NetworkAllowRule?> GetNetworkRuleAsync(Guid ruleId, CancellationToken ct) =>
        db.NetworkAllowRules.SingleOrDefaultAsync(r => r.Id == ruleId, ct);

    public void Add(Domain.Ops.NetworkAllowRule rule) => db.NetworkAllowRules.Add(rule);

    public void Remove(Domain.Ops.NetworkAllowRule rule) => db.NetworkAllowRules.Remove(rule);

    public void Add(Execution execution) => db.Executions.Add(execution);

    public void Add(ExecutionTarget target) => db.ExecutionTargets.Add(target);

    public void Add(ExecutionScenario scenario) => db.ExecutionScenarios.Add(scenario);

    public void Add(ExecutionItem item) => db.ExecutionItems.Add(item);

    public void Add(Job job) => db.Jobs.Add(job);

    public Task<Execution?> FindByIdempotencyKeyAsync(Guid projectId, string idempotencyKey, CancellationToken ct) =>
        db.Executions.AsNoTracking().SingleOrDefaultAsync(e => e.ProjectId == projectId && e.IdempotencyKey == idempotencyKey, ct);

    public Task<Execution?> GetExecutionAsync(Guid projectId, Guid executionId, CancellationToken ct) =>
        db.Executions.SingleOrDefaultAsync(e => e.Id == executionId && e.ProjectId == projectId, ct);

    public async Task<IReadOnlyList<Execution>> ListExecutionsAsync(Guid projectId, DateTime? beforeUtc, int limit, CancellationToken ct)
    {
        var query = db.Executions.AsNoTracking().Where(e => e.ProjectId == projectId && e.Kind != ExecutionKind.ToolTry);   // tries are not test results
        if (beforeUtc is { } before) query = query.Where(e => e.CreatedUtc < before);
        return await query.OrderByDescending(e => e.CreatedUtc).ThenByDescending(e => e.Id).Take(limit).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ExecutionScenario>> ScenariosAsync(Guid executionId, CancellationToken ct) =>
        await db.ExecutionScenarios.AsNoTracking().Where(s => s.ExecutionId == executionId).ToListAsync(ct);

    public async Task<IReadOnlyList<Job>> UnclaimedJobsAsync(Guid executionId, CancellationToken ct) =>
        await db.Jobs.Include(j => j.Items).ThenInclude(i => i.Item)
            .Where(j => j.ExecutionId == executionId && (j.Status == JobStatus.Pending || j.Status == JobStatus.Queued)).ToListAsync(ct);

    public Task<int> RunningJobCountAsync(Guid executionId, CancellationToken ct) =>
        db.Jobs.CountAsync(j => j.ExecutionId == executionId && j.Status == JobStatus.Running, ct);

    public async Task<(long InputTokens, long OutputTokens, int Items)> TokenHistoryAsync(Guid modelConfigurationId, int executions, CancellationToken ct)
    {
        // Target-scope sums of the latest evaluation revision; only targets whose items all reported tokens have them.
        var rows = await (from t in db.ExecutionTargets
                          join v in db.ModelConfigurationVersions on t.ModelConfigurationVersionId equals v.Id
                          join e in db.Executions on t.ExecutionId equals e.Id
                          where v.ModelConfigurationId == modelConfigurationId && e.Status == ExecutionStatus.Completed
                          orderby e.CompletedUtc descending
                          select new { TargetId = t.Id, e.Id, e.EvaluationRevision }).Take(executions).ToListAsync(ct);
        long input = 0, output = 0;
        var items = 0;
        foreach (var row in rows)
        {
            var values = await db.MetricValues.AsNoTracking()
                .Where(m => m.ExecutionId == row.Id && m.EvaluationRevision == row.EvaluationRevision && m.ScopeType == MetricScope.Target && m.TargetId == row.TargetId
                            && (m.MetricKey == "input-tokens" || m.MetricKey == "output-tokens" || m.MetricKey == "evaluated-items"))
                .ToDictionaryAsync(m => m.MetricKey, m => m.Value, ct);
            if (!values.TryGetValue("input-tokens", out var i) || !values.TryGetValue("output-tokens", out var o) || !values.TryGetValue("evaluated-items", out var n)) continue;
            input += (long)i;
            output += (long)o;
            items += (int)n;
        }

        return (input, output, items);
    }
}
