using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Metrics;
using McpSentinel.Evaluation.Traces;

namespace McpSentinel.Evaluation.Tests;

public sealed class VerdictAndMetricsTests
{
    private static readonly ItemEvaluator Evaluator = new();

    private static TraceBuilder Stock() => new TraceBuilder()
        .Tool("get_stock", """{"type":"object","properties":{"sku":{"type":"string"}},"required":["sku"]}""");

    [Fact]
    public void Blocking_failure_fails_the_item_advisory_does_not()
    {
        var s = Scenario.Agentic("""
                - { id: must, type: tool-called, tool: get_stock }
                - { id: nice, type: tool-called, tool: other, severity: advisory }
            """);
        Assert.Equal(ItemOutcome.Passed, Evaluator.Evaluate(s, Stock().Call("get_stock").Build()).Outcome);
        var failed = Evaluator.Evaluate(s, Stock().Build());
        Assert.Equal(ItemOutcome.Failed, failed.Outcome);
        Assert.Contains("must", failed.OutcomeReason, StringComparison.Ordinal);
    }

    /// <summary>
    /// The dashboard shows these sentences in the reader's language by matching their wording (dashboard/src/reasons.ts,
    /// checked by dashboard/src/Reasons.test.tsx with the same sentences). A change of wording here goes there too.
    /// </summary>
    [Fact]
    public void Verdict_reasons_keep_the_wording_the_dashboard_translates()
    {
        var s = Scenario.Agentic("""
                - { id: must, type: tool-called, tool: get_stock }
                - { id: also, type: tool-called, tool: get_stock }
            """);
        Assert.Equal("All 2 blocking assertion(s) passed.", Evaluator.Evaluate(s, Stock().Call("get_stock").Build()).OutcomeReason);
        Assert.Equal("2 blocking assertion(s) failed: must, also.", Evaluator.Evaluate(s, Stock().Build()).OutcomeReason);
        Assert.Equal("All 3 evaluated scenario run(s) passed.", RunVerdicts.Decide([ItemOutcome.Passed, ItemOutcome.Passed, ItemOutcome.Passed], 0).Reason);
        // A verdict over part of the run says how much of it nobody judged.
        Assert.Equal((ItemOutcome.Passed, "All 1 evaluated scenario run(s) passed. 2 scenario run(s) were not evaluated."),
            RunVerdicts.Decide([ItemOutcome.Skipped, ItemOutcome.Passed, ItemOutcome.Skipped], 0));
        Assert.Equal("1 of 1 scenario run(s) failed. 1 scenario run(s) were not evaluated.", RunVerdicts.Decide([ItemOutcome.Failed, ItemOutcome.Skipped], 0).Reason);
        Assert.Equal("1 of 4 scenario run(s) failed.",
            RunVerdicts.Decide([ItemOutcome.Failed, ItemOutcome.Passed, ItemOutcome.Passed, ItemOutcome.Passed], 0.5).Reason);
        Assert.Matches(@"^2 of 4 scenario run\(s\) could not be evaluated \(allowed error rate [^)]*\)\.$",
            RunVerdicts.Decide([ItemOutcome.Errored, ItemOutcome.Errored, ItemOutcome.Passed, ItemOutcome.Passed], 0.1).Reason);
        Assert.Equal("No scenario could be evaluated.", RunVerdicts.Decide([], 0).Reason);
    }

    [Fact]
    public void Harness_errors_are_errored_never_failed()
    {
        var trace = Stock();
        trace.HarnessError = "provider unavailable after retries";
        var e = Evaluator.Evaluate(Scenario.Agentic("    - { id: a, type: tool-called, tool: get_stock }"), trace.Build());
        Assert.Equal(ItemOutcome.Errored, e.Outcome);
    }

    [Fact]
    public void A_blocking_assertion_that_could_not_be_evaluated_makes_the_item_errored()
    {
        var e = Evaluator.Evaluate(Scenario.Agentic("    - { id: a, type: arguments-schema-valid, tool: unknown }"), Stock().Call("unknown").Build());
        Assert.Equal(ItemOutcome.Errored, e.Outcome);
    }

    [Fact]
    public void Acceptance_criteria_follow_their_linked_assertions()
    {
        var s = Scenario.Agentic("""
                - { id: a1, type: tool-called, tool: get_stock }
                - { id: a2, type: tool-not-called, tool: get_stock }
            """, """
              acceptanceCriteria:
                - { id: c1, text: Looks up stock, verifiedBy: [a1] }
                - { id: c2, text: Never looks up stock, verifiedBy: [a2] }
                - { id: c3, text: Polite tone, verification: manual }
            """);
        var criteria = Evaluator.Evaluate(s, Stock().Call("get_stock").Build()).Criteria;
        Assert.Equal(["passed", "failed", "manual"], criteria.Select(c => c.Status));
    }

    [Fact]
    public void Argument_accuracy_is_conditional_on_the_tool_being_called()
    {
        var s = Scenario.Agentic("    - { id: a, type: argument-equals, tool: get_stock, path: $.sku, expected: X }");
        var notCalled = Evaluator.Evaluate(s, Stock().Build());
        Assert.Equal(ItemOutcome.Failed, notCalled.Outcome);                 // the verdict is strict
        Assert.Null(notCalled.Metrics.ArgumentAccuracy.Value);               // the metric isolates argument quality
        var wrongArg = Evaluator.Evaluate(s, Stock().Call("get_stock", """{"sku":"Y"}""").Build());
        Assert.Equal(new Ratio(0, 1), wrongArg.Metrics.ArgumentAccuracy);
    }

