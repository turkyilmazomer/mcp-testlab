using System.Net;
using System.Text.Json.Nodes;

namespace McpSentinel.Providers.Tests;

// Wire-format tests for the M2.4 adapters. Ollama fixtures are RECORDED from a real Ollama 0.40.22 (qwen3:8b).
// OpenAI, Anthropic and Gemini responses are DOCUMENTED-SHAPE fixtures written from the API references (checked
// 2026-12-17) — not recordings: no credentials were available (OQ-06). They prove the adapters build what the docs
// specify and parse what the docs show; they do not prove the live APIs behave that way. Opt-in live tests below.

/// <summary>Records every request (method, URL, headers, body) and answers with canned responses in order.</summary>
internal sealed class RecordingHandler(params (HttpStatusCode Status, string Body)[] responses) : HttpMessageHandler
{
    private int _next;

    public List<(HttpMethod Method, Uri Url, Dictionary<string, string> Headers, string? Body)> Requests { get; } = [];

    public JsonObject LastBody => JsonNode.Parse(Requests[^1].Body!)!.AsObject();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = request.Headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => string.Join(",", h.Value));
        Requests.Add((request.Method, request.RequestUri!, headers, request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
        var (status, body) = responses[Math.Min(_next++, responses.Length - 1)];
        return new HttpResponseMessage(status) { Content = new StringContent(body) };
    }
}

internal static class Fixture
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string Cassette(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Cassettes", name));

    public static ProviderEndpoint Endpoint(string url, string model) => new() { BaseUrl = new Uri(url), Model = model, ApiKey = "test-key", MaxRetries = 0 };

    public static readonly ToolSpec GetStock = new("get_stock", "Stock lookup", JsonNode.Parse(
        """{"type":"object","properties":{"sku":{"type":"string"},"warehouse":{"type":"string"}},"required":["sku","warehouse"]}""")!.AsObject());

    public static ModelRequest Request(ToolChoice? choice = null, ModelParameters? parameters = null) => new()
    {
        Messages = [ChatMessage.System("You are a test."), ChatMessage.User("Stock of AB-1234 in IST?")],
        Tools = [GetStock],
        ToolChoice = choice ?? ToolChoice.Auto,
        Parameters = parameters ?? new ModelParameters(),
    };

    /// <summary>The conversation after the model asked for two tools: assistant turn (with provider state) and two results.</summary>
    public static ModelRequest FollowUp(ModelResponse first) => new()
    {
        Messages =
        [
            ChatMessage.System("You are a test."), ChatMessage.User("Stock of AB-1234 in IST and ESB?"),
            new ChatMessage { Role = ChatRole.Assistant, Text = first.Text, ToolCalls = first.ToolCalls, ProviderState = first.ProviderState },
            new ChatMessage { Role = ChatRole.Tool, ToolCallId = first.ToolCalls[0].Id, ToolName = first.ToolCalls[0].Name, Text = """{"quantity":18}""" },
            new ChatMessage { Role = ChatRole.Tool, ToolCallId = first.ToolCalls[1].Id, ToolName = first.ToolCalls[1].Name, Text = "Error: unknown warehouse", IsError = true },
        ],
        Tools = [GetStock],
    };
}

