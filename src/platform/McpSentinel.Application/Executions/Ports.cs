using McpSentinel.Domain.Execution;

namespace McpSentinel.Application.Executions;

public interface IExecutionStore
{
    Task<IReadOnlyList<WorkerPool>> ListPoolsAsync(CancellationToken ct);

    Task<WorkerPool?> FindPoolAsync(string key, CancellationToken ct);

    Task<WorkerPool?> GetPoolAsync(Guid poolId, CancellationToken ct);

    void AddPool(WorkerPool pool);

    /// <summary>Workers whose last heartbeat is at or after <paramref name="seenSinceUtc"/>, with their pool key and running jobs.</summary>
    Task<IReadOnlyList<(Worker Worker, string Pool, int RunningJobs)>> ListWorkersAsync(DateTime seenSinceUtc, CancellationToken ct);

    /// <summary>Tracked, for a status change.</summary>
    Task<Worker?> FindWorkerAsync(Guid workerId, CancellationToken ct);

    /// <summary>Every rule when <paramref name="poolId"/> is null; otherwise the pool's rules and the global ones.</summary>
    Task<IReadOnlyList<Domain.Ops.NetworkAllowRule>> NetworkRulesAsync(Guid? poolId, CancellationToken ct);

    Task<Domain.Ops.NetworkAllowRule?> GetNetworkRuleAsync(Guid ruleId, CancellationToken ct);

    void Add(Domain.Ops.NetworkAllowRule rule);

    void Remove(Domain.Ops.NetworkAllowRule rule);

    void Add(Execution execution);

    void Add(ExecutionTarget target);

    void Add(ExecutionScenario scenario);

    void Add(ExecutionItem item);

    void Add(Job job);

    Task<Execution?> FindByIdempotencyKeyAsync(Guid projectId, string idempotencyKey, CancellationToken ct);

    Task<Execution?> GetExecutionAsync(Guid projectId, Guid executionId, CancellationToken ct);

    /// <summary>
    /// Model tokens of the evaluated agentic items of a model configuration (any version) in its project's latest completed
    /// executions (at most <paramref name="executions"/>): the basis of a cost estimate.
    /// </summary>
    Task<(long InputTokens, long OutputTokens, int Items)> TokenHistoryAsync(Guid modelConfigurationId, int executions, CancellationToken ct);

    /// <summary>Newest first, created before <paramref name="beforeUtc"/> when given.</summary>
    Task<IReadOnlyList<Execution>> ListExecutionsAsync(Guid projectId, DateTime? beforeUtc, int limit, CancellationToken ct);

    Task<IReadOnlyList<ExecutionScenario>> ScenariosAsync(Guid executionId, CancellationToken ct);

    /// <summary>Jobs not yet held by a worker, with their items (tracked: cancellation changes them).</summary>
    Task<IReadOnlyList<Job>> UnclaimedJobsAsync(Guid executionId, CancellationToken ct);

    Task<int> RunningJobCountAsync(Guid executionId, CancellationToken ct);
}

/// <summary>Baselines and stored regression comparisons (DATABASE-DESIGN §5.8).</summary>
public interface IRegressionStore
{
    void Add(Baseline baseline);

    void Add(RegressionComparison comparison);

    /// <summary>Tracked.</summary>
    Task<Baseline?> ActiveBaselineAsync(Guid datasetId, string tag, CancellationToken ct);

    /// <summary>Every baseline of the dataset, newest first (not tracked).</summary>
    Task<IReadOnlyList<Baseline>> BaselinesAsync(Guid datasetId, CancellationToken ct);

    /// <summary>The stored comparisons of an execution with their findings, newest first (not tracked).</summary>
    Task<IReadOnlyList<RegressionComparison>> ComparisonsAsync(Guid executionId, CancellationToken ct);

    /// <summary>The completed executions of any version of the dataset, newest first (not tracked).</summary>
    Task<IReadOnlyList<Execution>> CompletedDatasetExecutionsAsync(Guid datasetId, int limit, CancellationToken ct);

