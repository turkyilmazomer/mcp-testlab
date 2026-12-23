using McpSentinel.Contracts.Scenarios;

namespace McpSentinel.Contracts.Executions;

/// <summary>Promote a finished run of the dataset to its baseline for <paramref name="Tag"/> (default <c>default</c>).</summary>
public sealed record PromoteBaselineRequest(Guid Execution, string? Tag = null);

/// <summary>
/// A dataset's reference run (DOMAIN-MODEL §7): later runs of the dataset are compared with the active baseline of a tag.
/// Replaced baselines stay listed with <paramref name="ReplacedUtc"/>.
/// </summary>
public sealed record BaselineDto(Guid Id, string Dataset, string Tag, Guid Execution, int? DatasetVersion, string? Verdict, UserRefDto PromotedBy,
    DateTime PromotedUtc, bool Active, DateTime? ReplacedUtc);

/// <summary>A dimension that differs between the two runs; <paramref name="Primary"/> ones decide whether the comparison is confounded.</summary>
public sealed record DimensionDifferenceDto(string Dimension, bool Primary, string Baseline, string Current);

/// <summary>EVALUATION-SPEC §11.1: what differs, and the statement every regression report carries.</summary>
public sealed record ComparabilityDto(IReadOnlyList<DimensionDifferenceDto> Differences, string? IntendedDimension, bool Confounded, string Statement);

/// <summary>One scenario × target across the two runs (§11.2): classification, confidence and the pass rates behind it.</summary>
public sealed record ScenarioComparisonDto(string Scenario, string? Target, string Classification, string Confidence, string? BaselineVerdict,
    string? CurrentVerdict, double? BaselinePassRate, double? CurrentPassRate, int BaselineTrials, int CurrentTrials, double? PValue,
    bool? FailureCategoriesChanged, string Note);

/// <summary>A behaviour, argument, performance, token or metric change (§11.3): informational unless it caused failures.</summary>
public sealed record RegressionFindingDto(string Kind, string Subject, string Description, bool Degradation);

/// <summary>A tool catalog change between the two runs' discoveries (§11.4).</summary>
public sealed record RegressionCatalogChangeDto(string Kind, string Tool, string Description);

public sealed record RegressionCatalogDto(string Server, IReadOnlyList<RegressionCatalogChangeDto> Changes, IReadOnlyList<string> AffectedScenarios);

public sealed record RegressionCountsDto(int Matched, int NewFailures, int SignificantNewFailures, int Resolved, int PersistentFailures, int Stable,
    int Added, int Removed, int Inconclusive, int TestChanged, int BreakingCatalogChanges);

/// <summary>
/// A regression comparison of an execution with a baseline execution, as the engine's comparer computed it — the same
/// result <c>sentinel compare</c> gives for two reports. <paramref name="Id"/> and <paramref name="CreatedUtc"/> are null
/// for a comparison computed on request and not stored; <paramref name="Baseline"/> is the baseline record it used.
/// </summary>
public sealed record RegressionComparisonDto(Guid? Id, Guid Execution, Guid BaselineExecution, int EvaluationRevision, Guid? Baseline, DateTime? CreatedUtc,
    ComparabilityDto Comparability, RegressionCountsDto Counts, IReadOnlyList<ScenarioComparisonDto> Scenarios, IReadOnlyList<RegressionFindingDto> Findings,
    IReadOnlyList<RegressionCatalogDto> Catalog);

/// <summary>
/// One completed run of a golden dataset as a point of its quality trend: when, which dataset version and environment,
/// the server version label (CI context), run and gate verdicts, scenario × target results passed, and the execution's
/// aggregated metrics by key (ratios 0–1, latencies in ms, tokens).
/// </summary>
public sealed record TrendPointDto(Guid Execution, DateTime CompletedUtc, int DatasetVersion, string Environment, string? ServerVersion, string? Verdict,
    string? GateVerdict, int Results, int ResultsPassed, IReadOnlyDictionary<string, double> Metrics);

/// <summary>Quality trends of a dataset: its completed runs, oldest first.</summary>
public sealed record DatasetTrendDto(string Dataset, IReadOnlyList<TrendPointDto> Points);