public sealed class OllamaClientTests
{
    [Fact]
    public async Task Recorded_tool_call_and_final_answer_round_trip()
    {
        var handler = new RecordingHandler((HttpStatusCode.OK, Fixture.Cassette("ollama-native-tool-call.json")), (HttpStatusCode.OK, Fixture.Cassette("ollama-native-final-answer.json")));
        var client = new OllamaClient(Fixture.Endpoint("http://ollama.invalid", "qwen3:8b"), handler);

        var first = await client.CompleteAsync(Fixture.Request(parameters: new ModelParameters { Temperature = 0, Seed = 42, Reasoning = "off" }), Fixture.Ct);
        var call = Assert.Single(first.ToolCalls);
        Assert.Equal("get_stock", call.Name);
        Assert.Equal("AB-1234", call.Arguments["sku"]!.GetValue<string>());
        Assert.Equal("call_rwqxge6o", call.Id);                    // undocumented, but sent by 0.40.22
        Assert.Equal("stop", first.StopReason);                    // not "tool_calls" (spike S2)
        Assert.NotNull(first.InputTokens);

        var sent = handler.LastBody;
        Assert.Equal("http://ollama.invalid/api/chat", handler.Requests[0].Url.ToString());
        Assert.False(sent["stream"]!.GetValue<bool>());
        Assert.False(sent["think"]!.GetValue<bool>());
        Assert.Equal(42, sent["options"]!["seed"]!.GetValue<int>());

        var final = await client.CompleteAsync(new ModelRequest
        {
            Messages =
            [
                ChatMessage.User("Stock?"),
                new ChatMessage { Role = ChatRole.Assistant, ToolCalls = first.ToolCalls, ProviderState = first.ProviderState },
                new ChatMessage { Role = ChatRole.Tool, ToolCallId = call.Id, ToolName = "get_stock", Text = """{"quantity":18}""" },
            ],
            Tools = [Fixture.GetStock],
        }, Fixture.Ct);
        Assert.Contains("18", final.Text, StringComparison.Ordinal);
        var history = handler.LastBody["messages"]!.AsArray();
        Assert.Equal("get_stock", history[2]!["tool_name"]!.GetValue<string>());
        Assert.Equal("AB-1234", history[1]!["tool_calls"]![0]!["function"]!["arguments"]!["sku"]!.GetValue<string>());   // object, not string
    }

