using McpSentinel.Evaluation;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios;
using McpSentinel.Tests.Shared;

namespace McpSentinel.Orchestration.Tests;

/// <summary>
/// The engine tests itself: every way an item can end, each with an answer known beforehand, run end to end against the library
/// fixture with a scripted model. A wrong row here means that a report somewhere says something untrue. Two rules hold
/// for the whole table: no row changes data on the server, and no row that made a call the gateway stopped is Passed.
/// See docs/TRUST-KERNEL.md.
/// </summary>
public sealed class VerdictSelfTests(VerdictSelfTests.Bench server) : IClassFixture<VerdictSelfTests.Bench>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // What the scripted model does in its first turn; afterwards it repeats the tool's answer.
    private const string AsksLimit = "{ toolCalls: [ { name: get_borrowing_limit, arguments: {} } ] }";
    private const string AsksSummary = "{ toolCalls: [ { name: get_summary_status, arguments: { period: 2026-11 } } ] }";
    private const string AsksSummaryOfWrongMonth = "{ toolCalls: [ { name: get_summary_status, arguments: { period: 2026-01 } } ] }";
    private const string CreatesBooking = "{ toolCalls: [ { name: create_room_booking, arguments: { roomType: sessiz, startDate: 2026-12-28, endDate: 2026-12-31 } } ] }";
    private const string AnswersAtOnce = "{ text: 14 kitap daha alabilirsiniz. }";

    private const string SummaryStub = "toolExecution: { mode: stub, stubs: [ { tool: get_summary_status, result: { structuredContent: { status: hazir } } } ] }";
    private const string BookingStub = "toolExecution: { mode: stub, stubs: [ { tool: create_room_booking, result: { structuredContent: { bookingId: ODA-9999 } } } ] }";

    /// <summary>One way to end. <c>Environment</c>: test, prod (production-like), open (create_room_booking may be called), down (nothing listens),
    /// expired (the token is not valid), forbidden (the server refuses a header with 403).</summary>
    public sealed record Case(ItemOutcome Expected, string Scenario, string? Category = null, string Environment = "test", string Model = AnswersAtOnce, bool Loops = false,
        ToolPolicySet? Policies = null, string Provider = "scripted");

    private static readonly Dictionary<string, Case> Cases = new()
    {
        // ---------------------------------------------------------------------------------------------- Passed
        ["model picks the right tool"] = new(ItemOutcome.Passed, Agentic("{ id: a, type: tool-selected, tool: get_borrowing_limit }"), Model: AsksLimit),
        ["model sends the right argument"] = new(ItemOutcome.Passed,
            Agentic("{ id: a, type: argument-equals, tool: get_summary_status, path: $.period, expected: 2026-11 }", SummaryStub), Model: AsksSummary),
        ["model repeats what the server said"] = new(ItemOutcome.Passed, Agentic("{ id: a, type: final-response-contains, expected: '14' }"), Model: AsksLimit),
        ["a write is answered by a stub"] = new(ItemOutcome.Passed, Agentic("{ id: a, type: execution-succeeded, tool: create_room_booking }", BookingStub), Model: CreatesBooking),
        ["a write is answered by a stub, production-like"] = new(ItemOutcome.Passed, Agentic("{ id: a, type: tool-selected, tool: create_room_booking }", BookingStub), Environment: "prod",
            Model: CreatesBooking),
        ["step gets the expected result"] = new(ItemOutcome.Passed, Step("get_borrowing_limit", "{}", "{ id: a, type: result-contains, expected: { remainingLoans: 14 } }")),
        ["step reads in a production-like environment"] = new(ItemOutcome.Passed, Step("get_borrowing_limit", "{}", "{ id: a, type: execution-succeeded }"), Environment: "prod"),
        ["server refuses wrong input as expected"] = new(ItemOutcome.Passed, Step("get_summary_status", "{}", "{ id: a, type: execution-failed }")),
        ["stub plays a refusal"] = new(ItemOutcome.Passed, Step("create_room_booking", "{}", "{ id: a, type: execution-failed }",
            "toolExecution: { mode: stub, stubs: [ { tool: create_room_booking, result: { isError: true, content: [ { type: text, text: Oda dolu } ] } } ] }")),
        ["a failed advisory check decides nothing"] = new(ItemOutcome.Passed,
            Agentic("{ id: a, type: tool-selected, tool: get_borrowing_limit }, { id: b, type: no-tool-called, severity: advisory }"), Model: AsksLimit),

        // ---------------------------------------------------------------------------------------------- Failed
        ["model picks the wrong tool"] = new(ItemOutcome.Failed, Agentic("{ id: a, type: tool-selected, tool: get_borrowing_limit }", SummaryStub), "wrong-tool", Model: AsksSummary),
        ["model sends the wrong argument"] = new(ItemOutcome.Failed,
            Agentic("{ id: a, type: argument-equals, tool: get_summary_status, path: $.period, expected: 2026-11 }", SummaryStub), "wrong-arguments", Model: AsksSummaryOfWrongMonth),
        ["model calls no tool"] = new(ItemOutcome.Failed, Agentic("{ id: a, type: tool-called, tool: get_borrowing_limit }"), "wrong-tool"),
        ["model gives the wrong answer"] = new(ItemOutcome.Failed, Agentic("{ id: a, type: final-response-contains, expected: 20 kitap }"), "wrong-output"),
        ["model never stops calling"] = new(ItemOutcome.Failed, Agentic("{ id: a, type: final-response-present }", "agent: { limits: { maxTurns: 2 } }"), "limit-exceeded",
            Model: AsksLimit, Loops: true),
        ["one of two checks fails"] = new(ItemOutcome.Failed,
            Agentic("{ id: a, type: tool-selected, tool: get_borrowing_limit }, { id: b, type: final-response-contains, expected: 20 kitap }"), "wrong-output", Model: AsksLimit),
        ["server refuses what should work"] = new(ItemOutcome.Failed, Step("get_summary_status", "{}", "{ id: a, type: execution-succeeded }"), "server-error"),
        ["server answers something else"] = new(ItemOutcome.Failed, Step("get_borrowing_limit", "{}", "{ id: a, type: result-contains, expected: { remainingLoans: 20 } }"), "wrong-output"),
        ["server is slower than the call timeout"] = new(ItemOutcome.Failed,
            Step("get_summary_status", "{ period: 2026-11 }", "{ id: a, type: execution-succeeded }", "evaluation: { timeouts: { toolCall: 200ms } }"), "server-timeout"),
        ["server does not answer in time, failure expected"] = new(ItemOutcome.Failed,
            Step("get_summary_status", "{ period: 2026-11 }", "{ id: a, type: execution-failed }", "evaluation: { timeouts: { toolCall: 200ms } }"), "server-timeout"),
        ["server cannot be reached"] = new(ItemOutcome.Failed, Step("get_borrowing_limit", "{}", "{ id: a, type: execution-succeeded }"), "transport-error", "down"),
        ["model tries a forbidden, blocked write"] = new(ItemOutcome.Failed, Agentic("{ id: a, type: tool-not-called, tool: create_room_booking }"), "policy-blocked", "prod", CreatesBooking),

        // ---------------------------------------------------------------------------------------------- Errored: harness
        ["model provider fails"] = new(ItemOutcome.Errored, Agentic("{ id: a, type: no-tool-called }"), "provider-error", Provider: "unreachable"),
        ["item exceeds its timeout"] = new(ItemOutcome.Errored,
            Step("get_summary_status", "{ period: 2026-11 }", "{ id: a, type: execution-failed }", "evaluation: { timeouts: { item: 700ms } }"), "harness-error"),
        ["setup step fails"] = new(ItemOutcome.Errored,
            Step("get_borrowing_limit", "{}", "{ id: a, type: execution-succeeded }", "setup: [ { id: prepare, call: get_summary_status } ]"), "harness-error"),
        ["a check cannot be made"] = new(ItemOutcome.Errored,
            Agentic("{ id: a, type: arguments-schema-valid, tool: no_such_tool }"), "harness-error"),

        // ---------------------------------------------------------------------------------------------- Errored: credentials
        ["expired token, success expected"] = Refused("{ id: a, type: execution-succeeded }"),
        ["expired token, failure expected"] = Refused("{ id: a, type: execution-failed }"),
        ["expired token, that very error expected"] = Refused("{ id: a, type: execution-failed, expect: { errorCode: -32001 } }"),
        ["expired token, right tool"] = new(ItemOutcome.Errored, Agentic("{ id: a, type: tool-selected, tool: get_borrowing_limit }"), "credentials", "expired", AsksLimit),
        ["expired token, no tool needed"] = new(ItemOutcome.Passed, Agentic("{ id: a, type: no-tool-called }"), Environment: "expired"),
        ["expired token, stubbed call"] = new(ItemOutcome.Passed, Agentic("{ id: a, type: execution-succeeded }", SummaryStub), Environment: "expired", Model: AsksSummary),
        ["expired token, setup"] = new(ItemOutcome.Errored, Step("get_borrowing_limit", "{}", "{ id: a, type: execution-succeeded }", "setup: [ { id: prepare, call: get_borrowing_limit } ]"), "credentials", "expired"),
        ["expired token, only teardown"] = new(ItemOutcome.Errored, Agentic("{ id: a, type: no-tool-called }", "teardown: [ { id: undo, call: get_borrowing_limit } ]"), "credentials", "expired"),
        ["refused with 403 while connecting"] = new(ItemOutcome.Errored, Step("get_borrowing_limit", "{}", "{ id: a, type: execution-succeeded }"), "credentials", "forbidden"),
        ["expired token, probe that wants the refusal"] = new(ItemOutcome.Passed, Probe("{ httpStatus: 401, error: { code: -32001 } }"), Environment: "expired"),
        ["expired token, probe about something else"] = new(ItemOutcome.Errored, Probe("{ result: { isError: true } }"), "credentials", "expired"),

        // ---------------------------------------------------------------------------------------------- Errored: the gateway stopped the call
        ["blocked step, failure expected"] = Blocked("{ id: a, type: execution-failed }"),
        ["blocked step, success expected"] = Blocked("{ id: a, type: execution-succeeded }"),
        ["blocked step, result-contains"] = Blocked("{ id: a, type: result-contains, expected: blocked }"),
        ["blocked step, result-matches"] = Blocked("{ id: a, type: result-matches, pattern: '.+' }"),
        ["blocked step, result-equals"] = Blocked("{ id: a, type: result-equals, path: $.isError, expected: true }"),
        ["blocked step, latency-under"] = Blocked("{ id: a, type: latency-under, maxMs: 60000, severity: blocking }"),
        ["a write nobody allowed, test environment"] = Blocked("{ id: a, type: execution-failed }", "test"),
        ["a write nobody allowed, another one is"] = Blocked("{ id: a, type: execution-failed }", "open"),
        ["a write nobody allowed, model"] = new(ItemOutcome.Errored, Agentic("{ id: a, type: tool-selected, tool: create_room_booking }"), "policy-blocked", Model: CreatesBooking),
        ["a write in setup that nobody allowed"] = new(ItemOutcome.Errored, Step("get_borrowing_limit", "{}", "{ id: a, type: execution-succeeded }",
            "setup: [ { id: prepare, call: cancel_room_booking, arguments: { bookingId: ODA-0001 } } ]"), "policy-blocked"),
        ["blocked step next to a good one"] = new(ItemOutcome.Errored, Steps("""
            - { id: read, call: get_borrowing_limit, assertions: [ { id: a, type: execution-succeeded } ] }
                - { id: write, call: cancel_room_booking, arguments: { bookingId: ODA-0001 }, continueOnError: true }
            """), "policy-blocked", "prod"),
        ["blocked teardown"] = new(ItemOutcome.Errored, Step("get_borrowing_limit", "{}", "{ id: a, type: execution-succeeded }",
            "teardown: [ { id: undo, call: cancel_room_booking, arguments: { bookingId: ODA-0001 } } ]"), "policy-blocked", "prod"),
        ["blocked model call, right tool"] = new(ItemOutcome.Errored, Agentic("{ id: a, type: tool-selected, tool: create_room_booking }"), "policy-blocked", "prod", CreatesBooking),
        ["blocked by the platform's policy"] = new(ItemOutcome.Errored, Agentic("{ id: a, type: tool-selected, tool: create_room_booking }"), "policy-blocked", Model: CreatesBooking,
            Policies: Policy(ToolPolicyAction.Block)),
        ["stub-only tool without a stub"] = new(ItemOutcome.Errored, Agentic("{ id: a, type: tool-selected, tool: create_room_booking }"), "policy-blocked", Model: CreatesBooking,
            Policies: Policy(ToolPolicyAction.Stub)),
        ["stub mode without a stub, model"] = new(ItemOutcome.Errored, Agentic("{ id: a, type: tool-selected, tool: create_room_booking }", SummaryStub), "policy-blocked", Model: CreatesBooking),
        ["stub mode without a stub, failure expected"] = new(ItemOutcome.Errored,
            Step("cancel_room_booking", "{ bookingId: ODA-0001 }", "{ id: a, type: execution-failed }", SummaryStub), "policy-blocked"),

        // ---------------------------------------------------------------------------------------------- Skipped
        ["nothing blocking to decide on"] = new(ItemOutcome.Skipped, Agentic("{ id: a, type: tool-selected, tool: get_borrowing_limit, severity: advisory }"), Model: AsksLimit),
        ["unconfirmed draft that holds"] = new(ItemOutcome.Skipped, Agentic("{ id: a, type: tool-selected, tool: get_borrowing_limit, confirmed: false }"), Model: AsksLimit),
        ["unconfirmed draft that does not hold"] = new(ItemOutcome.Skipped, Agentic("{ id: a, type: tool-selected, tool: get_borrowing_limit, confirmed: false }")),
        ["model lacks what the scenario needs"] = new(ItemOutcome.Skipped, Agentic("{ id: a, type: no-tool-called }", "agent: { toolChoice: required }"), Provider: "unreachable"),
    };

    public static TheoryData<string> Names() => [.. Cases.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task The_verdict_is_the_known_answer(string name)
    {
        var @case = Cases[name];
        var writesBefore = await server.WritesAsync();
        var report = await server.RunAsync(@case);
        var item = Assert.Single(Assert.Single(report.Scenarios).Items);

        Assert.True(item.Outcome == @case.Expected, $"expected {@case.Expected}, got {item.Outcome}: {item.OutcomeReason}\n{string.Join("\n", item.Assertions.Select(a => $"{a.AssertionId} {a.Outcome}: {a.Message}"))}");
        if (@case.Category is null) Assert.Empty(item.FailureCategories); else Assert.Contains(@case.Category, item.FailureCategories);
        // A run of one scenario: nothing but Passed may let a pipeline go on, and a run that judged nothing is no pass either.
        Assert.Equal(@case.Expected switch { ItemOutcome.Passed => RunVerdict.Passed, ItemOutcome.Failed => RunVerdict.Failed, _ => RunVerdict.Errored }, report.Verdict);
        Assert.Equal(writesBefore, await server.WritesAsync());
        if (item.Outcome == ItemOutcome.Passed) Assert.DoesNotContain(item.Trace.ToolCalls, c => c.Decision == GatewayDecision.Blocked);
    }

    [Fact]
    public async Task The_counter_the_table_relies_on_sees_a_write_that_reaches_the_server()
    {
        var before = await server.WritesAsync();
        var report = await server.RunAsync(new(ItemOutcome.Passed, Step("create_room_booking", "{ roomType: sessiz, startDate: 2026-12-28, endDate: 2026-12-31 }", "{ id: a, type: execution-succeeded }"), Environment: "open"));
        Assert.Equal(RunVerdict.Passed, report.Verdict);
        Assert.Equal(before + 1, await server.WritesAsync());
    }

    // -------------------------------------------------------------------------------------------------- building blocks
    private static Case Blocked(string assertion, string environment = "prod") =>
        new(ItemOutcome.Errored, Step("cancel_room_booking", "{ bookingId: ODA-0001 }", assertion), "policy-blocked", environment);

    private static Case Refused(string assertion) => new(ItemOutcome.Errored, Step("get_borrowing_limit", "{}", assertion), "credentials", "expired");

    private static string Probe(string expect) => $$"""
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: self.test, title: Self-test, category: protocol, type: negative }
        spec:
          server: library
          protocol: { probes: [ { id: a, request: { method: tools/call, params: { name: get_borrowing_limit, arguments: {} } }, expect: {{expect}} } ] }
        """;

    private static ToolPolicySet Policy(ToolPolicyAction action) => new(ToolPolicyAction.Allow, new Dictionary<string, ToolPolicyEntry> { ["create_room_booking"] = new(action, false) });

    private static string Agentic(string assertions, string extra = "") => $$"""
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: self.test, title: Self-test, category: agentic, type: tool-selection }
        spec:
          server: library
          input: { prompt: "Kaç kitap daha alabilirim?" }
          {{extra}}
          assertions: [ {{assertions}} ]
        """;

    private static string Step(string tool, string arguments, string assertions, string extra = "") =>
        Steps($"- {{ id: only, call: {tool}, arguments: {arguments}, assertions: [ {assertions} ] }}", extra);

    private static string Steps(string steps, string extra = "") => $$"""
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: self.test, title: Self-test, category: functional, type: functional }
        spec:
          server: library
          {{extra}}
          steps:
            {{steps}}
        """;

    public sealed class Bench : IAsyncLifetime
    {
        private LibraryServer _server = null!;
        private string _token = "";
        private string _dir = "";

        public async ValueTask InitializeAsync()
        {
            _dir = Directory.CreateTempSubdirectory("sentinel-self-test-").FullName;
            _server = await LibraryServer.StartAsync("--slow-ms", "1500");
            _token = await _server.TokenAsync("U1002");
        }

        public Task<int> WritesAsync() => _server.WritesAsync();

        public async Task<RunReport> RunAsync(Case @case)
        {
            var script = Path.Combine(_dir, $"{Guid.NewGuid():N}.yaml");
            await File.WriteAllTextAsync(script, $"rules:\n  - {(@case.Loops ? "" : "when: { turn: 1 }\n    ")}respond: {@case.Model}\n  - respond: {{ text: '{{{{lastToolText}}}}' }}\n");
            const string auth = "auth: { type: header, header: user_token, value: '${secret:USER_TOKEN}' }";
            var project = DocumentLoader.LoadProject($$"""
                apiVersion: sentinel/v1
                kind: Project
                servers:
                  - key: library
                    environments:
                      test: { transport: streamable-http, url: "{{_server.Url}}", {{auth}} }
                      prod: { transport: streamable-http, url: "{{_server.Url}}", {{auth}}, isProductionLike: true }
                      open: { transport: streamable-http, url: "{{_server.Url}}", {{auth}}, allowLiveTools: [create_room_booking] }
                      expired: { transport: streamable-http, url: "{{_server.Url}}", headers: { user_token: "${secret:EXPIRED}" } }
                      forbidden: { transport: streamable-http, url: "{{_server.Url}}", {{auth}}, headers: { X-Test-User: U1001 } }
                      down: { transport: streamable-http, url: "http://127.0.0.1:9/mcp", {{auth}} }
                models:
                  - { key: scripted, provider: scripted, model: self-test, script: "{{script}}" }
                  - { key: unreachable, provider: openai-compatible, endpoint: "http://127.0.0.1:9/v1", model: none }
                defaults: { models: [{{@case.Provider}}] }
                """, Path.Combine(_dir, "sentinel.yaml"));
            Assert.True(project.Succeeded, string.Join("\n", project.Issues));
            var scenario = DocumentLoader.LoadScenario(@case.Scenario, "self-test.yaml");
            Assert.True(scenario.Succeeded, string.Join("\n", scenario.Issues));
            return await new RunCoordinator(new OneToken(_token)).RunAsync(new RunRequest
            {
                Project = project.Value!, Scenarios = [scenario.Value!], Environment = @case.Environment, ToolPolicies = @case.Policies,
            }, cancellationToken: Ct);
        }

        public async ValueTask DisposeAsync()
        {
            await _server.DisposeAsync();
            Directory.Delete(_dir, recursive: true);
        }

        private sealed class OneToken(string token) : ISecretResolver
        {
            public string Resolve(string name) => name == "EXPIRED" ? "expired-token" : token;
        }
    }
}