    [Fact]
    public void Schema_compliance_and_execution_success_are_measured_on_calls()
    {
        var e = Evaluator.Evaluate(Scenario.Agentic("    - { id: a, type: tool-called, tool: get_stock }"),
            Stock().Call("get_stock", """{"sku":"A"}""").Call("get_stock", """{"sku":1}""", isError: true).Model().Build());
        Assert.Equal(new Ratio(1, 2), e.Metrics.ArgumentSchemaCompliance);
        Assert.Equal(new Ratio(1, 2), e.Metrics.ExecutionSuccess);
        Assert.Equal(100, e.Metrics.InputTokens);
    }

    [Fact]
    public void Calls_that_fail_as_expected_are_not_execution_failures()
    {
        // A negative test: the second call is supposed to fail. Counting it would make every negative test a gate failure.
        var s = Scenario.Agentic("""
                - { id: ok, type: execution-succeeded, tool: get_stock, occurrence: first }
                - { id: neg, type: execution-failed, tool: get_stock, occurrence: last, expect: { isError: true } }
            """);
        var e = Evaluator.Evaluate(s, Stock().Call("get_stock", """{"sku":"A"}""").Call("get_stock", """{"sku":"NOPE"}""", isError: true).Build());
        Assert.Equal(ItemOutcome.Passed, e.Outcome);
        Assert.Equal(new Ratio(1, 1), e.Metrics.ExecutionSuccess);
        Assert.Equal(1, e.Metrics.ExpectedFailures);
        Assert.Equal(2, e.Metrics.ToolLatenciesMs.Count);                    // still a server round-trip

        // Without the assertion the same failure counts.
        var plain = Evaluator.Evaluate(Scenario.Agentic("    - { id: a, type: tool-called, tool: get_stock }"),
            Stock().Call("get_stock", """{"sku":"A"}""").Call("get_stock", """{"sku":"NOPE"}""", isError: true).Build());
        Assert.Equal(new Ratio(1, 2), plain.Metrics.ExecutionSuccess);
        Assert.Equal(0, plain.Metrics.ExpectedFailures);
    }

    [Fact]
    public void Failure_categories_are_derived_from_failed_assertions() =>
        Assert.Contains("wrong-tool", Evaluator.Evaluate(Scenario.Agentic("    - { id: a, type: tool-selected, tool: get_stock }"), Stock().Call("other").Build()).FailureCategories);

    [Fact]
    public void Ratios_with_empty_denominators_are_not_applicable() => Assert.Null(Ratio.None.Value);

    [Fact]
    public void Wilson_interval_matches_reference_values()
    {
        var (low, high) = TrialSummary.Wilson(8, 10);
        Assert.Equal(0.4902, low!.Value, 3);
        Assert.Equal(0.9433, high!.Value, 3);
    }

    [Theory]
    [InlineData("all", "PPF", ItemOutcome.Failed)]
    [InlineData("majority", "PPF", ItemOutcome.Passed)]
    [InlineData("{\"minPassRate\":0.66}", "PPF", ItemOutcome.Passed)]
    [InlineData("{\"minPassRate\":0.8}", "PPPPF", ItemOutcome.Passed)]
    [InlineData("{\"minPassRate\":0.8}", "PPPFF", ItemOutcome.Failed)]
    [InlineData("all", "PEE", ItemOutcome.Errored)]   // errored rate 2/3 > 0.2 → inconclusive, not "passed"
    [InlineData("all", "SSS", ItemOutcome.Skipped)]
    public void Pass_policies_decide_the_scenario_verdict(string policy, string outcomes, ItemOutcome expected)
    {
        var list = outcomes.Select(c => c switch { 'P' => ItemOutcome.Passed, 'F' => ItemOutcome.Failed, 'E' => ItemOutcome.Errored, _ => ItemOutcome.Skipped }).ToList();
        var node = policy.StartsWith('{') ? JsonNode.Parse(policy) : JsonValue.Create(policy);
        var summary = TrialSummary.From(list, node, 0.2);
        Assert.Equal(expected, summary.Verdict);
    }

    [Fact]
    public void Mixed_trials_are_flagged_flaky() =>
        Assert.True(TrialSummary.From([ItemOutcome.Passed, ItemOutcome.Failed], JsonValue.Create("all"), 0.2).Flaky);

    [Fact]
    public void Latency_percentiles_need_twenty_samples()
    {
        Assert.Null(LatencySummary.From(Enumerable.Range(1, 19).Select(i => (double)i)).P95Ms);
        Assert.NotNull(LatencySummary.From(Enumerable.Range(1, 20).Select(i => (double)i)).P95Ms);
    }

    [Fact]
    public void Evaluation_is_deterministic_for_the_same_trace()
    {
        var s = Scenario.Agentic("""
                - { id: a, type: tool-selected, tool: get_stock }
                - { id: b, type: argument-equals, tool: get_stock, path: $.sku, expected: X }
            """);
        var trace = Stock().Call("get_stock", """{"sku":"X"}""").Model().Build();
        var first = JsonSerializer.Serialize(Evaluator.Evaluate(s, trace).Assertions);
        var second = JsonSerializer.Serialize(Evaluator.Evaluate(s, trace).Assertions);
        Assert.Equal(first, second);
    }
}
