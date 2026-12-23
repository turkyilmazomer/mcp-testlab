using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using McpSentinel.Evaluation.Assertions;
using McpSentinel.Evaluation.Traces;

namespace McpSentinel.Evaluation.Conformance;

// M2.7: the rest of the lint catalogue (EVALUATION-SPEC §4.4). All advisory.

public static partial class ToolLint
{
    public static int MinDescriptionLength { get; set; } = 20;
    public static int MaxDescriptionLength { get; set; } = 2000;
    public static double NearDuplicateThreshold { get; set; } = 0.8;

    /// <summary>
    /// JSON Schema keywords every supported provider accepts as-is. The narrowest dialect is Gemini's OpenAPI subset;
    /// this set must equal <c>McpSentinel.Providers.SchemaTranslator</c>'s Gemini keyword set (checked by a test —
    /// Evaluation may not depend on Providers).
    /// </summary>
    public static readonly IReadOnlySet<string> PortableKeywords = new HashSet<string>(StringComparer.Ordinal)
    {
        "type", "format", "title", "description", "nullable", "enum", "items", "maxItems", "minItems", "properties", "required",
        "minProperties", "maxProperties", "minimum", "maximum", "minLength", "maxLength", "pattern", "example", "anyOf",
        "propertyOrdering", "default",
    };

    private static readonly HashSet<string> Ignorable = ["$schema", "$id", "$comment"];

    private static IEnumerable<LintFinding> ExtendedLint(IReadOnlyList<ToolDefinition> tools)
    {
        foreach (var t in tools)
        {
            var length = t.Description?.Trim().Length ?? 0;
            if (length > 0 && (length < MinDescriptionLength || length > MaxDescriptionLength))
                yield return new("TOOL-LINT-002", RuleLevel.Info, t.Name,
                    $"Description has {length} characters (expected {MinDescriptionLength}–{MaxDescriptionLength}): {(length < MinDescriptionLength ? "too short to tell the model when to use it" : "long descriptions dilute selection and cost tokens")}.");

            var keywords = SchemaKeywords(t.InputSchema).Where(k => !PortableKeywords.Contains(k) && !Ignorable.Contains(k)).Distinct().Order(StringComparer.Ordinal).ToList();
            if (keywords.Count > 0)
                yield return new("TOOL-LINT-005", RuleLevel.Info, t.Name,
                    $"Schema keywords some providers do not accept as-is: {string.Join(", ", keywords)} — they are rewritten or dropped for those providers (see adapter notes).");

            foreach (var (name, property) in t.InputSchema?["properties"] as JsonObject ?? [])
            {
                if (property?["enum"] is not JsonArray values || values.Count < 2) continue;
                var described = $"{property["description"]} {t.Description}";
                var unexplained = values.Select(v => v?.ToString() ?? "").Where(v => v.Length > 0 && !described.Contains(v, StringComparison.OrdinalIgnoreCase)).ToList();
                if (unexplained.Count > 0)
                    yield return new("TOOL-LINT-010", RuleLevel.Info, t.Name, $"Enum values of '{name}' are not explained in a description: {string.Join(", ", unexplained.Take(8))}.");
            }
        }

        // Near-duplicates: models choose between them by chance.
        for (var i = 0; i < tools.Count; i++)
            for (var j = i + 1; j < tools.Count; j++)
            {
                var similarity = Jaccard(Tokens(tools[i]), Tokens(tools[j]));
                if (similarity >= NearDuplicateThreshold)
                    yield return new("TOOL-LINT-006", RuleLevel.Warning, tools[i].Name,
                        $"Nearly identical to '{tools[j].Name}' (name+description similarity {similarity:0.00}) — the model may pick either.");
            }
    }

    private static IEnumerable<string> SchemaKeywords(JsonNode? node)
    {
        if (node is not JsonObject o) yield break;
        foreach (var (key, value) in o)
        {
            yield return key;
            switch (key)
            {
                case "properties" or "$defs" or "definitions" when value is JsonObject children:
                    foreach (var (_, child) in children)
                        foreach (var k in SchemaKeywords(child)) yield return k;
                    break;
                case "items" or "additionalProperties" or "not":
                    foreach (var k in SchemaKeywords(value)) yield return k;
                    break;
                case "anyOf" or "oneOf" or "allOf" when value is JsonArray list:
                    foreach (var item in list)
                        foreach (var k in SchemaKeywords(item)) yield return k;
                    break;
            }
        }
    }

    private static HashSet<string> Tokens(ToolDefinition t) =>
        Words().Matches($"{t.Name.Replace('_', ' ').Replace('-', ' ')} {t.Description}".ToLowerInvariant()).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);

    private static double Jaccard(HashSet<string> a, HashSet<string> b) =>
        a.Count == 0 && b.Count == 0 ? 0 : (double)a.Intersect(b).Count() / a.Union(b).Count();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Words();
}
