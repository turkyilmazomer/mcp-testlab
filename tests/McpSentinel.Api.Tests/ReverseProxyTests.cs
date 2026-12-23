using System.Net;
using McpSentinel.Infrastructure.Tests;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace McpSentinel.Api.Tests;

/// <summary>
/// Behind a TLS-terminating reverse proxy (DEPLOYMENT §8): the scheme and client address come from X-Forwarded-* — but
/// only from configured proxies. Real HTTP over Kestrel, so the connection's address is the loopback address.
/// </summary>
public sealed class ReverseProxyTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private SqlServerFixture Sql { get; } = sql;

    private const string ClientAddress = "203.0.113.7";

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("127.0.0.0/8", true)]
    [InlineData("10.0.0.0/8", false)]   // configured, but the request does not come from it
    [InlineData(null, false)]           // nothing configured: the default
    public async Task Forwarded_headers_are_believed_only_from_trusted_proxies(string? proxy, bool believed)
    {
        var settings = proxy is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["Sentinel:ReverseProxy:TrustedProxies:0"] = proxy };
        await using var host = new ApiHost(await Sql.CreateMigratedDatabaseAsync(Ct), Idp, settings);
        host.UseKestrel(0);
        host.StartServer();
        host.KestrelAddress = new Uri(host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());

        // The scheme: the sign-in sends the IdP a callback address built from the request — https only when believed.
        using var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = host.KestrelAddress };
        using var login = new HttpRequestMessage(HttpMethod.Get, "/bff/login");
        login.Headers.Add("X-Forwarded-Proto", "https");
        login.Headers.Add("X-Forwarded-For", ClientAddress);
        var challenge = await browser.SendAsync(login, Ct);
        var callback = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(challenge.Headers.Location!.Query)["redirect_uri"].ToString();
        Assert.StartsWith(believed ? "https://" : "http://", callback, StringComparison.Ordinal);

        // The client address the audit records.
        var (developer, _) = await host.CallerWithRoleAsync("dev", "developer", await host.ProjectAsync("stock"));
        using var denied = new HttpRequestMessage(HttpMethod.Post, "/api/v1/projects/stock/archive");
        denied.Headers.Add("X-Forwarded-Proto", "https");
        denied.Headers.Add("X-Forwarded-For", ClientAddress);
        Assert.Equal(HttpStatusCode.Forbidden, (await developer.SendAsync(denied, Ct)).StatusCode);
        await using var db = host.Db();
        var recorded = await db.AuditEvents.Where(e => e.Action == "authorization.denied").Select(e => e.SourceAddress).SingleAsync(Ct);
        Assert.Equal(believed ? ClientAddress : "127.0.0.1", recorded);
    }

    [Theory]
    [InlineData("proxy.internal", "is not an IP address or CIDR network")]
    [InlineData("0.0.0.0/0", "would trust every address")]
    public async Task A_proxy_list_that_cannot_be_trusted_stops_the_start(string entry, string message)
    {
        await using var host = new ApiHost(await Sql.CreateMigratedDatabaseAsync(Ct), Idp, new Dictionary<string, string> { ["Sentinel:ReverseProxy:TrustedProxies:0"] = entry });
        var error = Assert.ThrowsAny<Exception>(() => host.CreateClient());
        Assert.Contains(message, error.ToString(), StringComparison.Ordinal);
    }
}
