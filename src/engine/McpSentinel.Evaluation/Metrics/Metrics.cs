using McpSentinel.Evaluation.Assertions;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios.Json;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Evaluation.Metrics;

/// <summary>A ratio metric. <see cref="Value"/> is null ("not applicable") when the denominator is 0 — never 0 % or 100 %.</summary>
public sealed record Ratio(int Numerator, int Denominator)
{
    public static Ratio None { get; } = new(0, 0);

    public double? Value => Denominator == 0 ? null : (double)Numerator / Denominator;

    public static Ratio operator +(Ratio a, Ratio b) => new(a.Numerator + b.Numerator, a.Denominator + b.Denominator);

    public override string ToString() => Value is { } v ? FormattableString.Invariant($"{v:P1} ({Numerator}/{Denominator})") : "n/a";
}

/// <summary>Per-item metric inputs (docs/EVALUATION-SPEC.md §9.1–9.2).</summary>
public sealed record ItemMetrics
{
    /// <summary>1/1 if all selection expectations passed, 0/1 if not, 0/0 if the scenario declares none.</summary>
    public Ratio ToolSelection { get; init; } = Ratio.None;

    /// <summary>Argument checks whose target call exists (conditional argument accuracy).</summary>
    public Ratio ArgumentAccuracy { get; init; } = Ratio.None;

    /// <summary>Model-generated calls whose arguments validate against the tool's inputSchema.</summary>
    public Ratio ArgumentSchemaCompliance { get; init; } = Ratio.None;

    /// <summary>Live calls without protocol error, isError or timeout — excluding <see cref="ExpectedFailures"/>.</summary>
    public Ratio ExecutionSuccess { get; init; } = Ratio.None;

    /// <summary>Live calls that failed as a passed <c>execution-failed</c> assertion expected (negative tests, §9.1).</summary>
    public int ExpectedFailures { get; init; }

    public Ratio OutputCorrectness { get; init; } = Ratio.None;
    public Ratio MultiStep { get; init; } = Ratio.None;
    public IReadOnlyList<double> ToolLatenciesMs { get; init; } = [];
    public IReadOnlyList<double> ModelLatenciesMs { get; init; } = [];
    public int ModelToolCalls { get; init; }
    public int Turns { get; init; }
    public int? InputTokens { get; init; }
    public int? OutputTokens { get; init; }
}

public sealed record AggregateMetrics
{
    public required int Items { get; init; }
    public required Ratio ToolSelection { get; init; }
    public required Ratio ArgumentAccuracy { get; init; }
    public required Ratio ArgumentSchemaCompliance { get; init; }
    public required Ratio ExecutionSuccess { get; init; }
    public int ExpectedFailures { get; init; }
    public required Ratio OutputCorrectness { get; init; }
    public required Ratio MultiStep { get; init; }
    public required LatencySummary ToolLatency { get; init; }
    public required LatencySummary ModelLatency { get; init; }
    public int? InputTokens { get; init; }
    public int? OutputTokens { get; init; }
}

/// <summary>Percentiles only with ≥ 20 samples (docs/EVALUATION-SPEC.md §9.2); otherwise median and max only.</summary>
public sealed record LatencySummary(int Samples, double? MedianMs, double? P95Ms, double? MaxMs)
{
    public static LatencySummary From(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0) return new(0, null, null, null);
        return new(sorted.Count, Percentile(sorted, 0.5), sorted.Count >= 20 ? Percentile(sorted, 0.95) : null, sorted[^1]);
    }

    private static double Percentile(List<double> sorted, double p)
    {
        var rank = p * (sorted.Count - 1);
        var lo = (int)Math.Floor(rank);
        var hi = (int)Math.Ceiling(rank);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (rank - lo);
    }
}

public static class MetricsCalculator
{
    private static readonly HashSet<string> SelectionTypes = ["tool-selected", "tool-set", "no-tool-called"];
    private static readonly HashSet<string> ArgumentTypes = ["argument-exists", "argument-equals"];
    private static readonly HashSet<string> OutputTypes = ["result-contains", "result-schema", "final-response-contains"];

