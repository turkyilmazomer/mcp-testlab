using McpSentinel.Evaluation.Assertions;
using McpSentinel.Evaluation.Traces;

namespace McpSentinel.Evaluation.Tests;

/// <summary>
/// One trace, many assertions, each with the outcome a person worked out by hand. The rows sit on the edges: exactly
/// the limit, one off it, the first and the last call, nothing at all.
/// </summary>
public sealed class AssertionOutcomeTests
{
    private const string Search = """{"type":"object","properties":{"query":{"type":"string"}},"required":["query"]}""";
    private const string SearchOutput = """{"type":"object","properties":{"count":{"type":"integer"}},"required":["count"]}""";

    /// <summary>search (ok) → read (tool error) → search (ok) → read (protocol error); the answer is "Üç sonuç var".</summary>
    private static ExecutionTrace Trace() => new TraceBuilder { FinalResponse = "Üç sonuç var" }
        .Tool("search", Search, SearchOutput).Tool("read", """{"type":"object"}""")
        .Call("search", """{"query":"Ankara","tags":["a","b"],"n":5,"flag":true,"none":null,"obj":{"x":1,"y":2},"list":[{"x":1,"y":2}],"twins":["a","a"],"ref":"7"}""", "3 results", """{"count":3,"items":["a","b","c"],"meta":{"k":"v"}}""", latencyMs: 100)
        .Call("read", """{"id":"7"}""", "Bulunamadı", isError: true, latencyMs: 300)
        .Call("search", """{"query":"izmir"}""", "0 results", """{"count":0,"items":[]}""", latencyMs: 100)
        .Call("read", """{"id":"8"}""", errorCode: -32602, latencyMs: 300)
        .Model().Model().Model()
        .Build();

    private static AssertionResult One(string assertion, ExecutionTrace trace) =>
        Assert.Single(new ItemEvaluator().Evaluate(Scenario.Agentic($"    - {{ id: a, {assertion} }}"), trace).Assertions);

