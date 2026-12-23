using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace McpSentinel.Protocol;

/// <summary>Connection facts established at connect time.</summary>
/// <param name="Era"><c>modern</c> (2026-07-28+, no initialize) or <c>legacy</c> (initialize-based).</param>
/// <param name="Instructions">
/// What the server tells the model about itself: <c>instructions</c> of the <c>initialize</c> result (legacy) or of the
/// <c>server/discover</c> result (modern).
/// </param>
public sealed record ServerHandshake(string Era, string? ProtocolVersion, string? Name, string? Version, string Transport, string? Instructions = null);

/// <summary>Raw tools/list result across all pages.</summary>
/// <param name="CredentialsRefused">Set when the server answered with a credential error: nothing was learned about its tools.</param>
public sealed record DiscoveryResult(IReadOnlyList<JsonObject> Tools, int Pages, bool Aborted, string? AbortReason, string? Error, string? CredentialsRefused = null);

/// <summary>Raw outcome of a tools/call.</summary>
public sealed record ToolCallResult
{
    public JsonObject? Result { get; init; }
    public int? ErrorCode { get; init; }
    public string? ErrorMessage { get; init; }
    public bool TimedOut { get; init; }
    public TimeSpan Latency { get; init; }

    /// <summary>Set when the server refused the credentials (HTTP 401/403 or a configured error code): what it answered.</summary>
    public string? CredentialsRefused { get; init; }
}

/// <summary>A conformance probe: deliberately unusual request and the exact response that came back.</summary>
public sealed record ProbeResult(string Kind, JsonObject Request, JsonObject? Response, int? HttpStatus, bool TimedOut, string? TransportError, string? ContentType = null, bool CredentialsRefused = false);

/// <summary>Raised when no MCP session could be established. Carries what was recorded so conformance can still be judged.</summary>
public sealed class McpConnectException(string message, IReadOnlyList<ProtocolRecord> recording, IReadOnlyList<string> stderr, Exception? inner, string? credentialsRefused = null)
    : Exception(message, inner)
{
    /// <summary>Set when the server was reached and refused the credentials: what it answered.</summary>
    public string? CredentialsRefused { get; } = credentialsRefused;

    public IReadOnlyList<ProtocolRecord> Recording { get; } = recording;
    public IReadOnlyList<string> Stderr { get; } = stderr;
}

/// <summary>
/// Sentinel's narrow view of an MCP connection (ADR-006). SDK types never leak beyond this project, so SDK upgrades
/// (semi-annual spec revisions) stay contained here. Every operation is recorded.
/// </summary>
public interface IMcpSession : IAsyncDisposable
{
    ServerHandshake Server { get; }

    Task<DiscoveryResult> DiscoverToolsAsync(CancellationToken cancellationToken);

    Task<ToolCallResult> CallToolAsync(string name, JsonObject arguments, TimeSpan timeout, CancellationToken cancellationToken);

    Task<ProbeResult> ProbeAsync(string kind, string method, JsonObject parameters, CancellationToken cancellationToken);

    /// <summary>
    /// A hand-made HTTP request to the server's endpoint, outside the SDK (missing <c>_meta</c>, wrong headers, malformed
    /// JSON). Null for stdio servers.
    /// </summary>
    Task<ProbeResult?> RawHttpProbeAsync(string kind, string body, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken);

    IReadOnlyList<ProtocolRecord> Recording { get; }

    IReadOnlyList<string> Stderr { get; }
}

