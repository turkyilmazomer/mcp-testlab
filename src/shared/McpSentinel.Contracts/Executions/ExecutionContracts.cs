using System.Text.Json.Nodes;

namespace McpSentinel.Contracts.Executions;

/// <summary>
/// An execution of one source against one server environment. The source is exactly one of: ad-hoc
/// <paramref name="Scenarios"/> (YAML documents, sentinel/v1 kind Scenario), a test <see cref="Suite"/> (its entries
/// resolved now: pinned versions or each scenario's current version), or a golden <see cref="Dataset"/> version
/// (<see cref="DatasetVersion"/>: a number or label; default the latest published; drafts and retired versions are
/// refused). <paramref name="Server"/> is required for ad-hoc scenarios; for a suite or dataset it is taken from it (if
/// given, it must match). <paramref name="Models"/> and <paramref name="AgentProfile"/> are keys of the project's
/// configurations (current versions are pinned in the manifest); for a suite or dataset without agentic scenarios they
/// are ignored. <paramref name="Trials"/> overrides each scenario's evaluation.trials. Send an <c>Idempotency-Key</c>
/// header so a retried request creates the execution once.
/// </summary>
public sealed record CreateExecutionRequest(string? Server, string Environment, IReadOnlyList<string>? Scenarios, IReadOnlyList<string>? Models,
    string? AgentProfile, int? Trials, string? Trigger, JsonObject? CiContext)
{
    /// <summary>The share (0–1) of scenario runs that may end errored before the run verdict is errored; default 0.</summary>
    public double? MaxErrorRate { get; init; }

    /// <summary>Key of a test suite of the project.</summary>
    public string? Suite { get; init; }

    /// <summary>Key of a golden dataset of the project.</summary>
    public string? Dataset { get; init; }

    /// <summary>With <see cref="Dataset"/>: a version number or label; default the latest published version.</summary>
    public string? DatasetVersion { get; init; }

    /// <summary>
    /// Key of a quality gate policy of the project (its latest version is pinned). Refused when the dataset sets another
    /// one; default the dataset's gate, else the project default, else none.
    /// </summary>
    public string? Gate { get; init; }

    /// <summary>
    /// The run to compare with: an execution id (a completed run of the project), or for a dataset a baseline tag.
    /// Default for a dataset: its active <c>default</c> baseline, if any.
    /// </summary>
    public string? Baseline { get; init; }
}

/// <summary>
/// One call of a server's tool with the given arguments, outside every test result. The environment's tool policy applies;
/// a tool not marked read-only is called only with <paramref name="Confirmed"/>, and one that may change something also
/// needs <c>executions.run-live-mutating</c>.
/// </summary>
public sealed record ToolTryRequest(string Server, string Environment, string Tool, JsonObject? Arguments, bool Confirmed = false);

public sealed record ExecutionCounters(int Total, int Completed, int Passed, int Failed, int Errored);

public sealed record ExecutionTargetDto(int Ordinal, string? ModelConfiguration, int? ModelConfigurationVersion, string? AgentProfile, int? AgentProfileVersion);

/// <summary><see cref="Version"/>: the scenario version run, for a suite or dataset source (ad-hoc documents have none).</summary>
public sealed record ExecutionScenarioDto(string Key, string Title, string Category, string ContentHash)
{
    public int? Version { get; init; }
}

/// <summary>
/// What was run (frozen in the manifest). <paramref name="Kind"/>: ad-hoc | suite | dataset. <paramref name="AllApproved"/>:
/// every scenario version run was approved (always true for a dataset version; false for ad-hoc documents) — with a
/// central run, a precondition of release evidence (DOMAIN-MODEL §4).
/// </summary>
public sealed record ExecutionSourceDto(string Kind, string? Key, int? Version, string? Label, string? ManifestHash, bool AllApproved);

public sealed record ExecutionDto(
    Guid Id,
    string Kind,
    string Status,
    string Trigger,
    string Server,
    string Environment,
    string ManifestHash,
    ExecutionCounters Counters,
    IReadOnlyList<ExecutionTargetDto> Targets,
    IReadOnlyList<ExecutionScenarioDto> Scenarios,
    Guid RequestedByUserId,
    DateTime CreatedUtc,
    DateTime? StartedUtc,
    DateTime? CompletedUtc,
    DateTime? CancelRequestedUtc,
    string? Verdict,
    string? VerdictReason)
{
    /// <summary>Changes whenever the execution does (status, counters, verdict): poll with <c>If-None-Match</c> for a 304.</summary>
    public string? ETag { get; init; }

    public ExecutionSourceDto? Source { get; init; }

    /// <summary>passed | failed | inconclusive once the gate was evaluated; null without a gate.</summary>
    public string? GateVerdict { get; init; }

    public ExecutionGateDto? Gate { get; init; }

    public ExecutionBaselineDto? Baseline { get; init; }

    /// <summary>The estimate made when the run was created (pinned in its manifest).</summary>
    public ExecutionEstimateDto? Estimate { get; init; }

    /// <summary>Model tokens the evaluated items used so far.</summary>
    public long InputTokens { get; init; }

    public long OutputTokens { get; init; }

    /// <summary>Why the platform stopped the run (budget-exceeded), when it did.</summary>
    public string? CancelReason { get; init; }

    /// <summary>Retention keeps all of the run's evidence while a legal hold is set.</summary>
    public bool LegalHold { get; init; }

    /// <summary>Why the run is held; set only while <see cref="LegalHold"/> is.</summary>
    public string? LegalHoldReason { get; init; }
}

