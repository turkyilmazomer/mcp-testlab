using McpSentinel.Application.Dispatch;
using McpSentinel.Domain.Execution;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : ISchedulingStore
{
    public async Task<IReadOnlyList<SchedulableJob>> PendingJobsAsync(int limit, CancellationToken ct)
    {
        var batches = await (from j in db.Jobs
                             where j.Status == JobStatus.Pending
                             join e in db.Executions on j.ExecutionId equals e.Id
                             where e.CancelRequestedUtc == null
                             join se in db.ServerEnvironments on e.ServerEnvironmentId equals se.Id
                             join p in db.WorkerPools on j.PoolId equals p.Id
                             where p.Enabled
                             orderby j.Priority descending, j.CreatedUtc
                             select new { j, Environment = se.Id, se.MaxParallelItems, Pool = p.Key }).Take(limit).ToListAsync(ct);
        var discoveries = await (from j in db.Jobs
                                 where j.Status == JobStatus.Pending && j.Type == JobType.Discovery
                                 join d in db.Discoveries on j.Id equals d.JobId
                                 join se in db.ServerEnvironments on d.ServerEnvironmentId equals se.Id
                                 join p in db.WorkerPools on j.PoolId equals p.Id
                                 where p.Enabled
                                 orderby j.Priority descending, j.CreatedUtc
                                 select new { j, Environment = se.Id, se.MaxParallelItems, Pool = p.Key }).Take(limit).ToListAsync(ct);
        var generations = await (from j in db.Jobs
                                 where j.Status == JobStatus.Pending && j.Type == JobType.ScenarioGeneration
                                 join g in db.GenerationRequests on j.Id equals g.JobId
                                 join se in db.ServerEnvironments on g.ServerEnvironmentId equals se.Id
                                 join p in db.WorkerPools on j.PoolId equals p.Id
                                 where p.Enabled
                                 orderby j.Priority descending, j.CreatedUtc
                                 select new { j, Environment = se.Id, se.MaxParallelItems, Pool = p.Key }).Take(limit).ToListAsync(ct);
        var signIns = await (from j in db.Jobs
                             where j.Status == JobStatus.Pending && j.Type == JobType.OAuthSignIn
                             join o in db.OAuthSignIns on j.Id equals o.JobId
                             join se in db.ServerEnvironments on o.ServerEnvironmentId equals se.Id
                             join p in db.WorkerPools on j.PoolId equals p.Id
                             where p.Enabled
                             orderby j.Priority descending, j.CreatedUtc
                             select new { j, Environment = se.Id, se.MaxParallelItems, Pool = p.Key }).Take(limit).ToListAsync(ct);
        return [.. batches.Concat(discoveries).Concat(generations).Concat(signIns).OrderByDescending(r => r.j.Priority).ThenBy(r => r.j.CreatedUtc).Take(limit)
            .Select(r => new SchedulableJob(r.j, r.Environment, r.MaxParallelItems, r.Pool))];
    }

    public async Task<IReadOnlyDictionary<Guid, int>> ActiveJobsPerEnvironmentAsync(CancellationToken ct)
    {
        var batches = await (from j in db.Jobs
                             where j.Status == JobStatus.Queued || j.Status == JobStatus.Running
                             join e in db.Executions on j.ExecutionId equals e.Id
                             group j by e.ServerEnvironmentId into g
                             select new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var discoveries = await (from j in db.Jobs
                                 where (j.Status == JobStatus.Queued || j.Status == JobStatus.Running) && j.Type == JobType.Discovery
                                 join d in db.Discoveries on j.Id equals d.JobId
                                 group j by d.ServerEnvironmentId into g
                                 select new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var generations = await (from j in db.Jobs
                                 where (j.Status == JobStatus.Queued || j.Status == JobStatus.Running) && j.Type == JobType.ScenarioGeneration
                                 join g in db.GenerationRequests on j.Id equals g.JobId
                                 group j by g.ServerEnvironmentId into grp
                                 select new { grp.Key, Count = grp.Count() }).ToListAsync(ct);
        var signIns = await (from j in db.Jobs
                             where (j.Status == JobStatus.Queued || j.Status == JobStatus.Running) && j.Type == JobType.OAuthSignIn
                             join o in db.OAuthSignIns on j.Id equals o.JobId
                             group j by o.ServerEnvironmentId into grp
                             select new { grp.Key, Count = grp.Count() }).ToListAsync(ct);
        return batches.Concat(discoveries).Concat(generations).Concat(signIns).GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Sum(x => x.Count));
    }

    public async Task<IReadOnlyDictionary<Guid, int>> ActiveJobsPerProjectAsync(CancellationToken ct) =>
        await db.Jobs.Where(j => j.Status == JobStatus.Queued || j.Status == JobStatus.Running)
            .GroupBy(j => j.ProjectId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);

    public async Task<IReadOnlyList<Execution>> ExecutionsAsync(IReadOnlyCollection<Guid> executionIds, CancellationToken ct) =>
        executionIds.Count == 0 ? [] : await db.Executions.Where(e => executionIds.Contains(e.Id)).ToListAsync(ct);

    public void AddOutbox(OutboxMessage message) => db.OutboxMessages.Add(message);

    public async Task<IReadOnlyList<OutboxMessage>> UnsentOutboxAsync(int limit, CancellationToken ct) =>
        await db.OutboxMessages.Where(m => m.SentUtc == null).OrderBy(m => m.Id).Take(limit).ToListAsync(ct);

    public async Task<IReadOnlyList<Job>> ExpiredLeasesAsync(DateTime nowUtc, int limit, CancellationToken ct) =>
        await db.Jobs.Include(j => j.Items).ThenInclude(i => i.Item)
            .Where(j => j.Status == JobStatus.Running && j.LeaseExpiresUtc < nowUtc).OrderBy(j => j.LeaseExpiresUtc).Take(limit).ToListAsync(ct);

    public async Task<IReadOnlyList<Job>> NeverClaimedJobsAsync(IReadOnlyList<JobType> types, DateTime createdBeforeUtc, int limit, CancellationToken ct) =>
        await db.Jobs.Where(j => j.Status == JobStatus.Queued && j.Attempt == 0 && types.Contains(j.Type) && j.CreatedUtc < createdBeforeUtc)
            .OrderBy(j => j.CreatedUtc).Take(limit).ToListAsync(ct);

    public async Task<IReadOnlyList<(Job Job, string PoolKey)>> StaleQueuedJobsAsync(DateTime queuedBeforeUtc, int limit, CancellationToken ct)
    {
        var rows = await (from j in db.Jobs
                          where j.Status == JobStatus.Queued && j.QueuedUtc < queuedBeforeUtc
                                && !db.OutboxMessages.Any(m => m.JobId == j.Id && m.SentUtc == null)
                          join p in db.WorkerPools on j.PoolId equals p.Id
                          orderby j.QueuedUtc
                          select new { j, p.Key }).Take(limit).ToListAsync(ct);
        return [.. rows.Select(r => (r.j, r.Key))];
    }

    public async Task<string> PoolKeyAsync(Guid poolId, CancellationToken ct) =>
        await db.WorkerPools.Where(p => p.Id == poolId).Select(p => p.Key).SingleAsync(ct);
}
