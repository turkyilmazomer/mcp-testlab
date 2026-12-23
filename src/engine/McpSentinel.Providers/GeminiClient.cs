using System.Globalization;
using System.Text.Json.Nodes;

namespace McpSentinel.Providers;

/// <summary>
/// Google Gemini API, <c>models/{model}:generateContent</c>. Facts from the API docs (checked 2026-12-17; not verified
/// against the live API — no credentials, OQ-06). Google now labels generateContent "legacy, still supported" in favour
/// of its Interactions API; generateContent is used because it is fully documented and stable.
/// <list type="bullet">
/// <item>Schemas: OpenAPI subset → translated by <see cref="SchemaTranslator.ToGemini"/>, changes recorded as notes.</item>
/// <item><c>toolConfig.functionCallingConfig.mode</c> AUTO | ANY | NONE; a specific tool = ANY + <c>allowedFunctionNames</c>.
/// No parallel-call control.</item>
/// <item>Thought signatures must be returned in the exact part where they were received (HTTP 400 otherwise on Gemini 3
/// and later): the model's content is echoed back verbatim from <see cref="ChatMessage.ProviderState"/>.</item>
/// <item>Function results go back in one user content as <c>functionResponse</c> parts, in call order, matched by id.</item>
/// </list>
/// </summary>
public sealed class GeminiClient : IModelClient
{
    /// <summary>Gemini 2.5 issues no call ids; ids Sentinel makes up are never sent back to the API.</summary>
    private const string SyntheticIdPrefix = "sentinel-call-";

    private readonly ProviderHttp _http;
    private readonly ProviderEndpoint _endpoint;

    public GeminiClient(ProviderEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        _endpoint = endpoint;
        _http = new ProviderHttp(endpoint.Timeout, endpoint.MaxRetries, handler, headers =>
        {
            if (endpoint.ApiKey is not null) headers.Add("x-goog-api-key", endpoint.ApiKey);
        });
    }

    public static Uri DefaultBaseUrl { get; } = new("https://generativelanguage.googleapis.com/v1beta");

    public string Provider => "gemini";

    public string Model => _endpoint.Model;

    public ModelCapabilities Capabilities => _endpoint.Capabilities ?? new ModelCapabilities
    {
        ToolNames = ToolNameRules.Gemini,
        ReportsModelSnapshot = true,                 // response field modelVersion
        Source = "adapter-default",
    };

