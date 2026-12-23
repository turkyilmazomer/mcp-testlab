using McpSentinel.Domain.Execution;
using McpSentinel.Domain.Models;
using McpSentinel.Domain.Registry;

namespace McpSentinel.Application.Workers;

/// <summary>The token broker's state per delegated OAuth credential (ADR-022).</summary>
public interface IOAuthTokenStore
{
    /// <summary>Tracked.</summary>
    Task<OAuthTokenState?> GetAsync(Guid serverEnvironmentId, string secretName, CancellationToken ct);

    void Add(OAuthTokenState state);
}

public interface IWorkerStore
{
    void Add(Worker worker);

    void Add(WorkerKey key);

    Task<WorkerKey?> FindWorkerKeyByPrefixAsync(string prefix, CancellationToken ct);

    Task<WorkerKey?> GetWorkerKeyAsync(Guid keyId, CancellationToken ct);

    Task<bool> WorkerKeyNameExistsAsync(string name, CancellationToken ct);

    Task<IReadOnlyList<WorkerKey>> ListWorkerKeysAsync(CancellationToken ct);

    Task<Worker?> GetWorkerAsync(Guid workerId, CancellationToken ct);

    /// <summary>The job with its items (tracked).</summary>
    Task<Job?> GetJobAsync(Guid jobId, CancellationToken ct);

    Task<Execution> GetExecutionAsync(Guid executionId, CancellationToken ct);

    Task<IReadOnlyList<ExecutionScenario>> ScenariosAsync(IReadOnlyCollection<Guid> scenarioIds, CancellationToken ct);

    Task<IReadOnlyList<ExecutionTarget>> TargetsAsync(Guid executionId, CancellationToken ct);

    /// <summary>The environments of active servers in active projects that this pool reaches (stdio servers left out).</summary>
    Task<IReadOnlyList<ServerEnvironment>> ServerEnvironmentsOfPoolAsync(Guid poolId, CancellationToken ct);

    Task<ServerEnvironment> GetServerEnvironmentAsync(Guid serverEnvironmentId, CancellationToken ct);

    Task<(ModelConfigurationVersion Version, string Key)> GetModelConfigurationVersionAsync(Guid versionId, CancellationToken ct);

    Task<(AgentProfileVersion Version, string Key)> GetAgentProfileVersionAsync(Guid versionId, CancellationToken ct);

    void Add(Attempt attempt);

    Task<Attempt?> GetAttemptAsync(long itemId, int attemptNumber, CancellationToken ct);

    Task<IReadOnlyList<Attempt>> RunningAttemptsAsync(Guid jobId, CancellationToken ct);

    void Add(AssertionResult result);

    void Add(ExecutionArtifact artifact);

    Task<string> ProjectKeyAsync(Guid projectId, CancellationToken ct);

    /// <summary>The server key and the project environment key of a server environment.</summary>
    Task<(string Server, string Environment)> ServerEnvironmentKeysAsync(Guid serverEnvironmentId, CancellationToken ct);
}