    /// <summary>The golden dataset an execution ran (through its dataset version), if any.</summary>
    Task<Guid?> DatasetOfExecutionAsync(Guid executionId, CancellationToken ct);

    /// <summary>The distinct tool catalog hashes (<c>sha256:…</c>) the completed attempts of the execution observed.</summary>
    Task<IReadOnlyList<string>> ObservedCatalogHashesAsync(Guid executionId, CancellationToken ct);

    /// <summary>The versions of the workers whose completed attempts produced the execution's results (the engine dimension).</summary>
    Task<IReadOnlyList<string>> WorkerVersionsAsync(Guid executionId, CancellationToken ct);
}

/// <summary>Quality gate policies, their immutable versions and the gate evaluations of executions (EVALUATION-SPEC §13).</summary>
public interface IGateStore
{
    void Add(QualityGatePolicy policy);

    void Add(QualityGatePolicyVersion version);

    void Add(GateEvaluation evaluation);

    /// <summary>Tracked.</summary>
    Task<QualityGatePolicy?> FindPolicyAsync(Guid projectId, string key, CancellationToken ct);

    /// <summary>Tracked.</summary>
    Task<QualityGatePolicy?> GetPolicyAsync(Guid policyId, CancellationToken ct);

    /// <summary>Tracked.</summary>
    Task<QualityGatePolicy?> ProjectDefaultPolicyAsync(Guid projectId, CancellationToken ct);

    Task<IReadOnlyList<QualityGatePolicy>> ListPoliciesAsync(Guid projectId, CancellationToken ct);

    /// <summary>Newest first (not tracked).</summary>
    Task<IReadOnlyList<QualityGatePolicyVersion>> PolicyVersionsAsync(Guid policyId, CancellationToken ct);

    Task<QualityGatePolicyVersion?> PolicyVersionAsync(Guid policyId, int number, CancellationToken ct);

    Task<QualityGatePolicyVersion?> GetPolicyVersionAsync(Guid versionId, CancellationToken ct);

    /// <summary>The gate evaluations of an execution with their rules, newest revision first (not tracked).</summary>
    Task<IReadOnlyList<GateEvaluation>> GateEvaluationsAsync(Guid executionId, CancellationToken ct);
}

/// <summary>Failure triage (USER-WORKFLOWS §8).</summary>
public interface ITriageStore
{
    void Add(FailureTriage triage);

    /// <summary>Tracked.</summary>
    Task<FailureTriage?> GetTriageAsync(Guid projectId, Guid triageId, CancellationToken ct);

    /// <summary>Tracked: the active triage of a scenario on a target (null = every target).</summary>
    Task<FailureTriage?> ActiveTriageAsync(Guid projectId, string scenarioKey, string? targetKey, CancellationToken ct);

    /// <summary>Newest first (not tracked); <paramref name="scenarioKey"/> null = all scenarios.</summary>
    Task<IReadOnlyList<FailureTriage>> TriageAsync(Guid projectId, string? scenarioKey, bool activeOnly, CancellationToken ct);

    /// <summary>Items by id as the API addresses them: execution, scenario key, target ordinal, trial index (from 0).</summary>
    Task<IReadOnlyDictionary<long, (Guid Execution, string Scenario, int Target, int TrialIndex)>> ItemAddressesAsync(IReadOnlyCollection<long> itemIds,
        CancellationToken ct);
}

/// <summary>Release readiness and sign-off (USER-WORKFLOWS §7).</summary>
public interface IReleaseStore
{
    void Add(ReleaseAssessment assessment);

    /// <summary>Newest first (not tracked).</summary>
    Task<IReadOnlyList<ReleaseAssessment>> AssessmentsAsync(Guid projectId, Guid serverId, string? versionLabel, CancellationToken ct);

    /// <summary>
    /// The completed executions on the server environments whose CI context names <paramref name="versionLabel"/> as
    /// <c>serverVersion</c>, newest first (not tracked).
    /// </summary>
    Task<IReadOnlyList<Execution>> ExecutionsOfVersionAsync(Guid projectId, IReadOnlyCollection<Guid> serverEnvironmentIds, string versionLabel, CancellationToken ct);