public static class McpSessionFactory
{
    /// <summary>Connects; when the server refuses the credentials and they can be renewed, once more with new ones.</summary>
    public static async Task<IMcpSession> ConnectAsync(ServerEndpoint endpoint, SessionOptions? options = null, ILoggerFactory? loggerFactory = null, CancellationToken cancellationToken = default)
    {
        try
        {
            return await ConnectOnceAsync(endpoint, options, loggerFactory, cancellationToken).ConfigureAwait(false);
        }
        catch (McpConnectException ex) when (ex.CredentialsRefused is not null && endpoint.Credentials is not null)
        {
            if (!await endpoint.Credentials.RenewAsync(cancellationToken).ConfigureAwait(false)) throw;
            return await ConnectOnceAsync(endpoint, options, loggerFactory, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<IMcpSession> ConnectOnceAsync(ServerEndpoint endpoint, SessionOptions? options, ILoggerFactory? loggerFactory, CancellationToken cancellationToken)
    {
        options ??= new SessionOptions();
        var recorder = new ProtocolRecorder();
        OwnedProcess? process = null;
        IClientTransport transport;

        switch (endpoint.Transport)
        {
            case "stdio":
                process = OwnedProcess.Start(endpoint, options.MaxStderrLines);
                transport = new StreamClientTransport(process.StandardInput, new StdoutTeeStream(process.StandardOutput, recorder), loggerFactory);
                break;
            case "streamable-http" or "legacy-sse":
                // No automatic redirects: a redirect target must be re-validated (SECURITY §8.2). In central mode the inner
                // handler is the egress policy handler. The recorder adds the HTTP wire layer to the recording (M2.7).
                var http = new HttpClient(new EndpointHeadersHandler(endpoint, new HttpExchangeRecorder(recorder, options.CreateHttpHandler?.Invoke()))) { Timeout = Timeout.InfiniteTimeSpan };
                transport = new HttpClientTransport(
                    new HttpClientTransportOptions
                    {
                        Endpoint = endpoint.Url ?? throw new ArgumentException("An HTTP endpoint needs a URL.", nameof(endpoint)),
                        TransportMode = endpoint.Transport == "legacy-sse" ? HttpTransportMode.Sse : HttpTransportMode.AutoDetect,
                        ConnectionTimeout = options.ConnectTimeout,
                    },
                    http,
                    loggerFactory,
                    ownsHttpClient: true);
                break;
            default:
                throw new ArgumentException($"Unsupported transport '{endpoint.Transport}'.", nameof(endpoint));
        }

        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectCts.CancelAfter(options.ConnectTimeout);
            var client = await McpClient.CreateAsync(
                new RecordingClientTransport(transport, recorder),
                new McpClientOptions
                {
                    ClientInfo = new Implementation { Name = options.ClientName, Version = options.ClientVersion },
                    // Like an MCP host, the test client says it can be asked for more information (elicitation), so a
                    // server that asks does so in tests too. Nobody is there to answer: the question is declined, as a
                    // user who does not want to answer would, and the request stays in the recording.
                    Handlers = new McpClientHandlers
                    {
                        ElicitationHandler = (_, _) => ValueTask.FromResult(new ElicitResult { Action = "decline" }),
                    },
                    InitializationTimeout = options.ConnectTimeout,
                },
                loggerFactory,
                connectCts.Token).ConfigureAwait(false);

            var version = client.NegotiatedProtocolVersion;
            var era = version is not null && string.CompareOrdinal(version, "2026-07-28") >= 0 ? "modern" : "legacy";
            var handshake = new ServerHandshake(era, version, client.ServerInfo?.Name, client.ServerInfo?.Version, endpoint.Transport, client.ServerInstructions);
            return new McpSession(client, handshake, recorder, process, options, endpoint);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var stderr = process?.Stderr ?? [];
            if (process is not null) await process.DisposeAsync().ConfigureAwait(false);
            if (transport is IAsyncDisposable d) await d.DisposeAsync().ConfigureAwait(false);
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested) throw;
            var reason = ex is OperationCanceledException ? $"no handshake within {options.ConnectTimeout.TotalSeconds:0} s" : ex.Message;
            throw new McpConnectException($"Could not establish an MCP session ({endpoint.Transport}): {reason}", recorder.Snapshot(), stderr, ex, CredentialRefusal.Find(recorder.Snapshot(), endpoint.CredentialErrorCodes));
        }
    }
}

internal sealed partial class McpSession(McpClient client, ServerHandshake handshake, ProtocolRecorder recorder, OwnedProcess? process, SessionOptions options, ServerEndpoint endpoint) : IMcpSession
{
    private int _nextId;

    public ServerHandshake Server => handshake;

    public IReadOnlyList<ProtocolRecord> Recording => recorder.Snapshot();

    public IReadOnlyList<string> Stderr => process?.Stderr ?? [];

