using System.Text.Json.Nodes;

namespace McpSentinel.Providers;

/// <summary>
/// Anthropic Messages API (<c>POST /v1/messages</c>). Plain HTTP like every adapter (ADR-007: the exact bytes go into
/// the trace and cassette tests run through the same handler). Facts this adapter relies on, from the API docs
/// (checked 2026-12-17; not verified against the live API — no credentials, OQ-06):
/// <list type="bullet">
/// <item>Tool names <c>^[a-zA-Z0-9_-]{1,128}$</c>; <c>tool_choice</c> auto | any | tool | none, plus
/// <c>disable_parallel_tool_use</c>. Some current models reject <c>any</c>/<c>tool</c> with HTTP 400 — the capability
/// probe finds out per model.</item>
/// <item>API version <c>2026-10-21</c> rejects <c>temperature</c>/<c>top_p</c>/<c>top_k</c> on every model: they are left out
/// and the omission is recorded. With <c>2023-06-01</c> temperature is sent.</item>
/// <item>Assistant turns are echoed back verbatim (thinking blocks must be passed back unchanged during tool use);
/// tool results go in one user message as <c>tool_result</c> blocks with <c>is_error</c>.</item>
/// </list>
/// </summary>
public sealed class AnthropicClient : IModelClient
{
    public const string DefaultApiVersion = "2026-10-21";
    private const int DefaultMaxTokens = 16000;

    private readonly ProviderHttp _http;
    private readonly ProviderEndpoint _endpoint;
    private readonly string _apiVersion;

    public AnthropicClient(ProviderEndpoint endpoint, string? apiVersion = null, HttpMessageHandler? handler = null)
    {
        _endpoint = endpoint;
        _apiVersion = apiVersion ?? DefaultApiVersion;
        _http = new ProviderHttp(endpoint.Timeout, endpoint.MaxRetries, handler, headers =>
        {
            if (endpoint.ApiKey is not null) headers.Add("x-api-key", endpoint.ApiKey);
            headers.Add("anthropic-version", _apiVersion);
        });
    }

    public static Uri DefaultBaseUrl { get; } = new("https://api.anthropic.com");

    public string Provider => "anthropic";

    public string Model => _endpoint.Model;

    /// <summary>Sampling parameters are rejected from API version 2026-10-21 on (string order = date order).</summary>
    private bool SamplingRejected => string.CompareOrdinal(_apiVersion, "2026-10-21") >= 0;

    public ModelCapabilities Capabilities => _endpoint.Capabilities ?? new ModelCapabilities
    {
        ToolNames = ToolNameRules.Anthropic,
        SupportsSeed = false,
        SupportsTemperature = !SamplingRejected,
        Source = "adapter-default",
    };

