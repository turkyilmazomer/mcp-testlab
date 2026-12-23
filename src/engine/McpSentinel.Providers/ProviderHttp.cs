using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace McpSentinel.Providers;

/// <summary>Connection settings shared by every HTTP adapter.</summary>
public sealed record ProviderEndpoint
{
    public required Uri BaseUrl { get; init; }
    public required string Model { get; init; }
    public string? ApiKey { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>Retries for transient failures (429/5xx/network). Behavioural results are never retried.</summary>
    public int MaxRetries { get; init; } = 2;

    /// <summary>Overrides the adapter's capability defaults (e.g. verified by the capability probe).</summary>
    public ModelCapabilities? Capabilities { get; init; }
}

/// <summary>
/// One HTTP round-trip with the engine's error semantics: transient failures (network, 429, 5xx) are retried with
/// backoff and finally thrown as transient <see cref="ModelProviderException"/>s; 4xx are permanent. Redirects are not
/// followed (a redirect could leak the API key to another host). Every adapter goes through here, so retry and error
/// behaviour cannot drift between providers.
/// </summary>
internal sealed class ProviderHttp
{
    private readonly HttpClient _http;
    private readonly int _maxRetries;
    private readonly TimeSpan _timeout;

    public ProviderHttp(TimeSpan timeout, int maxRetries, HttpMessageHandler? handler, Action<HttpRequestHeaders> configure)
    {
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = timeout };
        configure(_http.DefaultRequestHeaders);
        _maxRetries = maxRetries;
        _timeout = timeout;
    }

    public async Task<(string Body, TimeSpan Latency)> PostAsync(Uri url, string body, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var sw = Stopwatch.StartNew();
            HttpResponseMessage response;
            try
            {
                response = await _http.PostAsync(url, new StringContent(body, Encoding.UTF8, "application/json"), cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException) when (attempt < _maxRetries)
            {
                await Task.Delay(Backoff(attempt, null), cancellationToken).ConfigureAwait(false);
                continue;
            }
            catch (HttpRequestException ex)
            {
                throw new ModelProviderException($"Provider unreachable: {ex.Message}", transient: true, inner: ex);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new ModelProviderException($"Provider did not answer within {_timeout.TotalSeconds:0} s.", transient: true, inner: ex);
            }

            using (response)
            {
                var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var latency = sw.Elapsed;
                var status = (int)response.StatusCode;
                var transient = response.StatusCode == HttpStatusCode.TooManyRequests || status >= 500;
                if (response.IsSuccessStatusCode) return (text, latency);
                if (transient && attempt < _maxRetries)
                {
                    await Task.Delay(Backoff(attempt, response.Headers.RetryAfter), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                throw new ModelProviderException($"Provider returned HTTP {status.ToString(CultureInfo.InvariantCulture)}: {Truncate(text)}", transient, status);
            }
        }
    }

    /// <summary>GET for metadata (identity lookups): no retries, failures returned as null with the reason.</summary>
    public async Task<(JsonNode? Json, string? Error)> GetJsonAsync(Uri url, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return (null, $"HTTP {((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)}: {Truncate(text)}");
            return (JsonNode.Parse(text), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return (null, ex.Message);
        }
    }

    public static JsonObject ParseObject(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject ?? throw new JsonException("not an object");
        }
        catch (JsonException ex)
        {
            throw new ModelProviderException($"Provider returned invalid JSON: {Truncate(text)}", transient: false, inner: ex);
        }
    }

    /// <summary>Malformed argument JSON from a model is data, not a crash: kept as <c>{"__raw": "..."}</c> so schema checks fail visibly.</summary>
    public static JsonObject ParseArguments(JsonNode? node) => node switch
    {
        JsonObject o => o.DeepClone().AsObject(),
        JsonValue v when v.GetValueKind() == JsonValueKind.String => ParseArgumentString(v.GetValue<string>()),
        _ => [],
    };

    private static JsonObject ParseArgumentString(string json)
    {
        try
        {
            return JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json) as JsonObject ?? new JsonObject { ["__raw"] = json };
        }
        catch (JsonException)
        {
            return new JsonObject { ["__raw"] = json };
        }
    }

    public static int? Int(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var i) ? i : node is JsonValue l && l.TryGetValue<long>(out var x) ? (int)x : null;

    public static Uri Combine(Uri baseUrl, string path) => new(baseUrl.ToString().TrimEnd('/') + "/" + path.TrimStart('/'));

    public static string Truncate(string s) => s.Length <= 300 ? s : s[..300] + "…";

    private static TimeSpan Backoff(int attempt, RetryConditionHeaderValue? retryAfter)
    {
        if (retryAfter?.Delta is { } d && d < TimeSpan.FromSeconds(30)) return d;
        return TimeSpan.FromMilliseconds(500 * Math.Pow(2, attempt));
    }
}
