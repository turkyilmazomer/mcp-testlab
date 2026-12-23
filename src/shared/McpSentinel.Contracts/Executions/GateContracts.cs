using McpSentinel.Contracts.Scenarios;

namespace McpSentinel.Contracts.Executions;

/// <summary>
/// A <c>kind: QualityGatePolicy</c> YAML document (SCENARIO-FORMAT §12.1), validated with the engine's loader. Its
/// <c>metadata.key</c> names the policy; <c>metadata.version</c> is ignored — the platform numbers versions.
/// </summary>
public sealed record GatePolicyContentRequest(string Content);

/// <summary>Make the policy the project default (every run without a dataset gate or a requested gate uses it), or stop.</summary>
public sealed record SetProjectDefaultGateRequest(bool Default);

/// <summary>The policy every run of the dataset is gated by; null removes it (the project default applies again).</summary>
public sealed record SetDatasetGateRequest(string? Policy);

public sealed record GatePolicySummaryDto(string Key, string Title, int LatestVersion, bool ProjectDefault);

public sealed record GatePolicyVersionDto(string Policy, int Number, string Title, string Content, string ContentHash, UserRefDto CreatedBy, DateTime CreatedUtc);

/// <summary><paramref name="Datasets"/>: the datasets gated by this policy.</summary>
public sealed record GatePolicyDto(string Key, string Title, bool ProjectDefault, IReadOnlyList<string> Datasets, GatePolicyVersionDto Latest,
    IReadOnlyList<int> Versions);

/// <summary>One rule's result: <paramref name="Status"/> passed | failed | unavailable; <paramref name="Actual"/> the value it was decided on.</summary>
public sealed record GateRuleResultDto(string Id, string Metric, string Condition, string Scope, bool Blocking, string Status, double? Actual, string Detail);

/// <summary>
/// The quality gate of an execution's evaluation revision (EVALUATION-SPEC §13): <paramref name="Verdict"/> passed |
/// failed | inconclusive. <paramref name="BaselineExecution"/>: the run the regression rules were measured against.
/// </summary>
public sealed record GateEvaluationDto(int EvaluationRevision, string Policy, int PolicyVersion, string Verdict, string Reason, Guid? BaselineExecution,
    DateTime CreatedUtc, IReadOnlyList<GateRuleResultDto> Rules);

/// <summary>
/// The gate pinned when the execution was created: the policy version, the limit given with the run (it only tightens
/// the policy) and where it came from — dataset | request | project.
/// </summary>
public sealed record ExecutionGateDto(string Policy, int Version, string Source, double? MaxErrorRate);

/// <summary>The baseline pinned when the execution was created: an explicit run, or a dataset's baseline of <paramref name="Tag"/>.</summary>
public sealed record ExecutionBaselineDto(Guid Execution, string? Tag);