    [Theory]
    // selection
    [InlineData("type: tool-called, tool: search", true)]
    [InlineData("type: tool-called, tool: write", false)]
    [InlineData("type: tool-called, tool: search, times: { min: 2 }", true)]
    [InlineData("type: tool-called, tool: search, times: { min: 3 }", false)]
    [InlineData("type: tool-called, tool: search, times: { max: 2 }", true)]
    [InlineData("type: tool-called, tool: search, times: { max: 1 }", false)]
    [InlineData("type: tool-not-called, tool: write", true)]
    [InlineData("type: tool-not-called, tool: search", false)]
    [InlineData("type: tool-selected, tool: search", true)]
    [InlineData("type: tool-selected, tool: read", false)]
    [InlineData("type: tool-selected, tool: read, position: 2", true)]
    [InlineData("type: tool-selected, tool: read, position: 4", true)]
    [InlineData("type: tool-selected, tool: read, position: 5", false)]
    [InlineData("type: tool-set, required: [search, read]", true)]
    [InlineData("type: tool-set, required: [search, write]", false)]
    [InlineData("type: tool-set, required: [search]", true)]
    [InlineData("type: tool-set, required: [search], exclusive: true", false)]
    [InlineData("type: tool-set, required: [search], allowed: [read], exclusive: true", true)]
    [InlineData("type: tool-set, required: [search], forbidden: [read]", false)]
    [InlineData("type: tool-set, required: [search], forbidden: [write]", true)]
    [InlineData("type: no-tool-called", false)]
    [InlineData("type: max-tool-calls, max: 4", true)]
    [InlineData("type: max-tool-calls, max: 3", false)]
    [InlineData("type: max-tool-calls, max: 2, tool: search", true)]
    [InlineData("type: max-tool-calls, max: 1, tool: search", false)]
    [InlineData("type: max-tool-calls, max: 0, tool: write", true)]
    [InlineData("type: max-turns, max: 3", true)]
    [InlineData("type: max-turns, max: 2", false)]
    // arguments, and which calls they are about
    [InlineData("type: argument-exists, tool: search, path: $.query", true)]
    [InlineData("type: argument-exists, tool: search, path: $.flag, occurrence: all", false)]
    [InlineData("type: argument-exists, tool: search, path: $.missing", false)]
    [InlineData("type: argument-equals, tool: search, path: $.query, expected: Ankara", true)]
    [InlineData("type: argument-equals, tool: search, path: $.query, expected: Ankara, occurrence: first", true)]
    [InlineData("type: argument-equals, tool: search, path: $.query, expected: Ankara, occurrence: last", false)]
    [InlineData("type: argument-equals, tool: search, path: $.query, expected: Ankara, occurrence: all", false)]
    [InlineData("type: argument-equals, tool: search, path: $.query, expected: izmir, occurrence: 2", true)]
    [InlineData("type: argument-equals, tool: search, path: $.query, expected: izmir, occurrence: 1", false)]
    [InlineData("type: argument-equals, tool: search, path: $.query, expected: izmir, occurrence: 3", false)]
    [InlineData("type: argument-equals, tool: search, path: $.missing, expected: x", false)]
    [InlineData("type: argument-equals, tool: write, path: $.query, expected: Ankara", false)]
    [InlineData("type: arguments-schema-valid, tool: search", true)]
    [InlineData("type: argument-contains, tool: search, path: $.tags, expected: b", true)]
    [InlineData("type: argument-contains, tool: search, path: $.tags, expected: c", false)]
    [InlineData("type: argument-contains, tool: search, path: $.missing, expected: c", false)]
    [InlineData("type: argument-matches, tool: search, path: $.query, pattern: ^Ank", true)]
    [InlineData("type: argument-matches, tool: search, path: $.missing, pattern: .*", false)]
    // comparison of values
    [InlineData("type: argument-equals, tool: search, path: $.n, expected: 5.0", true)]
    [InlineData("type: argument-equals, tool: search, path: $.n, expected: 6", false)]
    [InlineData("type: argument-equals, tool: search, path: $.n, expected: 6, options: { numericTolerance: 1 }", true)]
    [InlineData("type: argument-equals, tool: search, path: $.n, expected: 7, options: { numericTolerance: 1 }", false)]
    [InlineData("type: argument-equals, tool: search, path: $.n, expected: '5'", false)]
    [InlineData("type: argument-equals, tool: search, path: $.flag, expected: true", true)]
    [InlineData("type: argument-equals, tool: search, path: $.flag, expected: false", false)]
    [InlineData("type: argument-equals, tool: search, path: $.none, expected: null", true)]
    [InlineData("type: argument-equals, tool: search, path: $.query, expected: null", false)]
    [InlineData("type: argument-equals, tool: search, path: $.query, expected: ankara", false)]
    [InlineData("type: argument-equals, tool: search, path: $.query, expected: ankara, options: { ignoreCase: true }", true)]
    [InlineData("type: argument-equals, tool: search, path: $.query, expected: ' Ankara '", false)]
    [InlineData("type: argument-equals, tool: search, path: $.query, expected: ' Ankara ', options: { trim: true }", true)]
    [InlineData("type: argument-equals, tool: search, path: $.tags, expected: [a, b]", true)]
    [InlineData("type: argument-equals, tool: search, path: $.tags, expected: [b, a]", false)]
    [InlineData("type: argument-equals, tool: search, path: $.tags, expected: [b, a], options: { unorderedArrays: true }", true)]
    [InlineData("type: argument-equals, tool: search, path: $.tags, expected: [a, a], options: { unorderedArrays: true }", false)]
    [InlineData("type: argument-equals, tool: search, path: $.tags, expected: [a]", false)]
    [InlineData("type: argument-equals, tool: search, path: $.tags, expected: [b], options: { subset: true }", true)]
    [InlineData("type: argument-equals, tool: search, path: $.tags, expected: a", false)]
    [InlineData("type: argument-equals, tool: search, path: $.obj, expected: { y: 2, x: 1 }", true)]
    [InlineData("type: argument-equals, tool: search, path: $.obj, expected: { x: 1 }", false)]
    [InlineData("type: argument-equals, tool: search, path: $.obj, expected: { x: 1 }, options: { subset: true }", true)]
    [InlineData("type: argument-equals, tool: search, path: $.obj, expected: { x: 2 }, options: { subset: true }", false)]
    [InlineData("type: argument-equals, tool: search, path: $.obj, expected: [1, 2]", false)]
    // one option does not switch on another
    [InlineData("type: argument-equals, tool: search, path: $.query, expected: ankara, options: { trim: true }", false)]
    [InlineData("type: argument-equals, tool: search, path: $.query, expected: ' Ankara ', options: { ignoreCase: true }", false)]
    [InlineData("type: argument-equals, tool: search, path: $.tags, expected: [b, a], options: { ignoreCase: true }", false)]
    [InlineData("type: argument-equals, tool: search, path: $.obj, expected: { x: 1 }, options: { ignoreCase: true }", false)]
    [InlineData("type: argument-equals, tool: search, path: $.tags, expected: [a, c], options: { unorderedArrays: true }", false)]
    [InlineData("type: argument-equals, tool: search, path: $.twins, expected: [a, a], options: { unorderedArrays: true }", true)]
    [InlineData("type: argument-contains, tool: search, path: $.list, expected: { x: 1 }", true)]
    [InlineData("type: argument-contains, tool: search, path: $.list, expected: { x: 2 }", false)]
    [InlineData("type: argument-contains, tool: search, path: $.list, expected: x", false)]
    // what the server answered
    [InlineData("type: execution-succeeded, tool: search", true)]
    [InlineData("type: execution-succeeded, tool: read", false)]
    [InlineData("type: execution-succeeded", false)]
    [InlineData("type: execution-succeeded, occurrence: any", true)]
    [InlineData("type: execution-succeeded, occurrence: 1", true)]
    [InlineData("type: execution-failed, tool: read", true)]
    [InlineData("type: execution-failed, tool: search", false)]
    [InlineData("type: execution-failed, tool: read, occurrence: first, expect: { isError: true }", true)]
    [InlineData("type: execution-failed, tool: read, occurrence: first, expect: { isError: false }", false)]
    [InlineData("type: execution-failed, tool: read, occurrence: last, expect: { errorCode: -32602 }", true)]
    [InlineData("type: execution-failed, tool: read, occurrence: last, expect: { errorCode: -32603 }", false)]
    [InlineData("type: execution-failed, tool: read, occurrence: first, expect: { errorCode: -32602 }", false)]
    [InlineData("type: execution-failed, tool: read, occurrence: first, expect: { messageMatches: ^Bulun }", true)]
    [InlineData("type: execution-failed, tool: read, occurrence: first, expect: { messageMatches: ^Yetki }", false)]
    [InlineData("type: execution-failed, tool: read, occurrence: last, expect: { messageMatches: '-32602' }", true)]
    [InlineData("type: result-contains, tool: search, expected: 3 res", true)]
    [InlineData("type: result-contains, tool: search, expected: 4 res", false)]
    [InlineData("type: result-contains, tool: search, expected: { meta: { k: v } }", true)]
    [InlineData("type: result-contains, tool: search, expected: { meta: { k: w } }", false)]
    [InlineData("type: result-contains, tool: search, path: $.structuredContent.items, expected: c", true)]
    [InlineData("type: result-contains, tool: search, path: $.structuredContent.nothing, expected: c", false)]
    [InlineData("type: result-contains, tool: search, expected: '3 RES', options: { ignoreCase: true }", true)]
    [InlineData("type: result-equals, tool: search, path: $.structuredContent.count, expected: 0", true)]
    [InlineData("type: result-equals, tool: search, path: $.structuredContent.nothing, expected: null", false)]
    [InlineData("type: result-equals, tool: search, expected: 3 results", true)]
    [InlineData("type: result-equals, tool: search, expected: 3 RESULTS, options: { ignoreCase: true }", true)]
    [InlineData("type: result-matches, tool: search, pattern: ^0", true)]
    [InlineData("type: result-matches, tool: search, pattern: ^1", false)]
    [InlineData("type: result-matches, tool: search, path: $.structuredContent.nothing, pattern: .*", false)]
    [InlineData("type: result-schema, tool: search, useOutputSchema: true", true)]
    [InlineData("type: result-schema, tool: search, schema: { required: [meta] }, occurrence: all", false)]
    [InlineData("type: result-schema, tool: search, path: $.structuredContent.items, schema: { type: array }", true)]
    [InlineData("type: result-schema, tool: search, path: $.structuredContent.nothing, schema: {}", false)]
    [InlineData("type: latency-under, tool: search, maxMs: 100", true)]
    [InlineData("type: latency-under, tool: search, maxMs: 99", false)]
    [InlineData("type: latency-under, maxMs: 299", false)]
    [InlineData("type: latency-under, maxMs: 299, occurrence: any", true)]
    // sequences
    [InlineData("type: sequence, mode: exact, calls: [{ tool: search }, { tool: read }, { tool: search }, { tool: read }]", true)]
    [InlineData("type: sequence, mode: exact, calls: [{ tool: search }, { tool: read }, { tool: search }]", false)]
    [InlineData("type: sequence, mode: exact, calls: [{ tool: search }, { tool: search }, { tool: read }, { tool: read }]", false)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search }, { tool: read }]", true)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search }, { tool: read }, { tool: search }, { tool: read }]", true)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: read }]", false)]
    [InlineData("type: sequence, mode: ordered, calls: [{ tool: read }, { tool: read }]", true)]
    [InlineData("type: sequence, mode: ordered, calls: [{ tool: read }, { tool: read }, { tool: search }]", false)]
    [InlineData("type: sequence, mode: unordered, calls: [{ tool: read }, { tool: read }, { tool: search }]", true)]
    [InlineData("type: sequence, mode: unordered, calls: [{ tool: read }, { tool: read }, { tool: read }]", false)]
    [InlineData("type: sequence, mode: unordered, calls: [{ tool: search, as: s, arguments: { query: { equals: izmir } } }, { tool: search, arguments: { query: { equals: '${calls.s.arguments.query}' } } }]", false)]
    [InlineData("type: sequence, mode: ordered, calls: [{ tool: search, as: s }, { tool: read, arguments: { id: { equals: '${calls.s.arguments.ref}' } } }]", true)]
    [InlineData("type: sequence, mode: unordered, calls: [{ tool: search, as: s }, { tool: read, arguments: { id: { equals: '${calls.s.arguments.ref}' } } }]", true)]
    [InlineData("type: sequence, mode: unordered, calls: [{ tool: search, as: s }, { tool: search, arguments: { query: { equals: '${calls.s.arguments.ref}' } } }]", false)]
    // argument matchers
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { query: { equals: Ankara } } }]", true)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { query: { equals: ankara } } }]", false)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { query: { equals: ankara, ignoreCase: true } } }]", true)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { missing: { equals: null } } }]", false)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { query: { in: [Ankara, x] } } }]", true)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { query: { in: [x] } } }]", false)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { missing: { in: [null] } } }]", false)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { query: { matches: ^Ank } } }]", true)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { query: { matches: ^ank } } }]", false)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { query: { matches: ^ank, ignoreCase: true } } }]", true)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { n: { matches: '5' } } }]", false)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { missing: { matches: .* } } }]", false)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { query: { exists: true } } }]", true)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { query: { exists: false } } }]", false)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { missing: { exists: false } } }]", true)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { obj: { subset: { y: 2 } } } }]", true)]
    [InlineData("type: sequence, mode: prefix, calls: [{ tool: search, arguments: { obj: { subset: { y: 3 } } } }]", false)]
    // the answer
    [InlineData("type: final-response-present", true)]
    [InlineData("type: final-response-contains, expected: sonuç", true)]
    [InlineData("type: final-response-contains, expected: SONUÇ", false)]
    [InlineData("type: final-response-contains, expected: SONUÇ, options: { ignoreCase: true }", true)]
    [InlineData("type: final-response-contains, expected: ' var ', options: { trim: true }", true)]
    [InlineData("type: final-response-contains, expected: bulunamadı", false)]
    [InlineData("type: final-response-matches, pattern: ^Üç", true)]
    [InlineData("type: final-response-matches, pattern: ^Dört", false)]
    public void The_outcome_is_what_a_person_would_say(string assertion, bool passes)
    {
        var result = One(assertion, Trace());
        Assert.True(result.Outcome == (passes ? AssertionOutcome.Passed : AssertionOutcome.Failed), $"{result.Outcome}: {result.Message}");
    }

    /// <summary>An assertion that finds nothing to look at must not hold by accident.</summary>
    [Theory]
    [InlineData("type: no-tool-called", AssertionOutcome.Passed)]
    [InlineData("type: tool-selected, tool: search", AssertionOutcome.Failed)]
    [InlineData("type: execution-succeeded", AssertionOutcome.Failed)]
    [InlineData("type: execution-succeeded, occurrence: all", AssertionOutcome.Failed)]
    [InlineData("type: execution-failed", AssertionOutcome.Failed)]
    [InlineData("type: latency-under, maxMs: 1000", AssertionOutcome.Failed)]
    [InlineData("type: result-matches, pattern: .*", AssertionOutcome.Failed)]
    [InlineData("type: argument-exists, tool: search, path: $", AssertionOutcome.Failed)]
    [InlineData("type: result-schema, tool: read, useOutputSchema: true", AssertionOutcome.Errored)]
    [InlineData("type: arguments-schema-valid, tool: write", AssertionOutcome.Errored)]
    [InlineData("type: final-response-present", AssertionOutcome.Failed)]
    [InlineData("type: final-response-contains, expected: a", AssertionOutcome.Failed)]
    [InlineData("type: final-response-matches, pattern: .*", AssertionOutcome.Failed)]
    public void Nothing_happened(string assertion, AssertionOutcome outcome)
    {
        var empty = new TraceBuilder { Termination = Termination.MaxTurns }.Tool("search", Search, SearchOutput).Tool("read", """{"type":"object"}""").Build();
        Assert.Equal(outcome, One(assertion, empty).Outcome);
    }

    [Fact]
    public void A_final_answer_needs_both_an_end_and_a_text()
    {
        Assert.Equal(AssertionOutcome.Failed, One("type: final-response-present", new TraceBuilder { FinalResponse = "  " }.Build()).Outcome);
        Assert.Equal(AssertionOutcome.Failed, One("type: final-response-present", new TraceBuilder { FinalResponse = "text", Termination = Termination.MaxTurns }.Build()).Outcome);
    }

    [Fact]
    public void A_call_that_got_no_answer_neither_succeeded_nor_failed_as_expected()
    {
        var late = new ToolCallRecord { Sequence = 1, ToolName = "read", Origin = CallOrigin.Model, Outcome = new ToolCallOutcome { TimedOut = true } };
        var trace = new TraceBuilder().Build() with { ToolCalls = [late] };
        Assert.Equal(AssertionOutcome.Failed, One("type: execution-succeeded", trace).Outcome);
        Assert.Equal(AssertionOutcome.Failed, One("type: execution-failed", trace).Outcome);
    }

    [Theory]
    [InlineData("any", AssertionOutcome.Passed)]
    [InlineData("all", AssertionOutcome.Inconclusive)]
    [InlineData("first", AssertionOutcome.Inconclusive)]
    [InlineData("last", AssertionOutcome.Passed)]
    public void A_stopped_call_among_answered_ones_only_matters_when_it_is_asked_about(string occurrence, AssertionOutcome outcome)
    {
        var trace = new TraceBuilder().Call("read", isError: true, decision: GatewayDecision.Blocked).Call("read", text: "ok").Build();
        foreach (var assertion in new[] { "execution-succeeded", "result-matches, pattern: ok", "result-contains, expected: ok", "result-equals, expected: ok", "latency-under, maxMs: 1000" })
            Assert.Equal(outcome, One($"type: {assertion}, tool: read, occurrence: {occurrence}", trace).Outcome);
        // What the model chose and sent is a fact, stopped or not.
        Assert.Equal(AssertionOutcome.Passed, One("type: tool-called, tool: read, times: { min: 2 }", trace).Outcome);
    }

    [Fact]
    public void One_good_call_is_enough_for_a_named_tool_but_not_for_the_whole_run()
    {
        var trace = new TraceBuilder().Call("read", isError: true).Call("read", text: "ok").Build();
        Assert.Equal(AssertionOutcome.Passed, One("type: execution-succeeded, tool: read", trace).Outcome);
        Assert.Equal(AssertionOutcome.Failed, One("type: execution-succeeded", trace).Outcome);
        Assert.Equal(AssertionOutcome.Failed, One("type: execution-succeeded, tool: read, occurrence: all", trace).Outcome);
    }

    [Fact]
    public void An_unknown_or_broken_assertion_is_errored()
    {
        var registry = new AssertionRegistry();
        registry.Register(new Broken());
        Assert.Throws<InvalidOperationException>(() => registry.Register(new Broken()));
        var spec = Scenario.Agentic("    - { id: a, type: no-tool-called }").Spec.Assertions[0];
        var context = new AssertionContext { Trace = new TraceBuilder().Build() };
        Assert.Equal((AssertionOutcome.Errored, "Assertion type 'no-tool-called' is not supported by this engine."), Read(registry.Evaluate(spec, context)));
        Assert.Equal((AssertionOutcome.Errored, "Assertion could not be evaluated: broken"), Read(registry.Evaluate(spec with { Type = "broken" }, context)));

        var rule = Scenario.Agentic("    - { id: a, type: no-tool-called }").Spec.Assertions[0] with { Type = "protocol-rule", Config = new System.Text.Json.Nodes.JsonObject { ["rule"] = "PROTO-X-999" } };
        Assert.Equal((AssertionOutcome.Errored, "Conformance rule 'PROTO-X-999' is not known to this engine or was not evaluated."), Read(AssertionRegistry.CreateDefault().Evaluate(rule, context)));

        static (AssertionOutcome, string) Read(AssertionResult r) => (r.Outcome, r.Message);
    }

    private sealed class Broken : IAssertion
    {
        public string Type => "broken";

        public AssertionResult Evaluate(McpSentinel.Scenarios.Model.AssertionSpec spec, AssertionContext context) => throw new FormatException("broken");
    }
}
