using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace McpSentinel.Providers;

/// <summary>
/// OpenAI Responses API (<c>POST /v1/responses</c>), used statelessly. Why Responses and not Chat Completions (API docs,
/// checked 2026-12-17): Chat Completions remains supported, but from GPT-5.4 it allows tool calling only with
/// <c>reasoning_effort: none</c>, and some current models require Responses for tool calling. Not verified against the
/// live API (no credentials, OQ-06).
/// <list type="bullet">
/// <item><c>store: false</c> + <c>include: ["reasoning.encrypted_content"]</c>: nothing is kept at OpenAI, and reasoning items —
/// which must be passed back with tool outputs — are echoed verbatim from <see cref="ChatMessage.ProviderState"/>.</item>
/// <item>Function tools are sent with <c>strict: false</c>: the MCP schema is evaluated as published; strict mode would
/// require rewriting it (all properties required, no additional properties).</item>
/// <item>Arguments arrive as a JSON string; tool results go back as <c>function_call_output</c> items by <c>call_id</c>.</item>
/// </list>
/// </summary>
public sealed class OpenAiClient : IModelClient
{
    private readonly ProviderHttp _http;
    private readonly ProviderEndpoint _endpoint;

    public OpenAiClient(ProviderEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        _endpoint = endpoint;
        _http = new ProviderHttp(endpoint.Timeout, endpoint.MaxRetries, handler, headers =>
        {
            if (endpoint.ApiKey is not null) headers.Authorization = new AuthenticationHeaderValue("Bearer", endpoint.ApiKey);
        });
    }

    public static Uri DefaultBaseUrl { get; } = new("https://api.openai.com/v1");

    public string Provider => "openai";

    public string Model => _endpoint.Model;

    public ModelCapabilities Capabilities => _endpoint.Capabilities ?? new ModelCapabilities
    {
        ToolNames = ToolNameRules.OpenAi,
        SupportsSeed = false,
        Source = "adapter-default",
    };

