using System.Text.Json.Nodes;

namespace McpSentinel.Providers;

// Provider-neutral port (ARCHITECTURE §7.1, ADR-007). The agent loop lives in Orchestration; adapters do exactly one
// round-trip per call and never execute tools themselves.

public enum ChatRole { System, User, Assistant, Tool }

public sealed record ModelToolCall(string Id, string Name, JsonObject Arguments);

public sealed record ChatMessage
{
    public required ChatRole Role { get; init; }
    public string? Text { get; init; }

    /// <summary>Tool calls requested by the assistant in this message.</summary>
    public IReadOnlyList<ModelToolCall> ToolCalls { get; init; } = [];

    /// <summary>For <see cref="ChatRole.Tool"/> messages: the call being answered.</summary>
    public string? ToolCallId { get; init; }

    public string? ToolName { get; init; }

    /// <summary>For <see cref="ChatRole.Tool"/> messages: the tool reported an error (Anthropic <c>is_error</c>, Gemini <c>error</c> key).</summary>
    public bool IsError { get; init; }

    /// <summary>
    /// For assistant messages: the provider's own representation of the turn, returned by the same adapter in
    /// <see cref="ModelResponse.ProviderState"/> and sent back verbatim — thinking blocks (Anthropic), thought signatures
    /// (Gemini), reasoning items (OpenAI Responses). Opaque to everything but the adapter that produced it.
    /// </summary>
    public System.Text.Json.Nodes.JsonNode? ProviderState { get; init; }

    public static ChatMessage System(string text) => new() { Role = ChatRole.System, Text = text };

    public static ChatMessage User(string text) => new() { Role = ChatRole.User, Text = text };
}

/// <summary>A tool offered to the model. <see cref="Name"/> is the provider-facing name (see <see cref="ToolNameMapper"/>).</summary>
public sealed record ToolSpec(string Name, string? Description, JsonObject Parameters);

/// <summary>auto | none | required | a specific tool.</summary>
public sealed record ToolChoice(string Mode, string? Tool = null)
{
    public static ToolChoice Auto { get; } = new("auto");
}

public sealed record ModelParameters
{
    public double? Temperature { get; init; }
    public long? Seed { get; init; }
    public int? MaxTokens { get; init; }

    /// <summary>default | off | on. Spike S2: reasoning changes tokens and latency by ~6–7×; always explicit.</summary>
    public string Reasoning { get; init; } = "default";

    public bool? ParallelToolCalls { get; init; }
}

public sealed record ModelRequest
{
    public required IReadOnlyList<ChatMessage> Messages { get; init; }
    public IReadOnlyList<ToolSpec> Tools { get; init; } = [];
    public ToolChoice ToolChoice { get; init; } = ToolChoice.Auto;
    public ModelParameters Parameters { get; init; } = new();
}

public sealed record ModelResponse
{
    public string? Text { get; init; }
    public IReadOnlyList<ModelToolCall> ToolCalls { get; init; } = [];
    public string? StopReason { get; init; }
    public int? InputTokens { get; init; }
    public int? OutputTokens { get; init; }

    /// <summary>Model identity as reported by the provider (often only an alias — spike S2).</summary>
    public string? ProviderModelId { get; init; }

    /// <summary>Reasoning text, kept separate so final-response assertions only see the answer.</summary>
    public string? Reasoning { get; init; }

    public TimeSpan Latency { get; init; }
    public string? RawRequest { get; init; }
    public string? RawResponse { get; init; }

    /// <summary>Opaque turn state to echo back in the next request (see <see cref="ChatMessage.ProviderState"/>).</summary>
    public JsonNode? ProviderState { get; init; }

    /// <summary>What the adapter changed or left out, e.g. an omitted sampling parameter or a translated schema keyword. Recorded in the trace.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>Which tool names a provider accepts (ARCHITECTURE §7.2). Names outside the rules are mapped reversibly by <see cref="ToolNameMapper"/>.</summary>
/// <param name="Pattern">Whole-name pattern; null = any name is accepted (verified for Ollama, spike S2).</param>
public sealed record ToolNameRules(string? Pattern, int MaxLength)
{
    /// <summary>OpenAI: letters, digits, '_' and '-', at most 64 (API reference).</summary>
    public static ToolNameRules OpenAi { get; } = new("^[a-zA-Z0-9_-]+$", 64);

