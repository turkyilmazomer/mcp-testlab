using System.Net;
using System.Net.Sockets;
using McpSentinel.Contracts.Workers;
using McpSentinel.Orchestration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace McpSentinel.Worker;

/// <summary>
/// Looks every <see cref="Interval"/> whether the MCP servers of this worker's pool answer, and tells the platform. A
/// check is one HTTP HEAD to the server's address through the egress rules: no credential is sent, no MCP session is
/// opened and no tool is called. Any answer means the server is up (one that wants a sign-in answers 401); no answer, or a
/// gateway that says it has nothing behind it (502, 503, 504), means it is down. A failure is tried once more first.
/// </summary>
public sealed class ServerWatch(PlatformClient platform, JobConsumer consumer, IReadOnlyList<IPNetwork> platformNetworks, ILogger<ServerWatch> logger) : BackgroundService
{
    public static TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);
    public static TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
    public static TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (consumer.WorkerId is { } worker) await CheckAllAsync(worker, stoppingToken);
                await Task.Delay(consumer.WorkerId is null ? TimeSpan.FromSeconds(1) : Interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            // Never the end of the worker: the next round tries again.
            catch (Exception ex)
            {
                logger.LogWarning("Could not check the servers: {Error}", ex.Message);
                await Task.Delay(Interval, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }

    private async Task CheckAllAsync(Guid worker, CancellationToken ct)
    {
        var due = await platform.DueServerChecksAsync(worker, ct);
        if (due.Servers.Count == 0) return;
        using var http = new HttpClient(JobRunner.Egress(due.Egress, platformNetworks).CreateHandler(EgressPurpose.Mcp)) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        using var slots = new SemaphoreSlim(8);
        var results = await Task.WhenAll(due.Servers.Select(async s =>
        {
            await slots.WaitAsync(ct);
            try
            {
                var error = await CheckAsync(http, s.Url, ct);
                if (error is not null)
                {
                    await Task.Delay(RetryDelay, ct);
                    error = await CheckAsync(http, s.Url, ct);
                }

                return new ServerCheckResult(s.ServerEnvironmentId, s.Url, error);
            }
            finally
            {
                slots.Release();
            }
        }));
        await platform.ServerChecksAsync(worker, new ServerCheckResults(results), ct);
    }

    /// <summary>Null when the server answered, else why not.</summary>
    public static async Task<string?> CheckAsync(HttpClient http, string url, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            return response.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout
                ? $"HTTP {(int)response.StatusCode}: the gateway answered, the server behind it did not"
                : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return $"No answer in {Timeout.TotalSeconds:0} seconds";
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or IOException or UriFormatException or InvalidOperationException)
        {
            return JobConsumer.Reason(ex);
        }
    }
}
