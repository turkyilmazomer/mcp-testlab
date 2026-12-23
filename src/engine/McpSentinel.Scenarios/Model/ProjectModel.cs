namespace McpSentinel.Scenarios.Model;

// Typed view of a validated `kind: Project` document (sentinel.yaml, docs/SCENARIO-FORMAT.md §3).

public sealed record ProjectDocument
{
    public required string ApiVersion { get; init; }
    public required string Kind { get; init; }
    public ProjectMetadata? Metadata { get; init; }
    public PlatformLink? Platform { get; init; }
    public required IReadOnlyList<ServerConfig> Servers { get; init; }
    public IReadOnlyList<ModelConfig> Models { get; init; } = [];
    public IReadOnlyList<AgentProfileConfig> AgentProfiles { get; init; } = [];
    public ProjectDefaults Defaults { get; init; } = new();

    /// <summary>Local/CI mode: where the value of <c>${secret:NAME}</c> comes from when no variable SENTINEL_SECRET_NAME is set.</summary>
    public IReadOnlyDictionary<string, SecretSourceConfig> Secrets { get; init; } = new Dictionary<string, SecretSourceConfig>();
    public MaskingConfig Masking { get; init; } = new();
    public JudgeConfig? Judge { get; init; }
    public GeneratorConfig? Generator { get; init; }
}

public sealed record GeneratorConfig
{
    public required string Model { get; init; }
}

public sealed record SecretSourceConfig
{
    public required ExecSecretConfig Exec { get; init; }
}

/// <summary>A command that prints the secret, started without a shell in the folder of sentinel.yaml.</summary>
public sealed record ExecSecretConfig
{
    public required string Command { get; init; }
    public IReadOnlyList<string> Args { get; init; } = [];

    /// <summary>Default 30s.</summary>
    public string? Timeout { get; init; }
}

public sealed record MaskingConfig
{
    public IReadOnlyList<string> Detectors { get; init; } = [];
    public IReadOnlyList<MaskingPattern> Patterns { get; init; } = [];
    public IReadOnlyList<string> SensitiveKeys { get; init; } = [];
}

public sealed record MaskingPattern
{
    public required string Name { get; init; }
    public required string Regex { get; init; }
}

public sealed record ProjectMetadata
{
    public string? Project { get; init; }
}

public sealed record PlatformLink
{
    public string? Url { get; init; }
}

public sealed record ServerConfig
{
    public required string Key { get; init; }
    public required IReadOnlyDictionary<string, ServerEnvironmentConfig> Environments { get; init; }
}

public sealed record ServerEnvironmentConfig
{
    /// <summary>stdio | streamable-http | legacy-sse</summary>
    public required string Transport { get; init; }
    public string? Command { get; init; }
    public IReadOnlyList<string> Args { get; init; } = [];
    public string? WorkingDirectory { get; init; }
    public IReadOnlyDictionary<string, string> Env { get; init; } = new Dictionary<string, string>();
    public string? Url { get; init; }
    public AuthConfig? Auth { get; init; }

    /// <summary>Further request headers: name → a literal or one <c>${secret:NAME}</c> reference (HTTP transports).</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    /// <summary>JSON-RPC error codes that mean "invalid credentials" for this server, besides HTTP 401 and 403.</summary>
    public IReadOnlyList<int> CredentialErrorCodes { get; init; } = [];

    /// <summary>For every scenario that does not set its own.</summary>
    public TimeoutsSpec Timeouts { get; init; } = new();

    public bool IsProductionLike { get; init; }

    /// <summary>
    /// Local/CI mode: tools that may be called although the server does not annotate them read-only — an explicit choice per
    /// environment, not possible in a production-like one. Central runs follow the platform's tool policies instead.
    /// </summary>
    public IReadOnlyList<string> AllowLiveTools { get; init; } = [];
}

public sealed record AuthConfig
{
    /// <summary>none | bearer | header | oauth (delegated OAuth 2.1, ADR-022)</summary>
    public required string Type { get; init; }
    public string? Token { get; init; }
    public string? Header { get; init; }
    public string? Value { get; init; }

    /// <summary>oauth: a pre-registered client id; omitted, <c>sentinel auth login</c> registers one.</summary>
    public string? ClientId { get; init; }

    /// <summary>oauth: the scopes to request.</summary>
    public IReadOnlyList<string> Scopes { get; init; } = [];

    /// <summary>oauth: a stored refresh token (<c>${secret:NAME}</c>); omitted, this machine's <c>sentinel auth login</c> credential.</summary>
    public string? RefreshToken { get; init; }
}

public sealed record ModelConfig
{
    public required string Key { get; init; }

    /// <summary>openai | anthropic | gemini | ollama | openai-compatible | scripted</summary>
    public required string Provider { get; init; }
    public string? Endpoint { get; init; }
    public required string Model { get; init; }
    public string? ApiKey { get; init; }
    public string? Script { get; init; }

    /// <summary>anthropic only: the <c>anthropic-version</c> header (default 2026-10-21).</summary>
    public string? ApiVersion { get; init; }

    public ModelParameters Parameters { get; init; } = new();
}

public sealed record ModelParameters
{
    public double? Temperature { get; init; }
    public long? Seed { get; init; }
    public int? MaxTokens { get; init; }

    /// <summary>default | off | on (spike S2: reasoning changes cost and latency by ~6–7×; always explicit).</summary>
    public string Reasoning { get; init; } = "default";

    /// <summary>
    /// openai-compatible only: for models whose chat template has no system role. Null when not set, so that the
    /// configuration's hash (stored probe results, older reports) stays the same.
    /// </summary>
    public bool? MergeSystemIntoUser { get; init; }
}

public sealed record AgentProfileConfig
{
    public required string Key { get; init; }
    public string? SystemPrompt { get; init; }

    /// <summary>
    /// Whether the model is told the server's own instructions, as many MCP hosts do: ignore (default) | prepend | append to
    /// the system prompt. Null when not set, so that the profile's hash in older reports stays the same.
    /// </summary>
    public string? ServerInstructions { get; init; }
    public string ToolChoice { get; init; } = "auto";
    public bool ParallelToolCalls { get; init; }
    public LimitsSpec? Limits { get; init; }
}

public sealed record ProjectDefaults
{
    public string? Environment { get; init; }
    public IReadOnlyList<string> Models { get; init; } = [];
    public string? AgentProfile { get; init; }
    public int? Trials { get; init; }

    /// <summary>For every environment and scenario that does not set its own.</summary>
    public TimeoutsSpec Timeouts { get; init; } = new();

    /// <summary>A run stops after this many items in a row whose credentials the server refused (default 3).</summary>
    public int StopAfterCredentialErrors { get; init; } = 3;

    /// <summary>Default quality gate policy file, relative to sentinel.yaml.</summary>
    public string? Gates { get; init; }
}
