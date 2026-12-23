using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Workers;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace McpSentinel.Worker;

/// <summary>
/// Consumes the pool's queue and runs claimed jobs (ARCHITECTURE §8.3, spike S5):
/// <list type="bullet">
/// <item>ack after the claim, never after completion (the broker's consumer timeout would hand a running job to another worker);</item>
/// <item>never <c>nack(requeue=true)</c>; a malformed message is rejected without requeue (→ dead-letter queue);</item>
/// <item>a message whose job cannot be claimed (taken, cancelled, unknown) is acked: SQL is the source of truth;</item>
/// <item>if the Api is unreachable the message is acked too: the reaper re-publishes queued jobs whose message was lost;</item>
/// <item>a consumer cancelled by the broker is re-subscribed deliberately, not left to topology recovery;</item>
/// <item>a lost channel or connection (broker restart, forced close) is noticed and the consumer subscribes again once
/// the connection has recovered; a claimed job runs even if its ack can no longer be sent (the redelivery is refused
/// at claim).</item>
/// </list>
/// </summary>
public sealed class JobConsumer(PlatformClient platform, JobRunner runner, WorkerOptions options, ILogger<JobConsumer> logger) : BackgroundService
{
    private static readonly TimeSpan ResubscribeDelay = TimeSpan.FromSeconds(1);
    private readonly SemaphoreSlim _slots = new(options.MaxConcurrency, options.MaxConcurrency);
    private int _running;

