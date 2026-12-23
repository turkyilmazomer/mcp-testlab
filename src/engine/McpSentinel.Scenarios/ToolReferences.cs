using System.Text.Json.Nodes;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Scenarios;

/// <summary>How a scenario refers to a tool (DATABASE-DESIGN §5.5 ScenarioVersionToolRefs).</summary>
public enum ToolRefKind
{
    /// <summary>An assertion expects it to be called (or checks its arguments, result or execution).</summary>
    Expected,

    /// <summary>An assertion forbids calling it.</summary>
    Forbidden,

    /// <summary>A tool-set assertion allows it without requiring it.</summary>
    Allowed,

    /// <summary>The scenario stubs it.</summary>
    Stubbed,

    /// <summary>A setup, step or teardown calls it directly.</summary>
    Step,

    /// <summary>The agent is given exactly these tools.</summary>
    Exposed,
}

public sealed record ToolReference(string Tool, ToolRefKind Kind);

/// <summary>
/// Every tool a scenario names, and how: the input of impact analysis when a server's catalog changes ("which scenarios
/// use the tool that was removed or changed?") and of coverage. Pure; the same answer in the CLI and the platform.
/// </summary>
public static class ToolReferences
{
    public static IReadOnlyList<ToolReference> Of(ScenarioDocument scenario)
    {
        var refs = new HashSet<ToolReference>();
        var spec = scenario.Spec;
        foreach (var step in spec.Setup.Concat(spec.Steps).Concat(spec.Teardown))
            if (!string.IsNullOrEmpty(step.Call)) refs.Add(new(step.Call, ToolRefKind.Step));
        foreach (var stub in spec.ToolExecution?.Stubs ?? []) refs.Add(new(stub.Tool, ToolRefKind.Stubbed));
        foreach (var tool in spec.Agent?.Tools ?? []) refs.Add(new(tool, ToolRefKind.Exposed));
        foreach (var assertion in spec.Assertions.Concat(spec.Steps.Concat(spec.Setup).Concat(spec.Teardown).SelectMany(s => s.Assertions)))
            Add(refs, assertion);
        return [.. refs.OrderBy(r => r.Tool, StringComparer.Ordinal).ThenBy(r => r.Kind)];
    }

    private static void Add(HashSet<ToolReference> refs, AssertionSpec assertion)
    {
        var config = assertion.Config;
        if (assertion.Type == "tool-set")
        {
            Names(config["required"], ToolRefKind.Expected);
            Names(config["allowed"], ToolRefKind.Allowed);
            Names(config["forbidden"], ToolRefKind.Forbidden);
            return;
        }

        if (assertion.Tool is { } tool) refs.Add(new(tool, assertion.Type == "tool-not-called" ? ToolRefKind.Forbidden : ToolRefKind.Expected));
        foreach (var call in config["calls"] as JsonArray ?? [])
            if (call?["tool"] is JsonValue v && v.TryGetValue<string>(out var name)) refs.Add(new(name, ToolRefKind.Expected));

        void Names(JsonNode? list, ToolRefKind kind)
        {
            foreach (var item in list as JsonArray ?? [])
                if (item is JsonValue v && v.TryGetValue<string>(out var name)) refs.Add(new(name, kind));
        }
    }
}
