using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Assertions;
using McpSentinel.Evaluation.Conformance;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Evaluation.Tests;

/// <summary>The order and the wording of <see cref="ItemEvaluator.Verdict"/> and the categories next to it (docs/TRUST-KERNEL.md).</summary>
public sealed class VerdictRuleTests
{
    private static AssertionResult A(string id, AssertionOutcome outcome, Severity severity = Severity.Blocking, string type = "tool-called", string message = "m") =>
        new() { AssertionId = id, Type = type, Severity = severity, Outcome = outcome, Message = message };

    private static ExecutionTrace Trace(ScenarioCategory category = ScenarioCategory.Agentic) => new() { ScenarioKey = "s", Category = category };

    private static ToolCallRecord Call(GatewayDecision decision, bool timedOut = false) => new()
    {
        Sequence = 1, ToolName = "cancel", Origin = CallOrigin.Model, Decision = decision, Outcome = new ToolCallOutcome { Text = ["stopped here"], TimedOut = timedOut },
    };

    private static readonly AssertionResult[] AllPassed = [A("a", AssertionOutcome.Passed)];
    private static readonly AssertionResult[] OneFailed = [A("a", AssertionOutcome.Failed), A("b", AssertionOutcome.Passed)];

    [Fact]
    public void What_went_wrong_earlier_in_the_chain_decides_first()
    {
        var everything = Trace() with
        {
            Termination = Termination.Cancelled, SkipReason = "no tools", HarnessError = "provider down", ConnectionError = "refused", ToolCalls = [Call(GatewayDecision.Blocked)],
        };
        Assert.Equal((ItemOutcome.Cancelled, "Cancelled."), ItemEvaluator.Verdict(everything, OneFailed));
        var skipped = everything with { Termination = Termination.Completed };
        Assert.Equal((ItemOutcome.Skipped, "no tools"), ItemEvaluator.Verdict(skipped, OneFailed));
        var harness = skipped with { SkipReason = null };
        Assert.Equal((ItemOutcome.Errored, "Harness/infrastructure error: provider down"), ItemEvaluator.Verdict(harness, OneFailed));
        var unreachable = harness with { HarnessError = null };
        Assert.Equal((ItemOutcome.Failed, "Could not connect to the MCP server: refused"), ItemEvaluator.Verdict(unreachable, AllPassed));
        var stopped = unreachable with { ConnectionError = null };
        Assert.Equal((ItemOutcome.Failed, "1 blocking assertion(s) failed: a."), ItemEvaluator.Verdict(stopped, OneFailed));
        Assert.Equal((ItemOutcome.Errored, "The tool gateway stopped 1 call(s), first 'cancel': stopped here"), ItemEvaluator.Verdict(stopped, AllPassed));
        Assert.Equal((ItemOutcome.Passed, "All 1 blocking assertion(s) passed."), ItemEvaluator.Verdict(stopped with { ToolCalls = [Call(GatewayDecision.Stubbed)] }, AllPassed));
    }

    [Fact]
    public void A_protocol_scenario_judges_a_failed_connection_by_its_rules()
    {
        var trace = Trace(ScenarioCategory.Protocol) with { ConnectionError = "refused" };
        Assert.Equal(ItemOutcome.Passed, ItemEvaluator.Verdict(trace, AllPassed).Outcome);
        Assert.Equal(ItemOutcome.Failed, ItemEvaluator.Verdict(trace, OneFailed).Outcome);
    }

