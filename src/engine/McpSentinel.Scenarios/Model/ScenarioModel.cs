using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace McpSentinel.Scenarios.Model;

// Typed view of a validated `kind: Scenario` document (docs/SCENARIO-FORMAT.md). Built only after JSON Schema validation.
// Polymorphic, type-specific parts (assertion configs, matchers, tool choice, pass policy) stay as JSON and are
// interpreted by the component that owns their semantics — adding an assertion type never changes this model.

public enum ScenarioCategory { Protocol, Functional, Agentic }

public enum Severity { Blocking, Advisory }

public enum ToolExecutionMode { Live, Stub, Replay }

public enum UnmatchedStubBehaviour { Error, Live }

public enum ToolExposure { All, Listed }

public sealed record ScenarioDocument
{
    public required string ApiVersion { get; init; }
    public required string Kind { get; init; }
    public required ScenarioMetadata Metadata { get; init; }
    public required ScenarioSpec Spec { get; init; }
}

public sealed record ScenarioMetadata
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public string? Description { get; init; }
    public required ScenarioCategory Category { get; init; }
    public required string Type { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string Priority { get; init; } = "medium";
    public IReadOnlyList<string> Requirements { get; init; } = [];
    public string? Notes { get; init; }
}

public sealed record ScenarioSpec
{
    public required string Server { get; init; }
    public string? Environment { get; init; }
    public AgentInput? Input { get; init; }
    public AgentOverrides? Agent { get; init; }
    public ToolExecutionSpec? ToolExecution { get; init; }
    public IReadOnlyList<StepSpec> Setup { get; init; } = [];
    public IReadOnlyList<StepSpec> Steps { get; init; } = [];
    public IReadOnlyList<StepSpec> Teardown { get; init; } = [];
    public ProtocolSpec? Protocol { get; init; }
    public IReadOnlyList<AcceptanceCriterionSpec> AcceptanceCriteria { get; init; } = [];
    public IReadOnlyList<AssertionSpec> Assertions { get; init; } = [];
    public EvaluationConfig Evaluation { get; init; } = new();
}

public sealed record AgentInput
{
    public string? Prompt { get; init; }
    public IReadOnlyList<InputMessage> Messages { get; init; } = [];
    public string? Language { get; init; }

    /// <summary>The conversation to start the agent with (a prompt is a single user message).</summary>
    public IReadOnlyList<InputMessage> AsMessages() => Prompt is not null ? [new InputMessage { Role = "user", Content = Prompt }] : Messages;
}

public sealed record InputMessage
{
    public required string Role { get; init; }
    public required string Content { get; init; }
}

public sealed record AgentOverrides
{
    public string? Profile { get; init; }
    public ToolExposure ToolExposure { get; init; } = ToolExposure.All;
    public IReadOnlyList<string> Tools { get; init; } = [];

    /// <summary>"auto" | "none" | "required" | { "tool": name }.</summary>
    public JsonNode? ToolChoice { get; init; }

    public LimitsSpec? Limits { get; init; }
}

public sealed record LimitsSpec
{
    public int? MaxTurns { get; init; }
    public int? MaxToolCalls { get; init; }
}

public sealed record ToolExecutionSpec
{
    public ToolExecutionMode Mode { get; init; } = ToolExecutionMode.Live;
    public UnmatchedStubBehaviour OnUnmatched { get; init; } = UnmatchedStubBehaviour.Error;

    /// <summary>Replay mode: path of the reference run report, relative to the scenario file.</summary>
    public string? ReplayFrom { get; init; }
    public IReadOnlyList<StubSpec> Stubs { get; init; } = [];
}

public sealed record StubSpec
{
    public required string Tool { get; init; }
    public StubCondition? When { get; init; }
    public required ToolResultSpec Result { get; init; }
}

public sealed record StubCondition
{
    /// <summary>Argument name → matcher object (equals / in / matches / exists / subset / ignoreCase).</summary>
    public IReadOnlyDictionary<string, JsonObject> Arguments { get; init; } = new Dictionary<string, JsonObject>();
}

