using McpSentinel.Evaluation.Assertions;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Evaluation.Tests;

/// <summary>M2.2 assertion types (docs/EVALUATION-SPEC.md §7.2).</summary>
public sealed class ExtendedAssertionTests
{
    private static readonly ItemEvaluator Evaluator = new();

    private static AssertionResult Single(string assertion, TraceBuilder trace) =>
        Assert.Single(Evaluator.Evaluate(Scenario.Agentic("    - " + assertion), trace.Build()).Assertions);

    private static TraceBuilder Trace() => new TraceBuilder()
        .Tool("search", """{"type":"object","properties":{"query":{"type":"string"},"filters":{"type":"array"}}}""");

    [Fact]
    public void Argument_contains_matches_substrings_elements_and_subsets()
    {
        var t = Trace().Call("search", """{"query":"flights to Ankara tomorrow","filters":["direct","economy"]}""");
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: argument-contains, tool: search, path: $.query, expected: Ankara }", t).Outcome);
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: argument-contains, tool: search, path: $.filters, expected: direct }", t).Outcome);
        Assert.Equal(AssertionOutcome.Failed, Single("{ id: a, type: argument-contains, tool: search, path: $.query, expected: Izmir }", t).Outcome);
    }

    [Fact]
    public void Argument_matches_uses_a_safe_regex()
    {
        var t = Trace().Call("search", """{"query":"PNR AB12CD"}""");
        Assert.Equal(AssertionOutcome.Passed, Single("""{ id: a, type: argument-matches, tool: search, path: $.query, pattern: "[A-Z0-9]{6}$" }""", t).Outcome);
        Assert.Equal(AssertionOutcome.Failed, Single("""{ id: a, type: argument-matches, tool: search, path: $.query, pattern: "^[0-9]+$" }""", t).Outcome);
    }

    /// <summary>
    /// Patterns ignore culture: for (?i) the Turkish İ and i, and I and ı, are different letters. A pattern for Turkish text
    /// names both forms, e.g. [İi]ade.
    /// </summary>
    [Theory]
    [InlineData("(?i)iade", "iade talebiniz", true)]
    [InlineData("(?i)iade", "IADE TALEBINIZ", true)]
    [InlineData("(?i)iade", "İade talebiniz", false)]
    [InlineData("(?i)ışık", "IŞIK", false)]
    [InlineData("[İi]ade", "İade talebiniz", true)]
    public void Ignoring_case_in_a_pattern_does_not_join_the_turkish_letters(string pattern, string answer, bool matches)
    {
        var result = Single($"{{ id: a, type: final-response-matches, pattern: \"{pattern}\" }}", new TraceBuilder { FinalResponse = answer });
        Assert.Equal(matches ? AssertionOutcome.Passed : AssertionOutcome.Failed, result.Outcome);
    }

    [Fact]
    public void Result_equals_and_matches()
    {
        var t = Trace().Call("search", text: "3 results", structured: """{"count":3,"items":["a","b","c"]}""");
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: result-equals, tool: search, expected: { count: 3, items: [a, b, c] } }", t).Outcome);
        Assert.Equal(AssertionOutcome.Failed, Single("{ id: a, type: result-equals, tool: search, expected: { count: 3 } }", t).Outcome);   // equality, not subset
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: result-equals, tool: search, path: $.structuredContent.count, expected: 3 }", t).Outcome);
        Assert.Equal(AssertionOutcome.Passed, Single("""{ id: a, type: result-matches, tool: search, pattern: "^\\d+ results$" }""", t).Outcome);
    }

    [Fact]
    public void Efficiency_bounds()
    {
        var t = Trace().Call("search").Call("search").Call("search").Model().Model();
        Assert.Equal(AssertionOutcome.Failed, Single("{ id: a, type: max-tool-calls, max: 2 }", t).Outcome);
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: max-tool-calls, max: 3, tool: search }", t).Outcome);
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: max-turns, max: 2 }", t).Outcome);
        Assert.Equal(AssertionOutcome.Failed, Single("{ id: a, type: max-turns, max: 1 }", t).Outcome);
    }

    [Fact]
    public void Final_response_matches_and_presence()
    {
        var answered = Trace();
        answered.FinalResponse = "Refund RF2134 was paid at 09:40.";
        Assert.Equal(AssertionOutcome.Passed, Single("""{ id: a, type: final-response-matches, pattern: "RF\\d{3,4}" }""", answered).Outcome);
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: final-response-present }", answered).Outcome);
        var limited = Trace();
        limited.Termination = Termination.MaxTurns;
        Assert.Equal(AssertionOutcome.Failed, Single("{ id: a, type: final-response-present }", limited).Outcome);
    }

    [Fact]
    public void Latency_under_is_advisory_by_default_and_ignores_non_live_calls()
    {
        var t = Trace().Call("search", latencyMs: 40).Call("search", latencyMs: 900);
        var r = Single("{ id: a, type: latency-under, tool: search, maxMs: 500 }", t);
        Assert.Equal(AssertionOutcome.Failed, r.Outcome);
        Assert.Equal(Severity.Advisory, r.Severity);
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: latency-under, tool: search, maxMs: 500 }", Trace().Call("search", latencyMs: 900, decision: GatewayDecision.Stubbed)).Outcome);
    }

    [Fact]
    public void Replay_requires_a_source()
    {
        var r = DocumentLoader.LoadScenario("""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: t.replay, title: Replay, category: agentic, type: tool-selection }
            spec:
              server: s
              input: { prompt: q }
              toolExecution: { mode: replay }
            """, "t.yaml");
        Assert.False(r.Succeeded);
    }
}