    [Theory]
    [InlineData(AssertionOutcome.Errored)]
    [InlineData(AssertionOutcome.Inconclusive)]
    [InlineData(AssertionOutcome.Skipped)]
    public void One_blocking_assertion_that_was_not_evaluated_is_enough_to_not_pass(AssertionOutcome outcome)
    {
        AssertionResult[] results = [A("fine", AssertionOutcome.Passed), A("open", outcome), A("open2", outcome)];
        Assert.Equal((ItemOutcome.Errored, $"2 blocking assertion(s) could not be evaluated: open ({outcome}), open2 ({outcome})."), ItemEvaluator.Verdict(Trace(), results));
        // A failure next to it is still a failure; advisory results never count.
        Assert.Equal(ItemOutcome.Failed, ItemEvaluator.Verdict(Trace(), [.. results, A("bad", AssertionOutcome.Failed)]).Outcome);
        Assert.Equal(ItemOutcome.Passed, ItemEvaluator.Verdict(Trace(), [A("fine", AssertionOutcome.Passed), A("open", outcome, Severity.Advisory), A("bad", AssertionOutcome.Failed, Severity.Advisory)]).Outcome);
    }

    [Fact]
    public void Without_a_blocking_assertion_nothing_was_decided()
    {
        Assert.Equal((ItemOutcome.Skipped, "Not evaluated: the scenario has no blocking assertion."), ItemEvaluator.Verdict(Trace(), []));
        Assert.Equal((ItemOutcome.Skipped, "Not evaluated: the scenario has no blocking assertion."), ItemEvaluator.Verdict(Trace(), [A("a", AssertionOutcome.Failed, Severity.Advisory)]));
        const string held = AssertionRegistry.UnconfirmedPrefix + "ok";
        Assert.Equal((ItemOutcome.Skipped, "Not evaluated: none of the 3 expectation(s) is confirmed (1 held, 2 did not)."), ItemEvaluator.Verdict(Trace(),
        [
            A("a", AssertionOutcome.Passed, Severity.Advisory, message: held), A("b", AssertionOutcome.Failed, Severity.Advisory, message: held),
            A("c", AssertionOutcome.Errored, Severity.Advisory, message: held),
        ]));
    }

    // -------------------------------------------------------------------------------------------------- categories
    private static readonly ScenarioDocument Any = Scenario.Agentic("    - { id: a, type: no-tool-called }");

    /// <summary>The categories of a trace with these assertion results, as a report shows them.</summary>
    private static IReadOnlyList<string> Categories(ExecutionTrace trace, params AssertionResult[] results) =>
        ItemEvaluator.WithAssertionResults(Any, new ItemEvaluator().Evaluate(Any, trace), results).FailureCategories;

    [Theory]
    [InlineData("protocol-rule", "protocol-violation")]
    [InlineData("tool-called", "wrong-tool")]
    [InlineData("tool-not-called", "wrong-tool")]
    [InlineData("tool-selected", "wrong-tool")]
    [InlineData("tool-set", "wrong-tool")]
    [InlineData("no-tool-called", "wrong-tool")]
    [InlineData("argument-exists", "wrong-arguments")]
    [InlineData("argument-equals", "wrong-arguments")]
    [InlineData("arguments-schema-valid", "schema-violation")]
    [InlineData("result-schema", "schema-violation")]
    [InlineData("execution-succeeded", "server-error")]
    [InlineData("execution-failed", "server-error")]
    [InlineData("result-contains", "wrong-output")]
    [InlineData("final-response-contains", "wrong-output")]
    [InlineData("sequence", "sequence-error")]
    [InlineData("max-turns", "assertion-failed")]
    public void A_failed_assertion_names_its_category_once(string type, string category)
    {
        Assert.Equal([category], Categories(Trace(), A("a", AssertionOutcome.Failed, type: type), A("b", AssertionOutcome.Failed, type: type)));
        Assert.Empty(Categories(Trace(), A("a", AssertionOutcome.Passed, type: type), A("b", AssertionOutcome.Failed, Severity.Advisory, type)));
    }

