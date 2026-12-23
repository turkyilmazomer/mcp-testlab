using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Metrics;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios.Json;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Evaluation.Regression;

/// <summary>Compares a run with a baseline (docs/EVALUATION-SPEC.md §11). Pure: no I/O, deterministic output order.</summary>
public static class RegressionComparer
{
    private static readonly string[] PrimaryDimensions = ["server", "model", "environment"];
    private const string MaskedMarker = "[masked:";

    public static RegressionResult Compare(ComparableRun baseline, ComparableRun current, RegressionOptions? options = null)
    {
        options ??= new RegressionOptions();
        // One environment on each side compares across environments (that is the "environment" dimension); with several, a
        // scenario is compared with itself in the same environment.
        var perEnvironment = Environments(baseline) > 1 || Environments(current) > 1;
        var before = Index(baseline, perEnvironment);
        var after = Index(current, perEnvironment);
        var ids = before.Keys.Union(after.Keys).Order(StringComparer.Ordinal).ToList();

        var scenarios = new List<ScenarioComparison>();
        var findings = new List<RegressionFinding>();
        foreach (var id in ids)
        {
            before.TryGetValue(id, out var b);
            after.TryGetValue(id, out var e);
            var comparison = Classify(b, e, options);
            if (perEnvironment) comparison = comparison with { Environment = EnvironmentOf((b ?? e)!, b is null ? current : baseline) };
            scenarios.Add(comparison);
            if (b is not null && e is not null && comparison.Classification != ScenarioClassification.TestChanged)
                findings.AddRange(BehaviourFindings(b, e, comparison, options));
        }

        var pairs = ids.Where(id => before.ContainsKey(id) && after.ContainsKey(id)).Select(id => (Before: before[id], After: after[id]))
            .Where(p => string.Equals(p.Before.ContentHash, p.After.ContentHash, StringComparison.Ordinal)).ToList();
        findings.AddRange(LatencyFindings(baseline, current, options));
        findings.AddRange(MetricFindings(baseline, current));
        var catalog = CatalogComparisons(baseline, current);
        var matched = scenarios.Count(s => s.Classification is not (ScenarioClassification.Added or ScenarioClassification.Removed));
        var comparability = Comparability(baseline, current, options);
        if (matched == 0)
            comparability = comparability with { Statement = "Nothing to compare: no scenario × target pair appears in both runs (different scenarios or model keys). " + comparability.Statement };

        return new RegressionResult
        {
            BaselineRunId = baseline.RunId,
            CurrentRunId = current.RunId,
            Comparability = comparability,
            Scenarios = scenarios,
            Findings = findings,
            Catalog = catalog,
            ToolSelection = ToolSelections(pairs),
            Counts = new RegressionCounts
            {
                Matched = matched,
                NewFailures = scenarios.Count(s => s.Classification == ScenarioClassification.NewFailure),
                SignificantNewFailures = scenarios.Count(s => s.Classification == ScenarioClassification.NewFailure && s.Confidence == ChangeConfidence.Significant),
                Resolved = scenarios.Count(s => s.Classification == ScenarioClassification.Resolved),
                PersistentFailures = scenarios.Count(s => s.Classification == ScenarioClassification.PersistentFailure),
                Stable = scenarios.Count(s => s.Classification == ScenarioClassification.Stable),
                Added = scenarios.Count(s => s.Classification == ScenarioClassification.Added),
                Removed = scenarios.Count(s => s.Classification == ScenarioClassification.Removed),
                Inconclusive = scenarios.Count(s => s.Classification == ScenarioClassification.Inconclusive),
                TestChanged = scenarios.Count(s => s.Classification == ScenarioClassification.TestChanged),
                BreakingCatalogChanges = catalog.Sum(c => c.Changes.Count(x => x.Kind == CatalogChangeKind.Breaking)),
            },
        };
    }

    // ---- §11.1 comparability --------------------------------------------------------------------------------------

