using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Assertions;
using McpSentinel.Evaluation.Conformance;
using McpSentinel.Evaluation.Gates;
using McpSentinel.Evaluation.Metrics;
using McpSentinel.Evaluation.Regression;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Evaluation.Tests;

public sealed class StatisticsTests
{
    [Theory]
    [InlineData(3, 1, 1, 3, 0.4857)]          // classic tea-tasting table
    [InlineData(5, 0, 0, 5, 0.007937)]        // 2 / C(10,5)
    [InlineData(10, 0, 0, 10, 0.00001083)]    // 2 / C(20,10)
    [InlineData(5, 5, 5, 5, 1.0)]
    public void Fisher_exact_two_sided_matches_reference_values(int a, int b, int c, int d, double expected) =>
        Assert.Equal(expected, Statistics.FisherExactTwoSided(a, b, c, d), expected * 1e-3 + 1e-9);

    [Fact]
    public void Mann_whitney_separates_shifted_samples_and_not_identical_ones()
    {
        var low = Enumerable.Range(1, 25).Select(i => (double)i).ToList();
        var high = Enumerable.Range(26, 25).Select(i => (double)i).ToList();
        Assert.True(Statistics.MannWhitneyTwoSided(low, high) < 1e-6);
        Assert.True(Statistics.MannWhitneyTwoSided(low, low) > 0.9);
        Assert.Equal(1, Statistics.MannWhitneyTwoSided([5, 5, 5], [5, 5, 5]));    // all ties: no evidence
    }

    [Fact]
    public void Total_variation_distance_of_categorical_samples() =>
        Assert.Equal(0.5, Statistics.TotalVariation(["a", "a", "b", "b"], ["a", "a", "a", "a"]), 1e-12);
}

public sealed class CatalogDiffTests
{
    private static ToolDefinition Tool(string name, string input, string? output = null, string description = "Looks up stock.") => new()
    {
        Name = name, Description = description, InputSchema = JsonNode.Parse(input), OutputSchema = output is null ? null : JsonNode.Parse(output),
        Raw = new JsonObject { ["name"] = name },
    };

    private const string Base = """{"type":"object","properties":{"sku":{"type":"string"},"wh":{"type":"string","enum":["IST","ESB"]}},"required":["sku"]}""";