    [Fact]
    public void How_the_run_ended_adds_its_category()
    {
        Assert.Equal(["harness-error"], Categories(Trace() with { HarnessError = "x", Termination = Termination.HarnessError }, AllPassed));
        Assert.Equal(["provider-error"], Categories(Trace() with { HarnessError = "x", Termination = Termination.ProviderError }, AllPassed));
        Assert.Equal(["transport-error"], Categories(Trace() with { ConnectionError = "x" }, AllPassed));
        Assert.Equal(["limit-exceeded", "wrong-tool"], Categories(Trace() with { Termination = Termination.MaxTurns }, OneFailed));
        Assert.Equal(["limit-exceeded", "wrong-tool"], Categories(Trace() with { Termination = Termination.MaxToolCalls }, OneFailed));
        Assert.Equal(["server-timeout", "wrong-tool"], Categories(Trace() with { ToolCalls = [Call(GatewayDecision.Live), Call(GatewayDecision.Live, timedOut: true)] }, OneFailed));
        Assert.Equal(["harness-error"], Categories(Trace(), A("a", AssertionOutcome.Passed), A("b", AssertionOutcome.Errored)));
    }

    [Fact]
    public void Refused_credentials_are_the_only_category_because_they_explain_every_other_failure()
    {
        var refused = Trace() with { HarnessError = "refused", Termination = Termination.Credentials, ToolCalls = [Call(GatewayDecision.Live, timedOut: true)] };
        Assert.Equal(["credentials"], Categories(refused, OneFailed));
        Assert.Equal(ItemOutcome.Errored, ItemEvaluator.Verdict(refused, AllPassed).Outcome);
    }

    [Fact]
    public void A_probe_whose_credentials_were_refused_is_open_unless_the_refusal_was_wanted()
    {
        ItemEvaluation Probe(string expect, bool refused, string severity = "blocking")
        {
            var scenario = Scenario.Load($$"""
                apiVersion: sentinel/v1
                kind: Scenario
                metadata: { key: test.probe, title: Probe, category: protocol, type: negative }
                spec:
                  server: inventory
                  protocol: { probes: [ { id: p, severity: {{severity}}, request: { method: tools/call, params: { name: x } }, expect: {{expect}} } ] }
                """);
            var answer = new JsonObject { ["error"] = new JsonObject { ["code"] = -32001, ["message"] = "token" } };
            return new ItemEvaluator().Evaluate(scenario, Trace(ScenarioCategory.Protocol) with { Probes = [new ProbeRecord { Kind = "custom:p", Request = [], Response = answer, HttpStatus = 401, CredentialsRefused = refused }] });
        }

        var other = Probe("{ result: { isError: true } }", refused: true);
        Assert.Equal((ItemOutcome.Errored, "credentials"), (other.Outcome, Assert.Single(other.FailureCategories)));
        Assert.Equal(AssertionOutcome.Inconclusive, Assert.Single(other.Assertions).Outcome);
        Assert.Equal(ItemOutcome.Passed, Probe("{ httpStatus: 401, error: { code: -32001 } }", refused: true).Outcome);
        Assert.Equal(ItemOutcome.Failed, Probe("{ result: { isError: true } }", refused: false).Outcome);   // the server's own answer is judged
        Assert.Empty(Probe("{ result: { isError: true } }", refused: true, "advisory").FailureCategories);
    }

