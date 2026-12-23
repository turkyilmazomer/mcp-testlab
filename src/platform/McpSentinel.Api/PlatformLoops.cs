using McpSentinel.Application.Dispatch;
using McpSentinel.Infrastructure.Dispatch;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace McpSentinel.Api;

/// <summary>
/// The background loops of ARCHITECTURE §8.3 — scheduler, reaper, outbox publisher, finalizer, retention purge — in exactly one Api instance at a
/// time (leader election on SQL Server). Every round runs in its own DI scope; a failure is logged and the next round tries again.
/// </summary>
internal sealed class PlatformLoops(IServiceScopeFactory scopes, ILeaderLock leaderLock, DispatchOptions options, ILogger<PlatformLoops> logger) : BackgroundService
{
    public const string LockName = "mcp-sentinel/platform-loops";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMilliseconds(options.IntervalMilliseconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            ILeadership? leadership = null;
            try
            {
                leadership = await leaderLock.TryAcquireAsync(LockName, stoppingToken);
                if (leadership is null)
                {
                    await Task.Delay(interval * 2, stoppingToken);   // another instance leads
                    continue;
                }

                logger.LogInformation("This instance leads the scheduler, reaper, outbox publisher and finalizer");
                while (!stoppingToken.IsCancellationRequested && await leadership.IsHeldAsync(stoppingToken))
                {
                    await RoundAsync(stoppingToken);
                    await Task.Delay(interval, stoppingToken);
                }

                logger.LogWarning("Leadership of the background loops was lost");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Leader election failed; retrying");
                await Task.Delay(interval * 2, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
            }
            finally
            {
                if (leadership is not null) await leadership.DisposeAsync();
            }
        }
    }

    private async Task RoundAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            await services.GetRequiredService<JobScheduler>().RunOnceAsync(ct);
            await services.GetRequiredService<Reaper>().RunOnceAsync(ct);
            await services.GetRequiredService<OutboxPublisher>().RunOnceAsync(ct);
            await services.GetRequiredService<Application.Executions.ExecutionFinalizer>().RunOnceAsync(ct);
            await services.GetRequiredService<Application.Executions.RetentionService>().RunOnceAsync(ct);   // every IntervalMinutes
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "A scheduling round failed; the next round retries");
        }
    }
}

/// <summary>Readiness: without the broker nothing new is dispatched, but the Api still serves — degraded, not unhealthy.</summary>
internal sealed class MessageBrokerHealthCheck(RabbitMqDispatcher dispatcher) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default) =>
        await dispatcher.IsReachableAsync(ct)
            ? HealthCheckResult.Healthy("Message broker reachable.")
            : HealthCheckResult.Degraded("Message broker unreachable: new jobs wait in the outbox.");
}