    /// <summary>Longest wait between start-up attempts.</summary>
    public static TimeSpan MaxStartupDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Retries <paramref name="step"/> with growing delays (1 s, 2 s, 4 s … <see cref="MaxStartupDelay"/>) until it succeeds or the host stops.</summary>
    private async Task<T> UntilAsync<T>(string what, Func<Task<T>> step, CancellationToken stoppingToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await step();
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                var delay = TimeSpan.FromSeconds(Math.Min(Math.Pow(2, attempt - 1), MaxStartupDelay.TotalSeconds));
                logger.LogWarning("Could not {What} (attempt {Attempt}): {Error}; retrying in {Delay} s", what, attempt, Reason(ex), delay.TotalSeconds);
                await Task.Delay(delay, stoppingToken);
            }
        }
    }

    /// <summary>
    /// The message with its cause: the broker client says "None of the specified endpoints were reachable" for a refused
    /// sign-in, a wrong virtual host and a closed port alike — the reason is in the innermost exception.
    /// </summary>
    internal static string Reason(Exception ex)
    {
        var innermost = ex;
        while (innermost.InnerException is not null) innermost = innermost.InnerException;
        return ReferenceEquals(innermost, ex) || ex.Message.Contains(innermost.Message, StringComparison.Ordinal) ? ex.Message : $"{ex.Message} ({innermost.Message})";
    }

    /// <summary>Set once registered (tests wait for it).</summary>
    public Guid? WorkerId { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Start-up order is not guaranteed (the Api, the IdP, the broker or the pool may not be there yet): retry until they are.
        var registered = await UntilAsync("register with the platform", () => platform.RegisterAsync(new RegisterWorkerRequest(options.Pool, options.InstanceName,
            typeof(JobConsumer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
            new JsonObject { ["maxConcurrency"] = options.MaxConcurrency, ["transports"] = new JsonArray("streamable-http", "legacy-sse") }), stoppingToken), stoppingToken);
        WorkerId = registered.WorkerId;
        var factory = new ConnectionFactory { Uri = new Uri(options.RabbitMqUri), AutomaticRecoveryEnabled = true, TopologyRecoveryEnabled = false, ClientProvidedName = $"mcp-sentinel-worker {options.InstanceName}" };
        await using var connection = await UntilAsync("connect to the broker", () => factory.CreateConnectionAsync(stoppingToken), stoppingToken);
        var status = "active";
        var heartbeat = TimeSpan.FromSeconds(registered.HeartbeatSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            if (status == "active")
            {
                IChannel channel;
                var cancelled = new TaskCompletionSource();
                string tag;
                try
                {
                    channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning("No channel to the broker ({Error}); retrying while the connection recovers", ex.Message);
                    await Task.Delay(ResubscribeDelay, stoppingToken);
                    continue;
                }

                await using (channel)
                {
                    channel.ChannelShutdownAsync += (_, _) =>
                    {
                        cancelled.TrySetResult();   // closed channel or connection: the consumer is gone with it
                        return Task.CompletedTask;
                    };
                    try
                    {
                        tag = await SubscribeAsync(channel, registered.WorkerId, cancelled, stoppingToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning("Subscribing failed ({Error}); retrying", ex.Message);
                        await Task.Delay(ResubscribeDelay, stoppingToken);
                        continue;
                    }

                    // Until the broker cancels the consumer, the channel is lost, or the platform drains/disables this worker.
                    while (!stoppingToken.IsCancellationRequested && !cancelled.Task.IsCompleted && status == "active")
                    {
                        await Task.WhenAny(Task.Delay(heartbeat, stoppingToken), cancelled.Task);
                        status = await BeatAsync(registered.WorkerId, status, stoppingToken);
                    }

                    if (channel.IsOpen && !cancelled.Task.IsCompleted) await channel.BasicCancelAsync(tag, cancellationToken: CancellationToken.None);
                }

                if (cancelled.Task.IsCompleted && !stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("The consumer was cancelled or its channel lost; subscribing again");
                    await Task.Delay(ResubscribeDelay, stoppingToken);
                }
            }
            else
            {
                await Task.Delay(heartbeat, stoppingToken);   // draining or disabled: running jobs finish, no new ones
                status = await BeatAsync(registered.WorkerId, status, stoppingToken);
            }
        }
    }

    private async Task<string> SubscribeAsync(IChannel channel, Guid workerId, TaskCompletionSource cancelled, CancellationToken stoppingToken)
    {
        var queue = "sentinel.jobs." + options.Pool;
        // The whole topology, with the same arguments as the Api's publisher (whichever side comes first declares it; a
        // mismatch would be a 406). The dead-letter exchange must exist before the first reject: a queue whose DLX is
        // missing drops rejected messages silently (S5).
        await channel.ExchangeDeclareAsync("sentinel.jobs", ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: stoppingToken);
        await channel.ExchangeDeclareAsync("sentinel.jobs.dlx", ExchangeType.Fanout, durable: true, autoDelete: false, cancellationToken: stoppingToken);
        await channel.QueueDeclareAsync("sentinel.jobs.dead", durable: true, exclusive: false, autoDelete: false,
            new Dictionary<string, object?> { ["x-queue-type"] = "quorum" }, cancellationToken: stoppingToken);
        await channel.QueueBindAsync("sentinel.jobs.dead", "sentinel.jobs.dlx", "", cancellationToken: stoppingToken);
        await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false,
            new Dictionary<string, object?> { ["x-queue-type"] = "quorum", ["x-dead-letter-exchange"] = "sentinel.jobs.dlx" }, cancellationToken: stoppingToken);
        await channel.BasicQosAsync(0, (ushort)options.MaxConcurrency, false, stoppingToken);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => OnMessageAsync(channel, workerId, delivery, stoppingToken);
        consumer.UnregisteredAsync += (_, _) =>
        {
            cancelled.TrySetResult();
            return Task.CompletedTask;
        };
        await channel.QueueBindAsync(queue, "sentinel.jobs", options.Pool, cancellationToken: stoppingToken);
        return await channel.BasicConsumeAsync(queue, autoAck: false, consumer, stoppingToken);
    }

    private async Task OnMessageAsync(IChannel channel, Guid workerId, BasicDeliverEventArgs delivery, CancellationToken stoppingToken)
    {
        if (!TryReadJobId(delivery.Body.Span, out var jobId))
        {
            logger.LogError("Malformed job message {MessageId}; dead-lettering it", delivery.BasicProperties.MessageId);
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false);
            return;
        }

        await _slots.WaitAsync(stoppingToken);
        JobPackage? package = null;
        try
        {
            package = await platform.ClaimAsync(jobId, workerId, stoppingToken);
        }
        catch (PlatformException ex) when (ex.IsConflictOrGone)
        {
            logger.LogInformation("Job {Job} not claimable ({Code}); dropping the message", jobId, ex.Code);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Claim of job {Job} failed; the reaper will publish it again", jobId);
        }
        finally
        {
            try
            {
                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);   // after the claim: SQL owns the job from here
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The channel is gone: the broker redelivers the message, and that claim is refused (409). A job
                // claimed here still runs — dropping it would leave it running in SQL until its lease expired.
                logger.LogWarning("Could not ack the message of job {Job} ({Error})", jobId, ex.Message);
            }

            if (package is null) _slots.Release();
        }

        if (package is null) return;
        Interlocked.Increment(ref _running);
        _ = Task.Run(async () =>
        {
            try
            {
                await runner.RunAsync(package, stoppingToken);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
                _slots.Release();
            }
        }, CancellationToken.None);
    }

    private async Task<string> BeatAsync(Guid workerId, string current, CancellationToken ct)
    {
        try
        {
            return (await platform.HeartbeatAsync(workerId, Volatile.Read(ref _running), ct)).Status;
        }
        catch (Exception ex) when (ex is HttpRequestException or PlatformException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Worker heartbeat failed");
            return current;
        }
    }

    private static bool TryReadJobId(ReadOnlySpan<byte> body, out Guid jobId)
    {
        jobId = default;
        try
        {
            using var document = JsonDocument.Parse(Encoding.UTF8.GetString(body));
            return document.RootElement.TryGetProperty("jobId", out var value) && value.TryGetGuid(out jobId);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public override void Dispose()
    {
        _slots.Dispose();
        base.Dispose();
    }
}
