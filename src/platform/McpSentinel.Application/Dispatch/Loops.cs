using McpSentinel.Application.Common;
using McpSentinel.Domain.Execution;
using Microsoft.Extensions.Logging;

namespace McpSentinel.Application.Dispatch;

public sealed class DispatchOptions
{
    public int IntervalMilliseconds { get; set; } = 2000;
    public int BatchSize { get; set; } = 200;

    /// <summary>Fairness: at most this many queued or running jobs per project.</summary>
    public int MaxActivePerProject { get; set; } = 100;

    /// <summary>A queued job whose message was not claimed for this long is published again (lost or dead-lettered message).</summary>
    public int RepublishQueuedAfterSeconds { get; set; } = 300;

    /// <summary>
    /// A discovery or a test generation that no worker took for this long is ended with a plain reason instead of waiting
    /// for ever (no worker of the pool is running). Runs are not ended this way: a long queue is normal for them, and they
    /// can be cancelled.
    /// </summary>
    public int UnclaimedInteractiveJobMinutes { get; set; } = 30;

    /// <summary>Run the leader-elected loops in this instance (tests drive the steps directly).</summary>
    public bool LoopsEnabled { get; set; } = true;
}

/// <summary>
/// Decides what to queue (ARCHITECTURE §8.3 "scheduler-owned concurrency"): within each server environment's
/// MaxParallelItems window and each project's share, highest priority and oldest first. Queuing and its outbox message
/// are one transaction.
/// </summary>
public sealed class JobScheduler(ISchedulingStore store, IUnitOfWork unitOfWork, TimeProvider clock, DispatchOptions options)
{
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var candidates = await store.PendingJobsAsync(options.BatchSize * 5, ct);
        if (candidates.Count == 0) return 0;
        var perEnvironment = (await store.ActiveJobsPerEnvironmentAsync(ct)).ToDictionary();
        var perProject = (await store.ActiveJobsPerProjectAsync(ct)).ToDictionary();
        var now = clock.GetUtcNow().UtcDateTime;
        var started = new HashSet<Guid>();
        var queued = 0;
        foreach (var c in candidates)
        {
            if (queued >= options.BatchSize) break;
            var environment = perEnvironment.GetValueOrDefault(c.ServerEnvironmentId);
            var project = perProject.GetValueOrDefault(c.Job.ProjectId);
            if (environment >= c.MaxParallelItems || project >= options.MaxActivePerProject) continue;

            c.Job.Queue(now);
            store.AddOutbox(OutboxMessage.JobDispatch(c.Job, c.PoolKey, now));
            perEnvironment[c.ServerEnvironmentId] = environment + 1;
            perProject[c.Job.ProjectId] = project + 1;
            if (c.Job.ExecutionId is { } e) started.Add(e);
            queued++;
        }

        foreach (var execution in await store.ExecutionsAsync(started, ct)) execution.MarkRunning(now);
        if (queued > 0) await unitOfWork.SaveChangesAsync(ct);
        return queued;
    }
}

/// <summary>
/// Publishes outbox rows in order (S5 rules: mandatory + publisher confirms). An unroutable message (no queue for the
/// pool) stays unsent and is logged as an error; an unreachable broker ends the batch until the next round.
/// </summary>
public sealed class OutboxPublisher(ISchedulingStore store, IJobDispatcher dispatcher, IUnitOfWork unitOfWork, TimeProvider clock, DispatchOptions options,
    ILogger<OutboxPublisher> logger)
{
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var sent = 0;
        foreach (var message in await store.UnsentOutboxAsync(options.BatchSize, ct))
        {
            var (result, error) = await dispatcher.PublishAsync(message.Destination, message.Payload, message.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
            if (result == DispatchResult.Published)
            {
                message.MarkSent(clock.GetUtcNow().UtcDateTime);
                sent++;
            }
            else
            {
                message.MarkFailed($"{result}: {error}");
                if (result == DispatchResult.Unroutable)
                    logger.LogError("Outbox message {Id} for pool {Pool} is unroutable (no queue bound): {Error}", message.Id, message.Destination, error);
            }

            await unitOfWork.SaveChangesAsync(ct);   // per message: a crash re-sends at most one (duplicates are harmless, the claim is exactly-once)
            if (result == DispatchResult.Unavailable)
            {
                logger.LogWarning("Message broker unavailable; {Count} message(s) wait in the outbox: {Error}", 1, error);
                break;
            }
        }

        return sent;
    }
}

