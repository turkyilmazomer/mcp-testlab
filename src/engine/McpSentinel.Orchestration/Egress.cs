using System.Net;
using System.Net.Sockets;

namespace McpSentinel.Orchestration;

public enum EgressPurpose { Mcp, Llm }

/// <summary>
/// One allowed destination (an admin network rule): a host pattern (<c>mcp.example.com</c> or <c>*.example.com</c>) or
/// a network (CIDR), optionally limited to ports, and whether plain http is acceptable (on-prem endpoints only).
/// </summary>
public sealed record EgressRule(EgressPurpose Purpose, string? HostPattern, IPNetwork? Network, IReadOnlySet<int>? Ports, bool AllowHttp)
{
    public bool MatchesHost(string host)
    {
        if (HostPattern is null) return false;
        if (HostPattern.StartsWith("*.", StringComparison.Ordinal))
            return host.EndsWith(HostPattern[1..], StringComparison.OrdinalIgnoreCase) && host.Length > HostPattern.Length - 1;
        return string.Equals(host, HostPattern, StringComparison.OrdinalIgnoreCase);
    }

    public bool AllowsPort(int port) => Ports is null || Ports.Contains(port);
}

/// <summary>Raised when the egress policy refuses a connection; the message says why (never a secret).</summary>
public sealed class EgressDeniedException(string message) : HttpRequestException(message);

/// <summary>A response grew past the egress response cap (SECURITY §8.3): the platform stops reading and drops the connection.</summary>
public sealed class EgressResponseTooLargeException(string message) : IOException(message);

/// <summary>
/// SSRF protection for every outbound HTTP connection in central mode (SECURITY §8.2): https only (http when a rule
/// allows it), host and port must match an allow rule of the purpose, every resolved address is checked against deny
/// ranges (loopback, link-local and cloud metadata, unspecified, multicast, IPv6 equivalents, IPv4-mapped forms, and the
/// platform's own networks) unless a rule names the address's network explicitly, the connection goes to the checked
/// address (no DNS rebinding between check and connect; TLS still validates the host name), and redirects are never
/// followed.
/// </summary>
public sealed class EgressPolicy(IReadOnlyList<EgressRule> rules, IReadOnlyList<IPNetwork>? platformNetworks = null, long maxResponseBytes = EgressPolicy.DefaultMaxResponseBytes)
{
    /// <summary>
    /// The default cap on one HTTP response body through egress (SECURITY §8.3): a tool result is capped at 1 MiB by the
    /// engine and an item trace at 20 MiB; no single response of an MCP server or model provider needs more than this.
    /// </summary>
    public const long DefaultMaxResponseBytes = 32L * 1024 * 1024;

    public long MaxResponseBytes { get; } = maxResponseBytes > 0 ? maxResponseBytes : throw new ArgumentOutOfRangeException(nameof(maxResponseBytes));

    private static readonly IPNetwork[] AlwaysDenied =
    [
        IPNetwork.Parse("0.0.0.0/8"), IPNetwork.Parse("127.0.0.0/8"), IPNetwork.Parse("169.254.0.0/16"), IPNetwork.Parse("224.0.0.0/4"),
        IPNetwork.Parse("240.0.0.0/4"), IPNetwork.Parse("100.100.100.200/32"),   // Alibaba metadata
        IPNetwork.Parse("::/128"), IPNetwork.Parse("::1/128"), IPNetwork.Parse("fe80::/10"), IPNetwork.Parse("ff00::/8"), IPNetwork.Parse("fd00:ec2::254/128"),
    ];

    public IReadOnlyList<EgressRule> Rules { get; } = rules;

    public HttpMessageHandler CreateHandler(EgressPurpose purpose) => new EgressHandler(this, purpose);

    /// <summary>The rule that admits this host and port for the purpose (host patterns by name, networks by literal IP).</summary>
    public EgressRule? Match(EgressPurpose purpose, string host, int port)
    {
        var literal = IPAddress.TryParse(host.Trim('[', ']'), out var ip) ? Normalize(ip) : null;
        return Rules.FirstOrDefault(r => r.Purpose == purpose && r.AllowsPort(port)
                                         && (r.MatchesHost(host) || (literal is not null && r.Network is { } n && n.Contains(literal))));
    }

    /// <summary>The first address a connection may use, or a reason why none may (checked before connecting, not after).</summary>
    public (IPAddress? Address, string? Denied) Choose(EgressPurpose purpose, IReadOnlyList<IPAddress> resolved, int port)
    {
        if (resolved.Count == 0) return (null, "the host did not resolve");
        foreach (var raw in resolved)
        {
            var address = Normalize(raw);
            if (!IsDenied(address) || NamedExactly(purpose, port, address)) return (address, null);
        }

        return (null, $"every address of the host is in a denied range ({string.Join(", ", resolved)})");
    }

