using McpSentinel.Contracts.Scenarios;

namespace McpSentinel.Contracts.Executions;

/// <summary>A version label of the server that completed central runs carry (CI context <c>serverVersion</c>), and its latest decision.</summary>
public sealed record ReleaseVersionDto(string Version, int Runs, DateTime LatestRunUtc, string? LatestDecision, DateTime? LatestDecisionUtc);

public sealed record ReleaseTargetDto(string Target, int Scenarios, int Passed, int Failed, int Errored);

/// <summary>The run's stored comparison with its baseline: the statement, counts, new failures and breaking catalog changes.</summary>
public sealed record ReleaseRegressionDto(Guid BaselineExecution, string Statement, bool Confounded, int NewFailures, int SignificantNewFailures, int Resolved,
    int BreakingCatalogChanges, IReadOnlyList<string> NewFailureScenarios, IReadOnlyList<string> BreakingChanges);

/// <summary>
/// One evidence run: its source (dataset key and version, suite, or ad-hoc), environment, run and gate verdicts, the
/// gate's failed or data-less blocking rules, scenario results per target, and its regression.
/// </summary>
public sealed record ReleaseRunDto(Guid Execution, string Source, string Environment, string? Verdict, string? GateVerdict, string? Gate, bool AllApproved,
    DateTime? CompletedUtc, IReadOnlyList<ReleaseTargetDto> Targets, IReadOnlyList<GateRuleResultDto> GateProblems, ReleaseRegressionDto? Regression);

public sealed record ReleaseCoverageDto(string? CatalogHash, int Tools, int ToolsWithApprovedTests, int Requirements, int ScenariosWithoutRequirement);

/// <summary>A blocking issue: an approval needs it waived with a reason. <paramref name="Id"/> is what a waiver names.</summary>
public sealed record ReleaseIssueDto(string Id, string Kind, string Description);

/// <summary>
/// Release Readiness of a server version (USER-WORKFLOWS §7): the latest completed run per source and environment that
/// carries the version label (older ones are <paramref name="Superseded"/>), the blocking issues they raise and the
/// recommendation — ready | not-ready | no-evidence — plus open triage of their scenarios and the server's coverage.
/// <see cref="ReadinessHash"/>: what a decision must name, so it is made on exactly what was reviewed.
/// </summary>
public sealed record ReleaseReadinessDto(string Server, string Version, string Recommendation, IReadOnlyList<ReleaseIssueDto> BlockingIssues,
    IReadOnlyList<ReleaseRunDto> Runs, IReadOnlyList<Guid> Superseded, IReadOnlyList<TriageDto> OpenTriage, ReleaseCoverageDto? Coverage)
{
    public string ReadinessHash { get; init; } = "";
}

public sealed record ReleaseWaiverDto(string Issue, string Reason);

/// <summary>
/// <paramref name="Decision"/> approved | rejected | approved-with-waiver; a justification always; for a waiver, one
/// reason per blocking issue; <paramref name="ReadinessHash"/> the readiness the decider reviewed.
/// </summary>
public sealed record ReleaseDecisionRequest(string Version, string Decision, string Justification, IReadOnlyList<ReleaseWaiverDto>? Waivers, string ReadinessHash);

/// <summary>An append-only sign-off; <see cref="Evidence"/> (the readiness it was made on) only when one assessment is read.</summary>
public sealed record ReleaseAssessmentDto(Guid Id, string Server, string Version, string Decision, string Justification, IReadOnlyList<ReleaseWaiverDto> Waivers,
    string EvidenceHash, UserRefDto DecidedBy, DateTime DecidedUtc)
{
    public ReleaseReadinessDto? Evidence { get; init; }
}