/// <summary>
/// Restores progress when workers or messages are lost (ARCHITECTURE §8.3): expired leases → the job is queued again or,
/// out of attempts, dead with its items errored; queued jobs whose message is gone → published again.
/// </summary>
public sealed class Reaper(ISchedulingStore store, IUnitOfWork unitOfWork, TimeProvider clock, DispatchOptions options, ILogger<Reaper> logger)
{
    public async Task<(int Requeued, int Dead, int Republished)> RunOnceAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        int requeued = 0, dead = 0, republished = 0;
        var expired = await store.ExpiredLeasesAsync(now, options.BatchSize, ct);
        var executions = (await store.ExecutionsAsync([.. expired.Select(j => j.ExecutionId).OfType<Guid>().Distinct()], ct)).ToDictionary(e => e.Id);
        foreach (var job in expired)
        {
            // The worker is gone: its attempt is over, whatever happens to the job next.
            foreach (var attempt in await store.RunningAttemptsAsync(job.Id, ct)) attempt.Abandon($"lease expired (attempt {job.Attempt})", now);
            var execution = job.ExecutionId is { } id ? executions[id] : null;
            if (execution?.CancelRequestedUtc is not null)
            {
                // Cancelled meanwhile: running it again would only be cancelled at the next claim.
                job.CancelAfterExpiredLease(now);
                execution.CountCancelled(job.Items.Count(item => item.Item.Cancel(now)));   // only items without a result yet
                continue;
            }

            if (job.ReturnAfterExpiredLease(now))
            {
                store.AddOutbox(OutboxMessage.JobDispatch(job, await store.PoolKeyAsync(job.PoolId, ct), now));
                requeued++;
                continue;
            }

            dead++;
            if (job.Type == JobType.Discovery && await store.DiscoveryOfJobAsync(job.Id, ct) is { } discovery)
                discovery.Fail($"No worker finished the discovery ({job.Attempt} attempt(s); worker lost).", now);
            if (job.Type == JobType.ScenarioGeneration && await store.GenerationOfJobAsync(job.Id, ct) is { } generation)
                generation.Fail($"No worker finished the generation ({job.Attempt} attempt(s); worker lost).", now);
            if (job.Type == JobType.OAuthSignIn && await store.OAuthSignInOfJobAsync(job.Id, ct) is { } signIn
                && signIn.Status is Domain.Registry.OAuthSignInStatus.Preparing or Domain.Registry.OAuthSignInStatus.Exchanging)
                signIn.Fail("No worker finished this step of the sign-in (worker lost); start it again.", now);
            // Only items that had no result: one whose result was stored before the worker vanished keeps it, and counting
            // it again finished the execution early and left its counters wrong.
            var lost = job.Items.Count(item => item.Item.MarkErrored("worker-lost", $"No worker finished the item after {job.Attempt} attempt(s) (worker lost).", now));
            if (lost > 0) execution?.CountErrored(lost);
            logger.LogWarning("Job {Job} is dead after {Attempts} attempt(s): {Error}", job.Id, job.Attempt, job.LastError);
        }

        foreach (var execution in executions.Values) execution.CompleteIfDone(now);

        var unclaimed = 0;
        foreach (var job in await store.NeverClaimedJobsAsync([JobType.Discovery, JobType.ScenarioGeneration], now.AddMinutes(-options.UnclaimedInteractiveJobMinutes), options.BatchSize, ct))
        {
            var reason = $"No worker took this job within {options.UnclaimedInteractiveJobMinutes} minutes: no worker of the server's pool seems to be running. Ask the platform administrator, then start it again.";
            job.FailBeforeStart("no-worker", now);
            if (job.Type == JobType.Discovery && await store.DiscoveryOfJobAsync(job.Id, ct) is { } waiting) waiting.Fail(reason, now);
            if (job.Type == JobType.ScenarioGeneration && await store.GenerationOfJobAsync(job.Id, ct) is { } request) request.Fail(reason, now);
            dead++;
            unclaimed++;
        }

        foreach (var (job, pool) in await store.StaleQueuedJobsAsync(now.AddSeconds(-options.RepublishQueuedAfterSeconds), options.BatchSize, ct))
        {
            job.Requeue(now);
            store.AddOutbox(OutboxMessage.JobDispatch(job, pool, now));
            republished++;
        }

        if (expired.Count + republished + unclaimed > 0) await unitOfWork.SaveChangesAsync(ct);
        return (requeued, dead, republished);
    }
}
