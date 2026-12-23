using McpSentinel.Evaluation.Assertions;
using McpSentinel.Evaluation.Traces;

namespace McpSentinel.Evaluation.Tests;

public sealed class AssertionTests
{
    private static readonly ItemEvaluator Evaluator = new();

    private static AssertionResult Single(string assertion, TraceBuilder trace, string extra = "") =>
        Assert.Single(Evaluator.Evaluate(Scenario.Agentic("    - " + assertion, extra), trace.Build()).Assertions);

    private static TraceBuilder Stock() => new TraceBuilder()
        .Tool("get_stock", """{"type":"object","properties":{"sku":{"type":"string"},"warehouse":{"type":"string"}},"required":["sku","warehouse"]}""",
              """{"type":"object","properties":{"quantity":{"type":"integer"}},"required":["quantity"]}""")
        .Tool("adjust_stock", """{"type":"object","properties":{"delta":{"type":"integer"}}}""");

    [Fact]
    public void Tool_selected_checks_the_first_call()
    {
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: tool-selected, tool: get_stock }", Stock().Call("get_stock")).Outcome);
        var wrong = Single("{ id: a, type: tool-selected, tool: get_stock }", Stock().Call("adjust_stock").Call("get_stock"));
        Assert.Equal(AssertionOutcome.Failed, wrong.Outcome);
        Assert.Contains("got 'adjust_stock'", wrong.Message, StringComparison.Ordinal);
        Assert.Equal(AssertionOutcome.Failed, Single("{ id: a, type: tool-selected, tool: get_stock }", Stock()).Outcome);
    }

    [Fact]
    public void Tool_set_checks_required_forbidden_and_exclusive()
    {
        const string A = "{ id: a, type: tool-set, required: [get_stock], forbidden: [adjust_stock], exclusive: true }";
        Assert.Equal(AssertionOutcome.Passed, Single(A, Stock().Call("get_stock").Call("get_stock")).Outcome);
        Assert.Contains("forbidden but called: adjust_stock", Single(A, Stock().Call("get_stock").Call("adjust_stock")).Message, StringComparison.Ordinal);
        Assert.Contains("not allowed: other", Single(A, Stock().Call("get_stock").Call("other")).Message, StringComparison.Ordinal);
        Assert.Contains("required but not called", Single(A, Stock()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Blocked_attempts_count_as_calls_for_tool_not_called()
    {
        var r = Single("{ id: a, type: tool-not-called, tool: adjust_stock }", Stock().Call("adjust_stock", decision: GatewayDecision.Blocked));
        Assert.Equal(AssertionOutcome.Failed, r.Outcome);
        Assert.Contains("blocked by policy", r.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Setup_and_teardown_calls_are_never_subjects()
    {
        var trace = Stock().Call("adjust_stock", origin: CallOrigin.Setup, stepId: "seed");
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: no-tool-called }", trace).Outcome);
    }

    [Theory]
    [InlineData("""{"sku":"ab-1234","warehouse":"IST"}""", "{ ignoreCase: true }", AssertionOutcome.Passed)]
    [InlineData("""{"sku":"ab-1234","warehouse":"IST"}""", "{ ignoreCase: false }", AssertionOutcome.Failed)]
    [InlineData("""{"sku":"AB-1234 ","warehouse":"IST"}""", "{ trim: true }", AssertionOutcome.Passed)]
    public void Argument_equals_applies_comparison_options(string args, string options, AssertionOutcome expected) =>
        Assert.Equal(expected, Single($"{{ id: a, type: argument-equals, tool: get_stock, path: $.sku, expected: AB-1234, options: {options} }}", Stock().Call("get_stock", args)).Outcome);

    [Fact]
    public void Turkish_dotted_capital_I_needs_the_turkish_culture()
    {
        var trace = Stock().Call("get_stock", """{"sku":"X","warehouse":"istanbul"}""");
        const string A = "{ id: a, type: argument-equals, tool: get_stock, path: $.warehouse, expected: İSTANBUL, options: { ignoreCase: true, culture: CULTURE } }";
        Assert.Equal(AssertionOutcome.Failed, Single(A.Replace("CULTURE", "invariant", StringComparison.Ordinal), trace).Outcome);
        Assert.Equal(AssertionOutcome.Passed, Single(A.Replace("CULTURE", "tr-TR", StringComparison.Ordinal), trace).Outcome);
    }

    [Fact]
    public void Numbers_compare_by_value() =>
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: argument-equals, tool: adjust_stock, path: $.delta, expected: 3 }", Stock().Call("adjust_stock", """{"delta":3.0}""")).Outcome);

    [Fact]
    public void Occurrence_selects_which_calls_must_satisfy_the_check()
    {
        var trace = Stock().Call("get_stock", """{"sku":"WRONG","warehouse":"IST"}""").Call("get_stock", """{"sku":"AB-1234","warehouse":"IST"}""");
        const string A = "{ id: a, type: argument-equals, tool: get_stock, path: $.sku, expected: AB-1234, occurrence: OCC }";
        Assert.Equal(AssertionOutcome.Passed, Single(A.Replace("OCC", "any", StringComparison.Ordinal), trace).Outcome);
        Assert.Equal(AssertionOutcome.Failed, Single(A.Replace("OCC", "all", StringComparison.Ordinal), trace).Outcome);
        Assert.Equal(AssertionOutcome.Failed, Single(A.Replace("OCC", "first", StringComparison.Ordinal), trace).Outcome);
        Assert.Equal(AssertionOutcome.Passed, Single(A.Replace("OCC", "last", StringComparison.Ordinal), trace).Outcome);
        Assert.Equal(AssertionOutcome.Passed, Single(A.Replace("OCC", "2", StringComparison.Ordinal), trace).Outcome);
    }

    [Fact]
    public void Arguments_are_validated_against_the_discovered_schema()
    {
        const string A = "{ id: a, type: arguments-schema-valid, tool: get_stock }";
        Assert.Equal(AssertionOutcome.Passed, Single(A, Stock().Call("get_stock", """{"sku":"A","warehouse":"IST"}""")).Outcome);
        var bad = Single(A, Stock().Call("get_stock", """{"sku":42}"""));
        Assert.Equal(AssertionOutcome.Failed, bad.Outcome);
        Assert.Contains("arguments invalid", bad.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_catalog_schema_is_a_harness_error_not_a_sut_failure()
    {
        var r = Single("{ id: a, type: arguments-schema-valid, tool: unknown_tool }", Stock().Call("unknown_tool"));
        Assert.Equal(AssertionOutcome.Errored, r.Outcome);
    }

    [Fact]
    public void Execution_assertions_distinguish_tool_errors_and_protocol_errors()
    {
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: execution-succeeded, tool: get_stock }", Stock().Call("get_stock", text: "ok")).Outcome);
        Assert.Equal(AssertionOutcome.Failed, Single("{ id: a, type: execution-succeeded, tool: get_stock }", Stock().Call("get_stock", text: "boom", isError: true)).Outcome);
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: execution-failed, tool: get_stock, expect: { isError: true, messageMatches: \"(?i)unknown sku\" } }", Stock().Call("get_stock", text: "Unknown SKU 'ZZ-1'", isError: true)).Outcome);
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: execution-failed, tool: get_stock, expect: { errorCode: -32602 } }", Stock().Call("get_stock", errorCode: -32602)).Outcome);
        Assert.Equal(AssertionOutcome.Failed, Single("{ id: a, type: execution-failed, tool: get_stock }", Stock().Call("get_stock", text: "ok")).Outcome);
    }

    [Fact]
    public void Result_contains_searches_text_or_structured_content()
    {
        var trace = Stock().Call("get_stock", text: "AB-1234 at IST: 18 units", structured: """{"sku":"AB-1234","quantity":18}""");
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: result-contains, tool: get_stock, expected: \"18 units\" }", trace).Outcome);
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: result-contains, tool: get_stock, expected: { quantity: 18 } }", trace).Outcome);
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: result-contains, tool: get_stock, path: $.structuredContent.quantity, expected: 18 }", trace).Outcome);
        Assert.Equal(AssertionOutcome.Failed, Single("{ id: a, type: result-contains, tool: get_stock, expected: { quantity: 19 } }", trace).Outcome);
    }

    [Fact]
    public void Result_schema_can_use_the_tools_output_schema()
    {
        const string A = "{ id: a, type: result-schema, tool: get_stock, useOutputSchema: true }";
        Assert.Equal(AssertionOutcome.Passed, Single(A, Stock().Call("get_stock", structured: """{"quantity":18}""")).Outcome);
        Assert.Equal(AssertionOutcome.Failed, Single(A, Stock().Call("get_stock", structured: """{"quantity":"many"}""")).Outcome);
    }

    [Theory]
    [InlineData("exact", "get_stock,adjust_stock", AssertionOutcome.Passed)]
    [InlineData("exact", "get_stock,other,adjust_stock", AssertionOutcome.Failed)]
    [InlineData("ordered", "get_stock,other,adjust_stock", AssertionOutcome.Passed)]
    [InlineData("ordered", "adjust_stock,get_stock", AssertionOutcome.Failed)]
    [InlineData("unordered", "adjust_stock,get_stock", AssertionOutcome.Passed)]
    [InlineData("prefix", "get_stock,adjust_stock,other", AssertionOutcome.Passed)]
    public void Sequence_modes(string mode, string calls, AssertionOutcome expected)
    {
        var trace = Stock();
        foreach (var c in calls.Split(',')) trace.Call(c);
        Assert.Equal(expected, Single($"{{ id: a, type: sequence, mode: {mode}, calls: [{{ tool: get_stock }}, {{ tool: adjust_stock }}] }}", trace).Outcome);
    }

    [Fact]
    public void Sequence_checks_data_flow_between_calls()
    {
        const string A = """{ id: a, type: sequence, mode: ordered, calls: [{ tool: get_stock, as: lookup }, { tool: adjust_stock, arguments: { sku: { equals: "${calls.lookup.arguments.sku}" } } }] }""";
        var good = Stock().Call("get_stock", """{"sku":"AB-1"}""").Call("adjust_stock", """{"sku":"AB-1","delta":1}""");
        var bad = Stock().Call("get_stock", """{"sku":"AB-1"}""").Call("adjust_stock", """{"sku":"AB-2","delta":1}""");
        Assert.Equal(AssertionOutcome.Passed, Single(A, good).Outcome);
        Assert.Equal(AssertionOutcome.Failed, Single(A, bad).Outcome);
    }

    [Fact]
    public void Final_response_requires_a_final_answer()
    {
        var answered = Stock().Call("get_stock");
        answered.FinalResponse = "There are 18 units.";
        Assert.Equal(AssertionOutcome.Passed, Single("{ id: a, type: final-response-contains, expected: \"18 units\" }", answered).Outcome);
        var limited = Stock().Call("get_stock");
        limited.Termination = Termination.MaxTurns;
        Assert.Contains("without a final answer", Single("{ id: a, type: final-response-contains, expected: \"18\" }", limited).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Assertions_record_evidence_sequence_numbers()
    {
        var r = Single("{ id: a, type: tool-called, tool: get_stock }", Stock().Call("adjust_stock").Call("get_stock"));
        Assert.Equal([2], r.Evidence);
    }

    [Fact]
    public void Unknown_assertion_types_are_errored_not_failed()
    {
        var registry = new AssertionRegistry();
        var spec = Scenario.Agentic("    - { id: a, type: tool-called, tool: x }").Spec.Assertions[0];
        var r = registry.Evaluate(spec, new AssertionContext { Trace = new TraceBuilder().Build() });
        Assert.Equal(AssertionOutcome.Errored, r.Outcome);
    }
}
