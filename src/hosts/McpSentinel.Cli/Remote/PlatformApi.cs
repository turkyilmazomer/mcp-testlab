using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using McpSentinel.Contracts.Datasets;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Contracts.Scenarios;

namespace McpSentinel.Cli.Remote;

/// <summary>What the CLI needs from its surroundings; tests replace the environment and the HTTP handler.</summary>
public sealed class CliHost
{
    public static readonly CliHost Default = new();

    public Func<string, string?> Environment { get; init; } = System.Environment.GetEnvironmentVariable;

    /// <summary>Null: a normal <see cref="HttpClientHandler"/> (system proxy and certificate store).</summary>
    public Func<HttpMessageHandler>? PlatformHandler { get; init; }

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Null: a normal handler for OAuth endpoints (sentinel auth). Tests reach fixtures through it.</summary>
    public Func<HttpMessageHandler>? OAuthHandler { get; init; }

    /// <summary>
    /// Asks the person at the terminal to choose one of several keys (which server, which model). Null when nobody can be
    /// asked — redirected input or output, or a CI variable is set: a pipeline never waits for an answer.
    /// </summary>
    public Func<string, IReadOnlyList<string>, string?>? Choose { get; init; } = Terminal.ConsoleChoice(System.Environment.GetEnvironmentVariable);

    /// <summary>Asks the person at the terminal for a line of text, offering a default. Null when nobody can be asked.</summary>
    public Func<string, string?, string?>? Ask { get; init; } = Terminal.ConsoleAsk(System.Environment.GetEnvironmentVariable);

    /// <summary>Asks for a secret without showing what is typed. Null when nobody can be asked.</summary>
    public Func<string, string?>? AskSecret { get; init; } = Terminal.ConsoleSecret(System.Environment.GetEnvironmentVariable);

    /// <summary>Standard input for <c>--token-stdin</c>. Null: the console's.</summary>
    public TextReader? Input { get; init; }

    /// <summary>The file of <c>sentinel login</c>. Null: <c>~/.config/mcp-sentinel/platform-credentials.json</c>. Tests point it elsewhere.</summary>
    public string? PlatformLogins { get; init; } = System.Environment.GetEnvironmentVariable("SENTINEL_PLATFORM_CREDENTIALS");

    /// <summary>Colors in the output. Null: only when the CLI writes to the console and it is a terminal.</summary>
    public bool? Color { get; init; }

    /// <summary>The width lines are fitted to. Null: the terminal's own width when the CLI writes to one; 0: lines are left as they are.</summary>
    public int? TerminalWidth { get; init; }

    /// <summary>Progress redrawn in place instead of one line per step. Null: only on a terminal, and never in CI or with TERM=dumb.</summary>
    public bool? InPlaceProgress { get; init; }

    /// <summary>Opens the sign-in page (null: the system browser). Tests act as the browser.</summary>
    public Func<Uri, Task>? OpenBrowser { get; init; }

    /// <summary>Null: wait as the authorization server asks between device-code polls. Tests shorten it.</summary>
    public Func<TimeSpan, CancellationToken, Task>? OAuthDelay { get; init; }
}

/// <summary>A platform call failed in a way that ends the command with <see cref="ExitCode"/> (ARCHITECTURE §12).</summary>
public sealed class PlatformException(int exitCode, string message) : Exception(message)
{
    public int ExitCode { get; } = exitCode;

    /// <summary>The problem code (e.g. <c>sync-conflict</c>) when the platform answered with a problem.</summary>
    public string? Code { get; init; }
}

