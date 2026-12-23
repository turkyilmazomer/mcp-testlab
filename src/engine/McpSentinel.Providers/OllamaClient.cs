using System.Globalization;
using System.Text.Json.Nodes;

namespace McpSentinel.Providers;

/// <summary>
/// Ollama's native API (<c>POST /api/chat</c>, docs.ollama.com). Differences from its OpenAI-compatible API (spike S2):
/// arguments are JSON objects, results are matched by <c>tool_name</c> (the docs show no call id; 0.40.22 sends one), the finish reason is
/// <c>stop</c> even with tool calls, reasoning comes in <c>message.thinking</c> and can be switched with <c>think</c>.
/// There is no tool-choice or parallel-call control: requested values are not sent and the omission is noted.
/// Model identity: the content digest from <c>GET /api/tags</c>.
/// </summary>
public sealed class OllamaClient : IModelClient
{
    private readonly ProviderHttp _http;
    private readonly ProviderEndpoint _endpoint;

    public OllamaClient(ProviderEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        _endpoint = endpoint;
        _http = new ProviderHttp(endpoint.Timeout, endpoint.MaxRetries, handler, _ => { });
    }

    public static Uri DefaultBaseUrl { get; } = new("http://127.0.0.1:11434");

    public string Provider => "ollama";

    public string Model => _endpoint.Model;

    public ModelCapabilities Capabilities => _endpoint.Capabilities ?? new ModelCapabilities
    {
        ToolNames = ToolNameRules.Unrestricted,   // spike S2: names with '.', '/' and 86 characters were accepted
        SupportsSeed = true,
        Source = "adapter-default",
    };

