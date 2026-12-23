using System.Globalization;
using McpSentinel.Evaluation.Conformance;
using McpSentinel.Evaluation.Metrics;
using McpSentinel.Evaluation.Regression;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Evaluation.Gates;

public enum GateVerdict { Passed, Failed, Inconclusive }

public enum GateRuleStatus { Passed, Failed, Unavailable }

public sealed record GateRuleResult
{
    public required string Id { get; init; }
    public required string Metric { get; init; }
    public required string Condition { get; init; }
    public required string Scope { get; init; }
    public required bool Blocking { get; init; }
    public required GateRuleStatus Status { get; init; }

    /// <summary>The value the rule was decided on (the worst target for each-target rules).</summary>
    public double? Actual { get; init; }

    public required string Detail { get; init; }
}

public sealed record GateResult
{
    public required string Policy { get; init; }
    public required GateVerdict Verdict { get; init; }
    public required string Reason { get; init; }
    public required IReadOnlyList<GateRuleResult> Rules { get; init; }
}

/// <summary>Evaluates a quality gate policy on a finished run, optionally with its regression analysis (docs/EVALUATION-SPEC.md §13).</summary>
public static class QualityGateEvaluator
{
    /// <summary>Depend on load, provider and model version as much as on the server: advisory unless the policy says otherwise.</summary>
    private static readonly HashSet<string> AdvisoryMetrics =
        ["toolLatencyMedianMs", "toolLatencyP95Ms", "modelLatencyMedianMs", "modelLatencyP95Ms", "inputTokensMedian", "inputTokensP95", "outputTokensMedian"];

    /// <summary>
    /// Verdict precedence: a failed reliability rule (erroredRate) makes the gate Inconclusive — failure counts are not
    /// trustworthy when too much could not be evaluated; otherwise any failed blocking rule fails it; otherwise a blocking
    /// rule without data makes it Inconclusive. Advisory rules never change the verdict.
    /// </summary>
    public static GateResult Evaluate(QualityGatePolicyDocument policy, ComparableRun run, RegressionResult? regression)
    {
        var results = policy.Spec.Rules.Select((rule, i) => EvaluateRule(rule, i, run, regression)).ToList();
        var blocking = results.Where(r => r.Blocking).ToList();
        var reliability = blocking.Where(r => r.Metric == "erroredRate" && r.Status == GateRuleStatus.Failed).ToList();
        var failed = blocking.Where(r => r.Status == GateRuleStatus.Failed).ToList();
        var unavailable = blocking.Where(r => r.Status == GateRuleStatus.Unavailable).ToList();

        var (verdict, reason) =
            reliability.Count > 0 ? (GateVerdict.Inconclusive, $"Reliability rule failed ({Ids(reliability)}): too much of the run could not be evaluated.")
            : failed.Count > 0 ? (GateVerdict.Failed, $"{failed.Count} blocking rule(s) failed: {Ids(failed)}.")
            : unavailable.Count > 0 ? (GateVerdict.Inconclusive, $"Required data unavailable for {Ids(unavailable)}.")
            : (GateVerdict.Passed, $"All {blocking.Count} blocking rule(s) passed.");

        var name = policy.Metadata.Version is { } v ? $"{policy.Metadata.Key}@{v}" : policy.Metadata.Key;
        return new GateResult { Policy = name, Verdict = verdict, Reason = reason, Rules = results };
    }

    private static string Ids(IEnumerable<GateRuleResult> rules) => string.Join(", ", rules.Select(r => r.Id));

    private static GateRuleResult EvaluateRule(GateRuleSpec rule, int index, ComparableRun run, RegressionResult? regression)
    {
        var blocking = (rule.Severity ?? (AdvisoryMetrics.Contains(rule.Metric) ? "advisory" : "blocking")) == "blocking";
        var condition = $"{rule.Metric} {rule.Op} {F(rule.Value)}";
        var scope = rule.Metric == "breakingCatalogChanges" ? "overall" : rule.Scope;   // the catalog belongs to the server, not a target
        var result = new GateRuleResult
        {
            Id = rule.Id ?? $"rule-{index + 1}", Metric = rule.Metric, Condition = condition, Scope = scope,
            Blocking = blocking, Status = GateRuleStatus.Unavailable, Detail = "",
        };

        // Values per scope group: overall = one group; each-target = one per target with data.
        var groups = scope == "each-target"
            ? run.Scenarios.GroupBy(s => s.Target ?? RegressionComparer.NoTarget, StringComparer.Ordinal).Select(g => (Name: g.Key, Scenarios: g.ToList()))
            : [(Name: "overall", Scenarios: run.Scenarios.ToList())];

        var values = new List<(string Group, double Value)>();
        string? unavailable = null;
        foreach (var (group, scenarios) in groups)
        {
            var (value, why) = Measure(rule, scenarios, regression);
            if (value is { } v) values.Add((group, v));
            else unavailable ??= why;
        }

        if (values.Count == 0)
            return result with { Detail = unavailable ?? "No data." };

        var failing = values.Where(v => !Holds(v.Value, rule.Op, rule.Value)).ToList();
        var worst = failing.Count > 0 ? failing[0] : values[0];
        var detail = scope == "each-target"
            ? string.Join("; ", values.Select(v => $"{v.Group}: {F(v.Value)}"))
            : F(values[0].Value);
        return result with
        {
            Status = failing.Count == 0 ? GateRuleStatus.Passed : GateRuleStatus.Failed,
            Actual = worst.Value,
            Detail = detail,
        };
    }

