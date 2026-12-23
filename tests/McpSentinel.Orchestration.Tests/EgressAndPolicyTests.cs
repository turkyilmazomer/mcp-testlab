using System.Net;
using McpSentinel.Evaluation;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Orchestration;
using McpSentinel.Scenarios;
using McpSentinel.Tests.Shared;

namespace McpSentinel.Orchestration.Tests;

/// <summary>Central-mode egress policy (SECURITY §8.2) and platform tool policies in the gateway (SECURITY §11).</summary>
public sealed class EgressAndPolicyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly EgressRule Loopback = new(EgressPurpose.Mcp, null, IPNetwork.Parse("127.0.0.1/32"), null, AllowHttp: true);

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.10.0.1")]
    [InlineData("169.254.169.254")]   // cloud metadata
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]  // IPv4-mapped: must not slip past the IPv4 ranges
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("fe80::1")]
    [InlineData("fd00:ec2::254")]
    [InlineData("255.255.255.255")]
    [InlineData("::ffff:255.255.255.255")]
    public void Denied_ranges_are_refused_without_an_explicit_network_rule(string address)
    {
        var policy = new EgressPolicy([new EgressRule(EgressPurpose.Mcp, "mcp.example.com", null, null, false)]);
        Assert.True(policy.IsDenied(IPAddress.Parse(address)));
        var (chosen, denied) = policy.Choose(EgressPurpose.Mcp, [IPAddress.Parse(address)], 443);
        Assert.Null(chosen);
        Assert.Contains("denied range", denied, StringComparison.Ordinal);
    }

    [Fact]
    public void A_broad_network_rule_does_not_open_a_denied_range_inside_it_and_a_rule_naming_it_exactly_does()
    {
        // "Our MCP servers are in 10.0.0.0/8" must not make the platform's own subnet (database, queue, Api) reachable.
        var platform = new[] { IPNetwork.Parse("10.20.0.0/16") };
        var broad = new EgressPolicy([new EgressRule(EgressPurpose.Mcp, null, IPNetwork.Parse("10.0.0.0/8"), null, false)], platform);
        Assert.Equal(IPAddress.Parse("10.1.2.3"), broad.Choose(EgressPurpose.Mcp, [IPAddress.Parse("10.1.2.3")], 443).Address);
        var (address, denied) = broad.Choose(EgressPurpose.Mcp, [IPAddress.Parse("10.20.5.6")], 443);
        Assert.Null(address);
        Assert.Contains("denied range", denied, StringComparison.Ordinal);
        Assert.Null(new EgressPolicy([new EgressRule(EgressPurpose.Mcp, null, IPNetwork.Parse("0.0.0.0/0"), null, false)]).Choose(EgressPurpose.Mcp, [IPAddress.Loopback], 443).Address);

        // Written on purpose: the platform subnet itself, or one address in it; and only for that purpose.
        foreach (var rule in new[] { "10.20.0.0/16", "10.20.5.6/32" })
        {
            var exact = new EgressPolicy([new EgressRule(EgressPurpose.Mcp, null, IPNetwork.Parse(rule), null, false)], platform);
            Assert.Equal(IPAddress.Parse("10.20.5.6"), exact.Choose(EgressPurpose.Mcp, [IPAddress.Parse("10.20.5.6")], 443).Address);
            Assert.Null(exact.Choose(EgressPurpose.Llm, [IPAddress.Parse("10.20.5.6")], 443).Address);
        }
    }

    [Fact]
    public void Private_networks_are_allowed_but_the_platforms_own_networks_are_not()
    {
        var policy = new EgressPolicy([new EgressRule(EgressPurpose.Mcp, "mcp.internal", null, null, false)], [IPNetwork.Parse("10.20.0.0/16")]);
        Assert.False(policy.IsDenied(IPAddress.Parse("10.1.2.3")));        // on-prem MCP servers live here
        Assert.True(policy.IsDenied(IPAddress.Parse("10.20.5.6")));        // the platform's own subnet
        // A host resolving to a denied and an allowed address connects to the allowed one only.
        Assert.Equal(IPAddress.Parse("10.1.2.3"), policy.Choose(EgressPurpose.Mcp, [IPAddress.Loopback, IPAddress.Parse("10.1.2.3")], 443).Address);
    }

    [Fact]
    public void Rules_match_host_port_and_purpose()
    {
        var policy = new EgressPolicy(
        [
            new EgressRule(EgressPurpose.Mcp, "*.example.com", null, new HashSet<int> { 443 }, false),
            new EgressRule(EgressPurpose.Llm, "llm.internal", null, null, true),
        ]);
        Assert.NotNull(policy.Match(EgressPurpose.Mcp, "orders.example.com", 443));
        Assert.Null(policy.Match(EgressPurpose.Mcp, "example.com", 443));             // the wildcard is for subdomains
        Assert.Null(policy.Match(EgressPurpose.Mcp, "evilexample.com", 443));
        Assert.Null(policy.Match(EgressPurpose.Mcp, "orders.example.com.evil.org", 443));
        Assert.Null(policy.Match(EgressPurpose.Mcp, "orders.example.com", 8443));        // port not allowed
        Assert.Null(policy.Match(EgressPurpose.Mcp, "llm.internal", 443));            // other purpose
        Assert.NotNull(policy.Match(EgressPurpose.Llm, "LLM.internal", 11434));
        Assert.NotNull(new EgressPolicy([Loopback]).Match(EgressPurpose.Mcp, "127.0.0.1", 9999));
    }

    [Fact]
    public async Task Redirects_are_returned_not_followed()
    {
        var port = Fixtures.FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            context.Response.StatusCode = 302;
            context.Response.RedirectLocation = "http://169.254.169.254/latest/meta-data/";
            context.Response.Close();
        }, Ct);

        using var http = new HttpClient(new EgressPolicy([Loopback]).CreateHandler(EgressPurpose.Mcp));
        var response = await http.GetAsync($"http://127.0.0.1:{port}/", Ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    [Theory]
    [InlineData("declared", true)]
    [InlineData("chunked", false)]
    public async Task Responses_over_the_cap_are_refused_and_smaller_ones_pass_unchanged(string @case, bool declareLength)
    {
        var port = Fixtures.FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                var context = await listener.GetContextAsync();
                var size = context.Request.Url!.AbsolutePath.EndsWith("/big", StringComparison.Ordinal) ? 3 * 1024 * 1024 : 1000;
                context.Response.ContentType = "application/json";
                context.Response.Headers["X-Case"] = @case;
                if (declareLength) context.Response.ContentLength64 = size; else context.Response.SendChunked = true;
                var chunk = new byte[64 * 1024];
                Array.Fill(chunk, (byte)'a');
                try
                {
                    for (var sent = 0; sent < size; sent += chunk.Length)
                        await context.Response.OutputStream.WriteAsync(chunk.AsMemory(0, Math.Min(chunk.Length, size - sent)));
                    context.Response.Close();
                }
                catch (HttpListenerException) { }   // the client dropped the connection at the cap
                catch (IOException) { }
            }
        }, Ct);

        using var http = new HttpClient(new EgressPolicy([Loopback], maxResponseBytes: 2 * 1024 * 1024).CreateHandler(EgressPurpose.Mcp));
        var small = await http.GetAsync($"http://127.0.0.1:{port}/small", Ct);
        Assert.Equal((1000, "application/json", @case), ((await small.Content.ReadAsByteArrayAsync(Ct)).Length, small.Content.Headers.ContentType!.MediaType, small.Headers.GetValues("X-Case").Single()));

        var error = await Assert.ThrowsAnyAsync<Exception>(() => http.GetAsync($"http://127.0.0.1:{port}/big", Ct));
        var cap = Find<EgressResponseTooLargeException>(error);
        Assert.NotNull(cap);
        Assert.Contains(declareLength ? "declares 3145728 bytes, over the 2097152-byte egress response cap" : "passed the 2097152-byte egress response cap", cap.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_cap_must_be_positive() => Assert.Throws<ArgumentOutOfRangeException>(() => new EgressPolicy([Loopback], maxResponseBytes: 0));

    private static T? Find<T>(Exception? e) where T : Exception
    {
        for (; e is not null; e = e.InnerException) if (e is T t) return t;
        return null;
    }

    public static TheoryData<string, string, string> Refused() => new()
    {
        { "no-rule", "http://127.0.0.1:{port}/mcp", "no mcp network rule" },
        { "name-resolving-to-loopback", "http://localhost:{port}/mcp", "denied range" },
        { "http-not-allowed", "http://127.0.0.1:{port}/mcp", "https required" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Refused_connections_leave_the_item_errored_with_the_reason(string @case, string url, string reason)
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        var rules = @case switch
        {
            "no-rule" => [],
            "name-resolving-to-loopback" => [new EgressRule(EgressPurpose.Mcp, "localhost", null, null, true)],
            _ => new[] { Loopback with { AllowHttp = false } },
        };
        var item = await RunAsync(url.Replace("{port}", fixture.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal),
            Functional("{ sku: AB-1234, warehouse: IST }"), new EgressPolicy(rules));
        Assert.Equal(ItemOutcome.Errored, item.Outcome);
        Assert.Contains(reason, item.OutcomeReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_allowed_connection_runs_normally()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        var item = await RunAsync(fixture.Url.ToString(), Functional("{ sku: AB-1234, warehouse: IST }"), new EgressPolicy([Loopback]));
        Assert.Equal(ItemOutcome.Passed, item.Outcome);
    }

    [Fact]
    public async Task Stdio_servers_are_not_run_with_an_egress_policy()
    {
        var project = Project($$"""{ transport: stdio, command: dotnet, args: ["{{Fixtures.Dll(Fixtures.Modern)}}", --stdio] }""");
        await Assert.ThrowsAsync<ConfigurationException>(() => new RunCoordinator(new EnvironmentSecretResolver()).RunAsync(new RunRequest
        {
            Project = project, Scenarios = [Scenario(Functional("{ sku: AB-1234, warehouse: IST }"))], Environment = "test", Egress = new EgressPolicy([Loopback]),
        }, cancellationToken: Ct));
    }

    public static TheoryData<string, string, string?, ItemOutcome, GatewayDecision> Policies() => new()
    {
        // case, arguments, extra scenario YAML (stubs), expected outcome, expected gateway decision
        { "allowed", "{ sku: AB-1234, warehouse: IST }", null, ItemOutcome.Passed, GatewayDecision.Live },
        // A blocked call never reached the server: the check on its result cannot be made (Errored), it is not a server failure.
        { "blocked", "{ sku: AB-1234, warehouse: IST }", null, ItemOutcome.Errored, GatewayDecision.Blocked },
        { "unclassified-default-block", "{ sku: AB-1234, warehouse: IST }", null, ItemOutcome.Errored, GatewayDecision.Blocked },
        // A scripted step with arguments the schema refuses is sent on purpose: the server answers, and its refusal fails "succeeded".
        { "invalid-arguments", "{ warehouse: IST }", null, ItemOutcome.Failed, GatewayDecision.Live },
        { "stub-without-stub", "{ sku: AB-1234, warehouse: IST }", null, ItemOutcome.Errored, GatewayDecision.Blocked },
        { "stub-with-stub", "{ sku: AB-1234, warehouse: IST }", "stub", ItemOutcome.Passed, GatewayDecision.Stubbed },
    };

    [Theory]
    [MemberData(nameof(Policies))]
    public async Task Platform_tool_policies_decide_every_call(string @case, string arguments, string? stubs, ItemOutcome expected, GatewayDecision decision)
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        var policies = @case switch
        {
            "allowed" => Set(ToolPolicyAction.Block, ("get_stock", ToolPolicyAction.Allow, true)),
            "blocked" => Set(ToolPolicyAction.Allow, ("get_stock", ToolPolicyAction.Block, false)),
            "unclassified-default-block" => Set(ToolPolicyAction.Block),
            "invalid-arguments" => Set(ToolPolicyAction.Block, ("get_stock", ToolPolicyAction.Allow, true)),
            _ => Set(ToolPolicyAction.Block, ("get_stock", ToolPolicyAction.Stub, false)),
        };
        var scenario = Functional(arguments, stubs is null ? "" : """
              toolExecution:
                mode: live
                stubs:
                  - tool: get_stock
                    result: { structuredContent: { sku: AB-1234, warehouse: IST, quantity: 1 }, content: [{ type: text, text: stubbed }] }
            """);
        var item = await RunAsync(fixture.Url.ToString(), scenario, new EgressPolicy([Loopback]), policies);
        Assert.Equal(expected, item.Outcome);
        Assert.Equal(decision, Assert.Single(item.Trace.ToolCalls).Decision);
        if (decision == GatewayDecision.Blocked) Assert.Contains("policy-blocked", item.FailureCategories);
    }

    [Theory]
    [InlineData(ToolPolicyAction.Allow, false)]
    [InlineData(ToolPolicyAction.Stub, true)]
    [InlineData(ToolPolicyAction.Block, true)]
    public async Task A_probe_that_calls_a_tool_follows_the_tool_policy(ToolPolicyAction action, bool blocked)
    {
        // A custom probe went straight to the server: a blocked (even destructive) tool could be called live.
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        var item = await RunAsync(fixture.Url.ToString(), """
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: probe.call, title: Probe, category: protocol, type: negative }
            spec:
              server: inventory
              protocol:
                probes:
                  - id: wrong-type-argument
                    request: { method: tools/call, params: { name: get_stock, arguments: { sku: 42, warehouse: IST } } }
                    expect:
                      anyOf:
                        - error: { code: -32602 }
                        - result: { isError: true }
            """, new EgressPolicy([Loopback]), Set(ToolPolicyAction.Allow, ("get_stock", action, false)));
        var probe = item.Trace.Probes.Single(p => p.Kind == "custom:wrong-type-argument");
        if (blocked)
        {
            Assert.StartsWith("blocked: the tool policy of this environment for 'get_stock'", probe.TransportError, StringComparison.Ordinal);
            Assert.Null(probe.Response);
        }
        else
        {
            Assert.Null(probe.TransportError);
            Assert.NotNull(probe.Response);
        }
    }

    [Fact]
    public async Task A_models_call_with_invalid_arguments_is_stopped_before_the_server()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        var script = Path.Combine(Path.GetTempPath(), $"invalid-{Guid.NewGuid():N}.yaml");
        await File.WriteAllTextAsync(script, """
            rules:
              - when: { turn: 1 }
                respond: { toolCalls: [ { name: get_stock, arguments: { warehouse: IST } } ] }
              - respond: { text: "ok" }
            """, Ct);
        try
        {
            var project = DocumentLoader.LoadProject($"""
                apiVersion: sentinel/v1
                kind: Project
                servers:
                  - key: inventory
                    environments:
                      test: {"{"} transport: streamable-http, url: "{fixture.Url}" {"}"}
                models:
                  - {"{"} key: m, provider: scripted, model: m, script: "{script}" {"}"}
                """, Path.Combine(Fixtures.RepoRoot, "sentinel.yaml"));
            Assert.True(project.Succeeded, string.Join("; ", project.Errors));
            var agentic = Scenario("""
                apiVersion: sentinel/v1
                kind: Scenario
                metadata: { key: stock.ask, title: Ask, category: agentic, type: tool-selection }
                spec:
                  server: inventory
                  input: { prompt: "Stock in IST?" }
                  assertions:
                    - { id: chosen, type: tool-called, tool: get_stock }
                """);
            var report = await new RunCoordinator(new EnvironmentSecretResolver()).RunAsync(new RunRequest
            {
                Project = project.Value!, Scenarios = [agentic], Environment = "test", Models = ["m"], MaxErrorRate = 1, Egress = new EgressPolicy([Loopback]),
                ToolPolicies = Set(ToolPolicyAction.Block, ("get_stock", ToolPolicyAction.Allow, true)),
            }, cancellationToken: Ct);
            var call = Assert.Single(report.Scenarios.Single().Items.Single().Trace.ToolCalls);
            Assert.Equal(GatewayDecision.Blocked, call.Decision);
            Assert.Contains("do not match the tool's input schema", call.Outcome.JoinedText, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(script);
        }
    }

    private static ToolPolicySet Set(ToolPolicyAction defaultAction, params (string Tool, ToolPolicyAction Action, bool BlockInvalid)[] tools) =>
        new(defaultAction, tools.ToDictionary(t => t.Tool, t => new ToolPolicyEntry(t.Action, t.BlockInvalid)));

    private static string Functional(string arguments, string extra = "") => $$"""
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: stock.read, title: Read stock, category: functional, type: functional }
        spec:
          server: inventory
        {{extra}}
          steps:
            - id: read
              call: get_stock
              arguments: {{arguments}}
              assertions:
                - { id: ok, type: execution-succeeded }
        """;

    private static async Task<ItemEvaluation> RunAsync(string url, string scenario, EgressPolicy egress, ToolPolicySet? policies = null)
    {
        var report = await new RunCoordinator(new EnvironmentSecretResolver()).RunAsync(new RunRequest
        {
            Project = Project($"{{ transport: streamable-http, url: \"{url}\" }}"), Scenarios = [Scenario(scenario)], Environment = "test",
            MaxErrorRate = 1, Egress = egress, ToolPolicies = policies,
        }, cancellationToken: Ct);
        return report.Scenarios.Single().Items.Single();
    }

    private static LoadedProject Project(string environment)
    {
        var r = DocumentLoader.LoadProject($"""
            apiVersion: sentinel/v1
            kind: Project
            servers:
              - key: inventory
                environments:
                  test: {environment}
            """, Path.Combine(Fixtures.RepoRoot, "sentinel.yaml"));
        Assert.True(r.Succeeded, string.Join("; ", r.Errors));
        return r.Value!;
    }

    private static LoadedScenario Scenario(string yaml)
    {
        var r = DocumentLoader.LoadScenario(yaml, "inline");
        Assert.True(r.Succeeded, string.Join("; ", r.Errors));
        return r.Value!;
    }
}
