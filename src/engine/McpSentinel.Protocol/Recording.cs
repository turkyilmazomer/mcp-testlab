using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace McpSentinel.Protocol;

/// <summary>
/// One recorded item. Layer: <c>jsonrpc</c> (a message as sent/received by the SDK transport), <c>stdout-json</c>
/// (a raw JSON line on a stdio server's stdout — the wire truth) or <c>stdout-raw</c> (a non-JSON stdout line).
/// </summary>
public sealed record ProtocolRecord(int Sequence, bool Outgoing, string Layer, string Text, DateTimeOffset At);

/// <summary>Thread-safe, ordered recording of everything observed on one connection (ADR-006, spike S1).</summary>
public sealed class ProtocolRecorder
{
    private readonly List<ProtocolRecord> _records = [];
    private readonly Lock _gate = new();
    private int _sequence;

    public int Add(bool outgoing, string layer, string text)
    {
        lock (_gate)
        {
            var seq = ++_sequence;
            _records.Add(new ProtocolRecord(seq, outgoing, layer, text, DateTimeOffset.UtcNow));
            return seq;
        }
    }

    public IReadOnlyList<ProtocolRecord> Snapshot()
    {
        lock (_gate) return [.. _records];
    }
}

/// <summary>Decorates an SDK client transport so every JSON-RPC message is recorded as sent and received.</summary>
internal sealed class RecordingClientTransport(IClientTransport inner, ProtocolRecorder recorder) : IClientTransport, IAsyncDisposable
{
    public string Name => inner.Name;

    public async Task<ITransport> ConnectAsync(CancellationToken cancellationToken = default) =>
        new RecordingTransport(await inner.ConnectAsync(cancellationToken).ConfigureAwait(false), recorder);

    public ValueTask DisposeAsync() => inner is IAsyncDisposable d ? d.DisposeAsync() : ValueTask.CompletedTask;
}

internal sealed class RecordingTransport : ITransport
{
    private readonly ITransport _inner;
    private readonly ProtocolRecorder _recorder;
    private readonly Channel<JsonRpcMessage> _incoming = Channel.CreateUnbounded<JsonRpcMessage>();

    public RecordingTransport(ITransport inner, ProtocolRecorder recorder)
    {
        _inner = inner;
        _recorder = recorder;
        _ = Task.Run(PumpAsync);
    }

    public string? SessionId => _inner.SessionId;

    public ChannelReader<JsonRpcMessage> MessageReader => _incoming.Reader;

    public Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default)
    {
        _recorder.Add(true, "jsonrpc", Serialize(message));
        return _inner.SendMessageAsync(message, cancellationToken);
    }

    public ValueTask DisposeAsync() => _inner.DisposeAsync();

    private async Task PumpAsync()
    {
        try
        {
            await foreach (var m in _inner.MessageReader.ReadAllAsync().ConfigureAwait(false))
            {
                _recorder.Add(false, "jsonrpc", Serialize(m));
                await _incoming.Writer.WriteAsync(m).ConfigureAwait(false);
            }

            _incoming.Writer.TryComplete();
        }
        catch (Exception ex)
        {
            _incoming.Writer.TryComplete(ex);
        }
    }

    private static string Serialize(JsonRpcMessage m) => JsonSerializer.Serialize(m, McpJsonUtilities.DefaultOptions);
}

/// <summary>
/// Read-side tee for a stdio server's stdout: passes bytes through unchanged and records every complete line that is not
/// a JSON-RPC message (PROTO-T-001). The SDK silently ignores such lines (spike S1).
/// </summary>
internal sealed class StdoutTeeStream(Stream inner, ProtocolRecorder recorder) : Stream
{
    private readonly StringBuilder _line = new();
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var n = inner.Read(buffer, offset, count);
        Observe(buffer.AsSpan(offset, n));
        return n;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var n = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        Observe(buffer.Span[..n]);
        return n;
    }

    private void Observe(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return;
        Span<char> chars = stackalloc char[Encoding.UTF8.GetMaxCharCount(Math.Min(bytes.Length, 4096))];
        while (!bytes.IsEmpty)
        {
            var chunk = bytes[..Math.Min(bytes.Length, 4096)];
            var count = _decoder.GetChars(chunk, chars, flush: false);
            foreach (var c in chars[..count])
            {
                if (c == '\n')
                {
                    var line = _line.ToString().TrimEnd('\r');
                    _line.Clear();
                    if (line.Length == 0) continue;
                    // The raw line is the wire truth. The SDK drops messages it cannot parse (e.g. an error without a code)
                    // before they reach message-level recording, so conformance rules read these lines for stdio.
                    if (line.TrimStart().StartsWith('{')) recorder.Add(false, "stdout-json", line.Length > 1_000_000 ? line[..1_000_000] : line);
                    else recorder.Add(false, "stdout-raw", line.Length > 2000 ? line[..2000] : line);
                }
                else if (_line.Length < 64 * 1024)
                {
                    _line.Append(c);
                }
            }

            bytes = bytes[chunk.Length..];
        }
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }
}