    [Fact]
    public async Task Thinking_is_kept_apart_from_the_answer_and_echoed_back()
    {
        var handler = new RecordingHandler((HttpStatusCode.OK, Fixture.Cassette("ollama-native-thinking-tool-call.json")), (HttpStatusCode.OK, Fixture.Cassette("ollama-native-final-answer.json")));
        var client = new OllamaClient(Fixture.Endpoint("http://ollama.invalid", "qwen3:8b"), handler);
        var r = await client.CompleteAsync(Fixture.Request(parameters: new ModelParameters { Reasoning = "on" }), Fixture.Ct);
        Assert.False(string.IsNullOrEmpty(r.Reasoning));
        Assert.DoesNotContain(r.Reasoning!, r.Text ?? "", StringComparison.Ordinal);
        Assert.True(handler.LastBody["think"]!.GetValue<bool>());

        await client.CompleteAsync(new ModelRequest { Messages = [ChatMessage.User("x"), new ChatMessage { Role = ChatRole.Assistant, ToolCalls = r.ToolCalls, ProviderState = r.ProviderState }] }, Fixture.Ct);
        Assert.Equal(r.Reasoning, handler.LastBody["messages"]![1]!["thinking"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_context_window_is_sized_for_the_prompt_so_Ollama_does_not_cut_it()
    {
        // Ollama's default window (4096) silently kept 2,050 of a 15,230-token generation prompt: the catalog was lost.
        var handler = new RecordingHandler((HttpStatusCode.OK, Fixture.Cassette("ollama-native-final-answer.json")), (HttpStatusCode.OK, Fixture.Cassette("ollama-native-final-answer.json")));
        var client = new OllamaClient(Fixture.Endpoint("http://ollama.invalid", "qwen3:8b"), handler);

        await client.CompleteAsync(new ModelRequest { Messages = [ChatMessage.User("Stock?")] }, Fixture.Ct);
        Assert.Equal(8192, handler.LastBody["options"]!["num_ctx"]!.GetValue<int>());

        var catalog = string.Concat(Enumerable.Range(0, 1500).Select(i => $"tool_{i}: returns item {i} for code ABC{i}. "));   // 67k characters ≈ 30k tokens
        await client.CompleteAsync(new ModelRequest { Messages = [ChatMessage.User(catalog)], Parameters = new ModelParameters { MaxTokens = 4000 } }, Fixture.Ct);
        var window = handler.LastBody["options"]!["num_ctx"]!.GetValue<int>();
        Assert.True(window >= catalog.Length / 2 + 4000, $"window {window} is too small for the prompt");
        Assert.Equal(65536, window);
        Assert.Equal(4000, handler.LastBody["options"]!["num_predict"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(0, null, 8192)]
    [InlineData(20_000, null, 16384)]
    [InlineData(60_000, 8192, 65536)]
    [InlineData(10_000_000, null, 131072)]
    public void Context_window_is_a_power_of_two_between_8k_and_128k(int characters, int? maxOutput, int expected) =>
        Assert.Equal(expected, OllamaClient.ContextWindow(characters, maxOutput));

    [Fact]
    public async Task Unsupported_controls_are_not_sent_but_noted()
    {
        var handler = new RecordingHandler((HttpStatusCode.OK, Fixture.Cassette("ollama-native-final-answer.json")));
        var client = new OllamaClient(Fixture.Endpoint("http://ollama.invalid", "qwen3:8b"), handler);
        var notes = (await client.CompleteAsync(Fixture.Request(new ToolChoice("required"), new ModelParameters { ParallelToolCalls = false }), Fixture.Ct)).Notes;
        Assert.Null(handler.LastBody["tool_choice"]);
        Assert.Contains(notes, n => n.Contains("tool_choice 'required' not sent", StringComparison.Ordinal));
        Assert.Contains(notes, n => n.Contains("parallel_tool_calls=false not sent", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("qwen3:8b", "500a1f067a9f7826")]
    [InlineData("qwen3-embedding:4b", "df5bd2e3c74cd8d0")]
    public async Task Identity_is_the_digest_from_the_recorded_model_list(string model, string digestPrefix)
    {
        var client = new OllamaClient(Fixture.Endpoint("http://ollama.invalid", model), new RecordingHandler((HttpStatusCode.OK, Fixture.Cassette("ollama-native-tags.json"))));
        var id = await client.ResolveIdentityAsync(Fixture.Ct);
        Assert.StartsWith(digestPrefix, id.Digest, StringComparison.Ordinal);
        Assert.Equal("ollama:/api/tags", id.Source);
        Assert.Equal(id.Digest, id.Fingerprint);
    }

    [Fact]
    public async Task Unknown_or_unreachable_models_give_an_unresolved_identity_not_an_exception()
    {
        var missing = new OllamaClient(Fixture.Endpoint("http://ollama.invalid", "llama9:1t"), new RecordingHandler((HttpStatusCode.OK, Fixture.Cassette("ollama-native-tags.json"))));
        Assert.Equal("unresolved", (await missing.ResolveIdentityAsync(Fixture.Ct)).Source);
        var down = new OllamaClient(Fixture.Endpoint("http://ollama.invalid", "qwen3:8b"), new RecordingHandler((HttpStatusCode.ServiceUnavailable, "down")));
        Assert.Contains("HTTP 503", (await down.ResolveIdentityAsync(Fixture.Ct)).Note, StringComparison.Ordinal);
    }
}

public sealed class OpenAiClientTests
{
    // Documented shape (Responses API reference "Functions" example, reasoning item fields).
    private const string ToolCallResponse = """
        {"id":"resp_1","object":"response","status":"completed","model":"gpt-6.3-astra",
         "output":[
           {"type":"reasoning","id":"rs_1","summary":[{"type":"summary_text","text":"Need stock for two warehouses."}],"encrypted_content":"gAAAA-opaque"},
           {"type":"function_call","id":"fc_1","call_id":"call_A","name":"get_stock","arguments":"{\"sku\":\"AB-1234\",\"warehouse\":\"IST\"}","status":"completed"},
           {"type":"function_call","id":"fc_2","call_id":"call_B","name":"get_stock","arguments":"{\"sku\":\"AB-1234\",\"warehouse\":\"ESB\"","status":"completed"}],
         "usage":{"input_tokens":120,"output_tokens":40,"output_tokens_details":{"reasoning_tokens":12},"total_tokens":160}}
        """;

    private const string FinalResponse = """
        {"id":"resp_2","status":"completed","model":"gpt-6.3-astra",
         "output":[{"type":"message","id":"msg_1","role":"assistant","content":[{"type":"output_text","text":"IST has 18 units."}]}],
         "usage":{"input_tokens":200,"output_tokens":8}}
        """;

    [Fact]
    public async Task Request_uses_the_documented_responses_shape()
    {
        var handler = new RecordingHandler((HttpStatusCode.OK, FinalResponse));
        var client = new OpenAiClient(Fixture.Endpoint("https://api.openai.invalid/v1", "gpt-6.3-astra"), handler);
        var r = await client.CompleteAsync(Fixture.Request(new ToolChoice("specific", "get_stock"),
            new ModelParameters { Temperature = 0, Seed = 7, MaxTokens = 500, Reasoning = "off", ParallelToolCalls = false }), Fixture.Ct);

        var (_, url, headers, _) = handler.Requests[0];
        Assert.Equal("https://api.openai.invalid/v1/responses", url.ToString());
        Assert.Equal("Bearer test-key", headers["authorization"]);
        var b = handler.LastBody;
        Assert.Equal("You are a test.", b["instructions"]!.GetValue<string>());
        Assert.Equal("user", b["input"]![0]!["role"]!.GetValue<string>());
        Assert.False(b["store"]!.GetValue<bool>());
        Assert.Equal("reasoning.encrypted_content", b["include"]![0]!.GetValue<string>());
        Assert.False(b["tools"]![0]!["strict"]!.GetValue<bool>());                       // the MCP schema as published
        Assert.Equal("get_stock", b["tools"]![0]!["name"]!.GetValue<string>());           // flat function tool
        Assert.Equal("""{"type":"function","name":"get_stock"}""", b["tool_choice"]!.ToJsonString());
        Assert.False(b["parallel_tool_calls"]!.GetValue<bool>());
        Assert.Equal(500, b["max_output_tokens"]!.GetValue<int>());
        Assert.Equal("none", b["reasoning"]!["effort"]!.GetValue<string>());
        Assert.Null(b["seed"]);
        Assert.Contains(r.Notes, n => n.Contains("seed not sent", StringComparison.Ordinal));
        Assert.Equal("IST has 18 units.", r.Text);
    }

    [Fact]
    public async Task Function_calls_reasoning_and_malformed_arguments_are_parsed_and_echoed()
    {
        var handler = new RecordingHandler((HttpStatusCode.OK, ToolCallResponse), (HttpStatusCode.OK, FinalResponse));
        var client = new OpenAiClient(Fixture.Endpoint("https://api.openai.invalid/v1", "gpt-6.3-astra"), handler);
        var first = await client.CompleteAsync(Fixture.Request(), Fixture.Ct);
        Assert.Equal(["call_A", "call_B"], first.ToolCalls.Select(c => c.Id));
        Assert.Equal("IST", first.ToolCalls[0].Arguments["warehouse"]!.GetValue<string>());
        Assert.True(first.ToolCalls[1].Arguments.ContainsKey("__raw"));                  // truncated JSON from the model is data
        Assert.Equal("Need stock for two warehouses.", first.Reasoning);
        Assert.Equal("tool_calls", first.StopReason);
        Assert.Equal(40, first.OutputTokens);

        await client.CompleteAsync(Fixture.FollowUp(first), Fixture.Ct);
        var input = handler.LastBody["input"]!.AsArray();
        var reasoning = input.Single(i => i?["type"]?.GetValue<string>() == "reasoning")!;
        Assert.Equal("gAAAA-opaque", reasoning["encrypted_content"]!.GetValue<string>());   // passed back with the tool outputs
        var outputs = input.Where(i => i?["type"]?.GetValue<string>() == "function_call_output").ToList();
        Assert.Equal(["call_A", "call_B"], outputs.Select(o => o!["call_id"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Api_errors_are_permanent_provider_failures()
    {
        var client = new OpenAiClient(Fixture.Endpoint("https://api.openai.invalid/v1", "gpt-x"),
            new RecordingHandler((HttpStatusCode.BadRequest, """{"error":{"message":"Unsupported parameter: 'temperature'","type":"invalid_request_error"}}""")));
        var ex = await Assert.ThrowsAsync<ModelProviderException>(() => client.CompleteAsync(Fixture.Request(), Fixture.Ct));
        Assert.False(ex.Transient);
        Assert.Equal(400, ex.StatusCode);
        Assert.Contains("temperature", ex.Message, StringComparison.Ordinal);
    }
}

public sealed class AnthropicClientTests
{
    // Documented shape: thinking block with signature, text, tool_use blocks (Messages API docs).
    private const string ToolUseResponse = """
        {"id":"msg_1","type":"message","role":"assistant","model":"claude-sonnet-5-5",
         "content":[
           {"type":"thinking","thinking":"Two lookups needed.","signature":"sig-opaque-123"},
           {"type":"text","text":"Let me check both."},
           {"type":"tool_use","id":"toolu_A","name":"get_stock","input":{"sku":"AB-1234","warehouse":"IST"}},
           {"type":"tool_use","id":"toolu_B","name":"get_stock","input":{"sku":"AB-1234","warehouse":"ESB"}}],
         "stop_reason":"tool_use","usage":{"input_tokens":300,"output_tokens":60}}
        """;

    private const string FinalResponse = """
        {"id":"msg_2","type":"message","role":"assistant","model":"claude-sonnet-5-5",
         "content":[{"type":"text","text":"IST has 18 units; ESB is unknown."}],"stop_reason":"end_turn","usage":{"input_tokens":400,"output_tokens":12}}
        """;

    [Fact]
    public async Task Request_follows_the_messages_api_and_api_version_rules()
    {
        var handler = new RecordingHandler((HttpStatusCode.OK, FinalResponse));
        var client = new AnthropicClient(Fixture.Endpoint("https://api.anthropic.invalid", "claude-sonnet-5-5"), handler: handler);
        var r = await client.CompleteAsync(Fixture.Request(new ToolChoice("required"), new ModelParameters { Temperature = 0, Seed = 1, ParallelToolCalls = false, Reasoning = "on" }), Fixture.Ct);

        var (_, url, headers, _) = handler.Requests[0];
        Assert.Equal("https://api.anthropic.invalid/v1/messages", url.ToString());
        Assert.Equal("test-key", headers["x-api-key"]);
        Assert.Equal("2026-10-21", headers["anthropic-version"]);
        var b = handler.LastBody;
        Assert.Equal("You are a test.", b["system"]!.GetValue<string>());
        Assert.Equal(16000, b["max_tokens"]!.GetValue<int>());                             // required by the API
        Assert.Null(b["temperature"]);                                                    // 2026-10-21 rejects it on every model
        Assert.Equal("""{"type":"any","disable_parallel_tool_use":true}""", b["tool_choice"]!.ToJsonString());
        Assert.Equal("adaptive", b["thinking"]!["type"]!.GetValue<string>());
        Assert.Equal("get_stock", b["tools"]![0]!["name"]!.GetValue<string>());
        Assert.NotNull(b["tools"]![0]!["input_schema"]);
        Assert.Contains(r.Notes, n => n.Contains("temperature 0 not sent", StringComparison.Ordinal));
        Assert.Contains(r.Notes, n => n.Contains("seed not sent", StringComparison.Ordinal));
        Assert.Contains(r.Notes, n => n.Contains("max_tokens is required", StringComparison.Ordinal));
        Assert.False(client.Capabilities.SupportsTemperature);
    }

    [Fact]
    public async Task An_older_api_version_still_sends_temperature()
    {
        var handler = new RecordingHandler((HttpStatusCode.OK, FinalResponse));
        var client = new AnthropicClient(Fixture.Endpoint("https://api.anthropic.invalid", "claude-haiku-4-5"), "2023-06-01", handler);
        await client.CompleteAsync(Fixture.Request(parameters: new ModelParameters { Temperature = 0.2 }), Fixture.Ct);
        Assert.Equal("2023-06-01", handler.Requests[0].Headers["anthropic-version"]);
        Assert.Equal(0.2, handler.LastBody["temperature"]!.GetValue<double>());
    }

    [Fact]
    public async Task Thinking_blocks_are_echoed_unchanged_and_results_share_one_user_message()
    {
        var handler = new RecordingHandler((HttpStatusCode.OK, ToolUseResponse), (HttpStatusCode.OK, FinalResponse));
        var client = new AnthropicClient(Fixture.Endpoint("https://api.anthropic.invalid", "claude-sonnet-5-5"), handler: handler);
        var first = await client.CompleteAsync(Fixture.Request(), Fixture.Ct);
        Assert.Equal(["toolu_A", "toolu_B"], first.ToolCalls.Select(c => c.Id));
        Assert.Equal("Let me check both.", first.Text);
        Assert.Equal("Two lookups needed.", first.Reasoning);
        Assert.Equal("tool_use", first.StopReason);

        await client.CompleteAsync(Fixture.FollowUp(first), Fixture.Ct);
        var messages = handler.LastBody["messages"]!.AsArray();
        Assert.Equal(3, messages.Count);                                                  // user, assistant, one user with both results
        var assistant = messages[1]!["content"]!.AsArray();
        Assert.Equal("sig-opaque-123", assistant[0]!["signature"]!.GetValue<string>());  // byte-for-byte, first block
        var results = messages[2]!["content"]!.AsArray();
        Assert.Equal(["toolu_A", "toolu_B"], results.Select(x => x!["tool_use_id"]!.GetValue<string>()));
        Assert.Null(results[0]!["is_error"]);
        Assert.True(results[1]!["is_error"]!.GetValue<bool>());
    }
}

public sealed class GeminiClientTests
{
    // Documented shape: parallel functionCalls, the signature only on the first one; thought summary part.
    private const string ToolCallResponse = """
        {"candidates":[{"content":{"role":"model","parts":[
            {"text":"Planning lookups.","thought":true},
            {"functionCall":{"name":"get_stock","args":{"sku":"AB-1234","warehouse":"IST"},"id":"fc-1"},"thoughtSignature":"sig-gem-1"},
            {"functionCall":{"name":"get_stock","args":{"sku":"AB-1234","warehouse":"ESB"},"id":"fc-2"}}]},
          "finishReason":"STOP"}],
         "usageMetadata":{"promptTokenCount":90,"candidatesTokenCount":20,"thoughtsTokenCount":15,"totalTokenCount":125},
         "modelVersion":"gemini-3.6-flash-001","responseId":"r1"}
        """;

    private const string FinalResponse = """
        {"candidates":[{"content":{"role":"model","parts":[{"text":"IST has 18."}]},"finishReason":"STOP"}],
         "usageMetadata":{"promptTokenCount":150,"candidatesTokenCount":5},"modelVersion":"gemini-3.6-flash-001"}
        """;

    [Fact]
    public async Task Request_uses_generate_content_with_translated_schemas_and_tool_config()
    {
        var handler = new RecordingHandler((HttpStatusCode.OK, FinalResponse));
        var client = new GeminiClient(Fixture.Endpoint("https://gemini.invalid/v1beta", "gemini-3.6-flash"), handler);
        var tool = new ToolSpec("get_stock", "Stock", JsonNode.Parse("""
            {"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object","additionalProperties":false,
             "properties":{"sku":{"$ref":"#/$defs/sku"},"note":{"type":["string","null"]}},"required":["sku"],
             "$defs":{"sku":{"type":"string","pattern":"^[A-Z]{2}-\\d{4}$"}}}
            """)!.AsObject());
        var r = await client.CompleteAsync(new ModelRequest
        {
            Messages = [ChatMessage.System("You are a test."), ChatMessage.User("Stock?")], Tools = [tool],
            ToolChoice = new ToolChoice("specific", "get_stock"), Parameters = new ModelParameters { Temperature = 0, Seed = 3, MaxTokens = 256, Reasoning = "off" },
        }, Fixture.Ct);

        var (_, url, headers, _) = handler.Requests[0];
        Assert.Equal("https://gemini.invalid/v1beta/models/gemini-3.6-flash:generateContent", url.ToString());
        Assert.Equal("test-key", headers["x-goog-api-key"]);
        var b = handler.LastBody;
        Assert.Equal("You are a test.", b["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>());
        var parameters = b["tools"]![0]!["functionDeclarations"]![0]!["parameters"]!;
        Assert.Equal("^[A-Z]{2}-\\d{4}$", parameters["properties"]!["sku"]!["pattern"]!.GetValue<string>());   // $ref inlined
        Assert.True(parameters["properties"]!["note"]!["nullable"]!.GetValue<bool>());
        Assert.Null(parameters["additionalProperties"]);
        Assert.Null(parameters["$schema"]);
        Assert.Equal("""{"mode":"ANY","allowedFunctionNames":["get_stock"]}""", b["toolConfig"]!["functionCallingConfig"]!.ToJsonString());
        Assert.Equal(3, b["generationConfig"]!["seed"]!.GetValue<int>());
        Assert.Equal(0, b["generationConfig"]!["thinkingConfig"]!["thinkingBudget"]!.GetValue<int>());
        Assert.Contains(r.Notes, n => n.Contains("dropped 'additionalProperties'", StringComparison.Ordinal));
        Assert.Contains(r.Notes, n => n.Contains("inlined #/$defs/sku", StringComparison.Ordinal));
        Assert.Contains(r.Notes, n => n.Contains("thinkingBudget 0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Thought_signatures_stay_in_their_part_and_results_go_back_in_call_order()
    {
        var handler = new RecordingHandler((HttpStatusCode.OK, ToolCallResponse), (HttpStatusCode.OK, FinalResponse));
        var client = new GeminiClient(Fixture.Endpoint("https://gemini.invalid/v1beta", "gemini-3.6-flash"), handler);
        var first = await client.CompleteAsync(Fixture.Request(), Fixture.Ct);
        Assert.Equal(["fc-1", "fc-2"], first.ToolCalls.Select(c => c.Id));
        Assert.Equal("Planning lookups.", first.Reasoning);
        Assert.Null(first.Text);                                                         // thoughts are not the answer
        Assert.Equal(35, first.OutputTokens);                                            // candidates + thoughts
        Assert.Equal("gemini-3.6-flash-001", first.ProviderModelId);

        await client.CompleteAsync(Fixture.FollowUp(first), Fixture.Ct);
        var contents = handler.LastBody["contents"]!.AsArray();
        Assert.Equal("sig-gem-1", contents[1]!["parts"]![1]!["thoughtSignature"]!.GetValue<string>());   // exact part
        var results = contents[2]!["parts"]!.AsArray();
        Assert.Equal("user", contents[2]!["role"]!.GetValue<string>());
        Assert.Equal(["fc-1", "fc-2"], results.Select(p => p!["functionResponse"]!["id"]!.GetValue<string>()));
        Assert.Equal("Error: unknown warehouse", results[1]!["functionResponse"]!["response"]!["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task Calls_without_api_ids_get_local_ids_that_are_never_sent_back()
    {
        const string noIds = """{"candidates":[{"content":{"role":"model","parts":[{"functionCall":{"name":"get_stock","args":{}}},{"functionCall":{"name":"get_stock","args":{}}}]},"finishReason":"STOP"}]}""";
        var handler = new RecordingHandler((HttpStatusCode.OK, noIds), (HttpStatusCode.OK, FinalResponse));
        var client = new GeminiClient(Fixture.Endpoint("https://gemini.invalid/v1beta", "gemini-2.5-flash"), handler);
        var first = await client.CompleteAsync(Fixture.Request(), Fixture.Ct);
        Assert.Equal(2, first.ToolCalls.Select(c => c.Id).Distinct().Count());
        await client.CompleteAsync(Fixture.FollowUp(first), Fixture.Ct);
        Assert.All(handler.LastBody["contents"]![2]!["parts"]!.AsArray(), p => Assert.Null(p!["functionResponse"]!["id"]));
    }

    [Fact]
    public async Task A_blocked_prompt_is_a_response_without_candidates()
    {
        var client = new GeminiClient(Fixture.Endpoint("https://gemini.invalid/v1beta", "gemini-x"),
            new RecordingHandler((HttpStatusCode.OK, """{"promptFeedback":{"blockReason":"SAFETY"},"usageMetadata":{"promptTokenCount":12}}""")));
        var r = await client.CompleteAsync(Fixture.Request(), Fixture.Ct);
        Assert.Equal("blocked:SAFETY", r.StopReason);
        Assert.Empty(r.ToolCalls);
    }
}

public sealed class SchemaTranslatorTests
{
    private static (JsonObject Schema, List<string> Notes) Gemini(string schema)
    {
        var notes = new List<string>();
        return (SchemaTranslator.ToGemini("t", JsonNode.Parse(schema)!.AsObject(), notes), notes);
    }

    [Fact]
    public void Recursive_references_stop_at_a_depth_limit_with_a_note()
    {
        var (s, notes) = Gemini("""{"type":"object","properties":{"node":{"$ref":"#/$defs/n"}},"$defs":{"n":{"type":"object","properties":{"child":{"$ref":"#/$defs/n"}}}}}""");
        Assert.NotNull(s["properties"]!["node"]);
        Assert.Contains(notes, n => n.Contains("too deeply nested", StringComparison.Ordinal));
    }

    [Fact]
    public void Keyword_rewrites_are_reported()
    {
        var (s, notes) = Gemini("""{"type":"object","properties":{"kind":{"const":"a"},"n":{"enum":[1,2]},"v":{"oneOf":[{"type":"string"},{"type":"integer"}]},"x":{"type":"integer","exclusiveMinimum":0}}}""");
        Assert.Equal("""["a"]""", s["properties"]!["kind"]!["enum"]!.ToJsonString());
        Assert.Null(s["properties"]!["n"]!["enum"]);
        Assert.Equal(2, s["properties"]!["v"]!["anyOf"]!.AsArray().Count);
        Assert.Null(s["properties"]!["x"]!["exclusiveMinimum"]);
        Assert.Equal(4, notes.Count);
    }

    [Fact]
    public void A_non_object_top_level_schema_is_reported()
    {
        var (s, notes) = Gemini("""{"type":"string"}""");
        Assert.Equal("object", s["type"]!.GetValue<string>());
        Assert.Single(notes);
    }

    [Fact]
    public void Supported_schemas_pass_unchanged() =>
        Assert.Empty(Gemini("""{"type":"object","properties":{"sku":{"type":"string","description":"SKU","minLength":1}},"required":["sku"]}""").Notes);
}

public sealed class ProviderNameRuleTests
{
    [Fact]
    public void Each_provider_maps_only_what_its_rules_reject()
    {
        string[] names = ["get_stock", "inventory.get-stock/v2", "9lives", new string('x', 100)];
        var openAi = new ToolNameMapper(names, ToolNameRules.OpenAi);
        var anthropic = new ToolNameMapper(names, ToolNameRules.Anthropic);
        var gemini = new ToolNameMapper(names, ToolNameRules.Gemini);
        var ollama = new ToolNameMapper(names, ToolNameRules.Unrestricted);

        Assert.Equal(["inventory.get-stock/v2", new string('x', 100)], openAi.Renamed.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["inventory.get-stock/v2"], anthropic.Renamed.Keys);               // 100 characters fit 128
        Assert.Contains("9lives", gemini.Renamed.Keys);                                 // must start with a letter or '_'
        Assert.Empty(ollama.Renamed);
        foreach (var mapper in new[] { openAi, anthropic, gemini })
            foreach (var n in names) Assert.Equal(n, mapper.ToMcp(mapper.ToProvider(n)));
    }
}