    public static Comparability Comparability(ComparableRun baseline, ComparableRun current, RegressionOptions options)
    {
        var differences = new List<DimensionDifference>();
        void Check(string dimension, bool primary, string b, string e)
        {
            if (!string.Equals(b, e, StringComparison.Ordinal)) differences.Add(new(dimension, primary, b, e));
        }

        // Server: an explicit version label when both sides have one, and the observed tool catalogs.
        if (baseline.ServerVersion is not null && current.ServerVersion is not null)
            Check("server", true, baseline.ServerVersion, current.ServerVersion);
        else
            Check("server", true, CatalogFingerprint(baseline), CatalogFingerprint(current));

        Check("model", true, ModelFingerprint(baseline, current, baseline), ModelFingerprint(baseline, current, current));
        Check("environment", true, baseline.Environment, current.Environment);
        Check("tool description", true, baseline.CatalogOverride ?? "(the server's)", current.CatalogOverride ?? "(the server's)");
        Check("server instructions", false, baseline.ServerInstructions ?? "(not told)", current.ServerInstructions ?? "(not told)");
        Check("engine", false, baseline.EngineVersion, current.EngineVersion);
        Check("judge", false, baseline.JudgeConfiguration ?? "(none)", current.JudgeConfiguration ?? "(none)");

        var primary = differences.Where(d => d.Primary).Select(d => d.Dimension).Distinct().ToList();
        var intended = options.IntendedDimension ?? (primary.Count == 1 ? primary[0] : null);
        var confounded = primary.Count > 1 || (options.IntendedDimension is { } i && primary.Any(p => p != i));
        var statement = primary.Count switch
        {
            0 => "No primary dimension differs: differences reflect nondeterminism or flakiness, not a change.",
            1 when !confounded => $"Only the {primary[0]} differs: changes can be attributed to it.",
            _ => $"Confounded: {string.Join(", ", primary)} differ — causes cannot be attributed to a single change.",
        };
        return new Comparability { Differences = differences, IntendedDimension = intended, Confounded = confounded, Statement = statement };
    }

