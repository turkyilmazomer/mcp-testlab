using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;

namespace McpSentinel.Api.Tests;

/// <summary>
/// Opt-in smoke test of the Docker Compose stack (deployment/compose): the container images, the database scripts, the
/// real OIDC flow against Keycloak, the bootstrap admin, the dashboard and the audit chain, end to end in Chrome.
/// Run: deployment/compose/setup.sh, docker compose up --build -d, then
///   SENTINEL_COMPOSE_URL=https://localhost:18443 dotnet test --project tests/McpSentinel.Api.Tests -- --filter-class "*ComposeStackTests"
/// (the users' passwords are read from deployment/compose/.env).
/// </summary>
public sealed class ComposeStackTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sign_in_through_keycloak_administer_and_verify_the_audit_chain()
    {
        var url = Environment.GetEnvironmentVariable("SENTINEL_COMPOSE_URL");
        Assert.SkipWhen(string.IsNullOrEmpty(url), "Opt-in: set SENTINEL_COMPOSE_URL to a running deployment/compose stack.");
        var compose = Path.Combine(RepoRoot(), "deployment", "compose");
        var env = File.ReadAllLines(Path.Combine(compose, ".env")).Where(l => l.Contains('=') && !l.StartsWith('#'))
            .ToDictionary(l => l[..l.IndexOf('=')], l => l[(l.IndexOf('=') + 1)..]);

        // TLS validated against the development CA (no validation bypass in this client).
        using var ca = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(compose, ".local", "ca.crt")));
        using var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                using var chain = new X509Chain { ChainPolicy = { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck } };
                chain.ChainPolicy.CustomTrustStore.Add(ca);
                return cert is not null && chain.Build(cert);
            },
        };
        using var http = new HttpClient(handler) { BaseAddress = new Uri(url!) };
        var ready = await http.GetAsync("/health/ready", Ct);
        Assert.True(ready.StatusCode == HttpStatusCode.OK, await ready.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Healthy", (await ready.Content.ReadFromJsonAsync<JsonObject>(Ct))!["status"]!.GetValue<string>());

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "chrome", Headless = true });
        // The browser does not know the development CA; certificate checks are covered by the HttpClient above.
        var context = await browser.NewContextAsync(new BrowserNewContextOptions { IgnoreHTTPSErrors = true, Locale = "en-GB" });
        var page = await context.NewPageAsync();
        var violations = new List<string>();
        page.Console += (_, m) => { if (m.Text.Contains("Content Security Policy", StringComparison.Ordinal)) violations.Add(m.Text); };

        await page.GotoAsync(url + "/admin/teams");
        await page.GetByRole(AriaRole.Link, new() { Name = "Sign in" }).ClickAsync();
        await page.WaitForURLAsync(u => u.StartsWith("https://keycloak.localhost:18444/", StringComparison.Ordinal));
        await page.Locator("#username").FillAsync("alice");
        await page.Locator("#password").FillAsync(env["ALICE_PASSWORD"]);
        await page.Locator("#kc-login").ClickAsync();

        // Back on the SPA shell, at the requested deep link, signed in as the bootstrap admin.
        await page.WaitForURLAsync(url + "/admin/teams", new() { Timeout = 30000 });
        await page.GetByText("Alice Admin").First.WaitForAsync(new() { Timeout = 30000 });
        var key = "compose-" + Guid.NewGuid().ToString("N")[..6];
        await page.GetByRole(AriaRole.Button, new() { Name = "New team" }).ClickAsync();
        var form = page.GetByRole(AriaRole.Form, new() { Name = "Create team" });
        await form.GetByRole(AriaRole.Textbox, new() { Name = "Key" }).FillAsync(key);
        await form.GetByRole(AriaRole.Textbox, new() { Name = "Name" }).FillAsync("Compose smoke test");
        await form.GetByRole(AriaRole.Button, new() { Name = "Create team" }).ClickAsync();
        await page.GetByText($"Team {key} created.").WaitForAsync();

        await page.GetByRole(AriaRole.Link, new() { Name = "Audit log" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Verify hash chain" }).ClickAsync();
        await page.GetByText(new System.Text.RegularExpressions.Regex("^Chain verified: \\d+ events")).WaitForAsync();
        Assert.True(await page.GetByRole(AriaRole.Cell, new() { Name = "Team: created" }).CountAsync() >= 1);

        // This run's team goes again, with those earlier runs left: people using the stack do not see them.
        var left = await page.EvaluateAsync<string[]>("""
            async () => {
              const t = await (await fetch('/bff/antiforgery')).json();
              const mine = (await (await fetch('/api/v1/teams')).json()).filter(x => /^compose-[0-9a-f]{6}$/.test(x.key) && x.name === 'Compose smoke test');
              const failed = [];
              for (const x of mine) {
                const r = await fetch('/api/v1/teams/' + x.key, { method: 'DELETE', headers: { [t.headerName]: t.requestToken } });
                if (!r.ok) failed.push(x.key + ' ' + r.status + ' ' + await r.text());
              }
              return failed;
            }
            """);
        Assert.Empty(left);
        Assert.Empty(violations);
    }

    private const string Functional = """
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: inventory.stock-functional, title: get_stock returns structured stock, category: functional, type: functional }
        spec:
          server: inventory
          steps:
            - id: read-known
              call: get_stock
              arguments: { sku: AB-1234, warehouse: IST }
              assertions:
                - { id: read-ok, type: execution-succeeded }
                - id: quantity
                  type: result-contains
                  path: $.structuredContent
                  expected: { sku: AB-1234, warehouse: IST, quantity: 18 }
                  options: { subset: true }
        """;

    /// <summary>
    /// M4.7c: the compose worker (client credentials at Keycloak, pool "dev") runs work against the fixture MCP server on
    /// the "targets" network. Set up through the Api as the bootstrap admin in the browser; a discovery; a discovery aimed
    /// at the Api itself is refused by the worker's egress policy (platform network); a CI token and the CLI over TLS run
    /// a central execution; the dashboard shows it and its trace.
    /// </summary>
    [Fact]
    public async Task The_compose_worker_runs_a_central_execution_from_the_cli_and_the_dashboard_shows_it()
    {
        var url = Environment.GetEnvironmentVariable("SENTINEL_COMPOSE_URL");
        Assert.SkipWhen(string.IsNullOrEmpty(url), "Opt-in: set SENTINEL_COMPOSE_URL to a running deployment/compose stack.");
        var compose = Path.Combine(RepoRoot(), "deployment", "compose");
        var env = ReadEnv(compose);
        var caPem = File.ReadAllText(Path.Combine(compose, ".local", "ca.crt"));

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "chrome", Headless = true });
        var context = await browser.NewContextAsync(new BrowserNewContextOptions { IgnoreHTTPSErrors = true, Locale = "en-GB" });
        var page = await context.NewPageAsync();
        var violations = new List<string>();
        page.Console += (_, m) => { if (m.Text.Contains("Content Security Policy", StringComparison.Ordinal)) violations.Add(m.Text); };
        await page.GotoAsync(url + "/");
        await page.GetByRole(AriaRole.Link, new() { Name = "Sign in" }).ClickAsync();
        await page.WaitForURLAsync(u => u.StartsWith("https://keycloak.localhost:18444/", StringComparison.Ordinal));
        await page.Locator("#username").FillAsync("alice");
        await page.Locator("#password").FillAsync(env["ALICE_PASSWORD"]);
        await page.Locator("#kc-login").ClickAsync();
        await page.GetByText("Alice Admin").First.WaitForAsync(new() { Timeout = 30000 });

        // The Api, called as the signed-in admin from the page (session cookie + anti-forgery header, as the SPA does).
        async Task<(int Status, JsonNode? Body)> Api(string method, string path, object? body = null)
        {
            var result = await page.EvaluateAsync<JsonElement>("""
                async ([method, path, body]) => {
                  const t = await (await fetch('/bff/antiforgery')).json();
                  const r = await fetch(path, { method, headers: { 'content-type': 'application/json', [t.headerName]: t.requestToken },
                                                body: body === null ? undefined : body });
                  return { status: r.status, text: await r.text() };
                }
                """, new object?[] { method, path, body is null ? null : JsonSerializer.Serialize(body, Web) });
            var text = result.GetProperty("text").GetString();
            return (result.GetProperty("status").GetInt32(), string.IsNullOrEmpty(text) ? null : JsonNode.Parse(text));
        }

        async Task<JsonNode?> Ok(string method, string path, object? body = null, params int[] also)
        {
            var (status, response) = await Api(method, path, body);
            Assert.True(status is >= 200 and < 300 || also.Contains(status), $"{method} {path}: {status} {response?.ToJsonString()}");
            return response;
        }

        var me = (await Ok("GET", "/api/v1/me"))!;
        // Housekeeping: projects and teams left by earlier smoke and load runs are deleted (through the Api, audited), so
        // people using the stack do not see them.
        foreach (var leftover in (await Ok("GET", "/api/v1/projects"))!.AsArray())
            if (leftover!["key"]!.GetValue<string>() is var old && (old.StartsWith("smoke-", StringComparison.Ordinal) || old.StartsWith("load-", StringComparison.Ordinal)))
            {
                await Ok("DELETE", $"/api/v1/projects/{old}?confirm={old}");
                await Ok("DELETE", $"/api/v1/teams/{old}", null, 404);
            }
        var key = "smoke-" + Guid.NewGuid().ToString("N")[..6];
        var p = $"/api/v1/projects/{key}";
        await Ok("POST", "/api/v1/teams", new { key, name = "Compose smoke", externalGroupId = (string?)null });
        await Ok("POST", "/api/v1/projects", new { key, name = "Compose smoke", teamKey = key, dataClassification = "internal",
            ownerUserId = me["userId"]!.GetValue<Guid>(), environments = new[] { new { key = "dev", isProductionLike = false } } });
        await Ok("POST", "/api/v1/worker-pools", new { key = "dev", name = "Development", networkZone = "compose" }, 409);   // kept across runs
        // Kept across runs, like the pool: written once, not once per run (a stack in use had collected fifty copies).
        var rules = (await Ok("GET", "/api/v1/network-rules"))!.AsArray();
        foreach (var (host, ports, allowHttp) in new[] { ("fixture-mcp", "8080", true), ("api", "8443", false) })
            if (!rules.Any(r => r!["purpose"]!.GetValue<string>() == "mcp" && r["workerPool"]?.GetValue<string>() == "dev" && r["hostPattern"]?.GetValue<string>() == host && r["ports"]!.GetValue<string>() == ports))
                await Ok("POST", "/api/v1/network-rules", new { purpose = "mcp", workerPool = "dev", hostPattern = host, ports, allowHttp });
        foreach (var (server, connection) in new[] { ("inventory", "http://fixture-mcp:8080/mcp"), ("platform-probe", "https://api:8443/mcp") })
        {
            await Ok("POST", $"{p}/servers", new { key = server, name = server });
            await Ok("PUT", $"{p}/servers/{server}/environments/dev", new
            {
                connection = new { transport = "streamable-http", url = connection }, dataClassification = "internal", maxParallelItems = 4, workerPool = "dev",
            });
        }

        await Ok("PUT", $"{p}/servers/inventory/environments/dev/tool-policies/get_stock", new { classification = "read-only", action = "allow", blockInvalidArguments = true });

        async Task<JsonNode> DiscoverAsync(string server)
        {
            var id = (await Ok("POST", $"{p}/servers/{server}/environments/dev/discoveries"))!["id"]!.GetValue<Guid>();
            for (var i = 0; i < 120; i++)
            {
                var d = (await Ok("GET", $"{p}/discoveries/{id}"))!;
                if (d["status"]!.GetValue<string>() is "completed" or "failed") return d;
                await Task.Delay(500, Ct);
            }

            Assert.Fail($"Discovery of {server} did not finish (is the worker up and registered for pool 'dev'?).");
            return null!;
        }

        var discovery = await DiscoverAsync("inventory");
        Assert.True(discovery["status"]!.GetValue<string>() == "completed", discovery.ToJsonString());
        Assert.True(discovery["snapshot"]!["toolCount"]!.GetValue<int>() >= 2);
        // A rule names the Api's host, but its address is on the platform network: the worker refuses (SECURITY §8.2).
        var probe = await DiscoverAsync("platform-probe");
        Assert.Equal("failed", probe["status"]!.GetValue<string>());
        Assert.Contains("Egress denied for api", probe["error"]!.GetValue<string>(), StringComparison.Ordinal);

        // CI: a CI token and the CLI over TLS (the development CA, no validation bypass).
        var ci = (await Ok("POST", $"{p}/ci-tokens", new { name = "smoke", scopes = (string[]?)null, expiresInDays = 1 }))!["token"]!.GetValue<string>();
        var dir = Directory.CreateTempSubdirectory("sentinel-compose-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "sentinel.yaml"), $"""
                apiVersion: sentinel/v1
                kind: Project
                metadata: {"{"} project: {key} {"}"}
                servers:
                  - key: inventory
                    environments:
                      dev: {"{"} transport: streamable-http, url: "http://fixture-mcp:8080/mcp" {"}"}
                defaults: {"{"} environment: dev {"}"}
                """);
            File.WriteAllText(Path.Combine(dir, "stock.yaml"), Functional);
            var values = new Dictionary<string, string> { ["SENTINEL_URL"] = url!, ["SENTINEL_TOKEN"] = ci };
            using var output = new StringWriter();
            using var error = new StringWriter();
            var code = await Cli.SentinelCli.InvokeAsync(
                ["run", dir, "--project", Path.Combine(dir, "sentinel.yaml"), "--remote", "--wait", "--report", $"junit:{Path.Combine(dir, "junit.xml")}"],
                output, error, new Cli.Remote.CliHost
                {
                    Environment = name => values.GetValueOrDefault(name), PlatformHandler = () => TrustingDevelopmentCa(caPem), PollInterval = TimeSpan.FromSeconds(1),
                }, Ct);
            Assert.True(code == Cli.ExitCodes.Passed, $"exit {code}\n{output}\n{error}");
            Assert.Contains("✔ inventory.stock-functional: passed (1/1)", output.ToString(), StringComparison.Ordinal);
            var id = System.Text.RegularExpressions.Regex.Match(output.ToString(), "Central run ([0-9a-f-]{36})").Groups[1].Value;

            // The dashboard shows the run and its trace.
            await page.GotoAsync($"{url}/projects/{key}/executions/{id}");
            await page.GetByText("1/1 done · 1 passed · 0 failed · 0 errored").WaitForAsync(new() { Timeout = 30000 });
            await page.GetByRole(AriaRole.Link, new() { Name = "get_stock returns structured stock" }).First.ClickAsync();   // a test is named by its title
            await page.GetByRole(AriaRole.Heading, new() { NameRegex = new System.Text.RegularExpressions.Regex("tool call get_stock") }).WaitForAsync(new() { Timeout = 30000 });
            await page.GetByText("Technical details", new() { Exact = true }).ClickAsync();   // closed until opened
            Assert.Contains("compose-worker-1", await page.GetByRole(AriaRole.Table, new() { Name = "Attempts" }).InnerTextAsync(), StringComparison.Ordinal);

            // Getting started: the one-click example really runs on the stack and passes. Only where nobody uses the example
            // project yet: it would add a server, a test and a run to a person's own project.
            if ((await Ok("GET", "/api/v1/projects"))!.AsArray().All(x => x!["key"]!.GetValue<string>() != "ornek"))
            {
                await page.GotoAsync($"{url}/start");
                await page.GetByRole(AriaRole.Button, new() { Name = "Set up and run the example" }).ClickAsync();
                var result = page.GetByRole(AriaRole.Link, new() { Name = "open the result" });
                await result.WaitForAsync(new() { Timeout = 180000 });
                await page.ScreenshotAsync(new() { Path = Path.Combine(Root, "artifacts", "screenshots", "start.png"), FullPage = true });
                await result.ClickAsync();
                await page.GetByText("1/1 done · 1 passed · 0 failed · 0 errored").WaitForAsync(new() { Timeout = 120000 });
            }

            // The overview pages people land on (screenshots for review).
            foreach (var (path, file) in new[] { ("/", "home.png"), ($"/projects/{key}", "project.png"), ($"/projects/{key}/executions", "results.png"), ($"/projects/{key}/releases", "releases.png"), ($"/projects/{key}/run", "run.png"), ($"/projects/{key}/tests", "tests.png"), ($"/projects/{key}/settings", "settings.png"), ("/admin/providers", "providers.png"), ("/admin/audit", "audit.png"), ("/admin/users", "users.png") })
            {
                await page.GotoAsync(url + path);
                await page.GetByRole(AriaRole.Heading, new() { Level = 1 }).First.WaitForAsync(new() { Timeout = 30000 });
                await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
                await page.ScreenshotAsync(new() { Path = Path.Combine(Root, "artifacts", "screenshots", file), FullPage = true });
            }

            // Servers and secrets: the configured connection, the bound secret and the tools found by discovery.
            await page.GotoAsync($"{url}/projects/{key}/servers");
            await page.GetByRole(AriaRole.Heading, new() { Name = "MCP servers", Level = 1 }).WaitForAsync(new() { Timeout = 30000 });
            await page.GetByRole(AriaRole.Button, new() { Name = "inventory", Exact = true }).ClickAsync();   // several servers: folded until opened
            await page.GetByRole(AriaRole.List, new() { Name = "Tools of inventory in dev" }).WaitForAsync(new() { Timeout = 30000 });
            Assert.Contains("fixture-mcp", await page.Locator("main").InnerTextAsync(), StringComparison.Ordinal);
            await page.ScreenshotAsync(new() { Path = Path.Combine(Root, "artifacts", "screenshots", "servers.png"), FullPage = true });

            // Administration → Workers (M8): the compose worker is listed live and active in pool dev.
            await page.GotoAsync($"{url}/admin/workers");
            var workers = page.GetByRole(AriaRole.Table, new() { Name = "Workers" });
            await workers.WaitForAsync(new() { Timeout = 30000 });
            var row = workers.GetByRole(AriaRole.Row).Filter(new() { HasText = "compose-worker-1" }).First;
            Assert.Contains("Active", await row.InnerTextAsync(), StringComparison.Ordinal);
            Assert.DoesNotContain("No heartbeat", await row.InnerTextAsync(), StringComparison.Ordinal);
            Assert.True(await row.GetByRole(AriaRole.Button, new() { Name = "Drain compose-worker-1" }).IsVisibleAsync());
            await page.ScreenshotAsync(new() { Path = Path.Combine(Root, "artifacts", "screenshots", "admin-workers.png"), FullPage = true });
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        await Ok("DELETE", $"{p}?confirm={key}");   // this run's project and team: the screenshots are the evidence
        await Ok("DELETE", $"/api/v1/teams/{key}");
        Assert.Empty(violations);
    }

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    internal static string Root => RepoRoot();

    internal static string ComposeDir => Path.Combine(RepoRoot(), "deployment", "compose");

    internal static Dictionary<string, string> ReadEnv(string compose) =>
        File.ReadAllLines(Path.Combine(compose, ".env")).Where(l => l.Contains('=') && !l.StartsWith('#'))
            .ToDictionary(l => l[..l.IndexOf('=')], l => l[(l.IndexOf('=') + 1)..]);

    internal static HttpClientHandler TrustingDevelopmentCa(string caPem)
    {
        var ca = X509Certificate2.CreateFromPem(caPem);
        return new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                using var chain = new X509Chain { ChainPolicy = { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck } };
                chain.ChainPolicy.CustomTrustStore.Add(ca);
                return cert is not null && chain.Build(cert);
            },
        };
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "Directory.Packages.props"))) dir = Path.GetDirectoryName(dir)!;
        return dir;
    }
}
