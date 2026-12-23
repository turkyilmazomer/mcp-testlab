using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Evaluation.Generation;

/// <summary>Per-tool coverage (EVALUATION-SPEC §10 step 1). Dimensions: positive, negative, boundary, error-handling, multi-step.</summary>
public sealed record ToolCoverage
{
    public required string Tool { get; init; }
    public required IReadOnlyList<string> Scenarios { get; init; }
    public required IReadOnlyList<string> Covered { get; init; }
    public required IReadOnlyList<string> Missing { get; init; }

    /// <summary>Top-level input properties never given a value by any functional step or argument assertion.</summary>
    public required IReadOnlyList<string> UnexercisedProperties { get; init; }

    public bool ReadOnly { get; init; }
}

public sealed record CoverageReport(IReadOnlyList<ToolCoverage> Tools, IReadOnlyList<string> CriteriaWithoutAutomation, IReadOnlyList<string> UnknownTools);

/// <summary>Deterministic coverage analysis of existing scenarios against a tool catalog.</summary>
public static class CoverageAnalyzer
{
    public static readonly string[] Dimensions = ["positive", "negative", "boundary", "error-handling", "multi-step"];

    private static readonly HashSet<string> ToolAssertionTypes =
    [
        "tool-called", "tool-not-called", "tool-selected", "argument-exists", "argument-equals", "argument-contains", "argument-matches",
        "arguments-schema-valid", "execution-succeeded", "execution-failed", "result-contains", "result-equals", "result-matches", "result-schema",
    ];

    public static string Dimension(string scenarioType) => scenarioType switch
    {
        "negative" => "negative",
        "boundary" => "boundary",
        "error-handling" => "error-handling",
        "multi-step" => "multi-step",
        _ => "positive",   // tool-selection, functional, argument-validation
    };

    public static CoverageReport Analyze(IReadOnlyList<ToolDefinition> catalog, IEnumerable<ScenarioDocument> scenarios)
    {
        var list = scenarios.ToList();
        var known = catalog.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var unknown = new SortedSet<string>(StringComparer.Ordinal);
        var tools = new List<ToolCoverage>();

        foreach (var tool in catalog.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            var exercising = list.Where(s => ToolsOf(s).Contains(tool.Name)).ToList();
            var covered = exercising.Select(s => Dimension(s.Metadata.Type)).Distinct().ToHashSet(StringComparer.Ordinal);
            var used = exercising.SelectMany(s => ArgumentKeys(s, tool.Name)).ToHashSet(StringComparer.Ordinal);
            var properties = (tool.InputSchema?["properties"] as JsonObject)?.Select(p => p.Key) ?? [];
            tools.Add(new ToolCoverage
            {
                Tool = tool.Name,
                Scenarios = [.. exercising.Select(s => s.Metadata.Key).Order(StringComparer.Ordinal)],
                Covered = [.. Dimensions.Where(covered.Contains)],
                Missing = [.. Dimensions.Where(d => !covered.Contains(d))],
                UnexercisedProperties = [.. properties.Where(p => !used.Contains(p)).Order(StringComparer.Ordinal)],
                ReadOnly = IsReadOnly(tool),
            });
        }

        foreach (var s in list)
            foreach (var t in ToolsOf(s).Where(t => !known.Contains(t))) unknown.Add($"{s.Metadata.Key}: {t}");

        // The format requires every criterion to be either verified by assertions or marked manual, so "without
        // automation" means: manual, or verified only by unconfirmed (generated) expectations.
        var criteria = list.SelectMany(s => s.Spec.AcceptanceCriteria.Select(c => (s, c))
                .Where(x => x.c.IsManual || x.c.VerifiedBy.All(id => AllAssertions(x.s).FirstOrDefault(a => a.Id == id)?.Confirmed == false))
                .Select(x => $"{x.s.Metadata.Key}: {x.c.Id} ({(x.c.IsManual ? "manual" : "only unconfirmed expectations")})"))
            .Order(StringComparer.Ordinal).ToList();
        return new CoverageReport(tools, criteria, [.. unknown]);
    }

    private static IEnumerable<AssertionSpec> AllAssertions(ScenarioDocument s) =>
        s.Spec.Assertions.Concat(s.Spec.Setup.Concat(s.Spec.Steps).Concat(s.Spec.Teardown).SelectMany(st => st.Assertions));

    public static bool IsReadOnly(ToolDefinition tool) =>
        tool.Annotations?["readOnlyHint"] is JsonValue v && v.TryGetValue<bool>(out var ro) && ro;

    /// <summary>Tools a scenario exercises: functional step calls, tools named by assertions and sequences, listed agent tools.</summary>
    public static HashSet<string> ToolsOf(ScenarioDocument s)
    {
        var tools = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in s.Spec.Setup.Concat(s.Spec.Steps).Concat(s.Spec.Teardown)) tools.Add(step.Call);
        foreach (var a in s.Spec.Assertions)
        {
            if (a.Type == "tool-not-called") continue;   // naming a tool it must not call does not exercise it
            if (a.Tool is { } t && ToolAssertionTypes.Contains(a.Type)) tools.Add(t);
            foreach (var call in a.Config["calls"] as JsonArray ?? [])
                if (call?["tool"]?.GetValue<string>() is { } ct) tools.Add(ct);
            if (a.Type == "tool-set")
                foreach (var x in a.Config["tools"] as JsonArray ?? []) if (x?.GetValue<string>() is { } ts) tools.Add(ts);
        }

        return tools;
    }

    private static IEnumerable<string> ArgumentKeys(ScenarioDocument s, string tool)
    {
        foreach (var step in s.Spec.Steps.Where(st => st.Call == tool))
            foreach (var (k, _) in step.Arguments ?? []) yield return k;
        foreach (var a in s.Spec.Assertions.Where(a => a.Tool == tool && a.Type.StartsWith("argument-", StringComparison.Ordinal)))
            if (a.Config["path"]?.GetValue<string>() is { } path && path.StartsWith("$.", StringComparison.Ordinal))
                yield return path[2..].Split('.', '[')[0];
        foreach (var call in s.Spec.Assertions.SelectMany(a => a.Config["calls"] as JsonArray ?? []).OfType<JsonObject>().Where(c => c["tool"]?.GetValue<string>() == tool))
            foreach (var (k, _) in call["arguments"] as JsonObject ?? []) yield return k;
    }
}
