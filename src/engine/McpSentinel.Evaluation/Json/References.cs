using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using McpSentinel.Evaluation.Traces;

namespace McpSentinel.Evaluation.Json;

/// <summary>
/// Resolves <c>${setup.&lt;id&gt;.…}</c>, <c>${steps.&lt;id&gt;.…}</c>, <c>${calls.&lt;alias&gt;.…}</c>, <c>${vars.&lt;name&gt;}</c>,
/// <c>${run.…}</c>, <c>${item.…}</c> (docs/SCENARIO-FORMAT.md §14). A string that is exactly one reference becomes the
/// referenced JSON value (keeping its type); references embedded in longer strings are substituted as text.
/// </summary>
public sealed partial class ReferenceResolver
{
    private readonly Dictionary<string, JsonObject> _calls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonNode?> _values = new(StringComparer.Ordinal);

    /// <summary>Registers a completed step/setup call under <c>setup.&lt;id&gt;</c> or <c>steps.&lt;id&gt;</c>.</summary>
    public void AddCall(string prefix, string id, JsonObject arguments, ToolCallOutcome outcome) =>
        _calls[$"{prefix}.{id}"] = new JsonObject { ["arguments"] = arguments.DeepClone(), ["result"] = outcome.ToDocument() };

    public void AddValue(string name, JsonNode? value) => _values[name] = value?.DeepClone();

    public JsonNode? Resolve(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.Select(kv => KeyValuePair.Create(kv.Key, Resolve(kv.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Resolve)]),
        JsonValue v when v.GetValueKind() == JsonValueKind.String => ResolveString(v.GetValue<string>()),
        _ => node?.DeepClone(),
    };

    private JsonNode? ResolveString(string text)
    {
        var whole = ReferenceRegex().Match(text);
        if (whole.Success && whole.Length == text.Length) return Lookup(whole.Groups["expr"].Value, text);
        return JsonValue.Create(ReferenceRegex().Replace(text, m =>
        {
            var v = Lookup(m.Groups["expr"].Value, m.Value);
            return v is JsonValue jv && jv.GetValueKind() == JsonValueKind.String ? jv.GetValue<string>() : v?.ToJsonString() ?? "";
        }));
    }

    private JsonNode? Lookup(string expr, string original)
    {
        if (_values.TryGetValue(expr, out var direct)) return direct?.DeepClone();

        var parts = expr.Split('.');
        if (parts.Length >= 2 && _calls.TryGetValue($"{parts[0]}.{parts[1]}", out var call))
        {
            JsonNode? node = call;
            foreach (var seg in parts.Skip(2))
            {
                node = node switch
                {
                    JsonObject o when o.TryGetPropertyValue(seg, out var child) => child,
                    JsonArray a when int.TryParse(seg, out var i) && i >= 0 && i < a.Count => a[i],
                    _ => throw new UnresolvedReferenceException($"Reference '{original}' could not be resolved at '{seg}'."),
                };
            }

            return node?.DeepClone();
        }

        throw new UnresolvedReferenceException($"Reference '{original}' refers to something that has not run or does not exist.");
    }

    [GeneratedRegex(@"\$\{(?<expr>(setup|steps|calls|vars|run|item)\.[A-Za-z0-9._-]+)\}")]
    private static partial Regex ReferenceRegex();
}

public sealed class UnresolvedReferenceException(string message) : Exception(message);
