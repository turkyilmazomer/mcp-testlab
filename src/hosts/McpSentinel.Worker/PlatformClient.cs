using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using McpSentinel.Contracts.Workers;

namespace McpSentinel.Worker;

public sealed class WorkerOptions
{
    public const string Section = "Sentinel:Worker";

    /// <summary>The Api, e.g. https://sentinel.internal (the worker protocol lives under /internal/v1).</summary>
    public string ApiUrl { get; set; } = "";

    public string Pool { get; set; } = "";
    public string InstanceName { get; set; } = Environment.MachineName;
    public int MaxConcurrency { get; set; } = 2;

    /// <summary>
    /// A worker key (<c>sntw_…</c>) issued on the dashboard (Administration → Workers): the worker authenticates with it
    /// instead of client credentials, for installations without an identity provider. From the environment only.
    /// </summary>
    public string WorkerKey { get; set; } = "";

    /// <summary>OIDC issuer for client credentials (discovery gives the token endpoint). Not used with a worker key.</summary>
    public string Authority { get; set; } = "";

    public string ClientId { get; set; } = "sentinel-worker";

    /// <summary>From the environment, never a file in the repository.</summary>
    public string ClientSecret { get; set; } = "";

    public string? Scope { get; set; }

    /// <summary>amqp(s)://… of the broker the Api publishes to.</summary>
    public string RabbitMqUri { get; set; } = "";

    /// <summary>
    /// The platform's own networks in CIDR form (Api, database, broker, IdP subnets): denied as egress targets even when
    /// a host rule matches, unless a network rule names them (SECURITY §8.2).
    /// </summary>
    public List<string> PlatformNetworks { get; set; } = [];

    /// <summary>The cap on one HTTP response body through egress (SECURITY §8.3); default 32 MiB.</summary>
    public long MaxResponseBytes { get; set; } = Orchestration.EgressPolicy.DefaultMaxResponseBytes;
}

/// <summary>Problem returned by the Api: 409 (not claimable, lease lost) and 404 are expected outcomes of races.</summary>
public sealed class PlatformException(HttpStatusCode status, string? code, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    public string? Code { get; } = code;
    public bool IsConflictOrGone => Status is HttpStatusCode.Conflict or HttpStatusCode.NotFound;
}

