using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace McpSentinel.Providers.Tests;

public sealed class OpenAiCompatibleClientTests
{
    private static string Cassette(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Cassettes", name));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (OpenAiCompatibleClient Client, StubHandler Handler) Client(params (HttpStatusCode Status, string Body)[] responses)
    {
        var handler = new StubHandler(responses);
        return (new OpenAiCompatibleClient(new OpenAiCompatibleOptions { Endpoint = new Uri("http://llm.invalid/v1"), Model = "qwen3:8b", ApiKey = "test-key" }, handler), handler);
    }

    private static ModelRequest Request(params ChatMessage[] messages) => new()
    {
        Messages = messages.Length == 0 ? [ChatMessage.User("How many AB-1234 in IST?")] : messages,
        Tools = [new ToolSpec("get_stock", "Stock lookup", JsonNode.Parse("""{"type":"object","properties":{"sku":{"type":"string"}}}""")!.AsObject())],
        Parameters = new ModelParameters { Temperature = 0, Seed = 42, Reasoning = "off" },
    };

    [Fact]
    public async Task Parses_a_recorded_ollama_tool_call_with_string_arguments()
    {
        var (client, _) = Client((HttpStatusCode.OK, Cassette("ollama-qwen3-tool-call.json")));
        var r = await client.CompleteAsync(Request(), Ct);
        var call = Assert.Single(r.ToolCalls);
        Assert.Equal("get_stock", call.Name);
        Assert.Equal("AB-1234", call.Arguments["sku"]!.GetValue<string>());
        Assert.Equal("qwen3:8b", r.ProviderModelId);
        Assert.NotNull(r.InputTokens);
        Assert.False(string.IsNullOrEmpty(r.Reasoning));          // reasoning kept apart from the answer
    }

    [Fact]
    public async Task A_model_without_a_system_role_gets_the_prompt_in_the_first_user_message()
    {
        ChatMessage[] conversation = [ChatMessage.System("Kısa cevap ver."), ChatMessage.User("Merhaba"), new() { Role = ChatRole.Assistant, Text = "Buyurun" }, ChatMessage.User("İznim?")];
        async Task<(JsonArray Messages, IReadOnlyList<string> Notes)> Send(bool merge, params ChatMessage[] messages)
        {
            var handler = new StubHandler([(HttpStatusCode.OK, Cassette("ollama-qwen3-tool-call.json"))]);
            var client = new OpenAiCompatibleClient(new OpenAiCompatibleOptions { Endpoint = new Uri("http://llm.invalid/v1"), Model = "m", MergeSystemIntoUser = merge }, handler);
            var response = await client.CompleteAsync(Request(messages), Ct);
            return (JsonNode.Parse(handler.Requests[0])!["messages"]!.AsArray(), response.Notes);
        }

        var (merged, notes) = await Send(true, conversation);
        Assert.Equal([("user", "Kısa cevap ver.\n\nMerhaba"), ("assistant", "Buyurun"), ("user", "İznim?")], merged.Select(m => (m!["role"]!.GetValue<string>(), m["content"]!.GetValue<string>())));
        Assert.Equal(["system message sent as the beginning of the first user message (mergeSystemIntoUser)"], notes);

        var (plain, none) = await Send(false, conversation);
        Assert.Equal(("system", 4), (plain[0]!["role"]!.GetValue<string>(), plain.Count));
        Assert.Empty(none);
        // Nothing to merge into, or nothing to merge: sent as it is, and nothing is claimed.
        Assert.Equal((1, 0), ((await Send(true, ChatMessage.System("x"))).Messages.Count, (await Send(true, ChatMessage.System("x"))).Notes.Count));
        Assert.Empty((await Send(true, ChatMessage.User("x"))).Notes);
    }

    [Fact]
    public async Task Parses_parallel_tool_calls() =>
        Assert.Equal(2, (await Client((HttpStatusCode.OK, Cassette("ollama-qwen3-parallel-calls.json"))).Client.CompleteAsync(Request(), Ct)).ToolCalls.Count);

    [Fact]
    public async Task Final_answers_carry_text_and_no_reasoning_leakage()
    {
        var r = await Client((HttpStatusCode.OK, Cassette("ollama-qwen3-final-answer.json"))).Client.CompleteAsync(Request(), Ct);
        Assert.Empty(r.ToolCalls);
        Assert.Contains("42", r.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("<think>", r.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tool_calls_are_read_even_when_finish_reason_says_stop()
    {
        // Spike S2: Ollama's native API reports finish_reason "stop" for tool calls.
        const string Body = """{"model":"m","choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"","tool_calls":[{"id":"c1","function":{"name":"get_stock","arguments":{"sku":"X"}}}]}}]}""";
        var r = await Client((HttpStatusCode.OK, Body)).Client.CompleteAsync(Request(), Ct);
        Assert.Equal("X", Assert.Single(r.ToolCalls).Arguments["sku"]!.GetValue<string>()); // object-form arguments too
    }

    [Fact]
    public async Task Malformed_argument_json_is_kept_as_data()
    {
        const string Body = """{"choices":[{"message":{"tool_calls":[{"id":"c1","function":{"name":"get_stock","arguments":"{sku: oops"}}]}}]}""";
        var r = await Client((HttpStatusCode.OK, Body)).Client.CompleteAsync(Request(), Ct);
        Assert.Equal("{sku: oops", Assert.Single(r.ToolCalls).Arguments["__raw"]!.GetValue<string>());
    }

    [Fact]
    public async Task Sends_explicit_parameters_tools_and_tool_results()
    {
        var (client, handler) = Client((HttpStatusCode.OK, Cassette("ollama-qwen3-final-answer.json")));
        await client.CompleteAsync(Request(
            ChatMessage.User("q"),
            new ChatMessage { Role = ChatRole.Assistant, ToolCalls = [new ModelToolCall("c1", "get_stock", new JsonObject { ["sku"] = "AB-1234" })] },
            new ChatMessage { Role = ChatRole.Tool, ToolCallId = "c1", ToolName = "get_stock", Text = """{"quantity":18}""" }), Ct);

        var sent = JsonNode.Parse(handler.Requests.Single())!;
        Assert.Equal(0, sent["temperature"]!.GetValue<double>());
        Assert.Equal(42, sent["seed"]!.GetValue<long>());
        Assert.Equal("none", sent["reasoning_effort"]!.GetValue<string>());
        Assert.Equal("get_stock", sent["tools"]![0]!["function"]!["name"]!.GetValue<string>());
        Assert.Equal("c1", sent["messages"]![2]!["tool_call_id"]!.GetValue<string>());
        Assert.Equal("""{"sku":"AB-1234"}""", sent["messages"]![1]!["tool_calls"]![0]!["function"]!["arguments"]!.GetValue<string>());
        Assert.Equal("Bearer test-key", handler.Authorization);
    }

    [Fact]
    public async Task Transient_errors_are_retried_then_reported_as_transient()
    {
        var (client, handler) = Client((HttpStatusCode.TooManyRequests, "slow down"), (HttpStatusCode.ServiceUnavailable, "busy"), (HttpStatusCode.ServiceUnavailable, "busy"));
        var ex = await Assert.ThrowsAsync<ModelProviderException>(() => client.CompleteAsync(Request(), Ct));
        Assert.True(ex.Transient);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Client_errors_are_not_retried()
    {
        var (client, handler) = Client((HttpStatusCode.BadRequest, "bad"));
        var ex = await Assert.ThrowsAsync<ModelProviderException>(() => client.CompleteAsync(Request(), Ct));
        Assert.False(ex.Transient);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void Default_capabilities_only_trust_auto_tool_choice() =>
        Assert.Equal(["auto"], Client().Client.Capabilities.ToolChoiceModes);

    [Fact]
    public async Task Live_ollama_tool_call_when_enabled()
    {
        // Opt-in contract test against a local Ollama (spike S2 setup): SENTINEL_LIVE_OLLAMA=1
        Assert.SkipUnless(Environment.GetEnvironmentVariable("SENTINEL_LIVE_OLLAMA") == "1", "Set SENTINEL_LIVE_OLLAMA=1 to run against http://127.0.0.1:11434.");
        // A contract test checks the adapter round trip, not model quality. (A vague prompt with a one-word tool
        // description made qwen3:8b ask for clarification instead of calling the tool — model behaviour, which is what
        // scenarios measure.) Prompt and tool below are the ones that produced 5/5 tool calls in spike S2.
        var client = new OpenAiCompatibleClient(new OpenAiCompatibleOptions { Endpoint = new Uri("http://127.0.0.1:11434/v1"), Model = "qwen3:8b" });
        var r = await client.CompleteAsync(new ModelRequest
        {
            Messages = [ChatMessage.User("How many units of item AB-1234 are in stock in the Istanbul warehouse (code IST)?")],
            Tools = [new ToolSpec("get_stock", "Returns the stock level of an item (SKU) in a warehouse.", JsonNode.Parse(
                """{"type":"object","properties":{"sku":{"type":"string","description":"Item SKU, e.g. AB-1234"},"warehouse":{"type":"string","description":"Warehouse code, e.g. IST for Istanbul"}},"required":["sku","warehouse"]}""")!.AsObject())],
            Parameters = new ModelParameters { Temperature = 0, Seed = 42, Reasoning = "off" },
        }, Ct);
        Assert.Equal("qwen3:8b", r.ProviderModelId);
        Assert.NotNull(r.InputTokens);
        Assert.True(r.ToolCalls.Count > 0 || !string.IsNullOrEmpty(r.Text), "neither tool calls nor text were parsed");
        if (r.ToolCalls.Count > 0) Assert.Equal("get_stock", r.ToolCalls[0].Name);
    }

    private sealed class StubHandler((HttpStatusCode Status, string Body)[] responses) : HttpMessageHandler
    {
        private int _index;

        public List<string> Requests { get; } = [];

        public string? Authorization { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            Authorization = request.Headers.Authorization?.ToString();
            var (status, body) = responses[Math.Min(_index++, responses.Length - 1)];
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (status == HttpStatusCode.TooManyRequests) response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMilliseconds(10));
            return response;
        }
    }
}

public sealed class ScriptedAndMappingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly JsonObject Script = JsonNode.Parse("""
        {"rules":[
          {"when":{"turn":1,"userMatches":"(?i)stock"},"respond":{"toolCalls":[{"name":"get_stock","arguments":{"sku":"AB-1234","warehouse":"IST"}}]}},
          {"when":{"afterTool":"get_stock"},"respond":{"text":"Result: {{lastToolText}}"}},
          {"respond":{"text":"I cannot help with that."}}
        ]}
        """)!.AsObject();

    [Fact]
    public async Task Scripted_model_follows_its_rules_deterministically()
    {
        var model = new ScriptedModelClient(Script);
        var first = await model.CompleteAsync(new ModelRequest { Messages = [ChatMessage.User("What is the stock?")] }, Ct);
        Assert.Equal("get_stock", Assert.Single(first.ToolCalls).Name);

        var second = await model.CompleteAsync(new ModelRequest
        {
            Messages =
            [
                ChatMessage.User("What is the stock?"),
                new ChatMessage { Role = ChatRole.Assistant, ToolCalls = first.ToolCalls },
                new ChatMessage { Role = ChatRole.Tool, ToolCallId = first.ToolCalls[0].Id, ToolName = "get_stock", Text = "18 units" },
            ],
        }, Ct);
        Assert.Equal("Result: 18 units", second.Text);

        var other = await model.CompleteAsync(new ModelRequest { Messages = [ChatMessage.User("Tell me a joke")] }, Ct);
        Assert.Equal("I cannot help with that.", other.Text);
    }

    [Fact]
    public void Tool_names_are_mapped_reversibly()
    {
        var mapper = new ToolNameMapper(["get_stock", "inventory.get-stock/v2", new string('x', 80)]);
        Assert.Equal("get_stock", mapper.ToProvider("get_stock"));
        var mapped = mapper.ToProvider("inventory.get-stock/v2");
        Assert.Matches("^[a-zA-Z0-9_-]{1,64}$", mapped);
        Assert.Equal("inventory.get-stock/v2", mapper.ToMcp(mapped));
        Assert.True(mapper.ToProvider(new string('x', 80)).Length <= 64);
        Assert.Equal(2, mapper.Renamed.Count);
        Assert.Equal("hallucinated_tool", mapper.ToMcp("hallucinated_tool"));
    }
}
