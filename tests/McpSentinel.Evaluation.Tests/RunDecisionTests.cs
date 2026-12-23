using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Conformance;
using McpSentinel.Evaluation.Gates;
using McpSentinel.Evaluation.Metrics;
using McpSentinel.Evaluation.Regression;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Evaluation.Tests;

/// <summary>From items to a scenario, a run and a gate: the edges where one item more or less changes the result (docs/TRUST-KERNEL.md).</summary>
public sealed class RunDecisionTests
{
    /// <summary>P passed, F failed, E errored, C cancelled, S skipped.</summary>
    private static ItemOutcome[] Outcomes(string letters) => [.. letters.Select(c => c switch
    {
        'P' => ItemOutcome.Passed, 'F' => ItemOutcome.Failed, 'E' => ItemOutcome.Errored, 'C' => ItemOutcome.Cancelled, _ => ItemOutcome.Skipped,
    })];

    [Theory]
    [InlineData("PPP", "all", 'P')]
    [InlineData("PPF", "all", 'F')]
    [InlineData("PPF", "majority", 'P')]
    [InlineData("PF", "majority", 'F')]           // half is not a majority
    [InlineData("PFF", "majority", 'F')]
    [InlineData("PPPPF", "0.8", 'P')]             // exactly the rate
    [InlineData("PPPFF", "0.8", 'F')]
    [InlineData("PPPPE", "all", 'P')]             // one of five: exactly the allowed 0.2
    [InlineData("PPPE", "all", 'E')]              // one of four: over it
    [InlineData("PPPC", "all", 'E')]              // cancelled counts like errored
    [InlineData("FFFE", "all", 'E')]
    [InlineData("E", "all", 'E')]
    [InlineData("", "all", 'E')]                  // nothing ran, so nothing passed
    [InlineData("SSS", "all", 'S')]
    [InlineData("SSP", "all", 'P')]
    [InlineData("SSF", "all", 'F')]
    public void A_scenario_over_its_trials(string trials, string policy, char verdict)
    {
        JsonNode node = double.TryParse(policy, System.Globalization.CultureInfo.InvariantCulture, out var rate) ? new JsonObject { ["minPassRate"] = rate } : JsonValue.Create(policy);
        var summary = TrialSummary.From(Outcomes(trials), node, 0.2);
        Assert.Equal(Outcomes(verdict.ToString())[0], summary.Verdict);
        Assert.Equal(trials.Contains('P', StringComparison.Ordinal) && trials.Contains('F', StringComparison.Ordinal), summary.Flaky);
        int passed = trials.Count(c => c == 'P'), judged = passed + trials.Count(c => c == 'F');
        Assert.Equal(judged == 0 ? null : (double)passed / judged, summary.PassRate);
        Assert.Equal((trials.Length, passed, judged - passed), (summary.Trials, summary.Passed, summary.Failed));
        Assert.Equal((trials.Count(c => c is 'E' or 'C'), trials.Count(c => c == 'S')), (summary.Errored, summary.Skipped));
    }

    [Theory]
    [InlineData("PPPP", 0, 'P')]
    [InlineData("PPPF", 0, 'F')]
    [InlineData("PPFE", 0, 'E')]                  // an error comes before a failure
    [InlineData("PPFE", 0.25, 'F')]               // exactly the allowed rate: the failure decides
    [InlineData("PPPE", 0.25, 'P')]
    [InlineData("PPPE", 0.24, 'E')]
    [InlineData("SSPE", 0.25, 'E')]               // skipped runs do not dilute the rate
    [InlineData("SSSS", 1, 'E')]
    [InlineData("SP", 0, 'P')]
    public void A_run_over_its_scenarios(string scenarios, double maxErrorRate, char verdict) =>
        Assert.Equal(Outcomes(verdict.ToString())[0], RunVerdicts.Decide(Outcomes(scenarios), maxErrorRate).Verdict);

    // ------------------------------------------------------------------------------------------------------------ gate
    private static ComparableRun Run(string verdicts, string? tag = null) => new()
    {
        RunId = "r", Environment = "test", EngineVersion = "1",
        Scenarios = [.. Outcomes(verdicts).Select((v, i) => new ComparableScenario
        {
            Key = $"s.{i}", ContentHash = "h", Target = i % 2 == 0 ? "even" : "odd", Tags = tag is null ? [] : [tag], Items = [], Summary = TrialSummary.From([v], null, 0),
        })],
    };

