using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Protocol;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Orchestration.Tests;

/// <summary>Every decision of the tool gateway, on a session that only remembers what reached it (docs/TRUST-KERNEL.md).</summary>
public sealed class ToolGatewayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly IReadOnlyList<ToolDefinition> Catalog =
    [
        Tool("read", """{"readOnlyHint":true}"""), Tool("write", """{"readOnlyHint":false}"""), Tool("silent", null), Tool("odd", """{"readOnlyHint":"true"}"""),
    ];

    private static ToolDefinition Tool(string name, string? annotations) => ToolDefinition.FromRaw(new JsonObject
    {
        ["name"] = name, ["inputSchema"] = JsonNode.Parse("""{"type":"object","properties":{"n":{"type":"integer"}}}"""),
        ["annotations"] = annotations is null ? null : JsonNode.Parse(annotations),
    });

    private static ScenarioSpec Spec(string toolExecution = "{ mode: live }")
    {
        var r = DocumentLoader.LoadScenario($$"""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: gateway.test, title: Gateway, category: functional, type: functional }
            spec:
              server: any
              toolExecution: {{toolExecution}}
              steps: [ { id: only, call: read } ]
            """, "gateway.yaml");
        Assert.True(r.Succeeded, string.Join("\n", r.Issues));
        return r.Value!.Document.Spec;
    }

    private const string Stub = "stubs: [ { tool: write, when: { arguments: { n: { equals: 1 } } }, result: { isError: true, structuredContent: { from: stub }, content: [ { type: text, text: stub } ] } } ]";

    private static async Task<(ToolCallRecord Call, FakeSession Session)> CallAsync(string tool, ScenarioSpec? spec = null, bool productionLike = false, ToolPolicySet? policies = null,
        CallOrigin origin = CallOrigin.Model, string arguments = """{"n":1}""", IReadOnlyDictionary<string, ToolCallOutcome>? replay = null, ToolCallResult? answer = null,
        string[]? allowed = null)
    {
        var session = new FakeSession { Answer = answer ?? Text("live") };
        var environment = new ServerEnvironmentConfig { Transport = "streamable-http", IsProductionLike = productionLike, AllowLiveTools = allowed ?? [] };
        var gateway = new ToolGateway(session, spec ?? Spec(), environment, Catalog, TimeSpan.FromSeconds(7), replay, policies);
        var call = await gateway.ExecuteAsync(tool, JsonNode.Parse(arguments)!.AsObject(), origin, "step-id", () => 42, Ct);
        Assert.Same(call, Assert.Single(gateway.Calls));
        Assert.Equal((42, tool, origin, "step-id"), (call.Sequence, call.ToolName, call.Origin, call.StepId));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(arguments), call.Arguments));
        // What the record says and what the server saw are the same thing.
        Assert.Equal(call.Decision == GatewayDecision.Live ? 1 : 0, session.Received.Count);
        return (call, session);
    }

    private static ToolCallResult Text(string text) => new()
    {
        Result = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) }, Latency = TimeSpan.FromMilliseconds(5),
    };

    private static ToolPolicySet Policy(ToolPolicyAction byDefault, ToolPolicyAction? write = null, bool blockInvalid = false) =>
        new(byDefault, write is { } a ? new Dictionary<string, ToolPolicyEntry> { ["write"] = new(a, blockInvalid) } : []);

    private const string NotReadOnly = "not annotated read-only, and not in this environment's allowLiveTools";
    private const string NotInProduction = "not annotated read-only, in a production-like environment";
    private const string NoSuchTool = "the server has no such tool";

    [Theory]
    [InlineData("read", "test", null)]
    [InlineData("write", "test", NotReadOnly)]
    [InlineData("silent", "test", NotReadOnly)]                // no annotations: treated as a tool that writes
    [InlineData("odd", "test", NotReadOnly)]                   // "true" is not true
    [InlineData("missing", "test", NoSuchTool)]
    [InlineData("read", "allowed", null)]
    [InlineData("write", "allowed", null)]
    [InlineData("silent", "allowed", NotReadOnly)]             // one name allows one tool
    [InlineData("missing", "allowed", null)]
    [InlineData("read", "production", null)]
    [InlineData("write", "production", NotInProduction)]       // whatever allowLiveTools says
    [InlineData("silent", "production", NotInProduction)]
    [InlineData("missing", "production", NoSuchTool)]
    public async Task Without_a_policy_only_read_only_and_allowed_tools_reach_the_server(string tool, string environment, string? refusal)
    {
        string[] allowed = environment == "test" ? [] : ["write", "missing"];
        foreach (var origin in new[] { CallOrigin.Model, CallOrigin.Setup, CallOrigin.Step, CallOrigin.Teardown })
        {
            var (call, _) = await CallAsync(tool, productionLike: environment == "production", origin: origin, allowed: allowed);
            Assert.Equal(refusal is null ? GatewayDecision.Live : GatewayDecision.Blocked, call.Decision);
            Assert.Equal(refusal is null ? "live" : $"{ToolGateway.BlockedMessage} ({refusal})", call.Outcome.JoinedText);
            Assert.Equal(refusal is not null, call.Outcome.IsError);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stub_or_a_recording_answers_for_a_tool_that_may_not_be_called(bool productionLike)
    {
        AssertStub((await CallAsync("write", Spec($$"""{ mode: stub, {{Stub}} }"""), productionLike)).Call);
        var recorded = new Dictionary<string, ToolCallOutcome> { [ItemPlan.ReplayKey("write", new JsonObject { ["n"] = 1 })] = new() { Text = ["recorded"] } };
        Assert.Equal(GatewayDecision.Replayed, (await CallAsync("write", Spec("{ mode: replay, replayFrom: reference.json }"), productionLike, replay: recorded)).Call.Decision);
        // Every way around the stub ends at the same rule.
        Assert.Equal(GatewayDecision.Blocked, (await CallAsync("write", Spec($$"""{ mode: stub, onUnmatched: live, {{Stub}} }"""), productionLike, arguments: """{"n":2}""")).Call.Decision);
        Assert.Equal(GatewayDecision.Blocked, (await CallAsync("write", Spec("{ mode: replay, replayFrom: reference.json, onUnmatched: live }"), productionLike, replay: recorded, arguments: """{"n":2}""")).Call.Decision);
        Assert.Equal(GatewayDecision.Blocked, (await CallAsync("write", Spec($$"""{ mode: stub, {{Stub}} }"""), productionLike, origin: CallOrigin.Setup)).Call.Decision);
    }

    [Fact]
    public async Task A_policy_replaces_the_local_rule()
    {
        Assert.Equal(GatewayDecision.Live, (await CallAsync("write", productionLike: true, policies: Policy(ToolPolicyAction.Block, ToolPolicyAction.Allow))).Call.Decision);
        Assert.Equal(GatewayDecision.Live, (await CallAsync("write", policies: Policy(ToolPolicyAction.Allow))).Call.Decision);

        var blocked = (await CallAsync("write", policies: Policy(ToolPolicyAction.Allow, ToolPolicyAction.Block))).Call;
        Assert.Equal((GatewayDecision.Blocked, $"{ToolGateway.BlockedMessage} (policy: blocked)"), (blocked.Decision, blocked.Outcome.JoinedText));
        var unclassified = (await CallAsync("read", policies: Policy(ToolPolicyAction.Block))).Call;
        Assert.Equal((GatewayDecision.Blocked, $"{ToolGateway.BlockedMessage} (policy: unclassified tool, the environment's default is block)"), (unclassified.Decision, unclassified.Outcome.JoinedText));
    }

    [Fact]
    public async Task Wrong_arguments_are_stopped_only_when_a_model_sends_them_and_the_policy_says_so()
    {
        const string wrong = """{"n":"one"}""";
        var guard = Policy(ToolPolicyAction.Block, ToolPolicyAction.Allow, blockInvalid: true);
        var stopped = (await CallAsync("write", policies: guard, arguments: wrong)).Call;
        Assert.Equal(GatewayDecision.Blocked, stopped.Decision);
        Assert.StartsWith($"{ToolGateway.BlockedMessage} (policy: arguments do not match the tool's input schema: /n ", stopped.Outcome.JoinedText, StringComparison.Ordinal);
        Assert.Equal(GatewayDecision.Live, (await CallAsync("write", policies: guard)).Call.Decision);
        Assert.Equal(GatewayDecision.Live, (await CallAsync("write", policies: guard, arguments: wrong, origin: CallOrigin.Step)).Call.Decision);
        Assert.Equal(GatewayDecision.Live, (await CallAsync("write", policies: Policy(ToolPolicyAction.Allow), arguments: wrong)).Call.Decision);
    }

    [Theory]
    [InlineData(CallOrigin.Model)]
    [InlineData(CallOrigin.Setup)]
    [InlineData(CallOrigin.Teardown)]
    public async Task A_stub_only_tool_gets_its_stub_or_nothing(CallOrigin origin)
    {
        var policy = Policy(ToolPolicyAction.Allow, ToolPolicyAction.Stub);
        // The policy wins over the scenario's mode: live here still means the stub.
        var spec = Spec($$"""{ mode: live, {{Stub}} }""");
        AssertStub((await CallAsync("write", spec, policies: policy, origin: origin)).Call);
        var unmatched = (await CallAsync("write", spec, policies: policy, origin: origin, arguments: """{"n":2}""")).Call;
        Assert.Equal(GatewayDecision.Blocked, unmatched.Decision);
        Assert.True(unmatched.Outcome.IsError);
        Assert.Contains("the scenario has no stub for this call", unmatched.Outcome.JoinedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stub_mode_answers_from_the_stub_and_stops_what_no_stub_matches()
    {
        var spec = Spec($$"""{ mode: stub, {{Stub}} }""");
        AssertStub((await CallAsync("write", spec)).Call);
        AssertStub((await CallAsync("write", spec, origin: CallOrigin.Step)).Call);
        foreach (var (tool, arguments) in new[] { ("write", """{"n":2}"""), ("read", """{"n":1}""") })
        {
            var (call, _) = await CallAsync(tool, spec, arguments: arguments);
            Assert.Equal(GatewayDecision.Blocked, call.Decision);
            Assert.True(call.Outcome.IsError);
            Assert.Equal($"No stub matches this call to '{tool}' (stub mode).", call.Outcome.JoinedText);
        }

        Assert.Equal(GatewayDecision.Live, (await CallAsync("read", Spec($$"""{ mode: stub, onUnmatched: live, {{Stub}} }"""))).Call.Decision);
        // Setup and teardown prepare the real server: stub mode is not for them.
        Assert.Equal(GatewayDecision.Live, (await CallAsync("write", spec, origin: CallOrigin.Setup, allowed: ["write"])).Call.Decision);
        Assert.Equal(GatewayDecision.Live, (await CallAsync("write", spec, origin: CallOrigin.Teardown, allowed: ["write"])).Call.Decision);
    }

    private static void AssertStub(ToolCallRecord call)
    {
        Assert.Equal(GatewayDecision.Stubbed, call.Decision);
        Assert.True(call.Outcome.IsError);   // as the stub says
        Assert.Equal("stub", call.Outcome.JoinedText);
        Assert.Equal("""{"from":"stub"}""", call.Outcome.StructuredContent!.ToJsonString());
    }

    [Fact]
    public async Task Replay_mode_answers_from_the_recording_and_stops_what_was_not_recorded()
    {
        var recorded = new Dictionary<string, ToolCallOutcome>
        {
            [ItemPlan.ReplayKey("read", new JsonObject { ["n"] = 1 })] = new() { Text = ["recorded"], Latency = TimeSpan.FromSeconds(3) },
        };
        var spec = Spec("{ mode: replay, replayFrom: reference.json }");
        foreach (var origin in new[] { CallOrigin.Model, CallOrigin.Step })
        {
            var hit = (await CallAsync("read", spec, replay: recorded, origin: origin)).Call;
            Assert.Equal((GatewayDecision.Replayed, "recorded", TimeSpan.Zero), (hit.Decision, hit.Outcome.JoinedText, hit.Outcome.Latency));
            var miss = (await CallAsync("read", spec, replay: recorded, origin: origin, arguments: """{"n":2}""")).Call;
            Assert.Equal((GatewayDecision.Blocked, true, "No recorded result for this call to 'read' (replay mode)."), (miss.Decision, miss.Outcome.IsError, miss.Outcome.JoinedText));
        }

        Assert.Equal(GatewayDecision.Blocked, (await CallAsync("read", spec, replay: null)).Call.Decision);
        Assert.Equal(GatewayDecision.Live, (await CallAsync("read", spec, replay: recorded, origin: CallOrigin.Setup)).Call.Decision);
        Assert.Equal(GatewayDecision.Live, (await CallAsync("read", Spec("{ mode: replay, replayFrom: reference.json, onUnmatched: live }"), replay: recorded, arguments: """{"n":2}""")).Call.Decision);
    }

    [Fact]
    public async Task The_servers_answer_is_recorded_as_it_was()
    {
        var ok = (await CallAsync("read", answer: new ToolCallResult
        {
            Latency = TimeSpan.FromMilliseconds(12),
            Result = JsonNode.Parse("""{"content":[{"type":"text","text":"a"},{"type":"image","data":"x"},{"type":"text"}],"structuredContent":{"n":1},"isError":false}""")!.AsObject(),
        })).Call.Outcome;
        Assert.True(ok.Succeeded);
        Assert.Equal(["a", "[image content]", ""], ok.Text);
        Assert.Equal((1, TimeSpan.FromMilliseconds(12)), (ok.StructuredContent!["n"]!.GetValue<int>(), ok.Latency));

        var refused = (await CallAsync("read", answer: new ToolCallResult { Result = new JsonObject { ["isError"] = true } })).Call.Outcome;
        Assert.Equal((true, false), (refused.IsError, refused.Succeeded));
        Assert.Empty(refused.Text);

        var error = (await CallAsync("read", answer: new ToolCallResult { ErrorCode = -32602, ErrorMessage = "bad", Latency = TimeSpan.FromMilliseconds(3) })).Call.Outcome;
        Assert.Equal((-32602, "bad", false, TimeSpan.FromMilliseconds(3)), (error.ProtocolErrorCode, error.ProtocolErrorMessage, error.Succeeded, error.Latency));

        var nothing = (await CallAsync("read", answer: new ToolCallResult())).Call.Outcome;
        Assert.Equal((-32603, "no result", false), (nothing.ProtocolErrorCode, nothing.ProtocolErrorMessage, nothing.Succeeded));

        var late = (await CallAsync("read", answer: new ToolCallResult { TimedOut = true, Latency = TimeSpan.FromSeconds(7) })).Call.Outcome;
        Assert.Equal((true, false, TimeSpan.FromSeconds(7), (int?)null), (late.TimedOut, late.Succeeded, late.Latency, late.ProtocolErrorCode));
    }

    [Fact]
    public async Task A_refusal_of_the_credentials_is_recorded_and_ends_the_item()
    {
        var session = new FakeSession { Answer = new ToolCallResult { ErrorCode = -32001, ErrorMessage = "token", CredentialsRefused = "HTTP 401, error -32001: token" } };
        var gateway = new ToolGateway(session, Spec(), new ServerEnvironmentConfig { Transport = "streamable-http" }, Catalog, TimeSpan.FromSeconds(7));
        var refused = await Assert.ThrowsAsync<CredentialsRefusedException>(() => gateway.ExecuteAsync("read", [], CallOrigin.Model, null, () => 1, Ct));
        Assert.Equal("The server refused the credentials at tools/call 'read' (HTTP 401, error -32001: token). The token is not valid or has expired.", refused.Message);
        Assert.Equal((GatewayDecision.Live, -32001), (Assert.Single(gateway.Calls).Decision, gateway.Calls[0].Outcome.ProtocolErrorCode));
    }

    private sealed class FakeSession : IMcpSession
    {
        public List<(string Tool, string Arguments)> Received { get; } = [];

        public required ToolCallResult Answer { get; init; }

        public ServerHandshake Server { get; } = new("legacy", "2025-11-25", "fake", "1", "streamable-http");

        public IReadOnlyList<ProtocolRecord> Recording => [];

        public IReadOnlyList<string> Stderr => [];

        public Task<ToolCallResult> CallToolAsync(string name, JsonObject arguments, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Assert.Equal(TimeSpan.FromSeconds(7), timeout);
            Received.Add((name, arguments.ToJsonString()));
            return Task.FromResult(Answer);
        }

        public Task<DiscoveryResult> DiscoverToolsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ProbeResult> ProbeAsync(string kind, string method, JsonObject parameters, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ProbeResult?> RawHttpProbeAsync(string kind, string body, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