/// <summary>Set (with a reason) or release a legal hold on an execution's evidence (DATABASE-DESIGN §9).</summary>
public sealed record LegalHoldRequest(bool Hold, string? Reason);

/// <summary><paramref name="Verdict"/>: passed | failed | errored once finalized (CI semantics), else null.</summary>
public sealed record ExecutionSummaryDto(Guid Id, string Kind, string Status, string Server, string Environment, ExecutionCounters Counters, DateTime CreatedUtc,
    string? Verdict)
{
    /// <summary>passed | failed | inconclusive once the gate was evaluated; null without a gate.</summary>
    public string? GateVerdict { get; init; }
}

/// <summary>Newest first; pass <paramref name="NextBefore"/> as <c>before</c> for the next page.</summary>
public sealed record ExecutionPage(IReadOnlyList<ExecutionSummaryDto> Items, DateTime? NextBefore);

public sealed record WorkerPoolDto(string Key, string Name, string NetworkZone, bool Enabled);

public sealed record CreateWorkerPoolRequest(string Key, string Name, string NetworkZone);

/// <summary>
/// A registered worker process. <c>Live</c>: its last heartbeat is recent (three heartbeat intervals). A restarted
/// process registers anew, so earlier registrations of the same instance stay listed as not live until they age out.
/// </summary>
/// <summary>A worker key for installations without an identity provider (SECURITY §3.2). <paramref name="Pools"/>: pool keys or "*".</summary>
public sealed record CreateWorkerKeyRequest(string Name, IReadOnlyList<string> Pools);

public sealed record WorkerKeyDto(Guid Id, string Name, string Prefix, IReadOnlyList<string> Pools, DateTime CreatedUtc, DateTime? LastUsedUtc, DateTime? RevokedUtc);

/// <summary>The only response that contains the key; it is not stored and cannot be shown again.</summary>
public sealed record CreatedWorkerKey(WorkerKeyDto Key, string Secret);

public sealed record WorkerDto(Guid Id, string Pool, string ClientId, string InstanceName, string Version, string Status, DateTime RegisteredUtc,
    DateTime LastHeartbeatUtc, int CurrentLoad, int RunningJobs, bool Live);

/// <summary>
/// An egress allow rule (SECURITY §8.2). <paramref name="Purpose"/>: mcp | llm. <paramref name="WorkerPool"/>: null for
/// every pool. Exactly one of <paramref name="HostPattern"/> (<c>host</c>, <c>*.domain</c>, an IP) and
/// <paramref name="Cidr"/>. <paramref name="Ports"/>: "*" or "80,443".
/// </summary>
public sealed record NetworkRuleDto(Guid Id, string? WorkerPool, string Purpose, string? HostPattern, string? Cidr, string Ports, bool AllowHttp);

/// <summary><paramref name="Ports"/> defaults to "443"; <paramref name="AllowHttp"/> to false (https only).</summary>
public sealed record CreateNetworkRuleRequest(string Purpose, string? WorkerPool, string? HostPattern, string? Cidr, string? Ports, bool? AllowHttp);

/// <summary>
/// Aggregated results of the latest evaluation revision (0 and empty lists until the finalizer ran). Errored, skipped
/// and cancelled items are excluded from metrics (EVALUATION-SPEC §9).
/// </summary>
public sealed record ExecutionResultsDto(Guid ExecutionId, int EvaluationRevision, string? Verdict, string? VerdictReason,
    IReadOnlyList<ScenarioResultDto> Scenarios, IReadOnlyList<MetricValueDto> Metrics);

/// <summary>One scenario on one target across its trials. <paramref name="TargetOrdinal"/> 0 is the target without a model.</summary>
public sealed record ScenarioResultDto(string Scenario, string Title, int TargetOrdinal, string? ModelConfiguration, string Verdict, int Trials, int Passed,
    int Failed, int Errored, int Skipped, double? PassRate, double? WilsonLow, double? WilsonHigh, bool Flaky, string Policy);

