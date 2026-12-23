using McpSentinel.Domain.Execution;

namespace McpSentinel.Application.Dispatch;

/// <summary>A pending job with what the scheduler needs to decide: environment window, project and pool.</summary>
public sealed record SchedulableJob(Job Job, Guid ServerEnvironmentId, int MaxParallelItems, string PoolKey);

public interface ISchedulingStore
{
    /// <summary>
    /// Pending jobs of enabled pools — of executions not being cancelled, discoveries and generations — highest priority and oldest
    /// first (tracked).
    /// </summary>
    Task<IReadOnlyList<SchedulableJob>> PendingJobsAsync(int limit, CancellationToken ct);

    /// <summary>Queued or running jobs per server environment, discoveries included (the window that protects the system under test).</summary>
    Task<IReadOnlyDictionary<Guid, int>> ActiveJobsPerEnvironmentAsync(CancellationToken ct);

    /// <summary>Queued or running jobs per project (fairness).</summary>
    Task<IReadOnlyDictionary<Guid, int>> ActiveJobsPerProjectAsync(CancellationToken ct);

    Task<IReadOnlyList<Execution>> ExecutionsAsync(IReadOnlyCollection<Guid> executionIds, CancellationToken ct);

    void AddOutbox(OutboxMessage message);

    Task<IReadOnlyList<OutboxMessage>> UnsentOutboxAsync(int limit, CancellationToken ct);

    /// <summary>Running jobs whose lease expired, with their items (tracked).</summary>
    Task<IReadOnlyList<Job>> ExpiredLeasesAsync(DateTime nowUtc, int limit, CancellationToken ct);

    /// <summary>Queued since before <paramref name="queuedBeforeUtc"/> and without an unsent message: the message was lost.</summary>
    Task<IReadOnlyList<(Job Job, string PoolKey)>> StaleQueuedJobsAsync(DateTime queuedBeforeUtc, int limit, CancellationToken ct);

    /// <summary>Queued jobs of these types that no worker ever claimed, created before the given time.</summary>
    Task<IReadOnlyList<Job>> NeverClaimedJobsAsync(IReadOnlyList<JobType> types, DateTime createdBeforeUtc, int limit, CancellationToken ct);

    Task<string> PoolKeyAsync(Guid poolId, CancellationToken ct);

    /// <summary>The discovery a discovery job runs (tracked).</summary>
    Task<Domain.Registry.Discovery?> DiscoveryOfJobAsync(Guid jobId, CancellationToken ct);

    /// <summary>The generation request a generation job runs (tracked).</summary>
    Task<Domain.Scenarios.GenerationRequest?> GenerationOfJobAsync(Guid jobId, CancellationToken ct);

    /// <summary>The dashboard OAuth sign-in a sign-in job runs a step of (tracked).</summary>
    Task<Domain.Registry.OAuthSignIn?> OAuthSignInOfJobAsync(Guid jobId, CancellationToken ct);

    /// <summary>Attempts of the job still marked running (tracked).</summary>
    Task<IReadOnlyList<Attempt>> RunningAttemptsAsync(Guid jobId, CancellationToken ct);
}

public enum DispatchResult { Published, Unroutable, Unavailable }

/// <summary>Publishes a job message to the pool's queue (RabbitMQ in Infrastructure). Never the source of truth.</summary>
public interface IJobDispatcher
{
    Task<(DispatchResult Result, string? Error)> PublishAsync(string poolKey, string payload, string messageId, CancellationToken ct);
}

/// <summary>Leader election for the background loops (ARCHITECTURE §8.3): one Api instance schedules, publishes and reaps.</summary>
public interface ILeaderLock
{
    Task<ILeadership?> TryAcquireAsync(string name, CancellationToken ct);
}

public interface ILeadership : IAsyncDisposable
{
    Task<bool> IsHeldAsync(CancellationToken ct);
}
