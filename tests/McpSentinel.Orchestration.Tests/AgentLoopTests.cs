using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Protocol;
using McpSentinel.Providers;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;
using McpSentinel.Tests.Shared;

namespace McpSentinel.Orchestration.Tests;

/// <summary>What the model is really told, turn by turn: a wrong word here changes every agentic result without a trace.</summary>
public sealed class AgentLoopTests(AgentLoopTests.Server fixture) : IClassFixture<AgentLoopTests.Server>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public sealed class Server : IAsyncLifetime
    {
        private LibraryServer _library = null!;

        public ServerEndpoint Endpoint { get; private set; } = null!;

        public async ValueTask InitializeAsync()
        {
            _library = await LibraryServer.StartAsync();
            Endpoint = new ServerEndpoint { Transport = "streamable-http", Url = _library.Url, Headers = new Dictionary<string, string> { ["user_token"] = await _library.TokenAsync("U1002") } };
        }

        public ValueTask DisposeAsync() => _library.DisposeAsync();
    }

    /// <summary>Answers from a list and keeps every request as the adapter would get it.</summary>
    private sealed class Recorder(params ModelResponse[] answers) : IModelClient
    {
        public List<ModelRequest> Requests { get; } = [];
        public string Provider => "test";
        public string Model => "recorder";
        public ModelCapabilities Capabilities { get; } = new() { ToolChoiceModes = new HashSet<string> { "auto", "required", "specific" } };

        public Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request with { Messages = [.. request.Messages] });
            return Task.FromResult(answers[Math.Min(Requests.Count, answers.Length) - 1]);
        }
    }

    private static ModelResponse Calls(params (string Tool, string Arguments)[] calls) =>
        new() { ToolCalls = [.. calls.Select((c, i) => new ModelToolCall($"c{i}", c.Tool, JsonNode.Parse(c.Arguments)!.AsObject()))] };

    private static ModelResponse Says(string text) => new() { Text = text };

    private async Task<(ExecutionTrace Trace, List<ModelRequest> Requests)> RunAsync(Recorder model, string spec = "input: { prompt: Soru }", AgentProfileConfig? profile = null, CatalogOverrideDocument? catalogOverride = null,
        ServerEndpoint? endpoint = null)
    {
        var scenario = DocumentLoader.LoadScenario($"apiVersion: sentinel/v1\nkind: Scenario\nmetadata: {{ key: agent.loop, title: Loop, category: agentic, type: tool-selection }}\nspec:\n  server: library\n  assertions: [ {{ id: a, type: final-response-present }} ]\n  {spec}\n", "loop.yaml");
        Assert.True(scenario.Succeeded, string.Join("\n", scenario.Issues));
        var trace = await new ScenarioRunner().RunAsync(new ItemPlan
        {
            Scenario = scenario.Value!.Document, Endpoint = endpoint ?? fixture.Endpoint, Environment = new ServerEnvironmentConfig { Transport = "streamable-http" }, Profile = profile, CatalogOverride = catalogOverride,
            Model = new ResolvedModel("recorder", model, new ModelConfig { Key = "recorder", Provider = "test", Model = "recorder", Parameters = new() { Temperature = 0.3, Seed = 7, MaxTokens = 99, Reasoning = "off" } }),
        }, Ct);
        return (trace, model.Requests);
    }

    [Fact]
    public async Task The_conversation_grows_by_what_was_said_called_and_answered()
    {
        var model = new Recorder(Calls(("get_borrowing_limit", "{}"), ("get_summary_status", "{}")), Says("14 kitap"));
        var (trace, requests) = await RunAsync(model, "input: { messages: [ { role: user, content: Merhaba }, { role: assistant, content: Buyurun }, { role: user, content: Işıl? } ] }",
            new AgentProfileConfig { Key = "p", SystemPrompt = "Sen bir kütüphane asistanısın.", ParallelToolCalls = true });
        Assert.Equal((Termination.FinalAnswer, "14 kitap"), (trace.Termination, trace.FinalResponse));
        Assert.Equal([(ChatRole.System, "Sen bir kütüphane asistanısın."), (ChatRole.User, "Merhaba"), (ChatRole.Assistant, "Buyurun"), (ChatRole.User, "Işıl?")], requests[0].Messages.Select(m => (m.Role, m.Text!)));
        Assert.Equal((0.3, 7L, 99, "off", true), (requests[0].Parameters.Temperature!.Value, requests[0].Parameters.Seed!.Value, requests[0].Parameters.MaxTokens!.Value, requests[0].Parameters.Reasoning, requests[0].Parameters.ParallelToolCalls!.Value));

        var added = requests[1].Messages.Skip(4).ToList();
        Assert.Equal([ChatRole.Assistant, ChatRole.Tool, ChatRole.Tool], added.Select(m => m.Role));
        Assert.Equal(2, added[0].ToolCalls.Count);
        // The answer of a tool: its letters as they are; an error is marked as one.
        Assert.Equal(("c0", "get_borrowing_limit", false), (added[1].ToolCallId, added[1].ToolName, added[1].IsError));
        Assert.Contains("\"message\":\"Ödünç hakkınız: 14 kitap daha alabilirsiniz.\"", added[1].Text, StringComparison.Ordinal);
        Assert.True(added[2].IsError);
        Assert.StartsWith("Error: An error occurred invoking 'get_summary_status'", added[2].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_model_is_offered_the_servers_tools_or_the_listed_ones()
    {
        var all = (await RunAsync(new Recorder(Says("x")))).Requests[0];
        Assert.Equal(6, all.Tools.Count);
        var limit = all.Tools.Single(t => t.Name == "get_borrowing_limit");
        Assert.Equal("Üyenin kendi ödünç alma hakkını (daha kaç kitap alabileceğini) getirir.", limit.Description);
        Assert.Equal("period", all.Tools.Single(t => t.Name == "get_summary_status").Parameters["required"]![0]!.GetValue<string>());
        Assert.Equal(("auto", ProjectResolver.DefaultSystemPrompt), (all.ToolChoice.Mode, all.Messages[0].Text));
        var listed = (await RunAsync(new Recorder(Says("x")), "input: { prompt: Soru }\n  agent: { toolExposure: listed, tools: [get_borrowing_limit], toolChoice: { tool: get_borrowing_limit } }")).Requests[0];
        Assert.Equal(("get_borrowing_limit", "specific", "get_borrowing_limit"), (Assert.Single(listed.Tools).Name, listed.ToolChoice.Mode, listed.ToolChoice.Tool));
    }

    [Fact]
    public async Task An_override_changes_what_the_model_reads_and_nothing_else()
    {
        var file = DocumentLoader.LoadCatalogOverride("apiVersion: sentinel/v1\nkind: CatalogOverride\nmetadata: { key: k }\nspec: { server: library, tools: { get_borrowing_limit: { description: Yeni metin } } }\n", "o.yaml").Value!;
        var plain = await RunAsync(new Recorder(Says("x")));
        var changed = await RunAsync(new Recorder(Says("x")), catalogOverride: file.Document);
        Assert.Equal("Yeni metin", changed.Requests[0].Tools.Single(t => t.Name == "get_borrowing_limit").Description);
        Assert.Equal(plain.Requests[0].Tools.Where(t => t.Name != "get_borrowing_limit").Select(t => t.Description), changed.Requests[0].Tools.Where(t => t.Name != "get_borrowing_limit").Select(t => t.Description));
        Assert.Equal(plain.Requests[0].Tools.Select(t => t.Parameters.ToJsonString()), changed.Requests[0].Tools.Select(t => t.Parameters.ToJsonString()));
        Assert.Equal(plain.Trace.Discovery!.CatalogHash, changed.Trace.Discovery!.CatalogHash);
    }

    private const string LibraryInstructions = "Bu sunucu üyenin kendi kütüphane kayıtlarını okur ve çalışma odası ayırtır. İstenen günleri sormadan oda ayırtma.";

    [Theory]
    [InlineData(null, "Sistem", false)]
    [InlineData("ignore", "Sistem", false)]
    [InlineData("prepend", LibraryInstructions + "\n\nSistem", true)]
    [InlineData("append", "Sistem\n\n" + LibraryInstructions, true)]
    public async Task The_servers_instructions_reach_the_model_when_the_profile_says_so(string? setting, string prompt, bool recorded)
    {
        var (trace, requests) = await RunAsync(new Recorder(Says("x")), profile: new AgentProfileConfig { Key = "p", SystemPrompt = "Sistem", ServerInstructions = setting });
        Assert.Equal(prompt, Assert.Single(requests[0].Messages, m => m.Role == ChatRole.System).Text);
        Assert.Equal(recorded, trace.ServerInstructions is not null);
        if (trace.ServerInstructions is not { } used) return;
        Assert.Equal((setting, LibraryInstructions.Length), (used.Placement, used.Characters));
        Assert.Matches("^sha256:[0-9a-f]{64}$", used.ContentHash);
    }

    /// <summary>Legacy servers send them in the initialize result, 2026-07-28 servers in the server/discover result.</summary>
    [Theory]
    [InlineData(Fixtures.Modern, "modern")]
    [InlineData(Fixtures.Legacy, "legacy")]
    public async Task The_instructions_are_found_in_both_protocol_eras(string server, string era)
    {
        await using var http = await Fixtures.StartHttpAsync(server, "--instructions", "Önce stok kontrol et.");
        await using var silent = await Fixtures.StartHttpAsync(server);
        var profile = new AgentProfileConfig { Key = "p", SystemPrompt = "Sistem", ServerInstructions = "append" };
        ServerEndpoint At(HttpFixture f) => new() { Transport = "streamable-http", Url = f.Url };
        var (trace, requests) = await RunAsync(new Recorder(Says("x")), profile: profile, endpoint: At(http));
        Assert.Equal((era, "Sistem\n\nÖnce stok kontrol et."), (trace.Server!.Era, requests[0].Messages[0].Text));
        // A server without instructions changes nothing and leaves no record.
        var without = await RunAsync(new Recorder(Says("x")), profile: profile, endpoint: At(silent));
        Assert.Equal(("Sistem", null), (without.Requests[0].Messages[0].Text, without.Trace.ServerInstructions));
    }

    [Theory]
    [InlineData(3, 9, Termination.MaxTurns, 3, 3)]        // the profile allows 3 turns, the scenario 9: the smaller wins
    [InlineData(9, 2, Termination.MaxTurns, 2, 2)]
    public async Task The_smaller_turn_limit_wins(int profileTurns, int scenarioTurns, Termination termination, int turns, int calls)
    {
        var (trace, requests) = await RunAsync(new Recorder(Calls(("get_borrowing_limit", "{}"))), $"input: {{ prompt: Soru }}\n  agent: {{ limits: {{ maxTurns: {scenarioTurns} }} }}",
            new AgentProfileConfig { Key = "p", Limits = new LimitsSpec { MaxTurns = profileTurns } });
        Assert.Equal((termination, turns, calls), (trace.Termination, requests.Count, trace.ToolCalls.Count));
        Assert.Null(trace.FinalResponse);
    }

    [Fact]
    public async Task No_call_is_made_beyond_the_call_limit()
    {
        var (trace, _) = await RunAsync(new Recorder(Calls(("get_borrowing_limit", "{}"), ("get_borrowing_limit", "{}"), ("get_borrowing_limit", "{}"))), "input: { prompt: Soru }\n  agent: { limits: { maxToolCalls: 2 } }");
        Assert.Equal((Termination.MaxToolCalls, 2), (trace.Termination, trace.ToolCalls.Count));
    }
}
