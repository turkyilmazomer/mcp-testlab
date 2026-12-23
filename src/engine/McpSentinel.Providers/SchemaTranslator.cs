using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace McpSentinel.Providers;

/// <summary>
/// Rewrites a tool's JSON Schema into a provider's schema dialect and reports every change (ARCHITECTURE §7.2: the
/// translator rewrites or drops keywords and records a translation report). A changed schema means the model saw a
/// different contract than the MCP server published — that is a compatibility finding, never silent.
/// </summary>
public static class SchemaTranslator
{
    /// <summary>
    /// Gemini function declarations take an OpenAPI Schema subset (<c>parameters</c>). Keywords kept, per the API reference
    /// (checked 2026-12-17): type, format, title, description, nullable, enum (strings), items, min/maxItems, properties,
    /// required, min/maxProperties, minimum, maximum, min/maxLength, pattern, example, anyOf, propertyOrdering, default.
    /// </summary>
    private static readonly HashSet<string> GeminiKeywords =
    [
        "type", "format", "title", "description", "nullable", "enum", "items", "maxItems", "minItems", "properties", "required",
        "minProperties", "maxProperties", "minimum", "maximum", "minLength", "maxLength", "pattern", "example", "anyOf",
        "propertyOrdering", "default",
    ];

    private static readonly HashSet<string> SilentlyDropped = ["$schema", "$id", "$comment", "$defs", "definitions"];
    private const int MaxRefDepth = 8;

    public static JsonObject ToGemini(string tool, JsonObject schema, List<string> notes)
    {
        var defs = (schema["$defs"] ?? schema["definitions"]) as JsonObject;
        var result = Translate(schema, "$", defs, tool, notes, 0) as JsonObject ?? [];
        if (result["type"]?.ToString() != "object")
        {
            notes.Add($"{tool}: top-level schema is not type object; Gemini requires an object — wrapped as an empty object schema");
            return new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
        }

        return result;
    }

    private static JsonNode? Translate(JsonNode? node, string path, JsonObject? defs, string tool, List<string> notes, int depth)
    {
        if (node is not JsonObject o) return node?.DeepClone();

        if (o["$ref"]?.ToString() is { } reference)
        {
            var name = reference.StartsWith("#/$defs/", StringComparison.Ordinal) ? reference[8..]
                : reference.StartsWith("#/definitions/", StringComparison.Ordinal) ? reference[14..] : null;
            if (name is not null && defs?[name] is JsonObject target && depth < MaxRefDepth)
            {
                notes.Add($"{tool}: inlined {reference} at {path}");
                return Translate(target, path, defs, tool, notes, depth + 1);
            }

            notes.Add($"{tool}: unresolvable or too deeply nested {reference} at {path} replaced by an unconstrained object");
            return new JsonObject { ["type"] = "object" };
        }

        var result = new JsonObject();
        foreach (var (key, value) in o)
        {
            switch (key)
            {
                case "type" when value is JsonArray types:
                    var nonNull = types.Select(t => t?.ToString()).Where(t => t is not null and not "null").ToList();
                    if (nonNull.Count == 1)
                    {
                        result["type"] = nonNull[0];
                        if (nonNull.Count < types.Count) result["nullable"] = true;
                        notes.Add($"{tool}: type union at {path} rewritten as {nonNull[0]}{(nonNull.Count < types.Count ? " + nullable" : "")}");
                    }
                    else
                    {
                        result["anyOf"] = new JsonArray([.. nonNull.Select(t => (JsonNode)new JsonObject { ["type"] = t })]);
                        notes.Add($"{tool}: type union at {path} rewritten as anyOf");
                    }

                    break;
                case "const":
                    if (value is JsonValue cv && cv.GetValueKind() == JsonValueKind.String) result["enum"] = new JsonArray(cv.GetValue<string>());
                    notes.Add($"{tool}: const at {path} {(value is JsonValue c2 && c2.GetValueKind() == JsonValueKind.String ? "rewritten as a one-value enum" : "dropped (only string enums are supported)")}");
                    break;
                case "oneOf":
                    result["anyOf"] = new JsonArray([.. (value as JsonArray ?? []).Select((v, i) => Translate(v, $"{path}.oneOf[{i.ToString(CultureInfo.InvariantCulture)}]", defs, tool, notes, depth))]);
                    notes.Add($"{tool}: oneOf at {path} relaxed to anyOf (exclusivity is lost)");
                    break;
                case "enum" when value is JsonArray values && values.Any(v => v is not JsonValue sv || sv.GetValueKind() != JsonValueKind.String):
                    notes.Add($"{tool}: non-string enum at {path} dropped (Gemini enums are strings)");
                    break;
                case "properties" when value is JsonObject props:
                    result["properties"] = new JsonObject(props.Select(p => KeyValuePair.Create(p.Key, Translate(p.Value, $"{path}.{p.Key}", defs, tool, notes, depth))));
                    break;
                case "items":
                    result["items"] = Translate(value, $"{path}[]", defs, tool, notes, depth);
                    break;
                case "anyOf" when value is JsonArray any:
                    result["anyOf"] = new JsonArray([.. any.Select((v, i) => Translate(v, $"{path}.anyOf[{i.ToString(CultureInfo.InvariantCulture)}]", defs, tool, notes, depth))]);
                    break;
                default:
                    if (GeminiKeywords.Contains(key)) result[key] = value?.DeepClone();
                    else if (!SilentlyDropped.Contains(key)) notes.Add($"{tool}: dropped '{key}' at {path} (not supported by Gemini)");
                    break;
            }
        }

        return result;
    }
}