    public static ItemMetrics ForItem(ExecutionTrace trace, IReadOnlyList<AssertionResult> results)
    {
        var evaluated = results.Where(r => r.Outcome is AssertionOutcome.Passed or AssertionOutcome.Failed).ToList();
        var subjectOrigin = trace.Category == ScenarioCategory.Agentic ? CallOrigin.Model : CallOrigin.Step;
        var calledTools = trace.ToolCalls.Where(c => c.Origin == subjectOrigin).Select(c => c.ToolName).ToHashSet(StringComparer.Ordinal);

        var selection = evaluated.Where(r => SelectionTypes.Contains(r.Type)).ToList();
        // Conditional: only argument checks whose target tool was actually called (EVALUATION-SPEC §9.1).
        var args = evaluated.Where(r => ArgumentTypes.Contains(r.Type) && r.Evidence.Count > 0
                                        && trace.ToolCalls.Any(c => r.Evidence.Contains(c.Sequence) && calledTools.Contains(c.ToolName))).ToList();

        // A negative test's call that failed as asserted is not an execution failure (EVALUATION-SPEC §9.1).
        var expectedFailures = results.Where(r => r.Type == "execution-failed" && r.Outcome == AssertionOutcome.Passed)
            .SelectMany(r => r.Evidence).ToHashSet();
        var forwarded = trace.ToolCalls.Where(c => c.Decision == GatewayDecision.Live && c.Origin is CallOrigin.Model or CallOrigin.Step).ToList();
        var expected = forwarded.Where(c => expectedFailures.Contains(c.Sequence) && !c.Outcome.Succeeded).ToList();
        var live = forwarded.Except(expected).ToList();
        var modelCalls = trace.ToolCalls.Where(c => c.Origin == CallOrigin.Model).ToList();

        return new ItemMetrics
        {
            ToolSelection = selection.Count == 0 ? Ratio.None : new(selection.All(r => r.Outcome == AssertionOutcome.Passed) ? 1 : 0, 1),
            ArgumentAccuracy = new(args.Count(r => r.Outcome == AssertionOutcome.Passed), args.Count),
            ArgumentSchemaCompliance = SchemaCompliance(trace, modelCalls),
            ExecutionSuccess = new(live.Count(c => c.Outcome.Succeeded), live.Count),
            ExpectedFailures = expected.Count,
            OutputCorrectness = Count(evaluated.Where(r => OutputTypes.Contains(r.Type))),
            MultiStep = Count(evaluated.Where(r => r.Type == "sequence")),
            ToolLatenciesMs = [.. forwarded.Select(c => c.Outcome.Latency.TotalMilliseconds)],
            ModelLatenciesMs = [.. trace.ModelCalls.Select(m => m.Latency.TotalMilliseconds)],
            ModelToolCalls = modelCalls.Count,
            Turns = trace.ModelCalls.Count,
            InputTokens = trace.ModelCalls.Count > 0 && trace.ModelCalls.All(m => m.InputTokens is not null) ? trace.ModelCalls.Sum(m => m.InputTokens) : null,
            OutputTokens = trace.ModelCalls.Count > 0 && trace.ModelCalls.All(m => m.OutputTokens is not null) ? trace.ModelCalls.Sum(m => m.OutputTokens) : null,
        };
    }

    /// <summary>Aggregates items that were actually evaluated (Passed/Failed); Errored/Skipped/Cancelled items are excluded.</summary>
    public static AggregateMetrics Aggregate(IEnumerable<ItemEvaluation> items) =>
        Aggregate(items.Where(i => i.Outcome is ItemOutcome.Passed or ItemOutcome.Failed).Select(i => i.Metrics));

    /// <summary>Aggregates the metrics of evaluated items (the caller has excluded Errored/Skipped/Cancelled ones).</summary>
    public static AggregateMetrics Aggregate(IEnumerable<ItemMetrics> evaluated)
    {
        var list = evaluated.ToList();
        return new AggregateMetrics
        {
            Items = list.Count,
            ToolSelection = Sum(list, m => m.ToolSelection),
            ArgumentAccuracy = Sum(list, m => m.ArgumentAccuracy),
            ArgumentSchemaCompliance = Sum(list, m => m.ArgumentSchemaCompliance),
            ExecutionSuccess = Sum(list, m => m.ExecutionSuccess),
            ExpectedFailures = list.Sum(m => m.ExpectedFailures),
            OutputCorrectness = Sum(list, m => m.OutputCorrectness),
            MultiStep = Sum(list, m => m.MultiStep),
            ToolLatency = LatencySummary.From(list.SelectMany(m => m.ToolLatenciesMs)),
            ModelLatency = LatencySummary.From(list.SelectMany(m => m.ModelLatenciesMs)),
            InputTokens = list.Count > 0 && list.All(m => m.InputTokens is not null) ? list.Sum(m => m.InputTokens) : null,
            OutputTokens = list.Count > 0 && list.All(m => m.OutputTokens is not null) ? list.Sum(m => m.OutputTokens) : null,
        };
    }

    private static Ratio SchemaCompliance(ExecutionTrace trace, List<ToolCallRecord> modelCalls)
    {
        var valid = 0;
        var total = 0;
        foreach (var group in modelCalls.GroupBy(c => c.ToolName))
        {
            var schema = trace.Discovery?.Tools.FirstOrDefault(t => t.Name == group.Key)?.InputSchema;
            if (schema is null) { total += group.Count(); continue; } // calling an unknown tool is non-compliant
            using var validator = JsonSchemaValidator.Compile(schema.ToJsonString());
            foreach (var call in group)
            {
                total++;
                if (validator.IsValid(call.Arguments)) valid++;
            }
        }

        return new(valid, total);
    }

    private static Ratio Count(IEnumerable<AssertionResult> results)
    {
        var list = results.ToList();
        return new(list.Count(r => r.Outcome == AssertionOutcome.Passed), list.Count);
    }