    public async Task<DiscoveryResult> DiscoverToolsAsync(CancellationToken cancellationToken)
    {
        var tools = new List<JsonObject>();
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        var pages = 0;
        while (true)
        {
            if (pages >= options.MaxDiscoveryPages)
                return new(tools, pages, true, $"more than {options.MaxDiscoveryPages} pages", null);
            pages++;
            var parameters = new JsonObject();
            if (cursor is not null) parameters["cursor"] = cursor;
            var (response, error, refused, _) = await RequestAsync("tools/list", parameters, options.RequestTimeout, cancellationToken).ConfigureAwait(false);
            if (refused is not null) return new(tools, pages, false, null, refused, refused);
            if (response?["result"] is not JsonObject result)
                return new(tools, pages, false, null, error ?? $"tools/list failed: {response?["error"]?.ToJsonString()}");

            foreach (var t in result["tools"] as JsonArray ?? []) if (t is JsonObject o) tools.Add(o.DeepClone().AsObject());
            var next = result["nextCursor"] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;
            if (string.IsNullOrEmpty(next)) return new(tools, pages, false, null, null);
            if (!seenCursors.Add(next)) return new(tools, pages, true, $"cursor '{next}' repeated", null);
            cursor = next;
        }
    }

    public async Task<ToolCallResult> CallToolAsync(string name, JsonObject arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var (response, error, refused, latency) = await RequestAsync("tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments.DeepClone() }, timeout, cancellationToken).ConfigureAwait(false);
        if (response is null) return new ToolCallResult { TimedOut = error == TimeoutMarker, ErrorMessage = error == TimeoutMarker ? $"no response within {timeout.TotalSeconds:0.#} s" : error, Latency = latency, CredentialsRefused = refused };
        if (response["error"] is JsonObject err)
        {
            return new ToolCallResult
            {
                ErrorCode = err["code"] is JsonValue c && c.GetValueKind() == JsonValueKind.Number ? c.GetValue<int>() : null,
                ErrorMessage = err["message"]?.ToString(),
                Latency = latency,
                CredentialsRefused = refused,
            };
        }

        return new ToolCallResult { Result = response["result"] as JsonObject ?? [], Latency = latency, CredentialsRefused = refused };
    }

    public async Task<ProbeResult> ProbeAsync(string kind, string method, JsonObject parameters, CancellationToken cancellationToken)
    {
        var request = new JsonObject { ["method"] = method, ["params"] = parameters.DeepClone() };
        var (response, error, refused, _) = await RequestAsync(method, parameters, options.RequestTimeout, cancellationToken).ConfigureAwait(false);
        var status = error is not null && HttpStatusRegex().Match(error) is { Success: true } m ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : (int?)null;
        return new ProbeResult(kind, request, response, status, error == TimeoutMarker, response is null && error != TimeoutMarker ? error : null, CredentialsRefused: refused is not null);
    }

    public async Task<ProbeResult?> RawHttpProbeAsync(string kind, string body, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
    {
        if (endpoint.Url is null || endpoint.Transport == "stdio") return null;
        using var prober = new RawHttpProber(endpoint.Url, endpoint.CurrentHeaders, options.RequestTimeout, options.CreateHttpHandler?.Invoke());
        var r = await prober.PostAsync(body, headers, cancellationToken).ConfigureAwait(false);
        var request = new JsonObject { ["raw"] = body, ["headers"] = new JsonObject([.. headers.Select(h => KeyValuePair.Create(h.Key, (JsonNode?)h.Value))]) };
        return new ProbeResult(kind, request, r.Message, r.Status == 0 ? null : r.Status, false, r.TransportError, r.ContentType);
    }

    private const string TimeoutMarker = "timeout";

    /// <summary>
    /// <see cref="SendAsync"/>; when the server refused the credentials and they can be renewed, once more with new ones. The
    /// refused request never ran, so repeating it changes nothing twice. The latency is that of the last attempt.
    /// </summary>
    private async Task<(JsonObject? Response, string? Error, string? CredentialsRefused, TimeSpan Latency)> RequestAsync(string method, JsonObject parameters, TimeSpan timeout, CancellationToken cancellationToken)
    {
        for (var renewed = false; ; renewed = true)
        {
            var sw = Stopwatch.StartNew();
            var (response, error, refused) = await SendAsync(method, parameters, timeout, cancellationToken).ConfigureAwait(false);
            var latency = sw.Elapsed;
            if (refused is null || renewed || endpoint.Credentials is not { } credentials || !await credentials.RenewAsync(cancellationToken).ConfigureAwait(false))
                return (response, error, refused, latency);
        }
    }

    /// <summary>
    /// Sends a request with Sentinel's own id and returns the response exactly as recorded on the wire (not the SDK's
    /// interpretation). Timeouts trigger the per-era cancellation strategy of spike S1.
    /// </summary>
    private async Task<(JsonObject? Response, string? Error, string? CredentialsRefused)> SendAsync(string method, JsonObject parameters, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var id = new RequestId($"sentinel-{Interlocked.Increment(ref _nextId)}");
        var idJson = JsonSerializer.Serialize(id, McpJsonUtilities.DefaultOptions);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        string? error = null;
        JsonObject? embedded = null;
        var before = recorder.Snapshot().Count;
        try
        {
            await client.SendRequestAsync(new JsonRpcRequest { Id = id, Method = method, Params = parameters.DeepClone() }, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await CancelRemoteAsync(id).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested) throw;
            error = TimeoutMarker;
        }
        catch (McpProtocolException)
        {
            // JSON-RPC error: the exact error object is taken from the recording below.
        }
        catch (HttpRequestException ex)
        {
            // e.g. a modern server answering an unknown method with HTTP 404 + JSON-RPC body (spike S1).
            var body = EmbeddedJsonRegex().Match(ex.Message);
            embedded = body.Success ? TryParse(body.Value) : null;
            error = embedded is not null ? $"HTTP {(int?)ex.StatusCode}" : $"HTTP {(int?)ex.StatusCode}: {ex.Message}";
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or McpException)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
        }

        // The authoritative response is the recorded wire message with our id.
        var snapshot = recorder.Snapshot();
        var inboundLayer = snapshot.Any(r => r.Layer == "stdout-json") ? "stdout-json" : "jsonrpc";
        var recorded = snapshot
            .Where(r => !r.Outgoing && r.Layer == inboundLayer)
            .Select(r => TryParse(r.Text))
            .LastOrDefault(j => j is not null && j["method"] is null && j["id"]?.ToJsonString() == idJson);
        var refused = CredentialRefusal.Find(snapshot.Skip(before), endpoint.CredentialErrorCodes, embedded ?? recorded, onlyPost: true);
        if (embedded is not null) return (embedded, error, refused);
        return recorded is not null ? (recorded, null, refused) : (null, error ?? "no response", refused);
    }

    /// <summary>
    /// Spike S1: stdio → the SDK sends notifications/cancelled itself; modern Streamable HTTP → aborting the request
    /// stops the server; legacy Streamable HTTP → the SDK sends nothing and the server keeps running unless Sentinel
    /// sends notifications/cancelled explicitly. Sending it is harmless where it is redundant.
    /// </summary>
    private async Task CancelRemoteAsync(RequestId id)
    {
        if (handshake.Era == "modern" && handshake.Transport != "stdio") return;
        try
        {
            await client.SendNotificationAsync("notifications/cancelled", new CancelledNotificationParams { RequestId = id, Reason = "Sentinel timeout or cancellation" }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or McpException or HttpRequestException)
        {
            // best effort
        }
    }

    private static JsonObject? TryParse(string text)
    {
        try { return JsonNode.Parse(text) as JsonObject; }
        catch (JsonException) { return null; }
    }

    public async ValueTask DisposeAsync()
    {
        await client.DisposeAsync().ConfigureAwait(false);
        if (process is not null) await process.DisposeAsync().ConfigureAwait(false);
    }

    [GeneratedRegex(@"\{.*\}", RegexOptions.Singleline)]
    private static partial Regex EmbeddedJsonRegex();

    [GeneratedRegex(@"^HTTP (\d{3})")]
    private static partial Regex HttpStatusRegex();
}
