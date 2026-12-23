using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios;

namespace McpSentinel.Evaluation.Tests;

/// <summary>
/// M1 acceptance criterion 4 — regression of Sentinel itself (ARCHITECTURE §18): real recorded traces are re-evaluated
/// on every build and must reproduce the stored verdicts exactly. A change here means evaluation semantics changed:
/// either a bug, or an intended change that must be reviewed and the expectation updated deliberately.
/// </summary>
public sealed class GoldenTraceTests
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    public static TheoryData<string> Cases() => ["qwen3-lookup-pass", "scripted-wrong-tool-fail"];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Stored_traces_reproduce_their_verdicts(string name)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Golden");
        var trace = JsonSerializer.Deserialize<ExecutionTrace>(File.ReadAllText(Path.Combine(dir, name + ".trace.json")), Options)!;
        var expected = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, name + ".expected.json")))!;
        var scenario = DocumentLoader.LoadScenarioFile(Path.Combine(Samples.Root, expected["scenario"]!.GetValue<string>())).Value!.Document;

        var actual = new ItemEvaluator().Evaluate(scenario, trace);

        Assert.Equal(expected["outcome"]!.GetValue<string>(), Kebab(actual.Outcome.ToString()));
        Assert.Equal(
            expected["assertions"]!.AsArray().Select(a => $"{a!["id"]} {a["outcome"]} {a["message"]}"),
            actual.Assertions.Select(a => $"{a.AssertionId} {Kebab(a.Outcome.ToString())} {a.Message}"));
        Assert.Equal(
            expected["criteria"]!.AsArray().Select(c => $"{c!["id"]} {c["status"]}"),
            actual.Criteria.Select(c => $"{c.Id} {c.Status}"));
        Assert.Equal(expected["failureCategories"]!.AsArray().Select(c => c!.GetValue<string>()), actual.FailureCategories);
    }

    private static string Kebab(string pascal) => JsonNamingPolicy.KebabCaseLower.ConvertName(pascal);
}

internal static class Samples
{
    public static string Root
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && !File.Exists(Path.Combine(d.FullName, "Directory.Packages.props"))) d = d.Parent;
            return d!.FullName;
        }
    }
}