/// <summary>The worker side of the protocol (ARCHITECTURE §8.2), typed with McpSentinel.Contracts.</summary>
public sealed class PlatformClient(HttpClient http, Func<CancellationToken, Task<string>> token)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<RegisteredWorker> RegisterAsync(RegisterWorkerRequest request, CancellationToken ct) =>
        PostAsync<RegisteredWorker>("/internal/v1/workers/register", request, ct)!;

    public Task<WorkerHeartbeatResponse> HeartbeatAsync(Guid workerId, int load, CancellationToken ct) =>
        PostAsync<WorkerHeartbeatResponse>($"/internal/v1/workers/{workerId}/heartbeat", new WorkerHeartbeatRequest(load), ct)!;

    public Task<DueServerChecks> DueServerChecksAsync(Guid workerId, CancellationToken ct) =>
        PostAsync<DueServerChecks>($"/internal/v1/workers/{workerId}/server-checks/due", new { }, ct)!;

    public Task ServerChecksAsync(Guid workerId, ServerCheckResults results, CancellationToken ct) =>
        PostAsync<object>($"/internal/v1/workers/{workerId}/server-checks", results, ct, expectBody: false);

    public Task<JobPackage> ClaimAsync(Guid jobId, Guid workerId, CancellationToken ct) =>
        PostAsync<JobPackage>($"/internal/v1/jobs/{jobId}/claim", new ClaimJobRequest(workerId), ct)!;

    public Task<LeaseResponse> ExtendLeaseAsync(Guid jobId, Guid lease, CancellationToken ct) =>
        PostAsync<LeaseResponse>($"/internal/v1/jobs/{jobId}/heartbeat", new LeaseRequest(lease), ct)!;

    public Task<SecretValues> SecretsAsync(Guid jobId, Guid lease, CancellationToken ct) =>
        PostAsync<SecretValues>($"/internal/v1/jobs/{jobId}/secrets", new LeaseRequest(lease), ct)!;

    public Task<OAuthTokenResponse> OAuthTokenAsync(Guid jobId, Guid lease, string secretName, CancellationToken ct) =>
        PostAsync<OAuthTokenResponse>($"/internal/v1/jobs/{jobId}/oauth/{Uri.EscapeDataString(secretName)}/token", new LeaseRequest(lease), ct)!;

    public Task OAuthTokenCompleteAsync(Guid jobId, string secretName, OAuthTokenCompletion completion, CancellationToken ct) =>
        PostAsync<object>($"/internal/v1/jobs/{jobId}/oauth/{Uri.EscapeDataString(secretName)}/token/complete", completion, ct, expectBody: false);

    public Task ResultAsync(long itemId, ItemResultRequest request, CancellationToken ct) =>
        PostAsync<object>($"/internal/v1/items/{itemId}/results", request, ct, expectBody: false);

    public Task OAuthSignInResultAsync(Guid jobId, OAuthSignInResultRequest request, CancellationToken ct) =>
        PostAsync<object>($"/internal/v1/jobs/{jobId}/oauth-sign-in", request, ct, expectBody: false);

    public Task DiscoveryResultAsync(Guid jobId, DiscoveryResultRequest request, CancellationToken ct) =>
        PostAsync<object>($"/internal/v1/jobs/{jobId}/discovery", request, ct, expectBody: false);

    public Task GenerationResultAsync(Guid jobId, GenerationResultRequest request, CancellationToken ct) =>
        PostAsync<object>($"/internal/v1/jobs/{jobId}/generation", request, ct, expectBody: false);

    public Task CompleteAsync(Guid jobId, CompleteJobRequest request, CancellationToken ct) =>
        PostAsync<object>($"/internal/v1/jobs/{jobId}/complete", request, ct, expectBody: false);

    private async Task<T?> PostAsync<T>(string path, object body, CancellationToken ct, bool expectBody = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body, options: Json) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await token(ct));
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            string? code = null;
            try
            {
                code = JsonDocument.Parse(text).RootElement.GetProperty("type").GetString()?.Split(':')[^1];
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
            }

            throw new PlatformException(response.StatusCode, code, $"{path}: HTTP {(int)response.StatusCode} {code}");
        }

        return expectBody ? await response.Content.ReadFromJsonAsync<T>(Json, ct) : default;
    }
}

/// <summary>Client credentials at the IdP (S6 T10): discovery → token endpoint, client_secret_post, cached until shortly before expiry.</summary>
public sealed class ClientCredentialsToken(HttpClient http, WorkerOptions options)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _token;
    private DateTimeOffset _expires;

    public async Task<string> GetAsync(CancellationToken ct)
    {
        if (_token is not null && DateTimeOffset.UtcNow < _expires) return _token;
        await _gate.WaitAsync(ct);
        try
        {
            if (_token is not null && DateTimeOffset.UtcNow < _expires) return _token;
            var discovery = await http.GetFromJsonAsync<JsonElement>(options.Authority.TrimEnd('/') + "/.well-known/openid-configuration", ct);
            var form = new Dictionary<string, string> { ["grant_type"] = "client_credentials", ["client_id"] = options.ClientId, ["client_secret"] = options.ClientSecret };
            if (options.Scope is { } scope) form["scope"] = scope;
            using var response = await http.PostAsync(discovery.GetProperty("token_endpoint").GetString(), new FormUrlEncodedContent(form), ct);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            _token = body.GetProperty("access_token").GetString()!;
            _expires = DateTimeOffset.UtcNow.AddSeconds(Math.Max(30, body.GetProperty("expires_in").GetInt32() - 60));
            return _token;
        }
        finally
        {
            _gate.Release();
        }
    }
}