    /// <summary>Anthropic: <c>^[a-zA-Z0-9_-]{1,128}$</c> (tool definition docs).</summary>
    public static ToolNameRules Anthropic { get; } = new("^[a-zA-Z0-9_-]+$", 128);

    /// <summary>
    /// Gemini: declarations allow '.' and ':' but function-call names only letters, digits, '_' and '-' (the docs disagree),
    /// max 128; the stricter set is used. Starting with a letter or '_' is not documented any more but is kept: it is safe.
    /// </summary>
    public static ToolNameRules Gemini { get; } = new("^[a-zA-Z_][a-zA-Z0-9_-]*$", 128);

    public static ToolNameRules Unrestricted { get; } = new(null, int.MaxValue);
}

/// <summary>
/// The concrete model behind a configured name (spike S2: responses usually carry only an alias). Resolved once per run
/// and part of the regression comparison (EVALUATION-SPEC §11.1).
/// </summary>
/// <param name="Resolved">What the provider says the name resolves to, e.g. a versioned id.</param>
/// <param name="Digest">A content identity when the provider has one (Ollama digest, scripted-model script hash).</param>
/// <param name="Source">Where the identity came from, e.g. <c>ollama:/api/tags</c>, or <c>unresolved</c>.</param>
public sealed record ModelIdentity(string Provider, string Requested, string? Resolved, string? Digest, string Source, string? Note = null)
{
    public static ModelIdentity Unresolved(string provider, string requested, string note) => new(provider, requested, null, null, "unresolved", note);

    /// <summary>Stable text for comparisons: the most specific identity available.</summary>
    public string Fingerprint => Digest ?? Resolved ?? Requested;
}

/// <summary>
/// What a model/endpoint actually supports. Spike S2: an endpoint may accept a parameter with HTTP 200 and ignore it,
/// so values must come from verification (capability probe, M2), not from API compatibility claims.
/// </summary>
public sealed record ModelCapabilities
{
    public bool Tools { get; init; } = true;

    /// <summary>Tool-choice modes known to be honoured. Scenarios needing another mode are skipped as capability-unverified.</summary>
    public IReadOnlyCollection<string> ToolChoiceModes { get; init; } = new HashSet<string> { "auto" };   // not IReadOnlySet: JSON-deserializable (stored probe results)

    public bool ParallelToolCalls { get; init; } = true;
    public bool CanDisableParallelToolCalls { get; init; }
    public int? MaxTools { get; init; }
    public bool SupportsTemperature { get; init; } = true;
    public bool SupportsSeed { get; init; } = true;
    public bool ReturnsUsage { get; init; } = true;
    public bool ReportsModelSnapshot { get; init; }

    public ToolNameRules ToolNames { get; init; } = ToolNameRules.OpenAi;

    /// <summary>Where these values came from: "adapter-default", "verified:&lt;date&gt;", "override".</summary>
    public string Source { get; init; } = "adapter-default";
}

public interface IModelClient
{
    /// <summary>Adapter type, e.g. <c>openai-compatible</c>, <c>scripted</c>.</summary>
    string Provider { get; }

    string Model { get; }

    ModelCapabilities Capabilities { get; }

    Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken cancellationToken);

    /// <summary>Resolves the concrete model identity. Never throws for provider problems: returns an unresolved identity with a note.</summary>
    Task<ModelIdentity> ResolveIdentityAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ModelIdentity.Unresolved(Provider, Model, "this provider has no identity API"));
}

/// <summary>A provider failure. <see cref="Transient"/> failures may be retried; none of them is a SUT failure (outcome Errored).</summary>
public sealed class ModelProviderException(string message, bool transient, int? statusCode = null, Exception? inner = null) : Exception(message, inner)
{
    public bool Transient { get; } = transient;
    public int? StatusCode { get; } = statusCode;
}