    public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        var (body, notes) = BuildRequest(request);
        var (text, latency) = await _http.PostAsync(ProviderHttp.Combine(_endpoint.BaseUrl, "v1/messages"), body, cancellationToken).ConfigureAwait(false);
        return Parse(text, body, latency) with { Notes = notes };
    }

    public async Task<ModelIdentity> ResolveIdentityAsync(CancellationToken cancellationToken)
    {
        var (json, error) = await _http.GetJsonAsync(ProviderHttp.Combine(_endpoint.BaseUrl, $"v1/models/{Uri.EscapeDataString(Model)}"), cancellationToken).ConfigureAwait(false);
        if (json is null) return ModelIdentity.Unresolved(Provider, Model, $"models API failed: {error}");
        return new ModelIdentity(Provider, Model, json["id"]?.ToString(), null, "anthropic:/v1/models", json["display_name"]?.ToString());
    }

    internal (string Body, IReadOnlyList<string> Notes) BuildRequest(ModelRequest request)
    {
        var notes = new List<string>();
        var system = string.Join("\n\n", request.Messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text).Where(t => !string.IsNullOrEmpty(t)));
        var messages = new JsonArray();
        JsonArray? pendingResults = null;
        foreach (var m in request.Messages.Where(m => m.Role != ChatRole.System))
        {
            if (m.Role == ChatRole.Tool)
            {
                // All results of one assistant turn go back in a single user message.
                if (pendingResults is null)
                {
                    pendingResults = [];
                    messages.Add(new JsonObject { ["role"] = "user", ["content"] = pendingResults });
                }

                var result = new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = m.ToolCallId, ["content"] = m.Text ?? "" };
                if (m.IsError) result["is_error"] = true;
                pendingResults.Add(result);
                continue;
            }

            pendingResults = null;
            if (m.Role == ChatRole.Assistant)
            {
                messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = m.ProviderState is JsonArray blocks ? blocks.DeepClone() : AssistantBlocks(m) });
            }
            else
            {
                messages.Add(new JsonObject { ["role"] = "user", ["content"] = m.Text ?? "" });
            }
        }

        var req = new JsonObject { ["model"] = Model, ["max_tokens"] = request.Parameters.MaxTokens ?? DefaultMaxTokens };
        if (request.Parameters.MaxTokens is null) notes.Add($"max_tokens is required by the API: sent {DefaultMaxTokens} (no maxTokens configured)");
        if (system.Length > 0) req["system"] = system;
        req["messages"] = messages;

        if (request.Tools.Count > 0)
        {
            req["tools"] = new JsonArray([.. request.Tools.Select(t => (JsonNode)new JsonObject
            {
                ["name"] = t.Name, ["description"] = t.Description ?? "", ["input_schema"] = t.Parameters.DeepClone(),
            })]);
            var choice = request.ToolChoice.Mode switch
            {
                "required" => new JsonObject { ["type"] = "any" },
                "specific" => new JsonObject { ["type"] = "tool", ["name"] = request.ToolChoice.Tool },
                "none" => new JsonObject { ["type"] = "none" },
                _ => new JsonObject { ["type"] = "auto" },
            };
            if (request.Parameters.ParallelToolCalls == false && request.ToolChoice.Mode != "none") choice["disable_parallel_tool_use"] = true;
            req["tool_choice"] = choice;
        }

        if (request.Parameters.Temperature is { } temperature)
        {
            if (SamplingRejected) notes.Add($"temperature {temperature} not sent: API version {_apiVersion} rejects sampling parameters");
            else req["temperature"] = temperature;
        }

        if (request.Parameters.Seed is not null) notes.Add("seed not sent: the Messages API has no seed parameter");
        switch (request.Parameters.Reasoning)
        {
            case "on": req["thinking"] = new JsonObject { ["type"] = "adaptive" }; break;
            case "off": req["thinking"] = new JsonObject { ["type"] = "disabled" }; break;   // some models reject this (HTTP 400)
        }

        return (req.ToJsonString(), notes);
    }

    private static JsonArray AssistantBlocks(ChatMessage m)
    {
        var blocks = new JsonArray();
        if (!string.IsNullOrEmpty(m.Text)) blocks.Add(new JsonObject { ["type"] = "text", ["text"] = m.Text });
        foreach (var c in m.ToolCalls)
            blocks.Add(new JsonObject { ["type"] = "tool_use", ["id"] = c.Id, ["name"] = c.Name, ["input"] = c.Arguments.DeepClone() });
        return blocks;
    }

    internal static ModelResponse Parse(string text, string rawRequest, TimeSpan latency)
    {
        var root = ProviderHttp.ParseObject(text);
        if (root["type"]?.ToString() == "error")
            throw new ModelProviderException($"Provider returned an error: {ProviderHttp.Truncate(root["error"]?.ToJsonString() ?? text)}", transient: false);
        var content = root["content"] as JsonArray ?? throw new ModelProviderException("Anthropic response has no content.", transient: false);

        var texts = new List<string>();
        var thinking = new List<string>();
        var calls = new List<ModelToolCall>();
        foreach (var block in content.OfType<JsonObject>())
        {
            switch (block["type"]?.ToString())
            {
                case "text": texts.Add(block["text"]?.ToString() ?? ""); break;
                case "thinking": if (block["thinking"]?.ToString() is { Length: > 0 } t) thinking.Add(t); break;
                case "tool_use":
                    calls.Add(new ModelToolCall(block["id"]?.ToString() ?? $"toolu_{calls.Count}", block["name"]?.ToString() ?? "", ProviderHttp.ParseArguments(block["input"])));
                    break;
            }
        }

        return new ModelResponse
        {
            Text = texts.Count == 0 ? null : string.Concat(texts),
            ToolCalls = calls,
            StopReason = root["stop_reason"]?.ToString(),
            InputTokens = ProviderHttp.Int(root["usage"]?["input_tokens"]),
            OutputTokens = ProviderHttp.Int(root["usage"]?["output_tokens"]),
            ProviderModelId = root["model"]?.ToString(),
            Reasoning = thinking.Count == 0 ? null : string.Join("\n", thinking),
            ProviderState = content.DeepClone(),
            Latency = latency,
            RawRequest = rawRequest,
            RawResponse = text,
        };
    }
}
