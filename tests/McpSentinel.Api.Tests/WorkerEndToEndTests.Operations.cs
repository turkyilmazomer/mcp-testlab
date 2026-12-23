using System.Net;
using System.Net.Http.Json;
using McpSentinel.Cli;
using McpSentinel.Cli.Remote;
using McpSentinel.Contracts.Executions;
using McpSentinel.Domain.Execution;
using McpSentinel.Tests.Shared;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Api.Tests;

/// <summary>
/// Worker operations with a real worker process and broker: an operator drains a worker before an upgrade (its running
/// job finishes, new work waits in the queue), then reactivates it (the waiting work runs).
/// </summary>
public sealed partial class WorkerEndToEndTests
{
    [Fact]
    public async Task A_drained_worker_finishes_its_running_job_takes_no_new_work_and_resumes_when_reactivated()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync(extra: new() { ["Sentinel:Workers:HeartbeatSeconds"] = "1" });
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        var (operatorClient, _) = await host.CallerWithRoleAsync("operator", "platform-admin");
        await using var worker = await StartWorkerAsync(host, pool, "upgrade-me");
        var workerId = (await operatorClient.GetFromJsonAsync<List<WorkerDto>>("/api/v1/workers", Ct))!.Single().Id;

        var running = await RunAsync(owner, [Wait4s], trials: 1);
        await UntilAsync(host, db => db.Attempts.AnyAsync(Ct));   // inside the four-second call
        var drained = await operatorClient.PostAsync($"/api/v1/workers/{workerId}/drain", null, Ct);
        Assert.Equal("draining", (await drained.Content.ReadFromJsonAsync<WorkerDto>(Ct))!.Status);
        await Task.Delay(2500, Ct);   // two heartbeats: the worker has seen the status and stopped consuming

        var waiting = await RunAsync(owner, [Functional], trials: 1);
        Assert.Equal(("completed", "passed"), (await WaitAsync(owner, running.Id, e => e.Status is "completed" or "failed") is var r ? (r.Status, r.Verdict) : default));
        await Task.Delay(3000, Ct);
        var held = await owner.GetFromJsonAsync<ExecutionDto>($"/api/v1/projects/stock/executions/{waiting.Id}", Ct);
        Assert.Equal(0, held!.Counters.Completed);
        await using (var db = host.Db())
        {
            Assert.Equal(JobStatus.Queued, await db.Jobs.Where(j => j.ExecutionId == waiting.Id).Select(j => j.Status).SingleAsync(Ct));
            Assert.False(await db.Attempts.AnyAsync(a => db.ExecutionItems.Any(i => i.Id == a.ExecutionItemId && i.ExecutionId == waiting.Id), Ct));
        }

        await operatorClient.PostAsync($"/api/v1/workers/{workerId}/activate", null, Ct);
        var resumed = await WaitAsync(owner, waiting.Id, e => e.Status is "completed" or "failed" or "cancelled");
        Assert.Equal(("completed", "passed"), (resumed.Status, resumed.Verdict));
        await using (var db = host.Db())
        {
            Assert.Equal([workerId], await db.Attempts.Select(a => a.WorkerId).Distinct().ToListAsync(Ct));   // the same worker, not a new one
        }
    }

    [Fact]
    public async Task A_rate_limited_cli_waits_for_retry_after_and_still_finishes_its_run()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync(extra: new() { ["Sentinel:RateLimits:RequestsPerSecond"] = "1", ["Sentinel:RateLimits:Burst"] = "10" });
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        await using var worker = await StartWorkerAsync(host, pool);
        var ci = await CiTokenAsync(owner);
        using var dir = new TempProject("stock", fixture.Url, ("functional.yaml", Functional));

        // The CLI polls every 50 ms: far above one request per second, so the platform refuses some of its requests.
        var seen = new List<HttpStatusCode>();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await SentinelCli.InvokeAsync(["run", dir.Path, "--project", dir.ProjectFile, "--remote", "--wait"], output, error, new CliHost
        {
            Environment = name => name switch { "SENTINEL_URL" => "https://localhost", "SENTINEL_TOKEN" => ci, _ => null },
            PlatformHandler = () => new Recording(host.Server.CreateHandler(), seen), PollInterval = TimeSpan.FromMilliseconds(50),
        }, Ct);

        Assert.True(code == ExitCodes.Passed, $"exit {code}\n{output}\n{error}");
        Assert.Contains("Result: passed", output.ToString(), StringComparison.Ordinal);
        lock (seen) Assert.Contains(HttpStatusCode.TooManyRequests, seen);   // refused, waited for Retry-After, went on
    }

    /// <summary>Below the CLI's retry handler: records what the platform really answered.</summary>
    private sealed class Recording(HttpMessageHandler inner, List<HttpStatusCode> seen) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            lock (seen) seen.Add(response.StatusCode);
            return response;
        }
    }
}
