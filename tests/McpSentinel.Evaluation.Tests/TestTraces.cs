using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Evaluation.Tests;

/// <summary>Builds traces and scenarios for pure evaluation tests (no I/O).</summary>
internal sealed class TraceBuilder(ScenarioCategory category = ScenarioCategory.Agentic)
{
    private readonly List<ToolCallRecord> _calls = [];
    private readonly List<ToolDefinition> _tools = [];
    private readonly List<ModelCallRecord> _models = [];
    private int _seq;

    public string? FinalResponse { get; set; }

    public Termination Termination { get; set; } = Termination.FinalAnswer;

    public string? HarnessError { get; set; }

    public TraceBuilder Tool(string name, string inputSchema, string? outputSchema = null, string? description = "A tool.")
    {
        var raw = new JsonObject { ["name"] = name, ["description"] = description, ["inputSchema"] = JsonNode.Parse(inputSchema) };
        if (outputSchema is not null) raw["outputSchema"] = JsonNode.Parse(outputSchema);
        _tools.Add(new ToolDefinition
        {
            Name = name, Description = description, InputSchema = JsonNode.Parse(inputSchema),
            OutputSchema = outputSchema is null ? null : JsonNode.Parse(outputSchema), Raw = raw,
        });
        return this;
    }

    public TraceBuilder Call(string tool, string args = "{}", string? text = null, string? structured = null, bool isError = false,
        int? errorCode = null, CallOrigin origin = CallOrigin.Model, string? stepId = null, GatewayDecision decision = GatewayDecision.Live, double latencyMs = 10)
    {
        _calls.Add(new ToolCallRecord
        {
            Sequence = ++_seq,
            ToolName = tool,
            Origin = origin,
            StepId = stepId,
            Arguments = JsonNode.Parse(args)!.AsObject(),
            Decision = decision,
            Outcome = new ToolCallOutcome
            {
                IsError = isError,
                Text = text is null ? [] : [text],
                StructuredContent = structured is null ? null : JsonNode.Parse(structured),
                ProtocolErrorCode = errorCode,
                ProtocolErrorMessage = errorCode is null ? null : $"error {errorCode}",
                Latency = TimeSpan.FromMilliseconds(latencyMs),
            },
        });
        return this;
    }

    public TraceBuilder Model(int inTokens = 100, int outTokens = 20)
    {
        _models.Add(new ModelCallRecord { Sequence = ++_seq, InputTokens = inTokens, OutputTokens = outTokens, Latency = TimeSpan.FromMilliseconds(500) });
        return this;
    }

    public ExecutionTrace Build() => new()
    {
        ScenarioKey = "test.scenario",
        Category = category,
        Target = category == ScenarioCategory.Agentic ? "model" : null,
        Server = new ServerInfo("legacy", "2025-11-25", "fixture", "1", "stdio"),
        Discovery = new DiscoveryRecord { Tools = _tools, Pages = 1 },
        ToolCalls = _calls,
        ModelCalls = _models,
        FinalResponse = FinalResponse,
        Termination = Termination,
        HarnessError = HarnessError,
    };
}

internal static class Scenario
{
    /// <summary>Agentic scenario with the given assertions block (YAML list items indented by 4).</summary>
    public static ScenarioDocument Agentic(string assertions, string extra = "") => Load($$"""
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: test.scenario, title: Test, category: agentic, type: tool-selection }
        spec:
          server: inventory
          input: { prompt: "question" }
          assertions:
        {{assertions}}
        {{extra}}
        """);

    public static ScenarioDocument Load(string yaml)
    {
        var r = DocumentLoader.LoadScenario(yaml, "test.yaml");
        Assert.True(r.Succeeded, string.Join("\n", r.Issues));
        return r.Value!.Document;
    }
}