    [Theory]
    [InlineData("""{"type":"object","properties":{"sku":{"type":"string"},"wh":{"type":"string","enum":["IST","ESB"]},"lot":{"type":"string"}},"required":["sku","lot"]}""", "Breaking", "New required input property 'lot'")]
    [InlineData("""{"type":"object","properties":{"sku":{"type":"string"}},"required":["sku"]}""", "Breaking", "Input property 'wh' removed")]
    [InlineData("""{"type":"object","properties":{"sku":{"type":"integer"},"wh":{"type":"string","enum":["IST","ESB"]}},"required":["sku"]}""", "Breaking", "type changed")]
    [InlineData("""{"type":"object","properties":{"sku":{"type":"string"},"wh":{"type":"string","enum":["IST"]}},"required":["sku"]}""", "Breaking", "enum value(s) removed")]
    [InlineData("""{"type":"object","properties":{"sku":{"type":"string"},"wh":{"type":"string","enum":["IST","ESB"]}},"required":["sku","wh"]}""", "Breaking", "became required")]
    [InlineData("""{"type":"object","properties":{"sku":{"type":"string"},"wh":{"type":"string","enum":["IST","ESB"]}},"required":["sku"],"additionalProperties":false}""", "Breaking", "forbids additional properties")]
    [InlineData("""{"type":"object","properties":{"sku":{"type":"string"},"wh":{"type":"string","enum":["IST","ESB","SAW"]}},"required":["sku"]}""", "NonBreaking", "enum value(s) added")]
    [InlineData("""{"type":"object","properties":{"sku":{"type":"string"},"wh":{"type":"string","enum":["IST","ESB"]},"lot":{"type":"string"}},"required":["sku"]}""", "NonBreaking", "Optional input property 'lot' added")]
    public void Input_schema_changes_are_classified(string after, string kind, string text)
    {
        var change = Assert.Single(CatalogDiff.Compare([Tool("get_stock", Base)], [Tool("get_stock", after)]));
        Assert.Equal(kind, change.Kind.ToString());
        Assert.Contains(text, change.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Tools_descriptions_and_output_schemas_are_compared()
    {
        var changes = CatalogDiff.Compare(
            [Tool("get_stock", Base, """{"type":"object","properties":{"quantity":{"type":"integer"}}}"""), Tool("old_tool", "{}")],
            [Tool("get_stock", Base, """{"type":"object","properties":{}}""", "Returns stock levels."), Tool("new_tool", "{}")]);

        Assert.Contains(changes, c => c is { Kind: CatalogChangeKind.Breaking, Tool: "old_tool" });
        Assert.Contains(changes, c => c is { Kind: CatalogChangeKind.Breaking, Tool: "get_stock" } && c.Description.Contains("Output property 'quantity' removed", StringComparison.Ordinal));
        Assert.Contains(changes, c => c is { Kind: CatalogChangeKind.BehaviouralRisk, Tool: "get_stock" });
        Assert.Contains(changes, c => c is { Kind: CatalogChangeKind.NonBreaking, Tool: "new_tool" });
        Assert.Equal(CatalogChangeKind.Breaking, changes[0].Kind);                       // most severe first
    }

    [Fact]
    public void Identical_catalogs_have_no_changes() => Assert.Empty(CatalogDiff.Compare([Tool("a", Base)], [Tool("a", Base)]));
}

/// <summary>Builds comparable runs from hand-made items (no I/O).</summary>
internal static class Runs
{
    public static ItemEvaluation Item(ItemOutcome outcome, Action<TraceBuilder>? trace = null, IReadOnlyList<string>? categories = null,
        IReadOnlyDictionary<string, RuleResult>? rules = null)
    {
        var builder = new TraceBuilder();
        trace?.Invoke(builder);
        var t = builder.Build();
        return new ItemEvaluation
        {
            Trace = t, Outcome = outcome, OutcomeReason = outcome.ToString(), Assertions = [], Criteria = [],
            Rules = rules ?? new Dictionary<string, RuleResult>(), Lint = [], Metrics = MetricsCalculator.ForItem(t, []),
            FailureCategories = categories ?? (outcome == ItemOutcome.Failed ? ["wrong-tool"] : []),
        };
    }

    public static ComparableScenario Scenario(string key, params ItemEvaluation[] items) => Scenario(key, "model", "sha256:1", items);

    public static ComparableScenario Scenario(string key, string? target, string hash, params ItemEvaluation[] items) => new()
    {
        Key = key, Target = target, Server = "inventory", ContentHash = hash, TargetConfigHash = "cfg", Items = items,
        Summary = TrialSummary.From([.. items.Select(i => i.Outcome)], null, 0),
    };

    public static ComparableRun Run(params ComparableScenario[] scenarios) => Run("v1", "test", scenarios);

    public static ComparableRun Run(string? serverVersion, string environment, params ComparableScenario[] scenarios) => new()
    {
        RunId = Guid.NewGuid().ToString("N"), Environment = environment, EngineVersion = "1.0.0", ServerVersion = serverVersion, Scenarios = scenarios,
    };

    public static ItemEvaluation[] Times(int n, Func<ItemEvaluation> make) => [.. Enumerable.Range(0, n).Select(_ => make())];
}

public sealed class RegressionComparerTests
{
    private static ItemEvaluation Pass() => Runs.Item(ItemOutcome.Passed);

    private static ItemEvaluation Fail(string category = "wrong-tool") => Runs.Item(ItemOutcome.Failed, categories: [category]);

    [Fact]
    public void Scenarios_are_classified_per_the_transition_table()
    {
        var baseline = Runs.Run("v1", "test",
            Runs.Scenario("a", Pass()), Runs.Scenario("b", Fail()), Runs.Scenario("c", Fail("wrong-tool")), Runs.Scenario("d", Pass()),
            Runs.Scenario("removed", Pass()), Runs.Scenario("errored", Pass()), Runs.Scenario("edited", Pass()));
        var current = Runs.Run("v2", "test",
            Runs.Scenario("a", Fail()), Runs.Scenario("b", Pass()), Runs.Scenario("c", Fail("argument-mismatch")), Runs.Scenario("d", Pass()),
            Runs.Scenario("added", Pass()), Runs.Scenario("errored", Runs.Item(ItemOutcome.Errored)), Runs.Scenario("edited", "model", "sha256:2", Fail()));

        var r = RegressionComparer.Compare(baseline, current);
        var byKey = r.Scenarios.ToDictionary(s => s.Key);
        Assert.Equal(ScenarioClassification.NewFailure, byKey["a"].Classification);
        Assert.Equal(ScenarioClassification.Resolved, byKey["b"].Classification);
        Assert.Equal(ScenarioClassification.PersistentFailure, byKey["c"].Classification);
        Assert.True(byKey["c"].FailureCategoriesChanged);
        Assert.Equal(ScenarioClassification.Stable, byKey["d"].Classification);
        Assert.Equal(ScenarioClassification.Added, byKey["added"].Classification);
        Assert.Equal(ScenarioClassification.Removed, byKey["removed"].Classification);
        Assert.Equal(ScenarioClassification.Inconclusive, byKey["errored"].Classification);
        Assert.Equal(ScenarioClassification.TestChanged, byKey["edited"].Classification);    // never reported as a regression
        Assert.Equal(1, r.Counts.NewFailures);
        Assert.Equal(ChangeConfidence.LowConfidence, byKey["a"].Confidence);                // 1 trial per side
    }

    [Fact]
    public void Significance_needs_enough_trials_a_small_p_value_and_a_large_effect()
    {
        var significant = RegressionComparer.Compare(
            Runs.Run(Runs.Scenario("s", Runs.Times(10, Pass))),
            Runs.Run(Runs.Scenario("s", Runs.Times(10, () => Fail()))));
        var s = Assert.Single(significant.Scenarios);
        Assert.Equal(ChangeConfidence.Significant, s.Confidence);
        Assert.True(s.PValue < 0.001);
        Assert.Equal(1, significant.Counts.SignificantNewFailures);

        // 5/5 → 4/5 flips the "all" verdict but is indistinguishable from noise.
        var noisy = RegressionComparer.Compare(
            Runs.Run(Runs.Scenario("s", Runs.Times(5, Pass))),
            Runs.Run(Runs.Scenario("s", [.. Runs.Times(4, Pass), Fail()])));
        Assert.Equal(ScenarioClassification.NewFailure, noisy.Scenarios[0].Classification);
        Assert.Equal(ChangeConfidence.Unconfirmed, noisy.Scenarios[0].Confidence);
        Assert.Equal(0, noisy.Counts.SignificantNewFailures);
    }

    [Fact]
    public void Comparability_attributes_a_single_changed_dimension_and_flags_confounding()
    {
        var single = RegressionComparer.Compare(Runs.Run("v1", "test", Runs.Scenario("s", Pass())), Runs.Run("v2", "test", Runs.Scenario("s", Pass())));
        Assert.False(single.Comparability.Confounded);
        Assert.Equal("server", single.Comparability.IntendedDimension);

        var confounded = RegressionComparer.Compare(Runs.Run("v1", "test", Runs.Scenario("s", Pass())), Runs.Run("v2", "preprod", Runs.Scenario("s", Pass())));
        Assert.True(confounded.Comparability.Confounded);
        Assert.Contains("cannot be attributed", confounded.Comparability.Statement, StringComparison.Ordinal);

        var same = RegressionComparer.Compare(Runs.Run(Runs.Scenario("s", Pass())), Runs.Run(Runs.Scenario("s", Pass())));
        Assert.DoesNotContain(same.Comparability.Differences, d => d.Primary);
        Assert.Contains("nondeterminism", same.Comparability.Statement, StringComparison.Ordinal);
    }

    [Fact]
    public void Model_configuration_changes_are_a_dimension()
    {
        var b = Runs.Run(Runs.Scenario("s", Pass()));
        var e = Runs.Run(Runs.Scenario("s", Pass()) with { TargetConfigHash = "cfg-temperature-0.7" });
        var d = Assert.Single(RegressionComparer.Compare(b, e).Comparability.Differences);
        Assert.Equal("model", d.Dimension);
    }

    [Fact]
    public void Tool_trajectory_and_argument_changes_are_informational_findings()
    {
        ItemEvaluation Lookup(string wh) => Runs.Item(ItemOutcome.Passed, t => t.Call("get_stock", $$"""{"sku":"AB-1","warehouse":"{{wh}}"}"""));
        ItemEvaluation ListThenLookup() => Runs.Item(ItemOutcome.Passed, t => t.Call("list_warehouses").Call("get_stock", """{"sku":"AB-1","warehouse":"IST"}"""));

        var r = RegressionComparer.Compare(
            Runs.Run(Runs.Scenario("s", Runs.Times(4, () => Lookup("IST")))),
            Runs.Run(Runs.Scenario("s", [.. Runs.Times(3, ListThenLookup), Lookup("ESB")])));

        var selection = Assert.Single(r.Findings, f => f.Kind == FindingKind.ToolSelection);
        Assert.Contains("get_stock → list_warehouses → get_stock", selection.Description, StringComparison.Ordinal);
        Assert.False(selection.Degradation);
        Assert.Equal(ScenarioClassification.Stable, r.Scenarios[0].Classification);           // different but valid: not a regression

        var stable = RegressionComparer.Compare(
            Runs.Run(Runs.Scenario("s", Runs.Times(4, () => Lookup("IST")))),
            Runs.Run(Runs.Scenario("s", Runs.Times(4, () => Lookup("ESB")))));
        var argument = Assert.Single(stable.Findings);
        Assert.Equal(FindingKind.Argument, argument.Kind);
        Assert.Contains("get_stock $.warehouse", argument.Description, StringComparison.Ordinal);
        Assert.Contains("\"IST\"", argument.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Masked_argument_values_are_not_compared_across_runs()
    {
        // Placeholders are keyed per run (ADR-020): the same secret masks differently in two reports.
        ItemEvaluation Call(string masked) => Runs.Item(ItemOutcome.Passed, t => t.Call("login", $$"""{"password":"{{masked}}"}"""));
        var r = RegressionComparer.Compare(
            Runs.Run(Runs.Scenario("s", Call("[masked:key:password:aaaa1111]"))),
            Runs.Run(Runs.Scenario("s", Call("[masked:key:password:bbbb2222]"))));
        Assert.Empty(r.Findings);
    }

    [Fact]
    public void Latency_degradation_needs_enough_samples_a_real_shift_and_significance()
    {
        ItemEvaluation Timed(double ms) => Runs.Item(ItemOutcome.Passed, t => t.Call("get_stock", latencyMs: ms), categories: []);
        ComparableRun Of(int n, double baseMs) => Runs.Run(Runs.Scenario("s", [.. Enumerable.Range(0, n).Select(i => Timed(baseMs + i % 7))]));

        var slower = RegressionComparer.Compare(Of(25, 100), Of(25, 400));
        var finding = Assert.Single(slower.Findings, f => f.Kind == FindingKind.Performance);
        Assert.Equal("tool get_stock", finding.Subject);
        Assert.True(finding.Degradation);

        Assert.DoesNotContain(RegressionComparer.Compare(Of(25, 100), Of(25, 150)).Findings, f => f.Kind == FindingKind.Performance);   // +50 ms < 100 ms floor
        Assert.DoesNotContain(RegressionComparer.Compare(Of(10, 100), Of(10, 400)).Findings, f => f.Kind == FindingKind.Performance);   // n < 20
    }

    [Fact]
    public void Catalog_changes_list_the_scenarios_that_use_the_changed_tools()
    {
        ItemEvaluation WithCatalog(string schema) => Runs.Item(ItemOutcome.Passed, t => t.Tool("get_stock", schema).Tool("echo", "{}").Call("get_stock", """{"sku":"A"}"""));
        var r = RegressionComparer.Compare(
            Runs.Run(Runs.Scenario("uses-stock", WithCatalog("""{"type":"object","properties":{"sku":{"type":"string"}}}"""))),
            Runs.Run(Runs.Scenario("uses-stock", WithCatalog("""{"type":"object","properties":{"sku":{"type":"string"},"lot":{"type":"string"}},"required":["lot"]}"""))));
        var catalog = Assert.Single(r.Catalog);
        Assert.Equal("inventory", catalog.Server);
        Assert.Equal(["uses-stock"], catalog.AffectedScenarios);
        Assert.Equal(1, r.Counts.BreakingCatalogChanges);
    }
}

public sealed class QualityGateTests
{
    private static QualityGatePolicyDocument Policy(string rules)
    {
        var r = DocumentLoader.LoadQualityGatePolicy($"""
            apiVersion: sentinel/v1
            kind: QualityGatePolicy
            metadata: {"{"} key: test, version: 3 {"}"}
            spec:
              rules:
            {rules}
            """, "gate.yaml");
        Assert.True(r.Succeeded, string.Join("\n", r.Issues));
        return r.Value!;
    }

    private static ItemEvaluation Selected(bool correct) => Runs.Item(correct ? ItemOutcome.Passed : ItemOutcome.Failed, t => t.Call("get_stock")) with
    {
        Metrics = new ItemMetrics { ToolSelection = new Ratio(correct ? 1 : 0, 1) },
    };

    [Fact]
    public void Metric_thresholds_pass_and_fail_with_the_worst_target_reported()
    {
        var run = Runs.Run(
            Runs.Scenario("s1", "model-a", "h", Selected(true)), Runs.Scenario("s2", "model-a", "h", Selected(true)),
            Runs.Scenario("s1", "model-b", "h", Selected(true)), Runs.Scenario("s2", "model-b", "h", Selected(false)));

        var overall = QualityGateEvaluator.Evaluate(Policy("    - { metric: toolSelectionAccuracy, op: '>=', value: 0.7 }"), run, null);
        Assert.Equal(GateVerdict.Passed, overall.Verdict);                                   // 3/4 overall
        Assert.Equal("test@3", overall.Policy);

        var each = QualityGateEvaluator.Evaluate(Policy("    - { id: sel, metric: toolSelectionAccuracy, op: '>=', value: 0.7, scope: each-target }"), run, null);
        Assert.Equal(GateVerdict.Failed, each.Verdict);
        var rule = Assert.Single(each.Rules);
        Assert.Equal(0.5, rule.Actual);
        Assert.Contains("model-a: 1; model-b: 0.5", rule.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Reliability_failure_makes_the_gate_inconclusive_even_with_other_failures()
    {
        var run = Runs.Run(Runs.Scenario("a", Runs.Item(ItemOutcome.Errored)), Runs.Scenario("b", Runs.Item(ItemOutcome.Failed)));
        var gate = QualityGateEvaluator.Evaluate(Policy("""
                - { metric: scenarioPassRate, op: '==', value: 1 }
                - { metric: erroredRate, op: '<=', value: 0.05 }
            """), run, null);
        Assert.Equal(GateVerdict.Inconclusive, gate.Verdict);
        Assert.Contains("Reliability", gate.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_data_for_a_blocking_rule_is_inconclusive_but_advisory_rules_never_decide()
    {
        var run = Runs.Run(Runs.Scenario("a", Runs.Item(ItemOutcome.Passed)));
        var noBaseline = QualityGateEvaluator.Evaluate(Policy("    - { metric: newFailures, op: '==', value: 0 }"), run, null);
        Assert.Equal(GateVerdict.Inconclusive, noBaseline.Verdict);
        Assert.Contains("needs a baseline", noBaseline.Rules[0].Detail, StringComparison.Ordinal);

        // Latency rules are advisory by default; here p95 is unavailable (< 20 samples) and the median fails.
        var advisory = QualityGateEvaluator.Evaluate(Policy("""
                - { metric: toolLatencyP95Ms, op: '<=', value: 3000 }
                - { metric: toolLatencyMedianMs, op: '<=', value: 1 }
                - { metric: scenarioPassRate, op: '>=', value: 1 }
            """), Runs.Run(Runs.Scenario("a", Runs.Item(ItemOutcome.Passed, t => t.Call("get_stock", latencyMs: 50)))), null);
        Assert.Equal(GateVerdict.Passed, advisory.Verdict);
        Assert.Equal(GateRuleStatus.Unavailable, advisory.Rules[0].Status);
        Assert.Equal(GateRuleStatus.Failed, advisory.Rules[1].Status);
        Assert.False(advisory.Rules[1].Blocking);
    }

    [Fact]
    public void Blocking_scenarios_are_selected_by_tag()
    {
        var critical = Runs.Scenario("pay", Runs.Item(ItemOutcome.Failed)) with { Tags = ["critical"] };
        var run = Runs.Run(critical, Runs.Scenario("other", Runs.Item(ItemOutcome.Passed)));
        Assert.Equal(GateVerdict.Failed, QualityGateEvaluator.Evaluate(Policy("    - { metric: blockingScenarioPassRate, op: '==', value: 1 }"), run, null).Verdict);
        var untagged = QualityGateEvaluator.Evaluate(Policy("    - { metric: blockingScenarioPassRate, op: '==', value: 1, tag: release }"), run, null);
        Assert.Equal(GateVerdict.Inconclusive, untagged.Verdict);
    }

    [Fact]
    public void Regression_rules_count_new_failures_and_unacknowledged_breaking_changes()
    {
        var baseline = Runs.Run(Runs.Scenario("a", Runs.Item(ItemOutcome.Passed, t => t.Tool("get_stock", "{}").Tool("gone", "{}"))));
        var current = Runs.Run(Runs.Scenario("a", Runs.Item(ItemOutcome.Failed, t => t.Tool("get_stock", "{}"))));
        var regression = RegressionComparer.Compare(baseline, current);

        var gate = QualityGateEvaluator.Evaluate(Policy("""
                - { id: nf, metric: newFailures, op: '==', value: 0 }
                - { id: nf-sig, metric: newFailures, op: '==', value: 0, significantOnly: true }
                - { id: cat, metric: breakingCatalogChanges, op: '==', value: 0 }
                - { id: cat-ack, metric: breakingCatalogChanges, op: '==', value: 0, acknowledged: [gone] }
            """), current, regression);
        var status = gate.Rules.ToDictionary(r => r.Id, r => r.Status);
        Assert.Equal(GateRuleStatus.Failed, status["nf"]);
        Assert.Equal(GateRuleStatus.Passed, status["nf-sig"]);                               // 1 trial: not significant
        Assert.Equal(GateRuleStatus.Failed, status["cat"]);
        Assert.Equal(GateRuleStatus.Passed, status["cat-ack"]);
        Assert.Equal(GateVerdict.Failed, gate.Verdict);
    }

    [Fact]
    public void Protocol_errors_count_failed_error_level_rules_once_per_scenario_run()
    {
        var failed = new Dictionary<string, RuleResult>
        {
            ["PROTO-J-001"] = new("PROTO-J-001", RuleLevel.Error, AssertionOutcome.Failed, "bad", []),
            ["PROTO-W-001"] = new("PROTO-W-001", RuleLevel.Warning, AssertionOutcome.Failed, "meh", []),
        };
        var run = Runs.Run(Runs.Scenario("p", null, "h", Runs.Item(ItemOutcome.Failed, rules: failed), Runs.Item(ItemOutcome.Failed, rules: failed)));
        var rule = Assert.Single(QualityGateEvaluator.Evaluate(Policy("    - { metric: protocolErrors, op: '==', value: 0 }"), run, null).Rules);
        Assert.Equal(1, rule.Actual);
    }

    [Theory]
    [InlineData("    - { metric: toolSelectionAccuracy, op: '>=', value: 95 }", "GATE-RATIO-RANGE")]
    [InlineData("    - { metric: erroredRate, op: '>=', value: 0.1 }", "GATE-ERRORED-RATE-OP")]
    [InlineData("    - { id: x, metric: newFailures, op: '==', value: 0 }\n    - { id: x, metric: protocolErrors, op: '==', value: 0 }", "GATE-DUPLICATE-ID")]
    [InlineData("    - { metric: newFailures, op: '==', value: 0, tag: critical }", "SCHEMA")]
    [InlineData("    - { metric: coverage, op: '>=', value: 0.5 }", "SCHEMA")]
    public void Invalid_policies_are_rejected(string rules, string code)
    {
        var r = DocumentLoader.LoadQualityGatePolicy($"apiVersion: sentinel/v1\nkind: QualityGatePolicy\nmetadata: {{ key: bad }}\nspec:\n  rules:\n{rules}\n", "gate.yaml");
        Assert.False(r.Succeeded);
        Assert.Contains(r.Errors, e => e.Code == code);
    }
}
