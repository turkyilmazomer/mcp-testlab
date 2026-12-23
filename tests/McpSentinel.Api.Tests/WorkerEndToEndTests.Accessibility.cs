using System.Net;
using System.Text.Json;
using McpSentinel.Tests.Shared;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace McpSentinel.Api.Tests;

/// <summary>
/// WCAG 2.2 AA (NFR-10) in a real Chrome: every dashboard page, with real data from a finished run, audited by axe-core
/// (test-only dependency, ADR-018 exception) in English and Turkish. axe is evaluated through the DevTools protocol, so
/// the strict CSP stays on. axe finds what can be found automatically — about half of WCAG; keyboard paths and screen
/// reader wording are covered by the component tests and remain a manual review.
/// </summary>
public sealed partial class WorkerEndToEndTests
{
    private static readonly string[] WcagTags = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"];

    [Fact]
    public async Task Every_dashboard_page_passes_the_automated_wcag_22_aa_audit()
    {
        var dist = Path.Combine(RepoRoot(), "dashboard", "dist");
        var axe = Path.Combine(RepoRoot(), "node_modules", "axe-core", "axe.min.js");
        Assert.SkipUnless(File.Exists(Path.Combine(dist, "index.html")), "dashboard/dist not built (npm run build).");
        Assert.SkipUnless(File.Exists(axe), "axe-core not installed (npm ci).");
        Assert.SkipUnless(File.Exists("/Applications/Google Chrome.app/Contents/MacOS/Google Chrome") || File.Exists("/usr/bin/google-chrome"),
            "Google Chrome is not installed.");

        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        // Local accounts on as well, so the sign-in page shows both ways and the user page its local-account form.
        await using var host = await HostAsync(extra: new() { ["Sentinel:Dashboard:Root"] = dist, ["Sentinel:Authentication:LocalAccounts:Enabled"] = "true" });
        host.UseKestrel(0);
        host.StartServer();
        var address = host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().Replace("127.0.0.1", "localhost", StringComparison.Ordinal);
        host.KestrelAddress = new Uri(address);
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        await host.CallerWithRoleAsync("owner", "platform-admin");   // the same person administers, so the admin pages show
        await using var worker = await StartWorkerAsync(host, pool);
        var execution = await RunAsync(owner, [Functional, WrongQuantity], trials: 1);
        await WaitAsync(owner, execution.Id, e => e.Status == "completed");
        Assert.Equal("completed", (await DiscoverAsync(owner)).Status);   // so the server's page has its tools, with the form to try one

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "chrome", Headless = true });
        var page = await browser.NewPageAsync();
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
        var axeSource = await File.ReadAllTextAsync(axe, Ct);
        var findings = new List<string>();
        async Task AuditAsync(string locale, string path)
        {
            await page.GetByRole(AriaRole.Heading, new() { Level = 1 }).First.WaitForAsync(new() { Timeout = 20000 });
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            if (await page.EvaluateAsync<bool>("() => typeof window.axe === 'undefined'")) await page.EvaluateAsync(axeSource);
            var violations = await page.EvaluateAsync<JsonElement>("""
                async tags => (await axe.run(document, { runOnly: { type: 'tag', values: tags } })).violations
                  .map(v => `${v.id} (${v.impact}): ${v.nodes.length} × ${v.nodes.slice(0, 2).map(n => n.target.join(' ')).join(' | ')}`)
                """, WcagTags);
            findings.AddRange(violations.EnumerateArray().Select(v => $"[{locale}] {path}: {v.GetString()}"));
        }

        // The sign-in page, before anyone is signed in: the local form and the identity provider button.
        foreach (var locale in new[] { "en", "tr" })
        {
            await page.GotoAsync(address + "/");
            await page.EvaluateAsync("l => localStorage.setItem('sentinel.locale', l)", locale);
            await page.GotoAsync(address + "/");
            await page.GetByRole(AriaRole.Form).WaitForAsync(new() { Timeout = 20000 });
            await AuditAsync(locale, "sign-in");
        }

        await page.GotoAsync($"{address}/bff/login?returnUrl=%2F");
        await page.GetByRole(AriaRole.Heading, new() { Level = 1 }).WaitForAsync(new() { Timeout = 20000 });

        string[] pages =
        [
            "/", "/projects/stock", "/projects/stock/servers", "/projects/stock/tests", "/projects/stock/work", "/projects/stock/run", "/projects/stock/scenarios/new",
            "/projects/stock/datasets", "/projects/stock/gates", "/projects/stock/coverage", "/projects/stock/executions", $"/projects/stock/executions/{execution.Id}",
            $"/projects/stock/executions/{execution.Id}/items/inventory.stock-functional/0/1", "/projects/stock/triage", "/projects/stock/releases",
            "/projects/stock/trends", "/projects/stock/catalog-impact", "/projects/stock/secrets", "/projects/stock/settings", "/admin/teams", "/admin/users", "/admin/providers", "/admin/workers", "/admin/network-rules", "/admin/audit", "/start", "/account",
        ];
        foreach (var locale in new[] { "en", "tr" })
        {
            await page.EvaluateAsync("l => localStorage.setItem('sentinel.locale', l)", locale);
            foreach (var path in pages)
            {
                await page.GotoAsync(address + path);
                await AuditAsync(locale, path);
            }

            // The forms that add something wait behind a button: the page is audited with each of them open, too.
            foreach (var (path, english, turkish) in new[]
            {
                ("/", "New project", "Yeni proje"), ("/projects/stock/servers", "Add server", "Sunucu ekle"), ("/projects/stock/secrets", "New secret", "Yeni gizli değer"),
                ("/projects/stock/settings", "Add a person or team", "Kişi ya da ekip ekle"), ("/admin/teams", "New team", "Yeni ekip"),
                ("/admin/network-rules", "New network rule", "Yeni ağ kuralı"), ("/admin/workers", "New pool", "Yeni havuz"),
                ("/admin/workers", "New worker key", "Yeni worker anahtarı"), ("/account", "New personal token", "Yeni kişisel token"),
                ("/projects/stock/servers", "Try get_stock", "get_stock aracını dene"),
            })
            {
                await page.GotoAsync(address + path);
                await page.GetByRole(AriaRole.Button, new() { Name = locale == "tr" ? turkish : english, Exact = true }).ClickAsync(new() { Timeout = 20000 });
                await AuditAsync(locale, $"{path} with “{english}” open");
            }
        }

        Assert.True(findings.Count == 0, "WCAG 2.2 AA violations:\n" + string.Join("\n", findings));
    }
}