    public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        var (body, notes) = BuildRequest(request);
        var url = ProviderHttp.Combine(_endpoint.BaseUrl, $"models/{Uri.EscapeDataString(Model)}:generateContent");
        var (text, latency) = await _http.PostAsync(url, body, cancellationToken).ConfigureAwait(false);
        return Parse(text, body, latency) with { Notes = notes };
    }

    public async Task<ModelIdentity> ResolveIdentityAsync(CancellationToken cancellationToken)
    {
        var (json, error) = await _http.GetJsonAsync(ProviderHttp.Combine(_endpoint.BaseUrl, $"models/{Uri.EscapeDataString(Model)}"), cancellationToken).ConfigureAwait(false);
        if (json is null) return ModelIdentity.Unresolved(Provider, Model, $"models API failed: {error}");
        var version = json["version"]?.ToString();
        return new ModelIdentity(Provider, Model, json["name"]?.ToString() + (version is null ? "" : "@" + version), null, "gemini:models.get", json["displayName"]?.ToString());
    }

    internal (string Body, IReadOnlyList<string> Notes) BuildRequest(ModelRequest request)
    {
        var notes = new List<string>();
        var system = string.Join("\n\n", request.Messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text).Where(t => !string.IsNullOrEmpty(t)));
        var contents = new JsonArray();
        JsonArray? pendingResults = null;
        foreach (var m in request.Messages.Where(m => m.Role != ChatRole.System))
        {
            if (m.Role == ChatRole.Tool)
            {
                if (pendingResults is null)
                {
                    pendingResults = [];
                    contents.Add(new JsonObject { ["role"] = "user", ["parts"] = pendingResults });
                }

                var response = new JsonObject { [m.IsError ? "error" : "result"] = m.Text ?? "" };
                var fr = new JsonObject { ["name"] = m.ToolName, ["response"] = response };
                if (m.ToolCallId is { } id && !id.StartsWith(SyntheticIdPrefix, StringComparison.Ordinal)) fr["id"] = id;   // only ids the API issued
                pendingResults.Add(new JsonObject { ["functionResponse"] = fr });
                continue;
            }

            pendingResults = null;
            if (m.Role == ChatRole.Assistant)
            {
                contents.Add(m.ProviderState is JsonObject content ? content.DeepClone() : ModelContent(m));
            }
            else
            {
                contents.Add(new JsonObject { ["role"] = "user", ["parts"] = new JsonArray(new JsonObject { ["text"] = m.Text ?? "" }) });
            }
        }

        var req = new JsonObject();
        if (system.Length > 0) req["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = system }) };
        req["contents"] = contents;
        if (request.Tools.Count > 0)
        {
            req["tools"] = new JsonArray(new JsonObject
            {
                ["functionDeclarations"] = new JsonArray([.. request.Tools.Select(t => (JsonNode)new JsonObject
                {
                    ["name"] = t.Name, ["description"] = t.Description ?? "", ["parameters"] = SchemaTranslator.ToGemini(t.Name, t.Parameters, notes),
                })]),
            });
            var config = new JsonObject
            {
                ["mode"] = request.ToolChoice.Mode switch { "required" or "specific" => "ANY", "none" => "NONE", _ => "AUTO" },
            };
            if (request.ToolChoice.Mode == "specific") config["allowedFunctionNames"] = new JsonArray(request.ToolChoice.Tool);
            req["toolConfig"] = new JsonObject { ["functionCallingConfig"] = config };
            if (request.Parameters.ParallelToolCalls == false) notes.Add("parallel_tool_calls=false not sent: the Gemini API has no parallel-call control");
        }

        var generation = new JsonObject();
        if (request.Parameters.Temperature is { } t) generation["temperature"] = t;
        if (request.Parameters.Seed is { } seed) generation["seed"] = seed;
        if (request.Parameters.MaxTokens is { } max) generation["maxOutputTokens"] = max;
        switch (request.Parameters.Reasoning)
        {
            case "on": generation["thinkingConfig"] = new JsonObject { ["includeThoughts"] = true }; break;
            case "off":
                // Documented to disable thinking on Gemini 2.5; Gemini 3 and later cannot fully disable it and may reject this.
                generation["thinkingConfig"] = new JsonObject { ["thinkingBudget"] = 0 };
                notes.Add("reasoning off sent as thinkingBudget 0 (Gemini 2.5 semantics; later models may reject or only minimize thinking)");
                break;
        }

        if (generation.Count > 0) req["generationConfig"] = generation;
        return (req.ToJsonString(), notes);
    }

    private static JsonObject ModelContent(ChatMessage m)
    {
        var parts = new JsonArray();
        if (!string.IsNullOrEmpty(m.Text)) parts.Add(new JsonObject { ["text"] = m.Text });
        foreach (var c in m.ToolCalls) parts.Add(new JsonObject { ["functionCall"] = new JsonObject { ["name"] = c.Name, ["args"] = c.Arguments.DeepClone() } });
        return new JsonObject { ["role"] = "model", ["parts"] = parts };
    }

    internal static ModelResponse Parse(string text, string rawRequest, TimeSpan latency)
    {
        var root = ProviderHttp.ParseObject(text);
        if (root["error"] is JsonObject error)
            throw new ModelProviderException($"Provider returned an error: {ProviderHttp.Truncate(error.ToJsonString())}", transient: false);

        var usage = root["usageMetadata"];
        var output = ProviderHttp.Int(usage?["candidatesTokenCount"]) is { } cand ? cand + (ProviderHttp.Int(usage?["thoughtsTokenCount"]) ?? 0) : (int?)null;
        var candidate = (root["candidates"] as JsonArray)?.FirstOrDefault() as JsonObject;
        if (candidate is null)
        {
            // Prompt blocked: no candidate at all. A provider-side outcome, recorded as the stop reason.
            return new ModelResponse
            {
                StopReason = "blocked:" + (root["promptFeedback"]?["blockReason"]?.ToString() ?? "no-candidate"),
                InputTokens = ProviderHttp.Int(usage?["promptTokenCount"]),
                ProviderModelId = root["modelVersion"]?.ToString(),
                Latency = latency, RawRequest = rawRequest, RawResponse = text,
            };
        }

        var content = candidate["content"] as JsonObject;
        var texts = new List<string>();
        var thoughts = new List<string>();
        var calls = new List<ModelToolCall>();
        foreach (var part in (content?["parts"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (part["functionCall"] is JsonObject fc)
            {
                calls.Add(new ModelToolCall(fc["id"]?.ToString() ?? SyntheticIdPrefix + calls.Count.ToString(CultureInfo.InvariantCulture),
                    fc["name"]?.ToString() ?? "", ProviderHttp.ParseArguments(fc["args"])));
            }
            else if (part["text"]?.ToString() is { } t)
            {
                (part["thought"] is JsonValue th && th.TryGetValue<bool>(out var isThought) && isThought ? thoughts : texts).Add(t);
            }
        }

        return new ModelResponse
        {
            Text = texts.Count == 0 ? null : string.Concat(texts),
            ToolCalls = calls,
            StopReason = candidate["finishReason"]?.ToString(),
            InputTokens = ProviderHttp.Int(usage?["promptTokenCount"]),
            OutputTokens = output,
            ProviderModelId = root["modelVersion"]?.ToString(),
            Reasoning = thoughts.Count == 0 ? null : string.Join("\n", thoughts),
            ProviderState = content?.DeepClone(),
            Latency = latency,
            RawRequest = rawRequest,
            RawResponse = text,
        };
    }
}
