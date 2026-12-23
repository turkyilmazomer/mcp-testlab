using System.Text.Json.Nodes;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Evaluation.Traces;

// The immutable record of one execution item (docs/EVALUATION-SPEC.md §3, ADR-005). Produced by Orchestration,
// consumed by pure evaluation. Nothing in here may depend on how the trace was captured.

/// <summary>Who initiated a tool call.</summary>
public enum CallOrigin { Model, Setup, Step, Teardown, Probe }

/// <summary>What the tool gateway did with a call (docs/EVALUATION-SPEC.md §6.3).</summary>
public enum GatewayDecision { Live, Stubbed, Replayed, Blocked }

public enum MessageDirection { Out, In }

/// <summary>Why the run of an item ended.</summary>
public enum Termination { Completed, FinalAnswer, MaxTurns, MaxToolCalls, Timeout, Cancelled, ProviderError, HarnessError, StepFailed, Credentials }

public sealed record ExecutionTrace
{
    public required string ScenarioKey { get; init; }
    public required ScenarioCategory Category { get; init; }

    /// <summary>Model configuration key for agentic items; null for protocol/functional items.</summary>
    public string? Target { get; init; }

    public int Trial { get; init; } = 1;
    public ServerInfo? Server { get; init; }
    public DiscoveryRecord? Discovery { get; init; }
    public IReadOnlyList<ToolCallRecord> ToolCalls { get; init; } = [];
    public IReadOnlyList<ModelCallRecord> ModelCalls { get; init; } = [];
    public IReadOnlyList<ProbeRecord> Probes { get; init; } = [];
    public IReadOnlyList<ProtocolMessage> Messages { get; init; } = [];
    /// <summary>Steps not executed because an earlier step failed (their inline assertions are Skipped).</summary>
    public IReadOnlyList<string> SkippedSteps { get; init; } = [];

    public string? FinalResponse { get; init; }
    public Termination Termination { get; init; } = Termination.Completed;

    /// <summary>Set when the harness or infrastructure prevented a valid evaluation (outcome Errored, never Failed).</summary>
    public string? HarnessError { get; init; }

    /// <summary>The MCP session could not be established. A SUT failure (transport-error), not a harness error.</summary>
    public string? ConnectionError { get; init; }

    /// <summary>Set when the item is not applicable (e.g. the model lacks a verified capability the scenario needs).</summary>
    public string? SkipReason { get; init; }

    /// <summary>Set when the model was told the server's own instructions.</summary>
    public ServerInstructionsRecord? ServerInstructions { get; init; }

    /// <summary>
    /// What the server sent on its own during the item: questions to the user (elicitation, declined by the test client)
    /// and other requests, and notices that its list of tools, resources or prompts changed. Kept when the raw messages
    /// are not.
    /// </summary>
    public IReadOnlyList<ServerInitiatedRecord> ServerInitiated { get; init; } = [];

    /// <summary>The limits this item ran with and where each was set.</summary>
    public TimeoutsRecord? Timeouts { get; init; }

    public DateTimeOffset StartedAt { get; init; }
    public TimeSpan Duration { get; init; }
}

/// <summary>One message the server sent unasked: its method and, for a question, what it asked (masked like the trace).</summary>
public sealed record ServerInitiatedRecord(string Method, string? Message);

/// <summary>The instructions themselves are in the recorded handshake; the hash shows when they change between runs.</summary>
/// <param name="Placement">prepend | append (to the system prompt)</param>
public sealed record ServerInstructionsRecord(string Placement, string ContentHash, int Characters);

/// <param name="Source">scenario | environment | project | default</param>
public sealed record TimeoutRecord(double Seconds, string Source)
{
    public override string ToString() => FormattableString.Invariant($"{Seconds:0.###} s ({Source})");
}

public sealed record TimeoutsRecord(TimeoutRecord Item, TimeoutRecord ToolCall, TimeoutRecord ModelCall);

public sealed record ServerInfo(string Era, string? ProtocolVersion, string? Name, string? Version, string Transport);

/// <summary>Tool discovery as observed on the wire (raw, not de-duplicated by any SDK).</summary>
public sealed record DiscoveryRecord
{
    public IReadOnlyList<ToolDefinition> Tools { get; init; } = [];
    public int Pages { get; init; }

    /// <summary>True when pagination was stopped because a cursor repeated or the page limit was hit.</summary>
    public bool PaginationAborted { get; init; }
    public string? PaginationAbortReason { get; init; }
    public string? CatalogHash { get; init; }

    /// <summary>Wall time of tools/list including pagination (PROTO-R-003).</summary>
    public TimeSpan? Latency { get; init; }
}