    private static GateResult Gate(string rules, ComparableRun run, RegressionResult? regression = null)
    {
        var policy = DocumentLoader.LoadQualityGatePolicy($"apiVersion: sentinel/v1\nkind: QualityGatePolicy\nmetadata: {{ key: gate }}\nspec: {{ rules: [ {rules} ] }}\n", "gate.yaml");
        Assert.True(policy.Succeeded, string.Join("\n", policy.Issues));
        return QualityGateEvaluator.Evaluate(policy.Value!, run, regression);
    }

    [Theory]
    [InlineData(">=", 0.75, true)]
    [InlineData(">=", 0.76, false)]
    [InlineData("<=", 0.75, true)]
    [InlineData("<=", 0.74, false)]
    [InlineData(">", 0.74, true)]
    [InlineData(">", 0.75, false)]
    [InlineData("<", 0.76, true)]
    [InlineData("<", 0.75, false)]
    [InlineData("==", 0.75, true)]
    [InlineData("==", 0.74, false)]
    public void A_rule_at_its_limit(string op, double value, bool holds)
    {
        var gate = Gate(FormattableString.Invariant($"{{ metric: scenarioPassRate, op: \"{op}\", value: {value} }}"), Run("PPPF"));
        Assert.Equal(holds ? GateVerdict.Passed : GateVerdict.Failed, gate.Verdict);
        var rule = Assert.Single(gate.Rules);
        Assert.Equal((0.75, true, "rule-1"), (rule.Actual, rule.Blocking, rule.Id));
    }

    [Theory]
    [InlineData("{ metric: scenarioPassRate, op: \">=\", value: 1 }", "PPES", GateVerdict.Passed)]                               // errored and skipped are not failures …
    [InlineData("{ metric: erroredRate, op: \"<=\", value: 0.33 }", "PPES", GateVerdict.Inconclusive)]                            // … but too many errors decide nothing: 1 of 3
    [InlineData("{ metric: erroredRate, op: \"<=\", value: 0.34 }", "PPES", GateVerdict.Passed)]
    [InlineData("{ metric: erroredRate, op: \"<=\", value: 0 }, { metric: scenarioPassRate, op: \">=\", value: 1 }", "PFE", GateVerdict.Inconclusive)]
    [InlineData("{ metric: scenarioPassRate, op: \">=\", value: 1 }", "EE", GateVerdict.Inconclusive)]                            // no data is never a pass
    [InlineData("{ metric: erroredRate, op: \"<=\", value: 1 }", "SS", GateVerdict.Inconclusive)]
    [InlineData("{ metric: scenarioPassRate, op: \">=\", value: 1, severity: advisory }", "FF", GateVerdict.Passed)]
    [InlineData("{ metric: blockingScenarioPassRate, op: \">=\", value: 1 }", "PF", GateVerdict.Inconclusive)]                    // nobody is tagged critical
    [InlineData("{ metric: newFailures, op: \"<=\", value: 0 }", "PP", GateVerdict.Inconclusive)]                                 // no baseline
    [InlineData("{ metric: breakingCatalogChanges, op: \"<=\", value: 0 }", "PP", GateVerdict.Inconclusive)]
    [InlineData("{ metric: toolSelectionAccuracy, op: \">=\", value: 1 }", "PP", GateVerdict.Inconclusive)]
    [InlineData("{ metric: toolLatencyMedianMs, op: \"<=\", value: 1 }", "PP", GateVerdict.Passed)]                               // advisory unless stated, without data
    [InlineData("{ metric: modelLatencyMedianMs, op: \"<=\", value: 1 }", "PP", GateVerdict.Passed)]
    [InlineData("{ metric: modelLatencyP95Ms, op: \"<=\", value: 1 }", "PP", GateVerdict.Passed)]
    [InlineData("{ metric: toolLatencyP95Ms, op: \"<=\", value: 1, severity: blocking }", "PP", GateVerdict.Inconclusive)]
    [InlineData("{ metric: scenarioPassRate, op: \">=\", value: 0.5 }", "PFPF", GateVerdict.Passed)]
    [InlineData("{ metric: scenarioPassRate, op: \">=\", value: 0.5, scope: each-target }", "PFPF", GateVerdict.Failed)]          // the odd target fails alone
    [InlineData("{ metric: scenarioPassRate, op: \">=\", value: 0.5, scope: each-target }", "PEPE", GateVerdict.Passed)]
    public void A_gate_over_a_run(string rules, string run, GateVerdict verdict) => Assert.Equal(verdict, Gate(rules, Run(run)).Verdict);