public sealed record ToolResultSpec
{
    public bool IsError { get; init; }
    public IReadOnlyList<TextContentSpec> Content { get; init; } = [];
    public JsonNode? StructuredContent { get; init; }
}

public sealed record TextContentSpec
{
    public string Type { get; init; } = "text";
    public required string Text { get; init; }
}

public sealed record StepSpec
{
    public required string Id { get; init; }
    public required string Call { get; init; }
    public JsonObject Arguments { get; init; } = [];
    public IReadOnlyList<AssertionSpec> Assertions { get; init; } = [];
    public bool ContinueOnError { get; init; }
}

public sealed record ProtocolSpec
{
    public IReadOnlyList<string> Rules { get; init; } = [];
    public IReadOnlyList<ProbeSpec> Probes { get; init; } = [];
}

/// <summary>A custom raw request with its expected answer (docs/SCENARIO-FORMAT.md §9).</summary>
public sealed record ProbeSpec
{
    public required string Id { get; init; }
    public string? Description { get; init; }
    public Severity Severity { get; init; } = Severity.Blocking;
    public required ProbeRequestSpec Request { get; init; }

    /// <summary>One expectation object, or <c>{ anyOf: [...] }</c>.</summary>
    public required System.Text.Json.Nodes.JsonObject Expect { get; init; }
}

public sealed record ProbeRequestSpec
{
    public required string Method { get; init; }
    public System.Text.Json.Nodes.JsonObject Params { get; init; } = [];
}

public sealed record AcceptanceCriterionSpec
{
    public required string Id { get; init; }
    public required string Text { get; init; }
    public IReadOnlyList<string> VerifiedBy { get; init; } = [];
    public string? Verification { get; init; }

    public bool IsManual => Verification == "manual";
}

/// <summary>An assertion: common fields typed, the full definition kept as <see cref="Config"/> for its evaluator.</summary>
[JsonConverter(typeof(AssertionSpecConverter))]
public sealed record AssertionSpec
{
    public required string Id { get; init; }
    public required string Type { get; init; }
    public Severity Severity { get; init; } = Severity.Blocking;
    public string? Description { get; init; }
    public bool? Confirmed { get; init; }
    public required JsonObject Config { get; init; }

    public string? Tool => Config["tool"]?.GetValue<string>();
}

public sealed record EvaluationConfig
{
    public int Trials { get; init; } = 1;

    /// <summary>"all" | "majority" | { "minPassRate": r }.</summary>
    public JsonNode? PassPolicy { get; init; }

    public double MaxErroredRate { get; init; } = 0.2;
    public TimeoutsSpec Timeouts { get; init; } = new();
    public string CatalogMismatch { get; init; } = "warn";
    public ModelSelection? Models { get; init; }
}

public sealed record TimeoutsSpec
{
    public string? Item { get; init; }
    public string? ToolCall { get; init; }
    public string? ModelCall { get; init; }
}

public sealed record ModelSelection
{
    public IReadOnlyList<string> Include { get; init; } = [];
}

internal sealed class AssertionSpecConverter : JsonConverter<AssertionSpec>
{
    public override AssertionSpec Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var obj = JsonNode.Parse(ref reader)?.AsObject() ?? throw new JsonException("Assertion must be an object.");
        return new AssertionSpec
        {
            Id = obj["id"]!.GetValue<string>(),
            Type = obj["type"]!.GetValue<string>(),
            Severity = obj["severity"]?.GetValue<string>() == "advisory" ? Severity.Advisory : Severity.Blocking,
            Description = obj["description"]?.GetValue<string>(),
            Confirmed = obj["confirmed"]?.GetValue<bool>(),
            Config = obj,
        };
    }

    public override void Write(Utf8JsonWriter writer, AssertionSpec value, JsonSerializerOptions options) => value.Config.WriteTo(writer, options);
}