    private static Ratio Sum(List<ItemMetrics> items, Func<ItemMetrics, Ratio> pick) => items.Aggregate(Ratio.None, (acc, m) => acc + pick(m));
}

/// <summary>Scenario verdict across trials (docs/EVALUATION-SPEC.md §9.3).</summary>
public sealed record TrialSummary
{
    public required int Trials { get; init; }
    public required int Passed { get; init; }
    public required int Failed { get; init; }
    public required int Errored { get; init; }
    public required int Skipped { get; init; }
    public double? PassRate { get; init; }
    public double? WilsonLow { get; init; }
    public double? WilsonHigh { get; init; }
    public required bool Flaky { get; init; }
    public required ItemOutcome Verdict { get; init; }
    public required string Policy { get; init; }

    public static TrialSummary From(IReadOnlyList<ItemOutcome> outcomes, System.Text.Json.Nodes.JsonNode? passPolicy, double maxErroredRate)
    {
        var passed = outcomes.Count(o => o == ItemOutcome.Passed);
        var failed = outcomes.Count(o => o == ItemOutcome.Failed);
        var errored = outcomes.Count(o => o is ItemOutcome.Errored or ItemOutcome.Cancelled);
        var skipped = outcomes.Count(o => o == ItemOutcome.Skipped);
        var evaluable = passed + failed;
        var (policyText, required) = ParsePolicy(passPolicy, evaluable);
        var (low, high) = Wilson(passed, evaluable);

        ItemOutcome verdict;
        if (outcomes.Count > 0 && skipped == outcomes.Count) verdict = ItemOutcome.Skipped;
        else if (evaluable == 0 || (outcomes.Count > 0 && (double)errored / outcomes.Count > maxErroredRate)) verdict = ItemOutcome.Errored;
        else verdict = passed >= required ? ItemOutcome.Passed : ItemOutcome.Failed;

        return new TrialSummary
        {
            Trials = outcomes.Count, Passed = passed, Failed = failed, Errored = errored, Skipped = skipped,
            PassRate = evaluable == 0 ? null : (double)passed / evaluable,
            WilsonLow = low, WilsonHigh = high,
            Flaky = passed > 0 && failed > 0,
            Verdict = verdict, Policy = policyText,
        };
    }

    private static (string Text, int Required) ParsePolicy(System.Text.Json.Nodes.JsonNode? policy, int evaluable)
    {
        if (policy is System.Text.Json.Nodes.JsonObject o && o["minPassRate"] is { } r)
        {
            var rate = r.GetValue<double>();
            return ($"minPassRate {rate}", (int)Math.Ceiling(rate * evaluable - 1e-9));
        }

        return (policy?.GetValue<string>() ?? "all") switch
        {
            "majority" => ("majority", evaluable / 2 + 1),
            _ => ("all", evaluable),
        };
    }

    /// <summary>Wilson score interval, 95 %.</summary>
    public static (double? Low, double? High) Wilson(int successes, int n)
    {
        if (n == 0) return (null, null);
        const double z = 1.959963984540054;
        var p = (double)successes / n;
        var denom = 1 + z * z / n;
        var center = (p + z * z / (2 * n)) / denom;
        var margin = z * Math.Sqrt(p * (1 - p) / n + z * z / (4.0 * n * n)) / denom;
        return (Math.Max(0, center - margin), Math.Min(1, center + margin));
    }
}

/// <summary>
/// The run verdict over scenario verdicts with CI semantics (ARCHITECTURE §12): errors above the allowed rate first,
/// then failures. Skipped scenario runs do not count. Shared by the local engine and the platform's finalizer.
/// </summary>
public static class RunVerdicts
{
    public static (ItemOutcome Verdict, string Reason) Decide(IReadOnlyList<ItemOutcome> scenarioVerdicts, double maxErrorRate)
    {
        var evaluated = scenarioVerdicts.Where(v => v != ItemOutcome.Skipped).ToList();
        var errored = evaluated.Count(v => v == ItemOutcome.Errored);
        var failed = evaluated.Count(v => v == ItemOutcome.Failed);
        if (evaluated.Count == 0) return (ItemOutcome.Errored, "No scenario could be evaluated.");
        // A verdict over part of the run says so: "passed" next to 37 runs nobody judged must not read as "all is well".
        var skipped = scenarioVerdicts.Count - evaluated.Count;
        var note = skipped > 0 ? $" {skipped} scenario run(s) were not evaluated." : "";
        if ((double)errored / evaluated.Count > maxErrorRate)
            return (ItemOutcome.Errored, $"{errored} of {evaluated.Count} scenario run(s) could not be evaluated (allowed error rate {maxErrorRate:P0}).{note}");
        if (failed > 0) return (ItemOutcome.Failed, $"{failed} of {evaluated.Count} scenario run(s) failed.{note}");
        return (ItemOutcome.Passed, $"All {evaluated.Count} evaluated scenario run(s) passed.{note}");
    }
}
