using System.Net;
using System.Text.RegularExpressions;
using McpSentinel.Infrastructure.Tests;

namespace McpSentinel.Api.Tests;

/// <summary>The Api serves the dashboard shell with a per-response CSP nonce (ADR-017, OQ-23).</summary>
public sealed partial class DashboardHostTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private SqlServerFixture Sql { get; } = sql;

    [Fact]
    public async Task The_shell_carries_a_fresh_nonce_in_the_header_and_the_page()
    {
        await using var host = await HostWithDashboardAsync(FakeDashboard());
        var first = await host.Browser().GetAsync("/", Ct);
        var second = await host.Browser().GetAsync("/", Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("text/html", first.Content.Headers.ContentType!.MediaType);
        Assert.Equal("no-store", first.Headers.CacheControl!.ToString());

        var (headerNonce, pageNonce) = await NoncesAsync(first);
        Assert.Equal(headerNonce, pageNonce);
        Assert.NotEqual(headerNonce, (await NoncesAsync(second)).Header);
        var csp = first.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("script-src 'self';", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-inline", csp, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deep_links_reach_the_anonymous_shell_but_server_areas_never_do()
    {
        await using var host = await HostWithDashboardAsync(FakeDashboard());
        var deep = await host.Browser().GetAsync("/projects/stock?tab=servers", Ct);
        Assert.Equal(HttpStatusCode.OK, deep.StatusCode);
        Assert.Contains("csp-nonce", await deep.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        // A page whose address ends in a key with dots (every drafted test) is a page, signed in or not.
        foreach (var path in new[] { "/projects/stock/scenarios/gen.stock.get_stock.tool-selection-1", "/projects/stock/datasets/release.v2", "/projects/stock/scenarios/a.json" })
        {
            var dotted = await host.Browser().GetAsync(path, Ct);
            Assert.True(dotted.StatusCode == HttpStatusCode.OK, $"{path}: {(int)dotted.StatusCode}");
            Assert.Contains("csp-nonce", await dotted.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        foreach (var path in new[] { "/api/v1/nope", "/bff/nope", "/openapi/nope", "/internal/v1/jobs" })
        {
            var response = await host.Browser().GetAsync(path, Ct);
            Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized, $"{path}: {(int)response.StatusCode}");
            Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await host.Browser().PostAsync("/projects/stock", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Hashed_assets_are_served_and_cached_immutably()
    {
        await using var host = await HostWithDashboardAsync(FakeDashboard());
        var asset = await host.Browser().GetAsync("/assets/index-abc123.js", Ct);
        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        Assert.Contains("immutable", asset.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        foreach (var missing in new[] { "/assets/missing.js", "/assets/deeper/missing", "/favicon.ico", "/robots.txt" })
        {
            // A missing file is never the shell (signed out it is a 401 like any unknown address, signed in a 404).
            var response = await host.Browser().GetAsync(missing, Ct);
            Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized, $"{missing}: {(int)response.StatusCode}");
            Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
        }
        var raw = await host.Browser().GetAsync("/index.html", Ct);   // the template with its placeholder is never served
        Assert.DoesNotContain("__CSP_NONCE__", await raw.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_real_dashboard_build_is_served_with_its_script_and_no_inline_code()
    {
        var dist = Path.Combine(RepoRoot(), "dashboard", "dist");
        Assert.SkipUnless(File.Exists(Path.Combine(dist, "index.html")), "dashboard/dist not built (npm run build); scripts/ci.sh builds it first.");
        await using var host = await HostWithDashboardAsync(dist);
        var page = await (await host.Browser().GetAsync("/", Ct)).Content.ReadAsStringAsync(Ct);
        var script = ScriptSource().Match(page);
        Assert.True(script.Success, page);
        Assert.DoesNotContain("__CSP_NONCE__", page, StringComparison.Ordinal);
        Assert.DoesNotMatch(InlineScript(), page);
        Assert.Equal(HttpStatusCode.OK, (await host.Browser().GetAsync(script.Groups["src"].Value, Ct)).StatusCode);
    }

    private async Task<ApiHost> HostWithDashboardAsync(string root) =>
        new(await Sql.CreateMigratedDatabaseAsync(Ct), Idp, new Dictionary<string, string> { ["Sentinel:Dashboard:Root"] = root });

    private static string FakeDashboard()
    {
        var root = Directory.CreateTempSubdirectory("sentinel-dashboard-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "assets"));
        File.WriteAllText(Path.Combine(root, "index.html"),
            """<!doctype html><html><head><meta name="csp-nonce" content="__CSP_NONCE__" /><script type="module" src="/assets/index-abc123.js"></script></head><body><div id="root"></div></body></html>""");
        File.WriteAllText(Path.Combine(root, "assets", "index-abc123.js"), "console.log('shell');");
        return root;
    }

    private static async Task<(string Header, string Page)> NoncesAsync(HttpResponseMessage response)
    {
        var header = HeaderNonce().Match(response.Headers.GetValues("Content-Security-Policy").Single()).Groups[1].Value;
        var page = PageNonce().Match(await response.Content.ReadAsStringAsync(Ct)).Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(header));
        return (header, page);
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "Directory.Packages.props"))) dir = Path.GetDirectoryName(dir)!;
        return dir;
    }

    [GeneratedRegex("'nonce-([^']+)'")]
    private static partial Regex HeaderNonce();

    [GeneratedRegex("""<meta name="csp-nonce" content="([^"]+)"\s*/?>""")]
    private static partial Regex PageNonce();

    [GeneratedRegex(@"<script[^>]*\bsrc=""(?<src>/assets/[^""]+)""")]
    private static partial Regex ScriptSource();

    [GeneratedRegex(@"<script(?![^>]*\bsrc=)[^>]*>")]
    private static partial Regex InlineScript();
}
