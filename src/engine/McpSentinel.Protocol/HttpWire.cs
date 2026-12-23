using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace McpSentinel.Protocol;

/// <summary>
/// Records the metadata of every HTTP exchange of an MCP session as layer <c>http</c>: method, path, status,
/// content type and the MCP headers in both directions (M2.7: wire truth for HTTP, like raw stdout for stdio).
/// Bodies are not read here — an SSE response is a long-lived stream, and its messages are recorded at the JSON-RPC
/// layer anyway.
/// </summary>
internal sealed class HttpExchangeRecorder(ProtocolRecorder recorder, HttpMessageHandler? inner = null)
    : DelegatingHandler(inner ?? new SocketsHttpHandler { AllowAutoRedirect = false })
{
    internal static readonly string[] McpHeaders = ["MCP-Protocol-Version", "Mcp-Method", "Mcp-Name", "Mcp-Session-Id"];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var record = new JsonObject
        {
            ["method"] = request.Method.Method,
            ["path"] = request.RequestUri?.AbsolutePath,
            ["status"] = (int)response.StatusCode,
            ["contentType"] = response.Content.Headers.ContentType?.MediaType,
            ["hasBody"] = response.Content.Headers.ContentLength is not 0,
            ["requestHeaders"] = Headers(request.Headers),
            ["responseHeaders"] = Headers(response.Headers),
        };
        recorder.Add(outgoing: false, "http", record.ToJsonString());
        return response;
    }

    private static JsonObject Headers(HttpHeaders headers)
    {
        var o = new JsonObject();
        foreach (var name in McpHeaders)
            if (headers.TryGetValues(name, out var values)) o[name] = string.Join(",", values);
        return o;
    }
}

/// <summary>A hand-made HTTP request and what came back (status, content type, the JSON-RPC message in the body).</summary>
public sealed record RawHttpResult(int Status, string? ContentType, JsonObject? Message, string Body, string? TransportError, TimeSpan Latency);

/// <summary>
/// Sends deliberately unusual requests outside the SDK — missing <c>_meta</c>, wrong headers, malformed JSON — which an
/// SDK client never produces, but which conformance rules must test (EVALUATION-SPEC §4.3). Uses the endpoint's own
/// headers (authentication) and never follows redirects.
/// </summary>
public sealed class RawHttpProber : IDisposable
{
    private readonly HttpClient _http;
    private readonly Uri _url;

    public RawHttpProber(Uri url, IReadOnlyDictionary<string, string> headers, TimeSpan timeout, HttpMessageHandler? handler = null)
    {
        _url = url;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = timeout };
        foreach (var (k, v) in headers) _http.DefaultRequestHeaders.TryAddWithoutValidation(k, v);
    }

    public async Task<RawHttpResult> PostAsync(string body, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        foreach (var (k, v) in headers) request.Headers.TryAddWithoutValidation(k, v);
        var sw = Stopwatch.StartNew();
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            var contentType = response.Content.Headers.ContentType?.MediaType;
            var text = await ReadBodyAsync(response, contentType, cancellationToken).ConfigureAwait(false);
            return new RawHttpResult((int)response.StatusCode, contentType, FirstMessage(text, contentType), text, null, sw.Elapsed);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new RawHttpResult(0, null, null, "", ex.Message, sw.Elapsed);
        }
    }

    /// <summary>For SSE responses only the first event matters (a single response); the stream is not held open.</summary>
    private static async Task<string> ReadBodyAsync(HttpResponseMessage response, string? contentType, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        if (contentType != "text/event-stream") return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        var sb = new StringBuilder();
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            sb.AppendLine(line);
            if (line.StartsWith("data:", StringComparison.Ordinal) && line.Length > 5) break;
        }

        return sb.ToString();
    }

    public static JsonObject? FirstMessage(string body, string? contentType)
    {
        var json = contentType == "text/event-stream"
            ? body.Split('\n').Select(l => l.TrimEnd('\r')).FirstOrDefault(l => l.StartsWith("data:", StringComparison.Ordinal))?[5..].Trim()
            : body.Trim();
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; }
    }

    public void Dispose() => _http.Dispose();
}