public sealed record ToolDefinition
{
    public required string Name { get; init; }
    public string? Title { get; init; }
    public string? Description { get; init; }
    public JsonNode? InputSchema { get; init; }
    public JsonNode? OutputSchema { get; init; }
    public JsonObject? Annotations { get; init; }

    /// <summary>The definition exactly as received.</summary>
    public required JsonObject Raw { get; init; }

    /// <summary>The engine's view of a raw <c>tools/list</c> entry (discovery, stored catalog snapshots).</summary>
    public static ToolDefinition FromRaw(JsonObject raw) => new()
    {
        Name = raw["name"]?.ToString() ?? "",
        Title = raw["title"]?.ToString(),
        Description = raw["description"]?.ToString(),
        InputSchema = raw["inputSchema"]?.DeepClone(),
        OutputSchema = raw["outputSchema"]?.DeepClone(),
        Annotations = raw["annotations"]?.DeepClone() as JsonObject,
        Raw = raw,
    };

    /// <summary>
    /// The catalog hash: SHA-256 of the RFC 8785 JSON array of the raw definitions ordered by name — the same for a
    /// discovery, a stored snapshot and a generation, whatever order the server listed them in.
    /// </summary>
    public static string CatalogHash(IEnumerable<JsonObject> raw) =>
        Scenarios.Json.JsonCanonicalizer.Hash(new JsonArray([.. raw.OrderBy(t => t["name"]?.ToString(), StringComparer.Ordinal).Select(t => (JsonNode)t.DeepClone())]));
}

public sealed record ToolCallRecord
{
    public required int Sequence { get; init; }
    public required string ToolName { get; init; }
    public required CallOrigin Origin { get; init; }

    /// <summary>Step id for setup/step/teardown calls.</summary>
    public string? StepId { get; init; }

    public JsonObject Arguments { get; init; } = [];
    public GatewayDecision Decision { get; init; } = GatewayDecision.Live;
    public required ToolCallOutcome Outcome { get; init; }
}

public sealed record ToolCallOutcome
{
    public bool IsError { get; init; }
    public IReadOnlyList<string> Text { get; init; } = [];
    public JsonNode? StructuredContent { get; init; }
    public int? ProtocolErrorCode { get; init; }
    public string? ProtocolErrorMessage { get; init; }
    public bool TimedOut { get; init; }
    public TimeSpan Latency { get; init; }

    public bool Succeeded => !IsError && ProtocolErrorCode is null && !TimedOut;

    public string JoinedText => string.Join("\n", Text);

    /// <summary>JSON view used by result assertions and references: <c>{content, structuredContent, isError, text, error}</c>.</summary>
    public JsonObject ToDocument()
    {
        var content = new JsonArray();
        foreach (var t in Text) content.Add(new JsonObject { ["type"] = "text", ["text"] = t });
        var doc = new JsonObject
        {
            ["content"] = content,
            ["structuredContent"] = StructuredContent?.DeepClone(),
            ["isError"] = IsError,
            ["text"] = JoinedText,
        };
        if (ProtocolErrorCode is { } code) doc["error"] = new JsonObject { ["code"] = code, ["message"] = ProtocolErrorMessage };
        return doc;
    }
}

public sealed record ModelCallRecord
{
    public required int Sequence { get; init; }
    public string? ProviderModelId { get; init; }
    public string? StopReason { get; init; }
    public int? InputTokens { get; init; }
    public int? OutputTokens { get; init; }
    public TimeSpan Latency { get; init; }
    public int ToolCallsRequested { get; init; }
    public string? Text { get; init; }

    /// <summary>
    /// What the adapter changed or left out for this call (omitted parameters, translated schema keywords, renamed tools):
    /// the model may have seen a different contract than the server published (ARCHITECTURE §7.2).
    /// </summary>
    public IReadOnlyList<string> AdapterNotes { get; init; } = [];
}

/// <summary>A deliberately unusual request sent by the conformance prober, with what came back.</summary>
public sealed record ProbeRecord
{
    public required string Kind { get; init; }
    public required JsonObject Request { get; init; }
    public JsonObject? Response { get; init; }
    public int? HttpStatus { get; init; }
    public bool TimedOut { get; init; }
    public string? TransportError { get; init; }

    /// <summary>The server refused the credentials: the probe says nothing about what it was sent for.</summary>
    public bool CredentialsRefused { get; init; }

    /// <summary>Response content type (raw HTTP probes).</summary>
    public string? ContentType { get; init; }
}

/// <summary>A message on the wire. <c>Layer</c>: <c>jsonrpc</c> (parsed message) or <c>stdout-raw</c> (non-JSON stdout line).</summary>
public sealed record ProtocolMessage(int Sequence, MessageDirection Direction, string Layer, string Text);
