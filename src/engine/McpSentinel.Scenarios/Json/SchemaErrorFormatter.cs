using System.Text.Json;
using System.Text.Json.Nodes;

namespace McpSentinel.Scenarios.Json;

/// <summary>
/// Turns raw JSON Schema results into messages a scenario author (often a tester, not a schema expert) can act on.
/// Uses the failing keyword's location in the schema: e.g. an <c>enum</c> failure lists the allowed values, an
/// <c>additionalProperties</c> failure names the unknown field. Container results ("did not match the subschema") are
/// dropped because a more specific leaf result always accompanies them.
/// </summary>
public static class SchemaErrorFormatter
{
    private static readonly HashSet<string> LeafKeywords =
    [
        "enum", "const", "pattern", "required", "additionalProperties", "unevaluatedProperties", "type", "minimum", "maximum",
        "exclusiveMinimum", "exclusiveMaximum", "minLength", "maxLength", "minItems", "maxItems", "uniqueItems", "minProperties",
        "maxProperties", "propertyNames", "oneOf", "anyOf", "not", "multipleOf", "format", "contains",
    ];

    public static IReadOnlyList<(string InstancePath, string Message)> Format(IReadOnlyList<SchemaError> errors, JsonNode schema, JsonNode? instance)
    {
        var result = new List<(string, string)>();
        foreach (var e in errors)
        {
            var keyword = LastSegment(e.SchemaPath);
            var schemaNode = Resolve(schema, e.SchemaPath, out var found);

            string? message;
            if (keyword is "additionalProperties" or "unevaluatedProperties")
            {
                message = $"Unknown field '{LastSegment(e.InstancePath)}'.";
            }
            else if (found && schemaNode is JsonValue v && v.GetValueKind() == JsonValueKind.False)
            {
                message = $"Field '{LastSegment(e.InstancePath)}' is not allowed here.";
            }
            else if (LeafKeywords.Contains(keyword))
            {
                message = Describe(keyword, e, schemaNode, Resolve(instance, e.InstancePath, out _));
            }
            else
            {
                continue; // container result
            }

            if (message is not null && !result.Contains((e.InstancePath, message))) result.Add((e.InstancePath, message));
        }

        // A oneOf/anyOf failure is only worth showing when nothing more specific was reported for that location.
        return [.. result.Where(r => !r.Item2.StartsWith("No alternative", StringComparison.Ordinal)
                                     || !result.Any(o => o.Item1.StartsWith(r.Item1, StringComparison.Ordinal) && !o.Item2.StartsWith("No alternative", StringComparison.Ordinal)))];
    }

    private static string? Describe(string keyword, SchemaError e, JsonNode? keywordValue, JsonNode? actual)
    {
        var field = LastSegment(e.InstancePath);
        var actualText = actual is null ? "null" : actual.ToJsonString();
        return keyword switch
        {
            "enum" => $"{actualText} is not allowed; expected one of: {string.Join(", ", (keywordValue as JsonArray ?? []).Select(x => x?.ToJsonString().Trim('"')))}.",
            "const" => $"Expected {keywordValue?.ToJsonString()}, found {actualText}.",
            "pattern" => $"{actualText} does not match the required format {keywordValue?.ToJsonString()}.",
            "required" => $"Missing required field '{field}'.",
            "additionalProperties" or "unevaluatedProperties" => $"Unknown field '{field}'.",
            "type" => $"Expected type {keywordValue?.ToJsonString()}, found {actualText}.",
            "propertyNames" => $"Invalid name '{field}'.",
            "oneOf" or "anyOf" => $"No alternative matched ({keyword}); check the allowed shapes for this field.",
            "not" => "This combination of fields is not allowed.",
            _ => string.IsNullOrWhiteSpace(e.Message) ? $"Constraint '{keyword}' violated." : e.Message,
        };
    }

    private static string LastSegment(string pointer)
    {
        var i = pointer.LastIndexOf('/');
        var seg = i < 0 ? pointer : pointer[(i + 1)..];
        return seg.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
    }

    private static JsonNode? Resolve(JsonNode? root, string pointer, out bool found)
    {
        found = true;
        var node = root;
        foreach (var raw in pointer.TrimStart('#').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var seg = raw.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            switch (node)
            {
                case JsonObject o when o.TryGetPropertyValue(seg, out var child):
                    node = child;
                    break;
                case JsonArray a when int.TryParse(seg, out var idx) && idx >= 0 && idx < a.Count:
                    node = a[idx];
                    break;
                default:
                    found = false;
                    return null;
            }
        }

        return node;
    }
}
