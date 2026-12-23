using McpSentinel.Application.Workers;
using McpSentinel.Domain.Execution;
using McpSentinel.Domain.Models;
using McpSentinel.Domain.Registry;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : IWorkerStore
{
    public void Add(Worker worker) => db.Workers.Add(worker);

    public void Add(WorkerKey key) => db.WorkerKeys.Add(key);

    public Task<WorkerKey?> FindWorkerKeyByPrefixAsync(string prefix, CancellationToken ct) => db.WorkerKeys.SingleOrDefaultAsync(k => k.KeyPrefix == prefix, ct);

    public Task<WorkerKey?> GetWorkerKeyAsync(Guid keyId, CancellationToken ct) => db.WorkerKeys.SingleOrDefaultAsync(k => k.Id == keyId, ct);

    public Task<bool> WorkerKeyNameExistsAsync(string name, CancellationToken ct) => db.WorkerKeys.AnyAsync(k => k.Name == name, ct);

    public async Task<IReadOnlyList<WorkerKey>> ListWorkerKeysAsync(CancellationToken ct) =>
        await db.WorkerKeys.AsNoTracking().OrderBy(k => k.Name).ToListAsync(ct);

    public Task<Worker?> GetWorkerAsync(Guid workerId, CancellationToken ct) => db.Workers.SingleOrDefaultAsync(w => w.Id == workerId, ct);

    public Task<Job?> GetJobAsync(Guid jobId, CancellationToken ct) =>
        db.Jobs.Include(j => j.Items).ThenInclude(i => i.Item).SingleOrDefaultAsync(j => j.Id == jobId, ct);

    async Task<Execution> IWorkerStore.GetExecutionAsync(Guid executionId, CancellationToken ct) =>
        await db.Executions.SingleAsync(e => e.Id == executionId, ct);

    public async Task<IReadOnlyList<ExecutionScenario>> ScenariosAsync(IReadOnlyCollection<Guid> scenarioIds, CancellationToken ct) =>
        await db.ExecutionScenarios.AsNoTracking().Where(s => scenarioIds.Contains(s.Id)).ToListAsync(ct);

    public async Task<IReadOnlyList<ExecutionTarget>> TargetsAsync(Guid executionId, CancellationToken ct) =>
        await db.ExecutionTargets.AsNoTracking().Where(t => t.ExecutionId == executionId).ToListAsync(ct);

    async Task<ServerEnvironment> IWorkerStore.GetServerEnvironmentAsync(Guid serverEnvironmentId, CancellationToken ct) =>
        await db.ServerEnvironments.AsNoTracking().SingleAsync(e => e.Id == serverEnvironmentId, ct);

    public async Task<(ModelConfigurationVersion Version, string Key)> GetModelConfigurationVersionAsync(Guid versionId, CancellationToken ct)
    {
        var row = await (from v in db.ModelConfigurationVersions.AsNoTracking()
                         where v.Id == versionId
                         join c in db.ModelConfigurations on v.ModelConfigurationId equals c.Id
                         select new { v, c.Key }).SingleAsync(ct);
        return (row.v, row.Key);
    }

    public async Task<(AgentProfileVersion Version, string Key)> GetAgentProfileVersionAsync(Guid versionId, CancellationToken ct)
    {
        var row = await (from v in db.AgentProfileVersions.AsNoTracking()
                         where v.Id == versionId
                         join p in db.AgentProfiles on v.AgentProfileId equals p.Id
                         select new { v, p.Key }).SingleAsync(ct);
        return (row.v, row.Key);
    }

    public void Add(Attempt attempt) => db.Attempts.Add(attempt);

    public Task<Attempt?> GetAttemptAsync(long itemId, int attemptNumber, CancellationToken ct) =>
        db.Attempts.SingleOrDefaultAsync(a => a.ExecutionItemId == itemId && a.AttemptNumber == attemptNumber, ct);

    public async Task<IReadOnlyList<Attempt>> RunningAttemptsAsync(Guid jobId, CancellationToken ct) =>
        await db.Attempts.Where(a => a.JobId == jobId && a.Status == AttemptStatus.Running).ToListAsync(ct);

    public void Add(AssertionResult result) => db.AssertionResults.Add(result);

    public void Add(ExecutionArtifact artifact) => db.ExecutionArtifacts.Add(artifact);

    public async Task<string> ProjectKeyAsync(Guid projectId, CancellationToken ct) =>
        await db.Projects.Where(p => p.Id == projectId).Select(p => p.Key).SingleAsync(ct);
}
