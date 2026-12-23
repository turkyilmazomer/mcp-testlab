using McpSentinel.Evaluation.Metrics;
using McpSentinel.Evaluation.Traces;

namespace McpSentinel.Evaluation.Regression;

// Input and output of regression analysis (docs/EVALUATION-SPEC.md §11). The input is host-neutral: the CLI maps run
// reports to it, the platform will map persisted executions to it.

/// <summary>One side of a comparison: a finished, evaluated (and masked) run.</summary>
public sealed record ComparableRun
{
    public required string RunId { get; init; }
    public required string Environment { get; init; }
    public required string EngineVersion { get; init; }

    /// <summary>Version label of the server under test, as passed by the pipeline (may be absent).</summary>
    public string? ServerVersion { get; init; }

    public IReadOnlyList<string> ProviderModelIds { get; init; } = [];

    /// <summary>Target key → most specific resolved model identity (digest, versioned id or alias).</summary>
    public IReadOnlyDictionary<string, string> ModelIdentities { get; init; } = new Dictionary<string, string>();

    /// <summary>Judge model identity and rubric hashes, when judge assertions ran.</summary>
    public string? JudgeConfiguration { get; init; }

    /// <summary>Key and hash of the tool descriptions the model read instead of the server's; null: the server's own.</summary>
    public string? CatalogOverride { get; init; }

    /// <summary>Placement and hash of the server instructions the model was told; null: none.</summary>
    public string? ServerInstructions { get; init; }

    public required IReadOnlyList<ComparableScenario> Scenarios { get; init; }
}

/// <summary>A scenario × target with its trials.</summary>
public sealed record ComparableScenario
{
    public required string Key { get; init; }
    public string? Title { get; init; }

    /// <summary>Model configuration key for agentic scenarios; null for protocol/functional scenarios.</summary>
    public string? Target { get; init; }

    /// <summary>Server key the scenario ran against (null in reports written before M2.3).</summary>
    public string? Server { get; init; }

    /// <summary>The environment the scenario ran in; null: the run's.</summary>
    public string? Environment { get; init; }

    /// <summary>Content hash of the normalized scenario — differs ⇒ the test changed (§11.1).</summary>
    public required string ContentHash { get; init; }

    /// <summary>Hash of the model configuration and agent profile used for the target (null if not agentic or unknown).</summary>
    public string? TargetConfigHash { get; init; }

    public IReadOnlyList<string> Tags { get; init; } = [];
    public required TrialSummary Summary { get; init; }
    public required IReadOnlyList<ItemEvaluation> Items { get; init; }

    public string Id => Target is null ? Key : $"{Key} [{Target}]";
}

public sealed record RegressionOptions
{
    public double Alpha { get; init; } = 0.05;
    public double MinEffectSize { get; init; } = 0.2;
    public int MinTrialsForSignificance { get; init; } = 5;
    public double TrajectoryTvdThreshold { get; init; } = 0.3;
    public int MinLatencySamples { get; init; } = 20;
    public double LatencyRelativeIncrease { get; init; } = 0.2;
    public double LatencyAbsoluteIncreaseMs { get; init; } = 100;
    public double TokenRelativeChange { get; init; } = 0.2;

    /// <summary>The dimension the comparison is meant to vary (server, model, environment); null = infer.</summary>
    public string? IntendedDimension { get; init; }
}

public enum ScenarioClassification { NewFailure, Resolved, PersistentFailure, Stable, Added, Removed, Inconclusive, TestChanged }

/// <summary>Statistical confidence in a pass-rate change (§11.2).</summary>
public enum ChangeConfidence { Significant, Unconfirmed, LowConfidence, NotApplicable }

public sealed record DimensionDifference(string Dimension, bool Primary, string Baseline, string Current);

public sealed record Comparability
{
    public required IReadOnlyList<DimensionDifference> Differences { get; init; }
    public string? IntendedDimension { get; init; }
    public required bool Confounded { get; init; }
    public required string Statement { get; init; }
}

public sealed record ScenarioComparison
{
    public required string Key { get; init; }
    public string? Target { get; init; }

    /// <summary>Set when a compared run covers several environments, where the same scenario appears once per environment.</summary>
    public string? Environment { get; init; }

    public required ScenarioClassification Classification { get; init; }
    public required ChangeConfidence Confidence { get; init; }
    public ItemOutcome? BaselineVerdict { get; init; }
    public ItemOutcome? CurrentVerdict { get; init; }
    public double? BaselinePassRate { get; init; }
    public double? CurrentPassRate { get; init; }
    public int BaselineTrials { get; init; }
    public int CurrentTrials { get; init; }
    public double? PValue { get; init; }

    /// <summary>Persistent failures: whether the set of failure categories changed.</summary>
    public bool? FailureCategoriesChanged { get; init; }

    public required string Note { get; init; }
}

public enum FindingKind { ToolSelection, Argument, Performance, TokenUsage, Metric, PassRate }

/// <summary>A behaviour, argument, performance or metric change (§11.3). Informational unless it caused failures.</summary>
public sealed record RegressionFinding(FindingKind Kind, string Subject, string Description, bool Degradation);

public sealed record CatalogComparison(string Server, IReadOnlyList<CatalogChange> Changes, IReadOnlyList<string> AffectedScenarios);

/// <summary>
/// How often the model chose a tool when it was the expected one (<c>tool-selected</c> assertions), and what those tests
/// cost: the two things a tool's description changes.
/// </summary>
public sealed record ToolSelectionComparison
{
    public required string Tool { get; init; }
    public required Metrics.Ratio Baseline { get; init; }
    public required Metrics.Ratio Current { get; init; }

    /// <summary>Median input tokens of the items that expected the tool; null when the provider reported none.</summary>
    public double? BaselineInputTokens { get; init; }
    public double? CurrentInputTokens { get; init; }
}

public sealed record RegressionCounts
{
    /// <summary>Scenario × target pairs present on both sides. 0 = nothing was actually compared.</summary>
    public int Matched { get; init; }
    public int NewFailures { get; init; }
    public int SignificantNewFailures { get; init; }
    public int Resolved { get; init; }
    public int PersistentFailures { get; init; }
    public int Stable { get; init; }
    public int Added { get; init; }
    public int Removed { get; init; }
    public int Inconclusive { get; init; }
    public int TestChanged { get; init; }
    public int BreakingCatalogChanges { get; init; }
}

public sealed record RegressionResult
{
    public required string BaselineRunId { get; init; }
    public required string CurrentRunId { get; init; }
    public required Comparability Comparability { get; init; }
    public required IReadOnlyList<ScenarioComparison> Scenarios { get; init; }
    public required IReadOnlyList<RegressionFinding> Findings { get; init; }
    public required IReadOnlyList<CatalogComparison> Catalog { get; init; }

    /// <summary>Per expected tool, over the scenarios both runs have unchanged.</summary>
    public IReadOnlyList<ToolSelectionComparison> ToolSelection { get; init; } = [];
    public required RegressionCounts Counts { get; init; }
}
