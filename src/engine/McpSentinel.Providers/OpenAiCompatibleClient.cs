using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace McpSentinel.Providers;

public sealed record OpenAiCompatibleOptions
{
    /// <summary>Base URL including the version segment, e.g. <c>http://127.0.0.1:11434/v1</c>.</summary>
    public required Uri Endpoint { get; init; }

    public required string Model { get; init; }
    public string? ApiKey { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>Retries for transient failures (429/5xx/network). Behavioural results are never retried.</summary>
    public int MaxRetries { get; init; } = 2;

    public ModelCapabilities? Capabilities { get; init; }

    /// <summary>Put the system prompt in front of the first user message instead of sending a system message.</summary>
    public bool MergeSystemIntoUser { get; init; }
}

/// <summary>
/// Chat Completions–style adapter for OpenAI-compatible endpoints (vLLM, LM Studio, Ollama /v1, gateways). Spike S2:
/// "OpenAI-compatible" is a family, not a contract — tool calls are read from the message regardless of
/// <c>finish_reason</c>, arguments are accepted as JSON object or JSON string, reasoning is kept separate.
/// </summary>
public sealed class OpenAiCompatibleClient : IModelClient
{
    private readonly ProviderHttp _http;
    private readonly OpenAiCompatibleOptions _options;

    public OpenAiCompatibleClient(OpenAiCompatibleOptions options, HttpMessageHandler? handler = null)
    {
        _options = options;
        _http = new ProviderHttp(options.Timeout, options.MaxRetries, handler, headers =>
        {
            if (options.ApiKey is not null) headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
        });
    }

    public string Provider => "openai-compatible";

    public string Model => _options.Model;

    public ModelCapabilities Capabilities => _options.Capabilities ?? new ModelCapabilities();

    public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        var body = BuildRequest(request);
        var (text, latency) = await _http.PostAsync(ProviderHttp.Combine(_options.Endpoint, "chat/completions"), body, cancellationToken).ConfigureAwait(false);
        var response = Parse(text, body, latency);
        return Merges(request) ? response with { Notes = [.. response.Notes, MergedNote] } : response;
    }

    internal const string MergedNote = "system message sent as the beginning of the first user message (mergeSystemIntoUser)";

    private bool Merges(ModelRequest request) =>
        _options.MergeSystemIntoUser && request.Messages.Any(m => m.Role == ChatRole.System) && request.Messages.Any(m => m.Role == ChatRole.User);

    private IEnumerable<ChatMessage> Conversation(ModelRequest request)
    {
        if (!Merges(request)) return request.Messages;
        var system = string.Join("\n\n", request.Messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text));
        var first = request.Messages.First(m => m.Role == ChatRole.User);
        return request.Messages.Where(m => m.Role != ChatRole.System).Select(m => ReferenceEquals(m, first) ? m with { Text = $"{system}\n\n{m.Text}" } : m);
    }

    internal string BuildRequest(ModelRequest request)
    {
        var messages = new JsonArray();
        foreach (var m in Conversation(request))
        {
            var msg = new JsonObject { ["role"] = m.Role.ToString().ToLowerInvariant() };
            switch (m.Role)
            {
                case ChatRole.Assistant when m.ToolCalls.Count > 0:
                    msg["content"] = m.Text ?? "";
                    msg["tool_calls"] = new JsonArray([.. m.ToolCalls.Select(c => (JsonNode)new JsonObject
                    {
                        ["id"] = c.Id,
                        ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Arguments.ToJsonString() },
                    })]);
                    break;
                case ChatRole.Tool:
                    msg["tool_call_id"] = m.ToolCallId;
                    msg["content"] = m.Text ?? "";
                    break;
                default:
                    msg["content"] = m.Text ?? "";
                    break;
            }

            messages.Add(msg);
        }

        var req = new JsonObject { ["model"] = _options.Model, ["messages"] = messages, ["stream"] = false };
        if (request.Tools.Count > 0)
        {
            req["tools"] = new JsonArray([.. request.Tools.Select(t => (JsonNode)new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.Description ?? "", ["parameters"] = t.Parameters.DeepClone() },
            })]);
            req["tool_choice"] = request.ToolChoice.Mode switch
            {
                "specific" => new JsonObject { ["type"] = "function", ["function"] = new JsonObject { ["name"] = request.ToolChoice.Tool } },
                var mode => mode,
            };
            if (request.Parameters.ParallelToolCalls is { } parallel) req["parallel_tool_calls"] = parallel;
        }

        // Spike S2: send sampling parameters explicitly; never inherit model defaults silently.
        if (request.Parameters.Temperature is { } t2) req["temperature"] = t2;
        if (request.Parameters.Seed is { } seed) req["seed"] = seed;
        if (request.Parameters.MaxTokens is { } max) req["max_tokens"] = max;
        if (request.Parameters.Reasoning == "off") req["reasoning_effort"] = "none";
        else if (request.Parameters.Reasoning == "on") req["reasoning_effort"] = "medium";
        return req.ToJsonString();
    }

    internal static ModelResponse Parse(string text, string rawRequest, TimeSpan latency)
    {
        var root = ProviderHttp.ParseObject(text);

        var choice = root["choices"]?[0];
        var message = choice?["message"] as JsonObject ?? throw new ModelProviderException("Provider response has no choices[0].message.", transient: false);
        var calls = new List<ModelToolCall>();
        var index = 0;
        foreach (var tc in message["tool_calls"] as JsonArray ?? [])
        {
            var fn = tc?["function"];
            var name = fn?["name"]?.GetValue<string>() ?? "";
            var args = ProviderHttp.ParseArguments(fn?["arguments"]);
            calls.Add(new ModelToolCall(tc?["id"]?.GetValue<string>() ?? $"call_{index}", name, args));
            index++;
        }

        return new ModelResponse
        {
            Text = message["content"] is JsonValue c && c.GetValueKind() == JsonValueKind.String ? c.GetValue<string>() : null,
            ToolCalls = calls,
            StopReason = choice?["finish_reason"]?.ToString(),
            InputTokens = root["usage"]?["prompt_tokens"]?.GetValue<int>(),
            OutputTokens = root["usage"]?["completion_tokens"]?.GetValue<int>(),
            ProviderModelId = root["model"]?.ToString(),
            Reasoning = (message["reasoning"] ?? message["reasoning_content"])?.ToString(),
            Latency = latency,
            RawRequest = rawRequest,
            RawResponse = text,
        };
    }
}
