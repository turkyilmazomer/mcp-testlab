using McpSentinel.Application.Registry;
using McpSentinel.Application.Workspace;
using McpSentinel.Domain.Common;
using McpSentinel.Domain.Registry;
using McpSentinel.Domain.Workspace;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : IWorkspaceStore, IRegistryStore
{
    public Task<Project?> FindProjectAsync(string projectKey, CancellationToken ct) =>
        db.Projects.Include(p => p.Environments).SingleOrDefaultAsync(p => p.Key == projectKey && p.DeletedUtc == null, ct);

    public Task<Project?> GetProjectAsync(Guid projectId, CancellationToken ct) =>
        db.Projects.Include(p => p.Environments).SingleOrDefaultAsync(p => p.Id == projectId, ct);

    public async Task<IReadOnlyList<Project>> ListProjectsAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct) =>
        projectIds.Count == 0 ? [] : await db.Projects.AsNoTracking().Include(p => p.Environments).Where(p => projectIds.Contains(p.Id) && p.DeletedUtc == null).ToListAsync(ct);

    public void AddProject(Project project) => db.Projects.Add(project);

    public Task<int> UnfinishedExecutionsAsync(Guid projectId, CancellationToken ct) =>
        db.Executions.CountAsync(e => e.ProjectId == projectId
            && (e.Status == Domain.Execution.ExecutionStatus.Pending || e.Status == Domain.Execution.ExecutionStatus.Running || e.Status == Domain.Execution.ExecutionStatus.Finalizing), ct);

    public async Task<IReadOnlyList<McpServer>> ListServersAsync(Guid projectId, CancellationToken ct) =>
        await db.McpServers.AsNoTracking().Where(s => s.ProjectId == projectId && s.DeletedUtc == null).ToListAsync(ct);

    public Task<McpServer?> GetServerAsync(Guid serverId, CancellationToken ct) => db.McpServers.SingleOrDefaultAsync(s => s.Id == serverId, ct);

    public Task<McpServer?> FindServerAsync(Guid projectId, string serverKey, CancellationToken ct) =>
        db.McpServers.SingleOrDefaultAsync(s => s.ProjectId == projectId && s.Key == serverKey && s.DeletedUtc == null, ct);

    public void AddServer(McpServer server) => db.McpServers.Add(server);

    public async Task<IReadOnlyList<ServerEnvironment>> ServerEnvironmentsAsync(Guid serverId, CancellationToken ct) =>
        await db.ServerEnvironments.AsNoTracking().Where(e => e.ServerId == serverId).ToListAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, ServerCheck>> ServerChecksAsync(IReadOnlyCollection<Guid> serverEnvironmentIds, CancellationToken ct) =>
        await db.ServerChecks.Where(c => serverEnvironmentIds.Contains(c.ServerEnvironmentId)).ToDictionaryAsync(c => c.ServerEnvironmentId, ct);

    public void AddServerCheck(ServerCheck check) => db.ServerChecks.Add(check);

    public async Task<IReadOnlyList<ServerEnvironment>> ServerEnvironmentsOfPoolAsync(Guid poolId, CancellationToken ct) =>
        await (from e in db.ServerEnvironments.AsNoTracking()
               join s in db.McpServers on e.ServerId equals s.Id
               join p in db.Projects on s.ProjectId equals p.Id
               where e.WorkerPoolId == poolId && e.Transport != Transport.Stdio && s.Status == ConfigurationStatus.Active && p.Status == ConfigurationStatus.Active && p.DeletedUtc == null
               select e).ToListAsync(ct);

    public Task<ServerEnvironment?> FindServerEnvironmentAsync(Guid serverId, Guid projectEnvironmentId, CancellationToken ct) =>
        db.ServerEnvironments.SingleOrDefaultAsync(e => e.ServerId == serverId && e.ProjectEnvironmentId == projectEnvironmentId, ct);

    public Task<ServerEnvironment?> GetServerEnvironmentAsync(Guid serverEnvironmentId, CancellationToken ct) =>
        db.ServerEnvironments.SingleOrDefaultAsync(e => e.Id == serverEnvironmentId, ct);

    public void AddServerEnvironment(ServerEnvironment environment) => db.ServerEnvironments.Add(environment);

    public async Task<IReadOnlyList<ToolPolicy>> ToolPoliciesAsync(Guid serverEnvironmentId, CancellationToken ct) =>
        await db.ToolPolicies.AsNoTracking().Where(t => t.ServerEnvironmentId == serverEnvironmentId).ToListAsync(ct);

    public Task<ToolPolicy?> FindToolPolicyAsync(Guid serverEnvironmentId, string toolName, CancellationToken ct) =>
        db.ToolPolicies.SingleOrDefaultAsync(t => t.ServerEnvironmentId == serverEnvironmentId && t.ToolName == toolName, ct);

    public void AddToolPolicy(ToolPolicy policy) => db.ToolPolicies.Add(policy);

    public async Task<IReadOnlyList<SecretBinding>> SecretBindingsAsync(SecretBindingTarget target, Guid targetId, bool activeOnly, CancellationToken ct) =>
        await db.SecretBindings.Where(b => b.TargetType == target && b.TargetId == targetId && (!activeOnly || b.InvalidatedUtc == null)).ToListAsync(ct);

    public async Task<ServerUsage> ServerUsageAsync(Guid serverId, CancellationToken ct)
    {
        var environments = db.ServerEnvironments.Where(e => e.ServerId == serverId).Select(e => e.Id);
        return new ServerUsage(
            await db.Scenarios.CountAsync(x => x.ServerId == serverId, ct),
            await db.TestSuites.CountAsync(x => x.ServerId == serverId, ct),
            await db.GoldenDatasets.CountAsync(x => x.ServerId == serverId, ct),
            await db.Executions.CountAsync(x => environments.Contains(x.ServerEnvironmentId), ct),
            // Asking an AI what the tools do is not test history: it must not freeze the server's key or keep it from being deleted.
            await db.GenerationRequests.CountAsync(x => x.ServerId == serverId && x.Template != McpSentinel.Evaluation.Generation.ToolClassifier.Template, ct),
            await db.ReleaseAssessments.CountAsync(x => x.ServerId == serverId, ct),
            await db.Discoveries.CountAsync(x => environments.Contains(x.ServerEnvironmentId)
                && (x.Status == DiscoveryStatus.Pending || x.Status == DiscoveryStatus.Running), ct),
            // A worker job holds these two states; deleting the sign-in under it left the job pointing at nothing.
            await db.OAuthSignIns.CountAsync(x => environments.Contains(x.ServerEnvironmentId)
                && (x.Status == OAuthSignInStatus.Preparing || x.Status == OAuthSignInStatus.Exchanging), ct),
            await db.Executions.CountAsync(x => environments.Contains(x.ServerEnvironmentId) && (x.Status == Domain.Execution.ExecutionStatus.Pending
                || x.Status == Domain.Execution.ExecutionStatus.Running || x.Status == Domain.Execution.ExecutionStatus.Finalizing), ct),
            await db.GenerationRequests.CountAsync(x => x.ServerId == serverId
                && (x.Status == Domain.Scenarios.GenerationStatus.Pending || x.Status == Domain.Scenarios.GenerationStatus.Running), ct));
    }

    /// <summary>The servers to purge when the unit of work is saved: in the same transaction as its audit event.</summary>
    private readonly List<Guid> serversToPurge = [];

    private readonly List<Guid> projectsToPurge = [];

    public void RemoveProject(Project project)
    {
        db.Entry(project).State = EntityState.Detached;
        projectsToPurge.Add(project.Id);
    }

    /// <summary>Runs the purges this unit of work asked for, inside its transaction: tests, test sets, servers, then each project with every server of its own.</summary>
    private async Task PurgeAsync(CancellationToken ct)
    {
        if (!PurgePending) return;
        var timeout = db.Database.GetCommandTimeout();
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));   // a server with much history has many rows and large evidence
        try
        {
            await PurgeRowsAsync(ct);
        }
        finally
        {
            db.Database.SetCommandTimeout(timeout);
        }
    }

    private async Task PurgeRowsAsync(CancellationToken ct)
    {
        // Procedures, not statements: the application login is denied deleting approvals and release decisions (10-roles.sql).
        foreach (var scenarioId in scenariosToPurge)
            await db.Database.ExecuteSqlRawAsync("EXEC scenarios.PurgeScenario @ScenarioId", [new SqlParameter("@ScenarioId", scenarioId)], ct);
        foreach (var datasetId in datasetsToPurge)
            await db.Database.ExecuteSqlRawAsync("EXEC datasets.PurgeDataset @DatasetId", [new SqlParameter("@DatasetId", datasetId)], ct);
        foreach (var serverId in serversToPurge)
            await db.Database.ExecuteSqlRawAsync("EXEC registry.PurgeServer @ServerId", [new SqlParameter("@ServerId", serverId)], ct);
        foreach (var projectId in projectsToPurge)
            await db.Database.ExecuteSqlRawAsync("EXEC workspace.PurgeProject @ProjectId", [new SqlParameter("@ProjectId", projectId)], ct);
    }

    private bool PurgePending => scenariosToPurge.Count + datasetsToPurge.Count + serversToPurge.Count + projectsToPurge.Count > 0;

    private void PurgeDone()
    {
        scenariosToPurge.Clear();
        datasetsToPurge.Clear();
        serversToPurge.Clear();
        projectsToPurge.Clear();
    }

    public void RemoveServer(McpServer server)
    {
        db.Entry(server).State = EntityState.Detached;
        serversToPurge.Add(server.Id);
    }
}