/// <summary>The project-scoped execution endpoints of <c>/api/v1</c>, with a personal or CI token (SECURITY §3).</summary>
internal sealed class PlatformApi(HttpClient http, string project)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static PlatformApi Create(Uri platform, string token, string project, CliHost host)
    {
        var client = new HttpClient(new RateLimitRetryHandler(host.PlatformHandler?.Invoke() ?? new HttpClientHandler()), disposeHandler: true)
        {
            BaseAddress = platform, Timeout = TimeSpan.FromSeconds(100),
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("mcp-sentinel-cli", Orchestration.RunCoordinator.EngineVersion));
        return new PlatformApi(client, project);
    }

    private string Executions => $"api/v1/projects/{Uri.EscapeDataString(project)}/executions";

    /// <summary>
    /// Created once even when retried: every try sends the same <c>Idempotency-Key</c>, so a lost response followed by a
    /// retry returns the execution the first try created.
    /// </summary>
    public async Task<ExecutionDto> CreateAsync(CreateExecutionRequest request, string idempotencyKey, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, Executions) { Content = JsonContent.Create(request, options: Json) };
                message.Headers.Add("Idempotency-Key", idempotencyKey);
                using var response = await http.SendAsync(message, ct).ConfigureAwait(false);
                return await ReadAsync<ExecutionDto>(response, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (Transient(ex) && attempt < 4)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2), ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Null execution when unchanged since <paramref name="etag"/> (304).</summary>
    public async Task<(ExecutionDto? Execution, string? ETag)> GetAsync(Guid id, string? etag, CancellationToken ct)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"{Executions}/{id}");
        if (etag is not null) message.Headers.TryAddWithoutValidation("If-None-Match", etag);
        using var response = await http.SendAsync(message, ct).ConfigureAwait(false);
        var current = response.Headers.ETag?.ToString() ?? etag;
        if (response.StatusCode == HttpStatusCode.NotModified) return (null, current);
        return (await ReadAsync<ExecutionDto>(response, ct).ConfigureAwait(false), current);
    }

    /// <summary>Who the token belongs to: what <c>sentinel login</c> checks before it stores a token, and what <c>whoami</c> shows.</summary>
    public Task<McpSentinel.Contracts.Iam.MeResponse> MeAsync(CancellationToken ct) => GetJsonAsync<McpSentinel.Contracts.Iam.MeResponse>("api/v1/me", ct);

    public Task<ExecutionResultsDto> ResultsAsync(Guid id, CancellationToken ct) => GetJsonAsync<ExecutionResultsDto>($"{Executions}/{id}/results", ct);

    public Task<List<ExecutionItemDto>> ItemsAsync(Guid id, CancellationToken ct) => GetJsonAsync<List<ExecutionItemDto>>($"{Executions}/{id}/items", ct);

    public Task<ExecutionItemDetailDto> ItemAsync(Guid id, ExecutionItemDto item, CancellationToken ct) =>
        GetJsonAsync<ExecutionItemDetailDto>($"{Executions}/{id}/items/{Uri.EscapeDataString(item.Scenario)}/{item.TargetOrdinal}/{item.Trial}", ct);

    /// <summary>The server's latest discoveries, newest first: their findings (conformance rules, tool lint) feed SARIF.</summary>
    public Task<List<DiscoveryDto>> DiscoveriesAsync(string server, CancellationToken ct) =>
        GetJsonAsync<List<DiscoveryDto>>($"api/v1/projects/{Uri.EscapeDataString(project)}/servers/{Uri.EscapeDataString(server)}/discoveries?limit=20", ct);

    /// <summary>The gate evaluations of the run, newest revision first (EVALUATION-SPEC §13).</summary>
    public Task<List<GateEvaluationDto>> GateAsync(Guid id, CancellationToken ct) => GetJsonAsync<List<GateEvaluationDto>>($"{Executions}/{id}/gate", ct);

    /// <summary>The comparisons stored with the run's baseline, newest first (EVALUATION-SPEC §11).</summary>
    public Task<List<RegressionComparisonDto>> RegressionAsync(Guid id, CancellationToken ct) =>
        GetJsonAsync<List<RegressionComparisonDto>>($"{Executions}/{id}/regression", ct);

    public async Task CancelAsync(Guid id, CancellationToken ct)
    {
        using var response = await http.PostAsync(new Uri($"{Executions}/{id}/cancel", UriKind.Relative), null, ct).ConfigureAwait(false);
        await ReadAsync<ExecutionDto>(response, ct).ConfigureAwait(false);
    }

    private string Sync => $"api/v1/projects/{Uri.EscapeDataString(project)}/sync";

    /// <summary>Every scenario of the project with its current and approved version (USER-WORKFLOWS §5).</summary>
    public Task<List<SyncScenarioDto>> SyncIndexAsync(CancellationToken ct) => GetJsonAsync<List<SyncScenarioDto>>($"{Sync}/scenarios", ct);

    public Task<ScenarioFileDto> ScenarioFileAsync(string key, int version, CancellationToken ct) =>
        GetJsonAsync<ScenarioFileDto>($"{Sync}/scenarios/{Uri.EscapeDataString(key)}/versions/{version.ToString(System.Globalization.CultureInfo.InvariantCulture)}", ct);

    /// <summary>Not retried: a push that reached the platform and lost its response is recognized on the next push (unchanged).</summary>
    public async Task<SyncPushResultDto> PushAsync(string content, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync(new Uri($"{Sync}/push", UriKind.Relative), new SyncPushRequest(content), Json, ct).ConfigureAwait(false);
        return await ReadAsync<SyncPushResultDto>(response, ct).ConfigureAwait(false);
    }

    public Task<DatasetExportDto> DatasetExportAsync(string dataset, string? version, CancellationToken ct) =>
        GetJsonAsync<DatasetExportDto>($"{Sync}/datasets/{Uri.EscapeDataString(dataset)}{(version is null ? "" : "?version=" + Uri.EscapeDataString(version))}", ct);

    private async Task<T> GetJsonAsync<T>(string path, CancellationToken ct)
    {
        using var response = await http.GetAsync(new Uri(path, UriKind.Relative), ct).ConfigureAwait(false);
        return await ReadAsync<T>(response, ct).ConfigureAwait(false);
    }

    /// <summary>Unreachable, timed out, or a gateway/overload status: worth another try.</summary>
    public static bool Transient(Exception ex) => ex switch
    {
        HttpRequestException => true,
        TaskCanceledException { InnerException: TimeoutException } => true,
        PlatformException { ExitCode: ExitCodes.PlatformUnreachable } => true,
        _ => false,
    };

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return (await response.Content.ReadFromJsonAsync<T>(Json, ct).ConfigureAwait(false))!;

        var (code, detail) = await ProblemAsync(response, ct).ConfigureAwait(false);
        var text = detail is null ? $"{(int)response.StatusCode} {response.ReasonPhrase}" : $"{detail} ({code ?? ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture)})";
        throw (int)response.StatusCode switch
        {
            401 => new PlatformException(ExitCodes.AuthenticationFailed, "The platform refused the token (401): it is unknown, expired or revoked.") { Code = code },
            403 => new PlatformException(ExitCodes.AuthenticationFailed, $"Not allowed: {text}") { Code = code },
            404 or 400 or 409 or 412 or 422 or 428 => new PlatformException(ExitCodes.InvalidInput, text) { Code = code },
            429 or 502 or 503 or 504 => new PlatformException(ExitCodes.PlatformUnreachable, $"The platform is unavailable: {text}") { Code = code },
            _ => new PlatformException(ExitCodes.PlatformUnreachable, $"The platform failed: {text}") { Code = code },
        };
    }

    private static async Task<(string? Code, string? Detail)> ProblemAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            string? Text(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            return (Text("title"), Text("detail"));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }
}
