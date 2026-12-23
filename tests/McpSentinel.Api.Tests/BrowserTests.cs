using McpSentinel.Infrastructure.Tests;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace McpSentinel.Api.Tests;

/// <summary>
/// The built dashboard in a real Chrome against the Api on Kestrel: the bundle runs, Fluent UI's styles apply under the
/// nonce-based CSP, and the browser reports no CSP violation. jsdom cannot show this (it does not enforce CSP).
/// </summary>
public sealed class BrowserTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private SqlServerFixture Sql { get; } = sql;

    [Fact]
    public async Task The_dashboard_renders_under_the_strict_csp_in_chrome()
    {
        var dist = Path.Combine(RepoRoot(), "dashboard", "dist");
        Assert.SkipUnless(File.Exists(Path.Combine(dist, "index.html")), "dashboard/dist not built (npm run build).");
        Assert.SkipUnless(File.Exists("/Applications/Google Chrome.app/Contents/MacOS/Google Chrome") || File.Exists("/usr/bin/google-chrome"),
            "Google Chrome is not installed.");

        await using var host = new ApiHost(await Sql.CreateMigratedDatabaseAsync(Ct), Idp, new Dictionary<string, string> { ["Sentinel:Dashboard:Root"] = dist });
        host.UseKestrel(0);
        host.StartServer();
        var address = host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "chrome", Headless = true });
        var page = await browser.NewPageAsync();
        var problems = new List<string>();
        page.Console += (_, m) => { if (m.Type == "error") problems.Add(m.Text); };
        page.PageError += (_, e) => problems.Add(e);
        await page.AddInitScriptAsync("""
            window.__violations = [];
            document.addEventListener('securitypolicyviolation', e => window.__violations.push(e.violatedDirective + ' ' + e.blockedURI));
            """);

        await page.GotoAsync(address + "/projects/stock");
        var signIn = page.GetByRole(AriaRole.Link, new() { Name = "Sign in" });
        await signIn.WaitForAsync(new() { Timeout = 15000 });
        Assert.Equal("/bff/login?returnUrl=%2Fprojects%2Fstock", await signIn.GetAttributeAsync("href"));

        // Fluent's primary button styles (Griffel, injected with the nonce) are applied: not the browser default.
        var background = await signIn.EvaluateAsync<string>("e => getComputedStyle(e).backgroundColor");
        Assert.NotEqual("rgba(0, 0, 0, 0)", background);
        Assert.True(await page.EvaluateAsync<int>("document.querySelectorAll('style[nonce]').length") > 0);

        Assert.Empty(await page.EvaluateAsync<string[]>("window.__violations"));
        // The 401 of /api/v1/me is expected (signed out); nothing else may fail.
        Assert.All(problems, p => Assert.Contains("401", p, StringComparison.Ordinal));

        // Control: an inline style without the nonce is blocked, so the CSP is really enforced.
        await page.EvaluateAsync("() => { const s = document.createElement('style'); s.textContent = 'body{background:red}'; document.head.appendChild(s); }");
        await page.WaitForFunctionAsync("window.__violations.length > 0");
        Assert.Contains(await page.EvaluateAsync<string[]>("window.__violations"), v => v.StartsWith("style-src", StringComparison.Ordinal));
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "Directory.Packages.props"))) dir = Path.GetDirectoryName(dir)!;
        return dir;
    }
}