    [Fact]
    public void A_rule_without_data_is_unavailable_not_failed()
    {
        var rule = Assert.Single(Gate("{ metric: erroredRate, op: \"<=\", value: 1 }", Run("SS")).Rules);
        Assert.Equal((GateRuleStatus.Unavailable, null, "no scenario run"), (rule.Status, rule.Actual, rule.Detail));
    }

    [Fact]
    public void Tagged_scenarios_have_their_own_pass_rate()
    {
        Assert.Equal(GateVerdict.Failed, Gate("{ metric: blockingScenarioPassRate, op: \">=\", value: 1 }", Run("PF", "critical")).Verdict);
        Assert.Equal(GateVerdict.Passed, Gate("{ metric: blockingScenarioPassRate, op: \">=\", value: 0.5 }", Run("PF", "critical")).Verdict);
        Assert.Equal(GateVerdict.Failed, Gate("{ metric: blockingScenarioPassRate, tag: smoke, op: \">=\", value: 1 }", Run("PF", "smoke")).Verdict);
    }

    /// <summary>Items of two model calls each: input 100·n + 50, output 10·n.</summary>
    private static ComparableRun TokenRun(int items, bool lastReportsNone = false)
    {
        var scenario = Scenario.Agentic("    - { id: a, type: max-turns, max: 5 }");
        ItemEvaluation Item(int n, bool silent)
        {
            var trace = new TraceBuilder().Model(100 * n, 4 * n).Model(50, 6 * n).Build();
            return new ItemEvaluator().Evaluate(scenario, silent ? trace with { ModelCalls = [new ModelCallRecord { Sequence = 1 }] } : trace);
        }

        var run = Run("P");
        return run with { Scenarios = [run.Scenarios[0] with { Items = [.. Enumerable.Range(1, items).Select(n => Item(n, lastReportsNone && n == items))] }] };
    }

    [Theory]
    [InlineData("inputTokensMedian", 3, 250.0)]            // 150, 250, 350
    [InlineData("outputTokensMedian", 3, 20.0)]
    [InlineData("inputTokensMedian", 20, 1100.0)]
    [InlineData("inputTokensP95", 20, 1955.0)]             // between the 19th (1950) and the 20th (2050)
    [InlineData("inputTokensP95", 19, null)]               // too few for a percentile
    [InlineData("inputTokensMedian", 0, null)]
    public void Token_metrics_are_medians_over_whole_items(string metric, int items, double? actual)
    {
        var rule = Assert.Single(Gate($"{{ metric: {metric}, op: \"<=\", value: 100000 }}", TokenRun(items)).Rules);
        Assert.Equal(actual, rule.Actual is { } a ? Math.Round(a, 6) : null);
        Assert.Equal((actual is null ? GateRuleStatus.Unavailable : GateRuleStatus.Passed, false), (rule.Status, rule.Blocking));
    }

    [Fact]
    public void Token_rules_are_advisory_until_the_policy_makes_them_blocking()
    {
        const string rule = "metric: inputTokensMedian, op: \"<=\", value: 100";
        Assert.Equal(GateVerdict.Passed, Gate($"{{ {rule} }}", TokenRun(3)).Verdict);
        Assert.Equal(GateVerdict.Failed, Gate($"{{ {rule}, severity: blocking }}", TokenRun(3)).Verdict);
        Assert.Equal(GateVerdict.Inconclusive, Gate($"{{ {rule}, severity: blocking }}", TokenRun(0)).Verdict);
        // An item without usage data is left out; it is not an item of 0 tokens.
        Assert.Equal(200.0, Assert.Single(Gate($"{{ {rule} }}", TokenRun(3, lastReportsNone: true)).Rules).Actual);
    }

    [Fact]
    public void New_failures_are_counted_against_the_baseline()
    {
        const string rule = "{ metric: newFailures, op: \"<=\", value: 0 }";
        var worse = RegressionComparer.Compare(Run("PPF"), Run("PFF"));
        Assert.Equal((GateVerdict.Failed, 1.0), (Gate(rule, Run("PFF"), worse).Verdict, Gate(rule, Run("PFF"), worse).Rules[0].Actual));
        Assert.Equal(GateVerdict.Passed, Gate(rule, Run("PPF"), RegressionComparer.Compare(Run("PPF"), Run("PPF"))).Verdict);
        Assert.Equal(GateVerdict.Passed, Gate("{ metric: newFailures, op: \"<=\", value: 0, significantOnly: true }", Run("PFF"), worse).Verdict);   // one trial proves nothing
        Assert.Equal(GateVerdict.Inconclusive, Gate(rule, Run("PP"), RegressionComparer.Compare(Run(""), Run("PP"))).Verdict);                        // nothing in common
    }