    public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        var (body, notes) = BuildRequest(request);
        var (text, latency) = await _http.PostAsync(ProviderHttp.Combine(_endpoint.BaseUrl, "api/chat"), body, cancellationToken).ConfigureAwait(false);
        return Parse(text, body, latency) with { Notes = notes };
    }

    public async Task<ModelIdentity> ResolveIdentityAsync(CancellationToken cancellationToken)
    {
        var (json, error) = await _http.GetJsonAsync(ProviderHttp.Combine(_endpoint.BaseUrl, "api/tags"), cancellationToken).ConfigureAwait(false);
        if (json is null) return ModelIdentity.Unresolved(Provider, Model, $"/api/tags failed: {error}");
        var wanted = Model.Contains(':', StringComparison.Ordinal) ? Model : Model + ":latest";
        var entry = (json["models"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(m =>
            m["name"]?.ToString() is var n && (n == Model || n == wanted) || m["model"]?.ToString() is var x && (x == Model || x == wanted));
        if (entry is null) return ModelIdentity.Unresolved(Provider, Model, $"model '{Model}' is not installed on the Ollama server");
        var details = entry["details"];
        var note = details is null ? null : $"{details["family"]} {details["parameter_size"]} {details["quantization_level"]}".Trim();
        return new ModelIdentity(Provider, Model, entry["name"]?.ToString(), entry["digest"]?.ToString(), "ollama:/api/tags", note);
    }

    internal (string Body, IReadOnlyList<string> Notes) BuildRequest(ModelRequest request)
    {
        var notes = new List<string>();
        var messages = new JsonArray();
        foreach (var m in request.Messages)
        {
            var msg = new JsonObject { ["role"] = m.Role.ToString().ToLowerInvariant(), ["content"] = m.Text ?? "" };
            if (m.Role == ChatRole.Assistant)
            {
                if (m.ProviderState?["thinking"] is JsonValue thinking) msg["thinking"] = thinking.DeepClone();
                if (m.ToolCalls.Count > 0)
                    msg["tool_calls"] = new JsonArray([.. m.ToolCalls.Select(c => (JsonNode)new JsonObject
                    {
                        ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Arguments.DeepClone() },
                    })]);
            }
            else if (m.Role == ChatRole.Tool)
            {
                msg["tool_name"] = m.ToolName;
            }

            messages.Add(msg);
        }

        var req = new JsonObject { ["model"] = Model, ["messages"] = messages, ["stream"] = false };
        if (request.Tools.Count > 0)
        {
            req["tools"] = new JsonArray([.. request.Tools.Select(t => (JsonNode)new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.Description ?? "", ["parameters"] = t.Parameters.DeepClone() },
            })]);
            if (request.ToolChoice.Mode != "auto") notes.Add($"tool_choice '{request.ToolChoice.Mode}' not sent: the Ollama API has no tool-choice control");
            if (request.Parameters.ParallelToolCalls == false) notes.Add("parallel_tool_calls=false not sent: the Ollama API has no parallel-call control");
        }

        var options = new JsonObject { ["num_ctx"] = ContextWindow(req.ToJsonString().Length, request.Parameters.MaxTokens) };
        if (request.Parameters.Temperature is { } t) options["temperature"] = t;
        if (request.Parameters.Seed is { } seed) options["seed"] = seed;
        if (request.Parameters.MaxTokens is { } max) options["num_predict"] = max;
        req["options"] = options;
        if (request.Parameters.Reasoning is "on" or "off") req["think"] = request.Parameters.Reasoning == "on";
        return (req.ToJsonString(), notes);
    }

    /// <summary>
    /// The context window to ask for (<c>options.num_ctx</c>). Without it Ollama uses its small default (4096 on 0.40.22)
    /// and silently cuts a longer prompt to its last half, so a model asked about a 30-tool catalog never sees the
    /// catalog (observed: "truncating input prompt limit=2050 prompt=15230"). The prompt is estimated at two characters
    /// per token (JSON schemas tokenize densely: 67,169 characters were 29,699 tokens on qwen3), plus room for the answer,
    /// rounded up to a power of two so repeated calls reuse the loaded model. Ollama lowers a value above the model's
    /// trained context to that context itself.
    /// </summary>
    public static int ContextWindow(int requestCharacters, int? maxOutputTokens)
    {
        const int Minimum = 8192, Maximum = 131072;
        var needed = (long)requestCharacters / 2 + (maxOutputTokens ?? 4096) + 512;
        var window = Minimum;
        while (window < needed && window < Maximum) window *= 2;
        return window;
    }

    internal static ModelResponse Parse(string text, string rawRequest, TimeSpan latency)
    {
        var root = ProviderHttp.ParseObject(text);
        var message = root["message"] as JsonObject ?? throw new ModelProviderException("Ollama response has no message.", transient: false);
        var calls = new List<ModelToolCall>();
        foreach (var (tc, index) in (message["tool_calls"] as JsonArray ?? []).Select((c, i) => (c, i)))
        {
            var fn = tc?["function"];
            // The docs show no id, but Ollama 0.40.22 returns one (recorded cassette); synthesize one only when absent.
            var id = tc?["id"]?.ToString() ?? $"call_{index.ToString(CultureInfo.InvariantCulture)}";
            calls.Add(new ModelToolCall(id, fn?["name"]?.ToString() ?? "", ProviderHttp.ParseArguments(fn?["arguments"])));
        }

        var thinking = message["thinking"]?.ToString();
        return new ModelResponse
        {
            Text = message["content"]?.ToString() is { Length: > 0 } c ? c : null,
            ToolCalls = calls,
            StopReason = root["done_reason"]?.ToString(),
            InputTokens = ProviderHttp.Int(root["prompt_eval_count"]),
            OutputTokens = ProviderHttp.Int(root["eval_count"]),
            ProviderModelId = root["model"]?.ToString(),
            Reasoning = thinking,
            ProviderState = thinking is null ? null : new JsonObject { ["thinking"] = thinking },
            Latency = latency,
            RawRequest = rawRequest,
            RawResponse = text,
        };
    }
}
