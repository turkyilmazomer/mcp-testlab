using System.Text;
using McpSentinel.Application.Dispatch;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace McpSentinel.Infrastructure.Dispatch;

public sealed class RabbitMqOptions
{
    public const string Section = "Sentinel:RabbitMq";

    /// <summary>amqp(s)://user:password@host:port/vhost — from the environment, never from a file in the repository.</summary>
    public string? Uri { get; set; }

    public string Exchange { get; set; } = "sentinel.jobs";
}

/// <summary>
/// Topology and publishing per ADR-008 and spike S5: direct exchange <c>sentinel.jobs</c>, one quorum queue per pool
/// (<c>sentinel.jobs.{pool}</c>) dead-lettering to <c>sentinel.jobs.dlx</c> → <c>sentinel.jobs.dead</c>; persistent
/// messages, <c>mandatory</c>, publisher confirms. A return (no queue bound) is reported, never silently lost.
/// </summary>
public sealed class RabbitMqDispatcher(RabbitMqOptions options, ILogger<RabbitMqDispatcher> logger) : IJobDispatcher, IAsyncDisposable
{
    public const string DeadLetterExchange = "sentinel.jobs.dlx";
    public const string DeadLetterQueue = "sentinel.jobs.dead";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _declaredPools = new(StringComparer.Ordinal);
    private IConnection? _connection;
    private IChannel? _channel;

    public static string QueueOf(string poolKey) => "sentinel.jobs." + poolKey;

    public async Task<(DispatchResult Result, string? Error)> PublishAsync(string poolKey, string payload, string messageId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var channel = await ChannelAsync(ct);
            if (_declaredPools.Add(poolKey)) await DeclarePoolAsync(channel, poolKey, ct);
            var properties = new BasicProperties
            {
                Persistent = true, MessageId = messageId, ContentType = "application/json", Type = "job.dispatch",
                Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
            };
            await channel.BasicPublishAsync(options.Exchange, poolKey, mandatory: true, properties, Encoding.UTF8.GetBytes(payload), ct);
            return (DispatchResult.Published, null);
        }
        catch (PublishException ex) when (ex.IsReturn)
        {
            _declaredPools.Remove(poolKey);   // declare again next time (queue deleted by an operator?)
            return (DispatchResult.Unroutable, $"no queue bound for pool '{poolKey}'");
        }
        catch (Exception ex) when (ex is BrokerUnreachableException or AlreadyClosedException or OperationInterruptedException or PublishException
                                   or System.Net.Sockets.SocketException or IOException or TimeoutException)
        {
            logger.LogWarning(ex, "Publishing to RabbitMQ failed");
            await ResetAsync();
            return (DispatchResult.Unavailable, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Readiness: the broker accepts a connection and the topology can be declared.</summary>
    public async Task<bool> IsReachableAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await ChannelAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            await ResetAsync();
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IChannel> ChannelAsync(CancellationToken ct)
    {
        if (_channel is { IsOpen: true }) return _channel;
        await ResetAsync();
        var factory = new ConnectionFactory
        {
            Uri = new Uri(options.Uri ?? throw new InvalidOperationException($"{RabbitMqOptions.Section}:Uri is not configured.")),
            AutomaticRecoveryEnabled = true, TopologyRecoveryEnabled = true, ClientProvidedName = "mcp-sentinel-api",
        };
        _connection = await factory.CreateConnectionAsync(ct);
        _channel = await _connection.CreateChannelAsync(new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), ct);
        await _channel.ExchangeDeclareAsync(options.Exchange, ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: ct);
        await _channel.ExchangeDeclareAsync(DeadLetterExchange, ExchangeType.Fanout, durable: true, autoDelete: false, cancellationToken: ct);
        await _channel.QueueDeclareAsync(DeadLetterQueue, durable: true, exclusive: false, autoDelete: false,
            new Dictionary<string, object?> { ["x-queue-type"] = "quorum" }, cancellationToken: ct);
        await _channel.QueueBindAsync(DeadLetterQueue, DeadLetterExchange, "", cancellationToken: ct);
        _declaredPools.Clear();
        return _channel;
    }

    /// <summary>Every work queue has a dead-letter exchange (S5: without one, a crash-looping message is dropped silently).</summary>
    private async Task DeclarePoolAsync(IChannel channel, string poolKey, CancellationToken ct)
    {
        var queue = QueueOf(poolKey);
        await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false,
            new Dictionary<string, object?> { ["x-queue-type"] = "quorum", ["x-dead-letter-exchange"] = DeadLetterExchange }, cancellationToken: ct);
        await channel.QueueBindAsync(queue, options.Exchange, poolKey, cancellationToken: ct);
    }

    private async Task ResetAsync()
    {
        _declaredPools.Clear();
        try
        {
            if (_channel is not null) await _channel.DisposeAsync();
            if (_connection is not null) await _connection.DisposeAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogDebug(ex, "Ignoring an error while closing a broken RabbitMQ connection");
        }

        _channel = null;
        _connection = null;
    }

    public async ValueTask DisposeAsync()
    {
        await ResetAsync();
        _gate.Dispose();
    }
}