    [Fact]
    public void Protocol_errors_count_each_broken_rule_once_per_scenario()
    {
        RuleResult Rule(string id, RuleLevel level, Assertions.AssertionOutcome outcome) => new(id, level, outcome, "m", []);
        var item = new ItemEvaluator().Evaluate(Scenario.Agentic("    - { id: a, type: no-tool-called }"), new TraceBuilder().Build()) with
        {
            Rules = new Dictionary<string, RuleResult>
            {
                ["A"] = Rule("A", RuleLevel.Error, Assertions.AssertionOutcome.Failed), ["B"] = Rule("B", RuleLevel.Warning, Assertions.AssertionOutcome.Failed),
                ["C"] = Rule("C", RuleLevel.Error, Assertions.AssertionOutcome.Passed), ["D"] = Rule("D", RuleLevel.Warning, Assertions.AssertionOutcome.Failed),
            },
        };
        var run = Run("PP");
        run = run with { Scenarios = [.. run.Scenarios.Select(s => s with { Items = [item, item] })] };
        Assert.Equal(2.0, Assert.Single(Gate("{ metric: protocolErrors, op: \"<=\", value: 0 }", run).Rules).Actual);
        Assert.Equal(GateVerdict.Passed, Gate("{ metric: protocolErrors, op: \"<=\", value: 0 }", Run("PP")).Verdict);
    }

    [Fact]
    public void Metrics_add_up_over_calls_and_items()
    {
        var scenario = Scenario.Agentic("""
                - { id: a, type: tool-selected, tool: x }
                - { id: b, type: tool-set, required: [y] }
                - { id: c, type: argument-equals, tool: x, path: $.n, expected: 1 }
                - { id: d, type: argument-exists, tool: never, path: $.n }
                - { id: e, type: sequence, mode: exact, calls: [ { tool: x } ] }
            """);
        var trace = new TraceBuilder().Tool("x", """{"type":"object","properties":{"n":{"type":"integer"}}}""")
            .Call("x", """{"n":1}""", latencyMs: 10).Call("x", """{"n":"one"}""", latencyMs: 30).Call("x", """{"n":2}""", decision: GatewayDecision.Stubbed)
            .Call("x", "{}", origin: CallOrigin.Setup, isError: true).Model(100, 20).Model(50, 5).Build();
        var item = new ItemEvaluator().Evaluate(scenario, trace);
        Assert.Equal((new Ratio(0, 1), new Ratio(1, 1), new Ratio(2, 3), new Ratio(0, 1)),
            (item.Metrics.ToolSelection, item.Metrics.ArgumentAccuracy, item.Metrics.ArgumentSchemaCompliance, item.Metrics.MultiStep));
        Assert.Equal((150, 25), (item.Metrics.InputTokens, item.Metrics.OutputTokens));
        Assert.Equal(new Ratio(2, 2), item.Metrics.ExecutionSuccess);   // neither the stub nor the failed setup call

        var total = MetricsCalculator.Aggregate([item, item]);
        Assert.Equal((2, 300, 50, 20.0, 30.0), (total.Items, total.InputTokens, total.OutputTokens, total.ToolLatency.MedianMs, total.ToolLatency.MaxMs));
        var silent = new ItemEvaluator().Evaluate(Scenario.Agentic("    - { id: a, type: max-turns, max: 1 }"), new TraceBuilder().Build()).Metrics;
        Assert.Equal((null, null, Ratio.None), (silent.InputTokens, silent.OutputTokens, silent.ToolSelection));   // no model call is not "0 tokens"
        // One call that reports no tokens makes the sum unknown, not smaller.
        var unknown = new ItemEvaluator().Evaluate(scenario, trace with { ModelCalls = [.. trace.ModelCalls, new ModelCallRecord { Sequence = 9 }] });
        Assert.Equal((null, null), (unknown.Metrics.InputTokens, unknown.Metrics.OutputTokens));
        Assert.Equal((null, null), (MetricsCalculator.Aggregate([item, unknown]).InputTokens, MetricsCalculator.Aggregate([item, unknown]).OutputTokens));
        Assert.Equal((null, null), (MetricsCalculator.Aggregate(new List<ItemMetrics>()).InputTokens, MetricsCalculator.Aggregate(new List<ItemMetrics>()).OutputTokens));
    }
}
