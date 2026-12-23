using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace McpSentinel.Api;

/// <summary>
/// Section <c>Sentinel:ReverseProxy</c> (DEPLOYMENT §8): the reverse proxies whose <c>X-Forwarded-*</c> headers are believed.
/// Empty (the default): none — the Api serves TLS itself, and a client cannot make a plain request look like HTTPS or
/// choose the address the audit records.
/// </summary>
public sealed class ReverseProxyOptions
{
    public const string Section = "Sentinel:ReverseProxy";

    /// <summary>IP addresses or CIDR networks of the proxies directly in front of the Api.</summary>
    public List<string> TrustedProxies { get; set; } = [];

    /// <summary>How many proxies in a chain are unwrapped (each must be trusted).</summary>
    public int ForwardLimit { get; set; } = 1;

    /// <summary>Also believe <c>X-Forwarded-Host</c> (only when the proxy changes the Host header).</summary>
    public bool ForwardHost { get; set; }

    public IEnumerable<string> Problems()
    {
        foreach (var entry in TrustedProxies.Where(e => !IPAddress.TryParse(e, out _) && !System.Net.IPNetwork.TryParse(e, out _)))
            yield return $"TrustedProxies: '{entry}' is not an IP address or CIDR network.";
        foreach (var entry in TrustedProxies.Where(e => System.Net.IPNetwork.TryParse(e, out var n) && n.PrefixLength == 0))
            yield return $"TrustedProxies: '{entry}' would trust every address.";
        if (ForwardLimit is < 1 or > 10) yield return "ForwardLimit must be 1–10.";
    }

    /// <summary>The middleware's options: only the configured proxies, never ASP.NET Core's default (loopback).</summary>
    public ForwardedHeadersOptions ToMiddlewareOptions()
    {
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | (ForwardHost ? ForwardedHeaders.XForwardedHost : 0),
            ForwardLimit = ForwardLimit,
            RequireHeaderSymmetry = false,
        };
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var entry in TrustedProxies)
        {
            if (IPAddress.TryParse(entry, out var address)) options.KnownProxies.Add(address);
            else options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(entry));
        }

        return options;
    }
}
