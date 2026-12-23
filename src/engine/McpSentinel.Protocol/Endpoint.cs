namespace McpSentinel.Protocol;

/// <summary>How to reach an MCP server (from a project's server environment; secrets already resolved).</summary>
public sealed record ServerEndpoint
{
    /// <summary>stdio | streamable-http | legacy-sse</summary>
    public required string Transport { get; init; }

    public string? Command { get; init; }
    public IReadOnlyList<string> Args { get; init; } = [];
    public string? WorkingDirectory { get; init; }

    /// <summary>Environment variables for the server process. The process does NOT inherit Sentinel's environment beyond a minimal safe set.</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    public Uri? Url { get; init; }
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    /// <summary>Set when the headers can be renewed during the run; then they are used instead of <see cref="Headers"/>.</summary>
    public EndpointCredentials? Credentials { get; init; }

    internal IReadOnlyDictionary<string, string> CurrentHeaders => Credentials?.Headers ?? Headers;

    /// <summary>JSON-RPC error codes with which this server says "your credentials are not valid", besides HTTP 401 and 403.</summary>
    public IReadOnlyList<int> CredentialErrorCodes { get; init; } = [];
}

public sealed record SessionOptions
{
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>tools/list pagination guard (PROTO-TL-001): stop after this many pages.</summary>
    public int MaxDiscoveryPages { get; init; } = 50;

    /// <summary>Maximum stderr lines kept from a stdio server.</summary>
    public int MaxStderrLines { get; init; } = 2000;

    /// <summary>
    /// The innermost HTTP handler for HTTP transports and raw probes. Null: a plain <see cref="SocketsHttpHandler"/>
    /// without redirects (local mode). Central mode passes the egress policy handler (SECURITY §8.2).
    /// </summary>
    public Func<HttpMessageHandler>? CreateHttpHandler { get; init; }

    public string ClientName { get; init; } = "mcp-sentinel";
    public string ClientVersion { get; init; } = typeof(SessionOptions).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