    /// <summary>The version labels of completed executions on these server environments, with their run count and latest completion.</summary>
    Task<IReadOnlyList<(string Version, int Runs, DateTime LatestUtc)>> VersionLabelsAsync(Guid projectId, IReadOnlyCollection<Guid> serverEnvironmentIds,
        CancellationToken ct);
}

/// <summary>Retention (DATABASE-DESIGN §9): what is held, and batched deletes of old evidence.</summary>
public interface IRetentionStore
{
    /// <summary>Executions exempt from purging: active baselines, release assessments' evidence runs, legal holds.</summary>
    Task<IReadOnlySet<Guid>> HeldExecutionsAsync(CancellationToken ct);

    /// <summary>Up to <paramref name="batch"/> item evidence artifacts (tracked) that still hold raw messages, of executions finished before <paramref name="beforeUtc"/>, not held.</summary>
    Task<IReadOnlyList<Domain.Execution.ExecutionArtifact>> RawEvidenceAsync(DateTime beforeUtc, IReadOnlySet<Guid> held, int batch, CancellationToken ct);

    /// <summary>Deletes up to <paramref name="batch"/> item evidence artifacts of executions finished before <paramref name="beforeUtc"/>, not held.</summary>
    Task<int> PurgeArtifactsAsync(DateTime beforeUtc, IReadOnlySet<Guid> held, int batch, CancellationToken ct);

    /// <summary>Deletes up to <paramref name="batch"/> assertion results (trace detail) of executions finished before <paramref name="beforeUtc"/>, not held.</summary>
    Task<int> PurgeAssertionResultsAsync(DateTime beforeUtc, IReadOnlySet<Guid> held, int batch, CancellationToken ct);
}

/// <summary>What the finalizer reads and writes (ARCHITECTURE §8.2 "finalize"), and the results queries.</summary>
public interface IResultStore
{
    Task<IReadOnlyList<Guid>> FinalizingExecutionsAsync(int limit, CancellationToken ct);

    /// <summary>Tracked: the finalizer changes it.</summary>
    Task<Execution> GetExecutionAsync(Guid executionId, CancellationToken ct);

    Task<IReadOnlyList<ExecutionTarget>> TargetsAsync(Guid executionId, CancellationToken ct);

    Task<IReadOnlyList<ExecutionScenario>> ScenariosAsync(Guid executionId, CancellationToken ct);

    Task<IReadOnlyList<ExecutionItem>> ItemsAsync(Guid executionId, CancellationToken ct);

    /// <summary>The item of an execution by its natural key (scenario key, target ordinal, 0-based trial index).</summary>
    Task<ExecutionItem?> ItemAsync(Guid executionId, string scenario, int targetOrdinal, int trialIndex, CancellationToken ct);

    /// <summary>Number of attempts per item of the execution (items never claimed are absent).</summary>
    Task<IReadOnlyDictionary<long, int>> AttemptCountsAsync(Guid executionId, CancellationToken ct);

    /// <summary>The item's attempts in order, with the worker's instance name.</summary>
    Task<IReadOnlyList<(Attempt Attempt, string Worker)>> AttemptsAsync(long itemId, CancellationToken ct);

    Task<IReadOnlyList<AssertionResult>> AssertionResultsAsync(long attemptId, CancellationToken ct);

    /// <summary>The assertion results of every item's completed attempt in the execution (not tracked).</summary>
    Task<IReadOnlyList<AssertionResult>> CompletedAssertionResultsAsync(Guid executionId, CancellationToken ct);

    /// <summary>The item-evaluation artifact of each item's completed attempt (items without one are absent).</summary>
    Task<IReadOnlyDictionary<long, ExecutionArtifact>> EvidenceAsync(IReadOnlyCollection<long> itemIds, CancellationToken ct);

    void Add(ScenarioResult result);

    void Add(MetricValue value);

    Task<IReadOnlyList<ScenarioResult>> ScenarioResultsAsync(Guid executionId, int revision, CancellationToken ct);

    Task<IReadOnlyList<MetricValue>> MetricValuesAsync(Guid executionId, int revision, CancellationToken ct);
}
