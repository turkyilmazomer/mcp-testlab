using System.Net;
using McpSentinel.Tests.Shared;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace McpSentinel.Api.Tests;

/// <summary>
/// The execution views in a real Chrome against the Api on Kestrel, signed in through the BFF, while a real worker runs
/// the execution: live progress over ETag polling (the browser hands the 304s to the page), the finished verdict, the
/// item's trace — under the strict CSP. jsdom shows none of this.
/// </summary>
public sealed partial class WorkerEndToEndTests
{
    [Fact]
    public async Task The_dashboard_follows_a_running_execution_live_and_shows_its_trace_in_chrome()
    {
        var dist = Path.Combine(RepoRoot(), "dashboard", "dist");
        Assert.SkipUnless(File.Exists(Path.Combine(dist, "index.html")), "dashboard/dist not built (npm run build).");
        Assert.SkipUnless(File.Exists("/Applications/Google Chrome.app/Contents/MacOS/Google Chrome") || File.Exists("/usr/bin/google-chrome"),
            "Google Chrome is not installed.");

        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync(extra: new() { ["Sentinel:Dashboard:Root"] = dist });
        host.UseKestrel(0);
        host.StartServer();
        // "localhost", not 127.0.0.1: Chrome keeps Secure (__Host-) cookies over http only for localhost.
        var address = host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().Replace("127.0.0.1", "localhost", StringComparison.Ordinal);
        host.KestrelAddress = new Uri(address);
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        await using var worker = await StartWorkerAsync(host, pool);

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "chrome", Headless = true });
        var page = await browser.NewPageAsync();
        var problems = new List<string>();
        page.Console += (_, m) => { if (m.Type == "error") problems.Add(m.Text); };
        page.PageError += (_, e) => problems.Add(e);
        var statuses = new List<(string Url, int Status)>();
        page.Response += (_, r) => { lock (statuses) statuses.Add((r.Url, r.Status)); };
        await page.AddInitScriptAsync("""
            window.__violations = [];
            document.addEventListener('securitypolicyviolation', e => window.__violations.push(e.violatedDirective + ' ' + e.blockedURI));
            """);
        // Sign-in: Sentinel's challenge (its cookies kept) is answered as the identity provider would — the person signs
        // in and the IdP posts the code back (form_post). Chrome cannot reach the fake IdP's host, so the redirect to it
        // is replaced by that post.
        await page.RouteAsync("**/bff/login**", async route =>
        {
            var challenge = await route.FetchAsync(new() { MaxRedirects = 0 });
            var authorize = new Uri(challenge.Headers["location"]);
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(authorize.Query);
            var code = Idp.Authorize(authorize, new IdpUser("owner", "owner"));
            var cookies = string.Join("\n", challenge.HeadersArray.Where(h => h.Name.Equals("set-cookie", StringComparison.OrdinalIgnoreCase)).Select(h => h.Value));
            await route.FulfillAsync(new()
            {
                Status = 200,
                Headers = new Dictionary<string, string> { ["content-type"] = "text/html", ["set-cookie"] = cookies },
                Body = $"""
                    <form method="post" action="{WebUtility.HtmlEncode(query["redirect_uri"].ToString())}">
                      <input name="code" value="{code}"><input name="state" value="{WebUtility.HtmlEncode(query["state"].ToString())}">
                      <input name="iss" value="{FakeIdentityProvider.Issuer}">
                    </form><script>document.forms[0].submit()</script>
                    """,
            });
        });

        // Signed in before the run starts: on a slow machine the sign-in alone took longer than the run, and the page then
        // opened on a finished one with nothing left to follow.
        await page.GotoAsync($"{address}/bff/login?returnUrl={Uri.EscapeDataString("/projects/stock/executions")}");
        await page.GetByRole(AriaRole.Heading, new() { Level = 1 }).WaitForAsync(new() { Timeout = 20000 });
        var execution = await RunAsync(owner, [Wait4s, Functional], trials: 1);
        await page.GotoAsync($"{address}/projects/stock/executions/{execution.Id}");
        await page.GetByText("Execution on inventory / test").WaitForAsync(new() { Timeout = 20000 });

        // Live: the page updates by itself until the run is completed, with the verdict and the scenario results.
        await page.GetByText("2/2 done · 2 passed · 0 failed · 0 errored").WaitForAsync(new() { Timeout = 60000 });
        await page.GetByRole(AriaRole.Table, new() { Name = "Tests of this run" }).WaitForAsync(new() { Timeout = 20000 });
        Assert.False(await page.GetByRole(AriaRole.Table, new() { Name = "Test results" }).IsVisibleAsync());   // with the measurements, in the part that is closed until opened
        Assert.Equal("passed", await page.Locator("h1 .fui-Badge").Last.InnerTextAsync());
        int notModified;
        lock (statuses) notModified = statuses.Count(s => s.Url.EndsWith($"/executions/{execution.Id}", StringComparison.Ordinal) && s.Status == 304);
        Assert.True(notModified > 0, "the page polled with the ETag and the browser passed 304 to it");

        // The item's trace (the owner holds results.read-raw): the tool call and the server's result, as text.
        await page.GetByRole(AriaRole.Link, new() { Name = "get_stock returns structured stock" }).ClickAsync();   // a test is named by its title
        await page.GetByRole(AriaRole.Heading, new() { NameRegex = new System.Text.RegularExpressions.Regex("#\\d+ tool call get_stock") }).WaitForAsync(new() { Timeout = 20000 });
        Assert.Contains("\"sku\": \"AB-1234\"", await page.Locator("pre").First.InnerTextAsync(), StringComparison.Ordinal);
        Assert.Equal(1, await page.GetByRole(AriaRole.Table, new() { Name = "Expectations" }).GetByText("quantity").CountAsync());

        Assert.Empty(await page.EvaluateAsync<string[]>("window.__violations"));
        Assert.Empty(problems);
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "Directory.Packages.props"))) dir = Path.GetDirectoryName(dir)!;
        return dir;
    }
}