/// <summary><paramref name="Scope"/>: execution | target | scenario. Ratios carry numerator and denominator.</summary>
public sealed record MetricValueDto(string Scope, int? TargetOrdinal, string? Scenario, string Key, double Value, int? Numerator, int? Denominator, int Samples);

/// <summary>
/// One scenario × target × trial — which is also its address: <c>…/items/{Scenario}/{TargetOrdinal}/{Trial}</c>.
/// <paramref name="Status"/>: pending | running | completed | cancelled; <paramref name="Outcome"/>: passed | failed |
/// errored | skipped | cancelled once terminal. <paramref name="Reason"/> is the masked one-line outcome reason.
/// <paramref name="Trial"/> counts from 1.
/// </summary>
public sealed record ExecutionItemDto(string Scenario, int TargetOrdinal, string? ModelConfiguration, int Trial, string Status, string? Outcome,
    string? FailureCategory, string? Reason, int? DurationMs, DateTime? CompletedUtc, int Attempts);

/// <summary>An attempt of an item on a worker. <paramref name="Status"/>: running | completed | abandoned.</summary>
public sealed record ItemAttemptDto(int Number, string Status, string Worker, DateTime StartedUtc, DateTime? EndedUtc, string? CatalogHash);

/// <summary>An assertion of the completed attempt. <paramref name="Outcome"/>: passed | failed | errored | skipped.</summary>
public sealed record AssertionResultDto(string Assertion, string Type, bool Blocking, string Outcome, string? Message);

/// <summary>
/// An item with its attempts and assertion results. <paramref name="HasTrace"/>: a trace was stored for the completed
/// attempt (read it with <c>…/trace</c>, which needs <c>results.read-raw</c>).
/// </summary>
public sealed record ExecutionItemDetailDto(ExecutionItemDto Item, IReadOnlyList<ItemAttemptDto> Attempts, IReadOnlyList<AssertionResultDto> Assertions,
    bool HasTrace)
{
    /// <summary>The test's title as it was when the run was created.</summary>
    public string Title { get; init; } = "";

    /// <summary>
    /// What the user says in this test (the prompt, or the user messages in order), from the content frozen with the
    /// run; null for a test that calls tools directly. It is the test's own text, not something a server or a model
    /// produced.
    /// </summary>
    public string? UserInput { get; init; }
}

/// <summary>An assertion's result in one trial; <paramref name="Message"/> states expected and actual (masked).</summary>
public sealed record TrialCheckDto(int Trial, string Outcome, string? Message);

/// <summary>One verifying assertion of a criterion across the evaluated trials.</summary>
public sealed record CriterionCheckDto(string Assertion, string Type, bool Blocking, IReadOnlyList<TrialCheckDto> Trials);

/// <summary>
/// An acceptance criterion across trials (USER-WORKFLOWS §3.5, per-criterion expected vs actual). <paramref name="Outcome"/>:
/// passed (every evaluated trial met it) | failed (none did) | partial (some did) | manual (checked by a person) |
/// not-evaluated (no trial finished as passed or failed). A trial meets it when all its verifying assertions passed.
/// </summary>
public sealed record CriterionResultDto(string Id, string Text, bool Manual, string Outcome, int TrialsMet, int TrialsEvaluated, IReadOnlyList<CriterionCheckDto> Checks);

public sealed record ScenarioCriteriaDto(string Scenario, string Title, int TargetOrdinal, string? ModelConfiguration, IReadOnlyList<CriterionResultDto> Criteria);

public sealed record ExecutionCriteriaDto(Guid ExecutionId, IReadOnlyList<ScenarioCriteriaDto> Scenarios);

/// <summary>
/// One model configuration's share of an estimate: its agentic items, the tokens per item (<paramref name="Basis"/>
/// history — the mean of <paramref name="HistoryItems"/> evaluated items of earlier runs — or assumed), and the cost
/// from the allowed model's price table (null without a price in the project's currency).
/// </summary>
public sealed record TargetEstimateDto(string ModelConfiguration, int Items, long InputTokensPerItem, long OutputTokensPerItem, string Basis, int? HistoryItems,
    decimal? Cost);

/// <summary>
/// What a run will use before it starts (USER-WORKFLOWS §3.4 "cost estimate", OQ-13): items, model tokens and cost — an
/// estimate, never a promise. <paramref name="Cost"/> is null when a model has no price in <paramref name="Currency"/>.
/// Protocol and functional items use no model tokens.
/// </summary>
public sealed record ExecutionEstimateDto(int Items, int AgenticItems, long InputTokens, long OutputTokens, decimal? Cost, string Currency,
    IReadOnlyList<TargetEstimateDto> Targets, IReadOnlyList<string> Notes);
