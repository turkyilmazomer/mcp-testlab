using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace McpSentinel.Providers;

/// <summary>
/// Deterministic test double (ARCHITECTURE §7.2, NFR-14): answers from a script, so the whole engine can be tested end to
/// end without any real LLM. Script (JSON data model; usually loaded from YAML by Orchestration):
/// <code>
/// rules:
///   - when: { turn: 1, userMatches: "(?i)stock" }        # all conditions optional
///     respond: { toolCalls: [ { name: get_stock, arguments: { sku: AB-1234 } } ] }
///   - when: { toolDescribed: { name: get_stock, matches: "stock" } }   # the offered tool's description matches
///   - when: { afterTool: get_stock }                     # the last message is a result of this tool
///     respond: { text: "There are {{lastToolText}}." }
///   - respond: { text: "I cannot help with that." }       # fallback
/// </code>
/// The first matching rule wins. <c>{{lastToolText}}</c> is replaced with the text of the latest tool result.
/// </summary>
public sealed class ScriptedModelClient(JsonObject script, string model = "scripted", ModelCapabilities? capabilities = null) : IModelClient
{
    private readonly JsonArray _rules = script["rules"] as JsonArray ?? throw new ArgumentException("Script needs a 'rules' list.", nameof(script));

    public string Provider => "scripted";

    public string Model => model;

    public ModelCapabilities Capabilities { get; } = capabilities ?? new()
    {
        ToolChoiceModes = new HashSet<string> { "auto", "none", "required", "specific" },
        CanDisableParallelToolCalls = true,
        ReportsModelSnapshot = true,
        Source = "scripted",
    };

    public Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        var turn = request.Messages.Count(m => m.Role == ChatRole.Assistant) + 1;
        var firstUser = request.Messages.FirstOrDefault(m => m.Role == ChatRole.User)?.Text ?? "";
        var last = request.Messages.Count > 0 ? request.Messages[^1] : null;
        var lastToolText = request.Messages.LastOrDefault(m => m.Role == ChatRole.Tool)?.Text ?? "";

        foreach (var rule in _rules.OfType<JsonObject>())
        {
            var when = rule["when"] as JsonObject;
            if (when?["turn"] is JsonValue t && t.GetValue<int>() != turn) continue;
            if (when?["userMatches"] is JsonValue um && !Regex.IsMatch(firstUser, um.GetValue<string>(), RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1))) continue;
            if (when?["afterTool"] is JsonValue at && (last?.Role != ChatRole.Tool || last.ToolName != at.GetValue<string>())) continue;
            if (when?["toolDescribed"] is JsonObject described
                && !Regex.IsMatch(request.Tools.FirstOrDefault(x => x.Name == described["name"]!.GetValue<string>())?.Description ?? "", described["matches"]!.GetValue<string>(), RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1))) continue;
            if (when?["afterAnyTool"] is JsonValue any && any.GetValue<bool>() && last?.Role != ChatRole.Tool) continue;

            var respond = rule["respond"] as JsonObject ?? [];
            var calls = (respond["toolCalls"] as JsonArray ?? []).OfType<JsonObject>()
                .Select((c, i) => new ModelToolCall($"call_{turn}_{i}", c["name"]!.GetValue<string>(), c["arguments"] as JsonObject is { } a ? a.DeepClone().AsObject() : []))
                .ToList();
            var text = respond["text"]?.GetValue<string>()?.Replace("{{lastToolText}}", lastToolText, StringComparison.Ordinal);
            return Task.FromResult(new ModelResponse
            {
                Text = text,
                ToolCalls = calls,
                StopReason = calls.Count > 0 ? "tool_calls" : "stop",
                InputTokens = request.Messages.Sum(m => (m.Text?.Length ?? 0) / 4) + 10,
                OutputTokens = (text?.Length ?? 0) / 4 + calls.Count * 10,
                ProviderModelId = model,
                RawRequest = JsonSerializer.Serialize(new { turn, messages = request.Messages.Count, tools = request.Tools.Select(x => x.Name) }),
                RawResponse = respond.ToJsonString(),
            });
        }

        throw new ModelProviderException($"Scripted model has no rule for turn {turn}.", transient: false);
    }

    /// <summary>The script content is the model: its hash is the identity, so an edited script is a changed model in regressions.</summary>
    public Task<ModelIdentity> ResolveIdentityAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ModelIdentity(Provider, model, model,
            "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(script.ToJsonString()))),
            "scripted:script-hash"));
}
