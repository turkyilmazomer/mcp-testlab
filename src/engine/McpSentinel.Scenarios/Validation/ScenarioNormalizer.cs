using System.Text.Json.Nodes;

namespace McpSentinel.Scenarios.Validation;

/// <summary>
/// Makes defaults explicit before hashing (docs/SCENARIO-FORMAT.md §16): a file that omits a default and one that states
/// it must produce the same content hash. The <c>platform</c> block is excluded from content.
/// </summary>
public static class ScenarioNormalizer
{
    public static JsonObject Normalize(JsonObject document)
    {
        var doc = document.DeepClone().AsObject();
        doc.Remove("platform");

        var metadata = doc["metadata"]!.AsObject();
        metadata.TryAdd("tags", new JsonArray());
        metadata.TryAdd("requirements", new JsonArray());
        metadata.TryAdd("priority", "medium");

        var spec = doc["spec"]!.AsObject();
        spec.TryAdd("acceptanceCriteria", new JsonArray());
        spec.TryAdd("assertions", new JsonArray());
        foreach (var a in spec["assertions"]!.AsArray()) DefaultAssertion(a!.AsObject());
        foreach (var section in new[] { "setup", "steps", "teardown" })
        {
            if (spec[section] is not JsonArray steps) continue;
            foreach (var step in steps)
            {
                var s = step!.AsObject();
                s.TryAdd("arguments", new JsonObject());
                s.TryAdd("continueOnError", false);
                s.TryAdd("assertions", new JsonArray());
                foreach (var a in s["assertions"]!.AsArray()) DefaultAssertion(a!.AsObject());
            }
        }

        if (spec["toolExecution"] is JsonObject te)
        {
            te.TryAdd("mode", "live");
            te.TryAdd("onUnmatched", "error");
            te.TryAdd("stubs", new JsonArray());
        }

        if (spec["agent"] is JsonObject agent)
        {
            agent.TryAdd("toolExposure", "all");
        }

        var evaluation = spec["evaluation"] as JsonObject ?? new JsonObject();
        spec["evaluation"] = evaluation;
        evaluation.TryAdd("trials", 1);
        evaluation.TryAdd("passPolicy", "all");
        evaluation.TryAdd("maxErroredRate", 0.2);
        evaluation.TryAdd("catalogMismatch", "warn");
        return doc;
    }

    // latency-under depends on environment load, judge is advisory by policy (ADR-016): advisory unless stated otherwise.
    private static void DefaultAssertion(JsonObject assertion) =>
        assertion.TryAdd("severity", assertion["type"]?.GetValue<string>() is "latency-under" or "judge" ? "advisory" : "blocking");
}