    /// <summary>The metric's value for a group of scenario runs, or why it cannot be computed.</summary>
    private static (double? Value, string Why) Measure(GateRuleSpec rule, List<ComparableScenario> scenarios, RegressionResult? regression)
    {
        var items = scenarios.SelectMany(s => s.Items).ToList();
        AggregateMetrics Agg() => MetricsCalculator.Aggregate(items);
        (double?, string) Ratio(Ratio r) => (r.Value, $"{rule.Metric}: no item measured it (n/a).");
        (double?, string) Latency(double? ms, string what) => (ms, $"{rule.Metric}: {what}.");
        LatencySummary Tokens(Func<ItemMetrics, int?> pick) =>
            LatencySummary.From(items.Where(i => i.Outcome is ItemOutcome.Passed or ItemOutcome.Failed).Select(i => pick(i.Metrics)).OfType<int>().Select(t => (double)t));

        switch (rule.Metric)
        {
            case "toolSelectionAccuracy": return Ratio(Agg().ToolSelection);
            case "argumentAccuracy": return Ratio(Agg().ArgumentAccuracy);
            case "argumentSchemaCompliance": return Ratio(Agg().ArgumentSchemaCompliance);
            case "executionSuccessRate": return Ratio(Agg().ExecutionSuccess);
            case "outputCorrectness": return Ratio(Agg().OutputCorrectness);
            case "multiStepSuccess": return Ratio(Agg().MultiStep);
            case "toolLatencyMedianMs": return Latency(Agg().ToolLatency.MedianMs, "no live tool calls");
            case "toolLatencyP95Ms": return Latency(Agg().ToolLatency.P95Ms, "p95 needs at least 20 samples");
            case "modelLatencyMedianMs": return Latency(Agg().ModelLatency.MedianMs, "no model calls");
            case "modelLatencyP95Ms": return Latency(Agg().ModelLatency.P95Ms, "p95 needs at least 20 samples");

            // Sums per item (all its model calls); an item whose provider reported none is not 0.
            case "inputTokensMedian": return Latency(Tokens(m => m.InputTokens).MedianMs, "no item reported input tokens");
            case "inputTokensP95": return Latency(Tokens(m => m.InputTokens).P95Ms, "p95 needs at least 20 items with input tokens");
            case "outputTokensMedian": return Latency(Tokens(m => m.OutputTokens).MedianMs, "no item reported output tokens");

            case "scenarioPassRate":
                return PassRate(scenarios, "no scenario run was evaluated");
            case "blockingScenarioPassRate":
                var tag = rule.Tag ?? "critical";
                return PassRate([.. scenarios.Where(s => s.Tags.Contains(tag, StringComparer.Ordinal))], $"no evaluated scenario is tagged '{tag}'");
            case "erroredRate":
                var counted = scenarios.Where(s => s.Summary.Verdict != ItemOutcome.Skipped).ToList();
                return counted.Count == 0
                    ? (null, "no scenario run")
                    : ((double)counted.Count(s => s.Summary.Verdict is ItemOutcome.Errored or ItemOutcome.Cancelled) / counted.Count, "");
            case "protocolErrors":
                // Distinct failed error-level conformance rules per scenario run (not per trial).
                return (scenarios.Sum(s => s.Items.SelectMany(i => i.Rules.Values)
                    .Where(r => r.Level == RuleLevel.Error && r.Outcome == Assertions.AssertionOutcome.Failed)
                    .Select(r => r.RuleId).Distinct().Count()), "");

            case "newFailures":
                if (regression is null) return (null, "newFailures needs a baseline (--baseline).");
                if (regression.Counts.Matched == 0) return (null, "newFailures: no scenario × target pair appears in both runs, so nothing was compared.");
                var ids = scenarios.Select(s => (s.Key, s.Target)).ToHashSet();
                return (regression.Scenarios.Count(c => c.Classification == ScenarioClassification.NewFailure && ids.Contains((c.Key, c.Target))
                                                       && (!rule.SignificantOnly || c.Confidence == ChangeConfidence.Significant)), "");
            case "breakingCatalogChanges":
                if (regression is null) return (null, "breakingCatalogChanges needs a baseline (--baseline).");
                var ack = rule.Acknowledged.ToHashSet(StringComparer.Ordinal);
                return (regression.Catalog.SelectMany(c => c.Changes).Count(c => c.Kind == CatalogChangeKind.Breaking && !ack.Contains(c.Tool)), "");

            default:
                return (null, $"Unknown metric '{rule.Metric}'.");
        }
    }

    private static (double?, string) PassRate(List<ComparableScenario> scenarios, string none)
    {
        var evaluated = scenarios.Where(s => s.Summary.Verdict is ItemOutcome.Passed or ItemOutcome.Failed).ToList();
        return evaluated.Count == 0 ? (null, none) : ((double)evaluated.Count(s => s.Summary.Verdict == ItemOutcome.Passed) / evaluated.Count, "");
    }

    private static bool Holds(double actual, string op, double expected) => op switch
    {
        ">=" => actual >= expected - 1e-9,
        "<=" => actual <= expected + 1e-9,
        ">" => actual > expected + 1e-9,
        "<" => actual < expected - 1e-9,
        "==" => Math.Abs(actual - expected) <= 1e-9,
        _ => false,
    };

    private static string F(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
}