    private static string CatalogFingerprint(ComparableRun run) =>
        string.Join(";", run.Scenarios.GroupBy(s => s.Server ?? "?").OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key + "=" + string.Join(",", g.SelectMany(s => s.Items).Select(i => i.Trace.Discovery?.CatalogHash).OfType<string>().Distinct().Order(StringComparer.Ordinal))));

    /// <summary>Configuration of the targets both runs share, plus the provider-reported model identities.</summary>
    private static string ModelFingerprint(ComparableRun baseline, ComparableRun current, ComparableRun side)
    {
        var shared = baseline.Scenarios.Select(s => s.Target).Intersect(current.Scenarios.Select(s => s.Target)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var configs = side.Scenarios.Where(s => s.Target is not null && shared.Contains(s.Target))
            .Select(s => $"{s.Target} config {Short(s.TargetConfigHash)}"
                         + (side.ModelIdentities.TryGetValue(s.Target!, out var id) ? $" model {Short(id)}" : ""))
            .Distinct().Order(StringComparer.Ordinal).ToList();
        var ids = side.ProviderModelIds.Order(StringComparer.Ordinal).ToList();
        if (ids.Count > 0) configs.Add("reported " + string.Join(", ", ids));
        return configs.Count == 0 ? "(none)" : string.Join("; ", configs);
    }

    // ---- §11.2 classification ------------------------------------------------------------------------------------

    private static ScenarioComparison Classify(ComparableScenario? b, ComparableScenario? e, RegressionOptions options)
    {
        var any = (b ?? e)!;
        var baseFields = new ScenarioComparison
        {
            Key = any.Key, Target = any.Target,
            Classification = ScenarioClassification.Inconclusive, Confidence = ChangeConfidence.NotApplicable,
            BaselineVerdict = b?.Summary.Verdict, CurrentVerdict = e?.Summary.Verdict,
            BaselinePassRate = b?.Summary.PassRate, CurrentPassRate = e?.Summary.PassRate,
            BaselineTrials = b?.Summary.Trials ?? 0, CurrentTrials = e?.Summary.Trials ?? 0,
            Note = "",
        };

        if (b is null) return baseFields with { Classification = ScenarioClassification.Added, Note = "Not in the baseline." };
        if (e is null) return baseFields with { Classification = ScenarioClassification.Removed, Note = "Not in the current run." };
        if (!string.Equals(b.ContentHash, e.ContentHash, StringComparison.Ordinal))
            return baseFields with { Classification = ScenarioClassification.TestChanged, Note = "The scenario changed between the runs: a test change, not a regression of the system under test." };

        var (confidence, p) = Significance(b.Summary, e.Summary, options);
        var withStats = baseFields with { Confidence = confidence, PValue = p };
        var bv = b.Summary.Verdict;
        var ev = e.Summary.Verdict;
        if (bv is ItemOutcome.Errored or ItemOutcome.Cancelled || ev is ItemOutcome.Errored or ItemOutcome.Cancelled)
            return withStats with { Note = "Could not be evaluated on at least one side." };
        if (bv == ItemOutcome.Skipped || ev == ItemOutcome.Skipped)
            return withStats with { Note = "Not applicable on at least one side (skipped)." };

        return (bv, ev) switch
        {
            (ItemOutcome.Passed, ItemOutcome.Failed) => withStats with { Classification = ScenarioClassification.NewFailure, Note = ConfidenceNote(confidence) },
            (ItemOutcome.Failed, ItemOutcome.Passed) => withStats with { Classification = ScenarioClassification.Resolved, Note = ConfidenceNote(confidence) },
            (ItemOutcome.Failed, ItemOutcome.Failed) => PersistentFailure(withStats, b, e),
            _ => withStats with { Classification = ScenarioClassification.Stable, Note = "" },
        };
    }

    private static ScenarioComparison PersistentFailure(ScenarioComparison c, ComparableScenario b, ComparableScenario e)
    {
        var changed = !FailureCategories(b).SetEquals(FailureCategories(e));
        return c with
        {
            Classification = ScenarioClassification.PersistentFailure,
            FailureCategoriesChanged = changed,
            Note = changed ? $"Failure categories changed: {string.Join(", ", FailureCategories(b).Order())} → {string.Join(", ", FailureCategories(e).Order())}." : "",
        };
    }

    private static HashSet<string> FailureCategories(ComparableScenario s) =>
        s.Items.Where(i => i.Outcome == ItemOutcome.Failed).SelectMany(i => i.FailureCategories).ToHashSet(StringComparer.Ordinal);

    private static (ChangeConfidence, double?) Significance(TrialSummary b, TrialSummary e, RegressionOptions options)
    {
        int bn = b.Passed + b.Failed, en = e.Passed + e.Failed;
        if (bn == 0 || en == 0) return (ChangeConfidence.NotApplicable, null);
        if (bn < options.MinTrialsForSignificance || en < options.MinTrialsForSignificance) return (ChangeConfidence.LowConfidence, null);
        var p = Statistics.FisherExactTwoSided(b.Passed, b.Failed, e.Passed, e.Failed);
        var delta = Math.Abs((double)e.Passed / en - (double)b.Passed / bn);
        return (p < options.Alpha && delta >= options.MinEffectSize ? ChangeConfidence.Significant : ChangeConfidence.Unconfirmed, p);
    }

    private static string ConfidenceNote(ChangeConfidence c) => c switch
    {
        ChangeConfidence.Significant => "Statistically significant.",
        ChangeConfidence.Unconfirmed => "Not statistically significant: may be noise or flakiness (unconfirmed).",
        ChangeConfidence.LowConfidence => "Low confidence: fewer than the minimum trials on at least one side.",
        _ => "",
    };

    // ---- §11.3 behaviour, arguments, tokens, pass rate -------------------------------------------------------------

    private static IEnumerable<RegressionFinding> BehaviourFindings(ComparableScenario b, ComparableScenario e, ScenarioComparison c, RegressionOptions options)
    {
        // A pass-rate drop that did not flip the verdict (e.g. minPassRate policies) is still worth knowing when significant.
        if (c.Classification == ScenarioClassification.Stable && c.Confidence == ChangeConfidence.Significant && c.CurrentPassRate < c.BaselinePassRate)
            yield return new(FindingKind.PassRate, b.Id, $"Pass rate dropped {Pct(c.BaselinePassRate)} → {Pct(c.CurrentPassRate)} (p = {F(c.PValue!.Value, "0.###")}) while the verdict stayed passed.", true);

        var bItems = Evaluated(b);
        var eItems = Evaluated(e);
        if (bItems.Count == 0 || eItems.Count == 0 || b.Target is null) yield break;

        var bt = bItems.Select(Trajectory).ToList();
        var et = eItems.Select(Trajectory).ToList();
        var bModes = Modes(bt);
        var eModes = Modes(et);
        var tvd = Statistics.TotalVariation(bt, et);
        if (!bModes.Overlaps(eModes) || tvd > options.TrajectoryTvdThreshold)
            yield return new(FindingKind.ToolSelection, b.Id,
                $"Tool trajectory changed: {string.Join(" | ", bModes)} → {string.Join(" | ", eModes)} (total-variation distance {F(tvd, "0.00")}).", false);

        foreach (var f in ArgumentFindings(b.Id, bItems, eItems)) yield return f;

        var bTokens = bItems.Select(Tokens).OfType<double>().ToList();
        var eTokens = eItems.Select(Tokens).OfType<double>().ToList();
        if (bTokens.Count == bItems.Count && eTokens.Count == eItems.Count)
        {
            var bm = Statistics.Median(bTokens);
            var em = Statistics.Median(eTokens);
            if (bm > 0 && Math.Abs(em - bm) / bm > options.TokenRelativeChange)
                yield return new(FindingKind.TokenUsage, b.Id, $"Median tokens per item {F(bm, "0")} → {F(em, "0")} ({F((em - bm) / bm, "+0%;-0%")}).", em > bm);
        }
    }

    private static List<ItemEvaluation> Evaluated(ComparableScenario s) => [.. s.Items.Where(i => i.Outcome is ItemOutcome.Passed or ItemOutcome.Failed)];

    private static string Trajectory(ItemEvaluation item)
    {
        var tools = item.Trace.ToolCalls.Where(c => c.Origin == CallOrigin.Model).Select(c => c.ToolName).ToList();
        return tools.Count == 0 ? "(no tool)" : string.Join(" → ", tools);
    }

    private static double? Tokens(ItemEvaluation item) =>
        item.Metrics.InputTokens is { } i && item.Metrics.OutputTokens is { } o ? i + o : null;

    /// <summary>The most frequent values (all of them on a tie), ordered for stable output.</summary>
    private static SortedSet<string> Modes(IEnumerable<string> values)
    {
        var counts = values.GroupBy(v => v, StringComparer.Ordinal).Select(g => (g.Key, Count: g.Count())).ToList();
        if (counts.Count == 0) return new(StringComparer.Ordinal);
        var max = counts.Max(c => c.Count);
        return new(counts.Where(c => c.Count == max).Select(c => c.Key), StringComparer.Ordinal);
    }

    private static IEnumerable<RegressionFinding> ArgumentFindings(string subject, List<ItemEvaluation> b, List<ItemEvaluation> e)
    {
        var bv = ArgumentValues(b);
        var ev = ArgumentValues(e);
        foreach (var key in bv.Keys.Union(ev.Keys).Order(StringComparer.Ordinal))
        {
            var before = bv.GetValueOrDefault(key) ?? [];
            var after = ev.GetValueOrDefault(key) ?? [];
            if (before.Count == 0 || after.Count == 0)
            {
                // A tool missing on one side is a selection finding, not an argument finding.
                var tool = key[..key.IndexOf(' ', StringComparison.Ordinal)];
                if (bv.Keys.Any(k => k.StartsWith(tool + " ", StringComparison.Ordinal)) && ev.Keys.Any(k => k.StartsWith(tool + " ", StringComparison.Ordinal)))
                    yield return new(FindingKind.Argument, subject, $"{key}: {(before.Count == 0 ? "now passed" : "no longer passed")}.", false);
                continue;
            }

            // Masked placeholders are keyed per run (ADR-020): they never compare equal across runs, so say so instead.
            if (before.Any(v => v.Value.Contains(MaskedMarker, StringComparison.Ordinal)) || after.Any(v => v.Value.Contains(MaskedMarker, StringComparison.Ordinal)))
                continue;

            var bTypes = Modes(before.Select(v => v.Type));
            var eTypes = Modes(after.Select(v => v.Type));
            if (!bTypes.Overlaps(eTypes))
            {
                yield return new(FindingKind.Argument, subject, $"{key}: value type {string.Join("|", bTypes)} → {string.Join("|", eTypes)}.", false);
                continue;
            }

            var bModes = Modes(before.Select(v => v.Value));
            var eModes = Modes(after.Select(v => v.Value));
            if (!bModes.Overlaps(eModes))
                yield return new(FindingKind.Argument, subject, $"{key}: typical value {Clip(string.Join(" | ", bModes))} → {Clip(string.Join(" | ", eModes))}.", false);
        }
    }

    /// <summary>"tool $.path" → canonical leaf values of model-generated calls.</summary>
    private static Dictionary<string, List<(string Type, string Value)>> ArgumentValues(List<ItemEvaluation> items)
    {
        var map = new Dictionary<string, List<(string, string)>>(StringComparer.Ordinal);
        foreach (var call in items.SelectMany(i => i.Trace.ToolCalls).Where(c => c.Origin == CallOrigin.Model))
            Leaves(call.Arguments, "$", (path, node) =>
            {
                var key = $"{call.ToolName} {path}";
                if (!map.TryGetValue(key, out var list)) map[key] = list = [];
                list.Add((Kind(node), node is null ? "null" : JsonCanonicalizer.Canonicalize(node)));
            });
        return map;
    }

    private static void Leaves(JsonNode? node, string path, Action<string, JsonNode?> visit)
    {
        switch (node)
        {
            case JsonObject o when o.Count > 0:
                foreach (var (k, v) in o) Leaves(v, $"{path}.{k}", visit);
                break;
            case JsonArray a:
                visit(path, a);                                         // arrays compare as a whole: order matters to tools
                break;
            default:
                visit(path, node);
                break;
        }
    }

    private static string Kind(JsonNode? node) => node is null ? "null" : node.GetValueKind() switch
    {
        JsonValueKind.String => "string",
        JsonValueKind.Number => "number",
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Array => "array",
        JsonValueKind.Object => "object",
        _ => "null",
    };

    private static List<ToolSelectionComparison> ToolSelections(List<(ComparableScenario Before, ComparableScenario After)> pairs)
    {
        var before = Expected(pairs.Select(p => p.Before));
        var after = Expected(pairs.Select(p => p.After));
        static Ratio Chosen(List<(bool Chosen, int? Tokens)> items) => new(items.Count(i => i.Chosen), items.Count);
        static double? Tokens(List<(bool Chosen, int? Tokens)> items) => items.Where(i => i.Tokens is not null).Select(i => (double)i.Tokens!).ToList() is { Count: > 0 } t ? Statistics.Median(t) : null;
        return [.. before.Keys.Intersect(after.Keys).Order(StringComparer.Ordinal).Select(tool => new ToolSelectionComparison
        {
            Tool = tool, Baseline = Chosen(before[tool]), Current = Chosen(after[tool]), BaselineInputTokens = Tokens(before[tool]), CurrentInputTokens = Tokens(after[tool]),
        })];
    }

    /// <summary>Per tool a confirmed <c>tool-selected</c> assertion expects: whether each evaluated item chose it, and its input tokens.</summary>
    private static Dictionary<string, List<(bool Chosen, int? Tokens)>> Expected(IEnumerable<ComparableScenario> scenarios) =>
        scenarios.SelectMany(Evaluated)
            .SelectMany(i => i.Assertions.Where(a => a is { Type: "tool-selected", Outcome: Assertions.AssertionOutcome.Passed or Assertions.AssertionOutcome.Failed }
                                                     && !a.Message.StartsWith(Assertions.AssertionRegistry.UnconfirmedPrefix, StringComparison.Ordinal))
                .Select(a => (Tool: a.Expected?.ToString() ?? "", Chosen: a.Outcome == Assertions.AssertionOutcome.Passed, i.Metrics.InputTokens)))
            .GroupBy(x => x.Tool, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(x => (x.Chosen, x.InputTokens)).ToList(), StringComparer.Ordinal);

    // ---- performance (run level) -----------------------------------------------------------------------------------

    private static IEnumerable<RegressionFinding> LatencyFindings(ComparableRun baseline, ComparableRun current, RegressionOptions options)
    {
        var bTools = ToolLatencies(baseline);
        var eTools = ToolLatencies(current);
        foreach (var tool in bTools.Keys.Intersect(eTools.Keys).Order(StringComparer.Ordinal))
            if (Latency($"tool {tool}", bTools[tool], eTools[tool], options) is { } f) yield return f;

        var bModels = ModelLatencies(baseline);
        var eModels = ModelLatencies(current);
        foreach (var target in bModels.Keys.Intersect(eModels.Keys).Order(StringComparer.Ordinal))
            if (Latency($"model {target}", bModels[target], eModels[target], options) is { } f) yield return f;
    }

    private static RegressionFinding? Latency(string subject, List<double> b, List<double> e, RegressionOptions options)
    {
        if (b.Count < options.MinLatencySamples || e.Count < options.MinLatencySamples) return null;
        var bs = LatencySummary.From(b);
        var es = LatencySummary.From(e);
        bool Worse(double? before, double? after) =>
            before is { } x && after is { } y && y - x > Math.Max(options.LatencyRelativeIncrease * x, options.LatencyAbsoluteIncreaseMs);
        if (!Worse(bs.MedianMs, es.MedianMs) && !Worse(bs.P95Ms, es.P95Ms)) return null;
        var p = Statistics.MannWhitneyTwoSided(b, e);
        if (p >= options.Alpha) return null;
        return new(FindingKind.Performance, subject,
            $"Latency degraded: median {F(bs.MedianMs!.Value, "0")} → {F(es.MedianMs!.Value, "0")} ms, p95 {F(bs.P95Ms!.Value, "0")} → {F(es.P95Ms!.Value, "0")} ms " +
            $"(n = {b.Count}/{e.Count}, Mann–Whitney p = {F(p, "0.####")}).", true);
    }

    private static Dictionary<string, List<double>> ToolLatencies(ComparableRun run) =>
        run.Scenarios.SelectMany(s => s.Items).SelectMany(i => i.Trace.ToolCalls)
            .Where(c => c.Decision == GatewayDecision.Live && c.Origin is CallOrigin.Model or CallOrigin.Step)
            .GroupBy(c => c.ToolName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(c => c.Outcome.Latency.TotalMilliseconds).ToList(), StringComparer.Ordinal);

    private static Dictionary<string, List<double>> ModelLatencies(ComparableRun run) =>
        run.Scenarios.Where(s => s.Target is not null).GroupBy(s => s.Target!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.SelectMany(s => s.Items).SelectMany(i => i.Trace.ModelCalls).Select(m => m.Latency.TotalMilliseconds).ToList(), StringComparer.Ordinal);

    // ---- metric changes (Wilson intervals do not overlap) ----------------------------------------------------------

    private static IEnumerable<RegressionFinding> MetricFindings(ComparableRun baseline, ComparableRun current)
    {
        var b = TargetMetrics(baseline);
        var e = TargetMetrics(current);
        foreach (var target in b.Keys.Intersect(e.Keys).Order(StringComparer.Ordinal))
        {
            foreach (var (name, pick) in RatioMetrics)
            {
                var rb = pick(b[target]);
                var re = pick(e[target]);
                var (bl, bh) = TrialSummary.Wilson(rb.Numerator, rb.Denominator);
                var (el, eh) = TrialSummary.Wilson(re.Numerator, re.Denominator);
                if (bl is null || el is null) continue;
                if (eh < bl) yield return new(FindingKind.Metric, $"{name} [{target}]", $"Dropped {rb} → {re} (95 % intervals do not overlap).", true);
                else if (el > bh) yield return new(FindingKind.Metric, $"{name} [{target}]", $"Improved {rb} → {re} (95 % intervals do not overlap).", false);
            }
        }
    }

    internal static readonly (string Name, Func<AggregateMetrics, Ratio> Pick)[] RatioMetrics =
    [
        ("toolSelectionAccuracy", m => m.ToolSelection),
        ("argumentAccuracy", m => m.ArgumentAccuracy),
        ("argumentSchemaCompliance", m => m.ArgumentSchemaCompliance),
        ("executionSuccessRate", m => m.ExecutionSuccess),
        ("outputCorrectness", m => m.OutputCorrectness),
        ("multiStepSuccess", m => m.MultiStep),
    ];

    internal static Dictionary<string, AggregateMetrics> TargetMetrics(ComparableRun run) =>
        run.Scenarios.GroupBy(s => s.Target ?? NoTarget, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => MetricsCalculator.Aggregate(g.SelectMany(s => s.Items)), StringComparer.Ordinal);

    internal const string NoTarget = "(no model)";

    // ---- §11.4 catalog --------------------------------------------------------------------------------------------

    private static List<CatalogComparison> CatalogComparisons(ComparableRun baseline, ComparableRun current)
    {
        var b = Catalogs(baseline);
        var e = Catalogs(current);
        var result = new List<CatalogComparison>();
        foreach (var server in b.Keys.Intersect(e.Keys).Order(StringComparer.Ordinal))
        {
            var changes = CatalogDiff.Compare(b[server], e[server]);
            if (changes.Count == 0) continue;
            var tools = changes.Select(c => c.Tool).ToHashSet(StringComparer.Ordinal);
            var affected = baseline.Scenarios.Concat(current.Scenarios)
                .Where(s => (s.Server ?? "?") == server && s.Items.Any(i => i.Trace.ToolCalls.Any(c => tools.Contains(c.ToolName))))
                .Select(s => s.Key).Distinct().Order(StringComparer.Ordinal).ToList();
            result.Add(new(server, changes, affected));
        }

        return result;
    }

    /// <summary>The first catalog observed per server (a catalog that changes mid-run is visible in the run's catalog hashes).</summary>
    private static Dictionary<string, IReadOnlyList<ToolDefinition>> Catalogs(ComparableRun run)
    {
        var map = new Dictionary<string, IReadOnlyList<ToolDefinition>>(StringComparer.Ordinal);
        foreach (var s in run.Scenarios)
        {
            var discovery = s.Items.Select(i => i.Trace.Discovery).FirstOrDefault(d => d is { Tools.Count: > 0 });
            if (discovery is not null) map.TryAdd(s.Server ?? "?", discovery.Tools);
        }

        return map;
    }

    // ---- formatting ------------------------------------------------------------------------------------------------

    private static string F(double v, string format) => v.ToString(format, CultureInfo.InvariantCulture);

    private static string Pct(double? v) => v is { } x ? x.ToString("P0", CultureInfo.InvariantCulture) : "n/a";

    private static string Short(string? hash) => hash is null ? "?" : hash.Replace("sha256:", "", StringComparison.Ordinal)[..Math.Min(12, hash.Replace("sha256:", "", StringComparison.Ordinal).Length)];

    private static string Clip(string s) => s.Length <= 120 ? s : s[..117] + "...";

    private static string EnvironmentOf(ComparableScenario scenario, ComparableRun run) => scenario.Environment ?? run.Environment;

    private static int Environments(ComparableRun run) => run.Scenarios.Select(s => EnvironmentOf(s, run)).Distinct(StringComparer.Ordinal).Count();

    private static Dictionary<string, ComparableScenario> Index(ComparableRun run, bool perEnvironment)
    {
        var map = new Dictionary<string, ComparableScenario>(StringComparer.Ordinal);
        foreach (var s in run.Scenarios) map.TryAdd(perEnvironment ? $"{s.Id} @{EnvironmentOf(s, run)}" : s.Id, s);
        return map;
    }
}