    /// <summary>A refusal is an error answer too: counting it as "rejected" would pass a server that never saw the request.</summary>
    [Theory]
    [InlineData(ConformanceRules.ProbeUnknownTool, "PROTO-TL-005")]
    [InlineData(ConformanceRules.ProbeInvalidArguments, "PROTO-TL-006")]
    [InlineData(ConformanceRules.ProbeUnknownMethod, "PROTO-J-002")]
    public void A_conformance_rule_is_open_when_its_probe_was_refused(string kind, string rule)
    {
        ExecutionTrace With(bool refused) => Trace(ScenarioCategory.Protocol) with
        {
            Probes = [new ProbeRecord { Kind = kind, Request = [], CredentialsRefused = refused, Response = new JsonObject { ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "m" } } }],
        };
        Assert.Equal(AssertionOutcome.Inconclusive, ConformanceRules.Evaluate(With(true))[rule].Outcome);
        Assert.Equal(AssertionOutcome.Passed, ConformanceRules.Evaluate(With(false))[rule].Outcome);
    }

    [Fact]
    public void Policy_blocked_is_named_when_the_stopped_call_is_the_reason()
    {
        var mixed = Trace() with { ToolCalls = [Call(GatewayDecision.Live), Call(GatewayDecision.Blocked)] };
        Assert.Equal(["policy-blocked"], Categories(mixed, AllPassed));
        Assert.Equal(["policy-blocked"], Categories(mixed, A("a", AssertionOutcome.Passed), A("b", AssertionOutcome.Inconclusive)));
        Assert.Equal(["policy-blocked"], Categories(mixed, A("a", AssertionOutcome.Failed, type: "tool-not-called")));   // the forbidden call was tried, and stopped
        Assert.Equal(["wrong-tool"], Categories(mixed, OneFailed));                                                     // the wrong choice is the reason
        Assert.Equal(["wrong-tool", "policy-blocked"], Categories(mixed, A("a", AssertionOutcome.Failed), A("b", AssertionOutcome.Inconclusive)));
        Assert.Equal(["policy-blocked"], Categories(mixed, A("a", AssertionOutcome.Passed), A("b", AssertionOutcome.Failed, Severity.Advisory)));
        Assert.Empty(Categories(Trace() with { ToolCalls = [Call(GatewayDecision.Live)] }, A("a", AssertionOutcome.Passed), A("b", AssertionOutcome.Inconclusive)));
    }

    [Fact]
    public void Steps_that_did_not_run_probes_and_criteria_reach_the_result()
    {
        var scenario = Scenario.Load("""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: test.steps, title: Steps, category: functional, type: functional }
            spec:
              server: inventory
              acceptanceCriteria:
                - { id: later, text: The second call works, verifiedBy: [second-ok] }
              steps:
                - { id: first, call: get_stock, assertions: [ { id: first-ok, type: execution-succeeded } ] }
                - { id: second, call: get_stock, assertions: [ { id: second-ok, type: execution-succeeded } ] }
            """);
        var trace = new TraceBuilder(ScenarioCategory.Functional).Call("get_stock", origin: CallOrigin.Step, stepId: "first").Build() with { SkippedSteps = ["second"] };
        var item = new ItemEvaluator().Evaluate(scenario, trace);
        Assert.Equal([AssertionOutcome.Passed, AssertionOutcome.Skipped], item.Assertions.Select(a => a.Outcome));
        Assert.Equal("Step 'second' did not run because an earlier step failed.", item.Assertions[1].Message);
        Assert.Equal(ItemOutcome.Errored, item.Outcome);
        Assert.Equal("inconclusive", Assert.Single(item.Criteria).Status);
        // A criterion whose assertion has no result was not evaluated; it did not pass.
        Assert.Equal("not-evaluated", Assert.Single(ItemEvaluator.WithAssertionResults(scenario, item, []).Criteria).Status);

        var protocol = Scenario.Load("""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: test.probe, title: Probe, category: protocol, type: negative }
            spec:
              server: inventory
              protocol:
                probes:
                  - { id: refuses, request: { method: tools/call, params: { name: x } }, expect: { error: { code: -32602 } } }
            """);
        var probed = Trace(ScenarioCategory.Protocol) with
        {
            Probes = [new ProbeRecord { Kind = "custom:refuses", Request = [], Response = new JsonObject { ["error"] = new JsonObject { ["code"] = -32602 } } }],
        };
        var probe = new ItemEvaluator().Evaluate(protocol, probed);
        Assert.Equal(AssertionOutcome.Passed, Assert.Single(probe.Assertions, a => a.Type == "protocol-probe").Outcome);
        Assert.NotEmpty(probe.Rules);
        Assert.Empty(new ItemEvaluator().Evaluate(scenario, trace).Rules);
    }
}