    public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        var (body, notes) = BuildRequest(request);
        var (text, latency) = await _http.PostAsync(ProviderHttp.Combine(_endpoint.BaseUrl, "responses"), body, cancellationToken).ConfigureAwait(false);
        return Parse(text, body, latency) with { Notes = notes };
    }

    public async Task<ModelIdentity> ResolveIdentityAsync(CancellationToken cancellationToken)
    {
        var (json, error) = await _http.GetJsonAsync(ProviderHttp.Combine(_endpoint.BaseUrl, $"models/{Uri.EscapeDataString(Model)}"), cancellationToken).ConfigureAwait(false);
        if (json is null) return ModelIdentity.Unresolved(Provider, Model, $"models API failed: {error}");
        return new ModelIdentity(Provider, Model, json["id"]?.ToString(), null, "openai:/v1/models", null);
    }

    internal (string Body, IReadOnlyList<string> Notes) BuildRequest(ModelRequest request)
    {
        var notes = new List<string>();
        var instructions = string.Join("\n\n", request.Messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text).Where(t => !string.IsNullOrEmpty(t)));
        var input = new JsonArray();
        foreach (var m in request.Messages.Where(m => m.Role != ChatRole.System))
        {
            switch (m.Role)
            {
                case ChatRole.Assistant when m.ProviderState is JsonArray items:
                    foreach (var item in items) input.Add(item?.DeepClone());
                    break;
                case ChatRole.Assistant:
                    if (!string.IsNullOrEmpty(m.Text)) input.Add(new JsonObject { ["role"] = "assistant", ["content"] = m.Text });
                    foreach (var c in m.ToolCalls)
                        input.Add(new JsonObject { ["type"] = "function_call", ["call_id"] = c.Id, ["name"] = c.Name, ["arguments"] = c.Arguments.ToJsonString() });
                    break;
                case ChatRole.Tool:
                    input.Add(new JsonObject { ["type"] = "function_call_output", ["call_id"] = m.ToolCallId, ["output"] = m.Text ?? "" });
                    break;
                default:
                    input.Add(new JsonObject { ["role"] = "user", ["content"] = m.Text ?? "" });
                    break;
            }
        }

        var req = new JsonObject { ["model"] = Model };
        if (instructions.Length > 0) req["instructions"] = instructions;
        req["input"] = input;
        req["store"] = false;
        req["include"] = new JsonArray("reasoning.encrypted_content");
        if (request.Tools.Count > 0)
        {
            req["tools"] = new JsonArray([.. request.Tools.Select(t => (JsonNode)new JsonObject
            {
                ["type"] = "function", ["name"] = t.Name, ["description"] = t.Description ?? "", ["parameters"] = t.Parameters.DeepClone(), ["strict"] = false,
            })]);
            req["tool_choice"] = request.ToolChoice.Mode switch
            {
                "specific" => new JsonObject { ["type"] = "function", ["name"] = request.ToolChoice.Tool },
                var mode => mode,
            };
            if (request.Parameters.ParallelToolCalls is { } parallel) req["parallel_tool_calls"] = parallel;
        }

        if (request.Parameters.Temperature is { } t) req["temperature"] = t;
        if (request.Parameters.MaxTokens is { } max) req["max_output_tokens"] = max;
        if (request.Parameters.Seed is not null) notes.Add("seed not sent: the Responses API has no seed parameter");
        switch (request.Parameters.Reasoning)
        {
            case "on": req["reasoning"] = new JsonObject { ["effort"] = "medium" }; break;
            case "off": req["reasoning"] = new JsonObject { ["effort"] = "none" }; break;
        }

        return (req.ToJsonString(), notes);
    }

    internal static ModelResponse Parse(string text, string rawRequest, TimeSpan latency)
    {
        var root = ProviderHttp.ParseObject(text);
        if (root["error"] is JsonObject error)
            throw new ModelProviderException($"Provider returned an error: {ProviderHttp.Truncate(error.ToJsonString())}", transient: false);
        var output = root["output"] as JsonArray ?? throw new ModelProviderException("OpenAI response has no output.", transient: false);

        var texts = new List<string>();
        var reasoning = new List<string>();
        var calls = new List<ModelToolCall>();
        foreach (var item in output.OfType<JsonObject>())
        {
            switch (item["type"]?.ToString())
            {
                case "message":
                    foreach (var part in (item["content"] as JsonArray ?? []).OfType<JsonObject>())
                        if (part["type"]?.ToString() == "output_text") texts.Add(part["text"]?.ToString() ?? "");
                    break;
                case "function_call":
                    calls.Add(new ModelToolCall(item["call_id"]?.ToString() ?? $"call_{calls.Count.ToString(CultureInfo.InvariantCulture)}",
                        item["name"]?.ToString() ?? "", ProviderHttp.ParseArguments(item["arguments"])));
                    break;
                case "reasoning":
                    foreach (var s in (item["summary"] as JsonArray ?? []).OfType<JsonObject>())
                        if (s["text"]?.ToString() is { Length: > 0 } st) reasoning.Add(st);
                    break;
            }
        }

        var status = root["status"]?.ToString();
        var stop = status == "incomplete" ? root["incomplete_details"]?["reason"]?.ToString() ?? "incomplete" : calls.Count > 0 ? "tool_calls" : status;
        return new ModelResponse
        {
            Text = texts.Count == 0 ? null : string.Concat(texts),
            ToolCalls = calls,
            StopReason = stop,
            InputTokens = ProviderHttp.Int(root["usage"]?["input_tokens"]),
            OutputTokens = ProviderHttp.Int(root["usage"]?["output_tokens"]),
            ProviderModelId = root["model"]?.ToString(),
            Reasoning = reasoning.Count == 0 ? null : string.Join("\n", reasoning),
            ProviderState = output.DeepClone(),
            Latency = latency,
            RawRequest = rawRequest,
            RawResponse = text,
        };
    }
}
