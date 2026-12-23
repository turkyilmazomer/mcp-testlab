using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios.Json;

namespace McpSentinel.Evaluation.Regression;

public enum CatalogChangeKind { Breaking, BehaviouralRisk, NonBreaking }

public sealed record CatalogChange(CatalogChangeKind Kind, string Tool, string Description);

/// <summary>Tool catalog diff (docs/EVALUATION-SPEC.md §11.4): what changed between two discoveries, and does it break consumers?</summary>
public static class CatalogDiff
{
    public static IReadOnlyList<CatalogChange> Compare(IReadOnlyList<ToolDefinition> baseline, IReadOnlyList<ToolDefinition> current)
    {
        var changes = new List<CatalogChange>();
        var before = baseline.GroupBy(t => t.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var after = current.GroupBy(t => t.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        foreach (var removed in before.Keys.Except(after.Keys))
            changes.Add(new(CatalogChangeKind.Breaking, removed, "Tool removed (or renamed)."));
        foreach (var added in after.Keys.Except(before.Keys))
            changes.Add(new(CatalogChangeKind.NonBreaking, added, "Tool added (may change model tool selection)."));

        foreach (var name in before.Keys.Intersect(after.Keys))
        {
            var b = before[name];
            var a = after[name];
            if (!string.Equals(b.Description, a.Description, StringComparison.Ordinal))
                changes.Add(new(CatalogChangeKind.BehaviouralRisk, name, "Description changed — models select tools by description; re-run agentic scenarios."));
            CompareInput(name, b.InputSchema as JsonObject, a.InputSchema as JsonObject, changes);
            CompareOutput(name, b.OutputSchema as JsonObject, a.OutputSchema as JsonObject, changes);
        }

        return [.. changes.OrderBy(c => c.Kind).ThenBy(c => c.Tool, StringComparer.Ordinal)];
    }

    private static void CompareInput(string tool, JsonObject? before, JsonObject? after, List<CatalogChange> changes)
    {
        var bp = Properties(before);
        var ap = Properties(after);
        var bReq = Required(before);
        var aReq = Required(after);

        foreach (var p in bp.Keys.Except(ap.Keys))
            changes.Add(new(CatalogChangeKind.Breaking, tool, $"Input property '{p}' removed."));
        foreach (var p in ap.Keys.Except(bp.Keys))
            changes.Add(aReq.Contains(p)
                ? new(CatalogChangeKind.Breaking, tool, $"New required input property '{p}'.")
                : new(CatalogChangeKind.NonBreaking, tool, $"Optional input property '{p}' added."));
        foreach (var p in aReq.Except(bReq).Where(bp.ContainsKey))
            changes.Add(new(CatalogChangeKind.Breaking, tool, $"Input property '{p}' became required."));
        foreach (var p in bp.Keys.Intersect(ap.Keys))
            CompareProperty(tool, "Input", p, bp[p], ap[p], changes);

        if (before?["additionalProperties"] is not JsonValue && after?["additionalProperties"] is JsonValue ap2 && ap2.ToJsonString() == "false")
            changes.Add(new(CatalogChangeKind.Breaking, tool, "Input schema now forbids additional properties."));
    }

    private static void CompareOutput(string tool, JsonObject? before, JsonObject? after, List<CatalogChange> changes)
    {
        if (before is null && after is not null) { changes.Add(new(CatalogChangeKind.NonBreaking, tool, "Output schema added.")); return; }
        if (before is not null && after is null) { changes.Add(new(CatalogChangeKind.Breaking, tool, "Output schema removed.")); return; }
        var bp = Properties(before);
        var ap = Properties(after);
        foreach (var p in bp.Keys.Except(ap.Keys))
            changes.Add(new(CatalogChangeKind.Breaking, tool, $"Output property '{p}' removed (breaks consumers of structured output)."));
        foreach (var p in bp.Keys.Intersect(ap.Keys))
            CompareProperty(tool, "Output", p, bp[p], ap[p], changes);
    }

    private static void CompareProperty(string tool, string side, string name, JsonNode? before, JsonNode? after, List<CatalogChange> changes)
    {
        var bt = before?["type"]?.ToJsonString();
        var at = after?["type"]?.ToJsonString();
        if (bt != at)
            changes.Add(new(CatalogChangeKind.Breaking, tool, $"{side} property '{name}' type changed from {bt ?? "unspecified"} to {at ?? "unspecified"}."));

        var be = (before?["enum"] as JsonArray)?.Select(v => JsonCanonicalizer.Canonicalize(v)).ToHashSet() ?? [];
        var ae = (after?["enum"] as JsonArray)?.Select(v => JsonCanonicalizer.Canonicalize(v)).ToHashSet() ?? [];
        var removed = be.Except(ae).ToList();
        if (removed.Count > 0 && ae.Count > 0)
            changes.Add(new(CatalogChangeKind.Breaking, tool, $"{side} property '{name}': enum value(s) removed: {string.Join(", ", removed)}."));
        var added = ae.Except(be).ToList();
        if (added.Count > 0 && be.Count > 0)
            changes.Add(new(CatalogChangeKind.NonBreaking, tool, $"{side} property '{name}': enum value(s) added: {string.Join(", ", added)}."));
        if (!string.Equals(before?["description"]?.ToString(), after?["description"]?.ToString(), StringComparison.Ordinal))
            changes.Add(new(CatalogChangeKind.BehaviouralRisk, tool, $"{side} property '{name}' description changed."));
    }

    private static Dictionary<string, JsonNode?> Properties(JsonObject? schema) =>
        (schema?["properties"] as JsonObject)?.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal) ?? new(StringComparer.Ordinal);

    private static HashSet<string> Required(JsonObject? schema) =>
        (schema?["required"] as JsonArray)?.Select(r => r?.ToString() ?? "").ToHashSet(StringComparer.Ordinal) ?? [];
}