    public bool IsDenied(IPAddress address)
    {
        var a = Normalize(address);
        return AlwaysDenied.Any(n => n.Contains(a)) || (platformNetworks?.Any(n => n.Contains(a)) ?? false);   // broadcast: in 240/4
    }

    /// <summary>
    /// A denied address is reachable only through a network rule that names it exactly (SECURITY §8.3): the rule's
    /// network lies inside every denied range the address is in. A broad rule for the company's servers
    /// (<c>10.0.0.0/8</c>) therefore does not open the platform's own subnet (<c>10.20.0.0/16</c>: database, queue, Api)
    /// that happens to be inside it; <c>10.20.0.5/32</c> or the platform subnet itself, written on purpose, does.
    /// </summary>
    private bool NamedExactly(EgressPurpose purpose, int port, IPAddress address)
    {
        var denied = AlwaysDenied.Concat(platformNetworks ?? []).Where(n => n.Contains(address)).ToList();
        return Rules.Any(r => r.Purpose == purpose && r.AllowsPort(port) && r.Network is { } rule && rule.Contains(address)
                              && denied.All(d => rule.PrefixLength >= d.PrefixLength && d.Contains(Normalize(rule.BaseAddress))));
    }

    /// <summary>
    /// IPv4-mapped IPv6 (::ffff:127.0.0.1) is checked and connected to as IPv4. .NET 10's <see cref="IPNetwork.Contains"/>
    /// already maps such addresses (verified), so this is defense in depth: the deny check must not depend on that behaviour.
    /// </summary>
    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private sealed class EgressHandler : DelegatingHandler
    {
        private readonly EgressPolicy _policy;
        private readonly EgressPurpose _purpose;

        public EgressHandler(EgressPolicy policy, EgressPurpose purpose)
        {
            _policy = policy;
            _purpose = purpose;
            InnerHandler = new SocketsHttpHandler { AllowAutoRedirect = false, ConnectCallback = ConnectAsync, UseProxy = false };
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri ?? throw new EgressDeniedException("Egress denied: no request URI.");
            var rule = _policy.Match(_purpose, uri.IdnHost, uri.Port)
                       ?? throw new EgressDeniedException($"Egress denied: no {_purpose.ToString().ToLowerInvariant()} network rule allows {uri.IdnHost}:{uri.Port}.");
            if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && rule.AllowHttp))
                throw new EgressDeniedException($"Egress denied: {uri.Scheme} to {uri.IdnHost} (https required; a rule may allow http for an on-prem endpoint).");
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

            // Response cap: a declared length over the cap is refused before reading; otherwise the body is counted as read
            // (streamed responses — SSE — included), so a server cannot exhaust the worker's memory.
            var cap = _policy.MaxResponseBytes;
            if (response.Content.Headers.ContentLength is > 0 and var length && length > cap)
            {
                response.Dispose();
                throw new EgressResponseTooLargeException($"The response of {uri.IdnHost} declares {length} bytes, over the {cap}-byte egress response cap.");
            }

            var headers = response.Content.Headers.ToList();
            var capped = new StreamContent(new CappedStream(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cap, uri.IdnHost));
            foreach (var (name, values) in headers) capped.Headers.TryAddWithoutValidation(name, values);
            response.Content = capped;
            return response;
        }

        private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
        {
            var host = context.DnsEndPoint.Host;
            var port = context.DnsEndPoint.Port;
            if (_policy.Match(_purpose, host, port) is null)
                throw new EgressDeniedException($"Egress denied: no network rule allows {host}:{port}.");
            IReadOnlyList<IPAddress> addresses = IPAddress.TryParse(host.Trim('[', ']'), out var literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
            var (address, denied) = _policy.Choose(_purpose, addresses, port);
            if (address is null) throw new EgressDeniedException($"Egress denied for {host}: {denied}.");

            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken).ConfigureAwait(false);   // the checked address
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    }

    /// <summary>Counts what is read and fails the read that would pass the cap (the connection is then dropped with the stream).</summary>
    private sealed class CappedStream(Stream inner, long cap, string host) : Stream
    {
        private long _read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int Count(int n)
        {
            _read += n;
            if (_read > cap)
            {
                inner.Dispose();
                throw new EgressResponseTooLargeException($"The response of {host} passed the {cap}-byte egress response cap; the connection was dropped.");
            }

            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
