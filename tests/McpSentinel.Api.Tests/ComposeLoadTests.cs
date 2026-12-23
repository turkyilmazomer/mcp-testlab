using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;

namespace McpSentinel.Api.Tests;

/// <summary>
/// Load measurement against a running compose stack (NFR-06/07, opt-in): concurrent interactive reads, one CI token per
/// simulated user with a think time between requests (latency percentiles, errors, rate-limit refusals), and a burst of executions on the compose worker (dispatch latency from creation to
/// start, item throughput). The stack is one laptop with an emulated SQL Server, so the numbers describe this stack, not
/// production capacity; the report says so. Writes artifacts/load/compose-load.json.
///   SENTINEL_COMPOSE_URL=https://localhost:18443 SENTINEL_LOAD=1 dotnet test --project tests/McpSentinel.Api.Tests -- --filter-class "*ComposeLoadTests"
/// </summary>
public sealed class ComposeLoadTests
{
    private const string Scenario = """
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: inventory.load, title: get_stock under load, category: functional, type: functional }
        spec:
          server: inventory
          steps:
            - id: read
              call: get_stock
              arguments: { sku: AB-1234, warehouse: IST }
              assertions:
                - { id: ok, type: execution-succeeded }
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Between two requests of one simulated user (a person polls or clicks about once a second at most).</summary>
    private static readonly TimeSpan ThinkTime = TimeSpan.FromMilliseconds(500);

    [Fact]
    public async Task Interactive_reads_and_a_burst_of_executions_against_the_compose_stack()
    {
        var url = Environment.GetEnvironmentVariable("SENTINEL_COMPOSE_URL");
        Assert.SkipWhen(string.IsNullOrEmpty(url) || Environment.GetEnvironmentVariable("SENTINEL_LOAD") != "1",
            "Opt-in: set SENTINEL_COMPOSE_URL to a running deployment/compose stack and SENTINEL_LOAD=1.");
        var users = int.Parse(Environment.GetEnvironmentVariable("SENTINEL_LOAD_USERS") ?? "50", System.Globalization.CultureInfo.InvariantCulture);
        var seconds = int.Parse(Environment.GetEnvironmentVariable("SENTINEL_LOAD_SECONDS") ?? "60", System.Globalization.CultureInfo.InvariantCulture);
        var executions = int.Parse(Environment.GetEnvironmentVariable("SENTINEL_LOAD_EXECUTIONS") ?? "20", System.Globalization.CultureInfo.InvariantCulture);
        var trials = int.Parse(Environment.GetEnvironmentVariable("SENTINEL_LOAD_TRIALS") ?? "10", System.Globalization.CultureInfo.InvariantCulture);

        // One CI token per simulated user: rate limits apply per principal (SECURITY §5), as they would to real people.
        var (key, tokens) = await SetUpAsync(url!, users);
        var ca = File.ReadAllText(Path.Combine(ComposeStackTests.ComposeDir, ".local", "ca.crt"));
        HttpClient Client(string token)
        {
            var client = new HttpClient(ComposeStackTests.TrustingDevelopmentCa(ca)) { BaseAddress = new Uri(url!), Timeout = TimeSpan.FromSeconds(60) };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        var clients = tokens.Select(Client).ToList();
        var http = clients[0];
        var p = $"/api/v1/projects/{key}";

        // Seed: one finished execution so the reads have something to read.
        var seed = await CreateAsync(http, p, 2);
        await WaitDoneAsync(http, p, seed);

        // 1. Interactive reads: `users` concurrent clients, each looping over the pages a person opens.
        string[] reads = [$"{p}", $"{p}/executions?limit=20", $"{p}/executions/{seed}", $"{p}/executions/{seed}/results", $"{p}/executions/{seed}/items", "/api/v1/me"];
        var latencies = new System.Collections.Concurrent.ConcurrentBag<(string Path, double Ms, int Status)>();
        var until = DateTime.UtcNow.AddSeconds(seconds);
        await Task.WhenAll(Enumerable.Range(0, users).Select(async u =>
        {
            var i = u;
            var client = clients[u];
            while (DateTime.UtcNow < until)
            {
                var path = reads[i++ % reads.Length];
                var watch = Stopwatch.StartNew();
                int status;
                try
                {
                    using var response = await client.GetAsync(path, Ct);
                    await response.Content.ReadAsByteArrayAsync(Ct);
                    status = (int)response.StatusCode;
                }
                catch (HttpRequestException)
                {
                    status = 0;
                }
                catch (TaskCanceledException) when (!Ct.IsCancellationRequested)
                {
                    status = 0;
                }

                latencies.Add((path, watch.Elapsed.TotalMilliseconds, status));
                await Task.Delay(ThinkTime, Ct);   // a person reads a page before the next request
            }
        }));

        // 2. A burst of executions on the compose worker: dispatch latency (created → started) and item throughput.
        var burst = Stopwatch.StartNew();
        // Each run is started and followed by its own simulated pipeline (token), as separate CI jobs would.
        var created = await Task.WhenAll(Enumerable.Range(0, executions).Select(i => CreateAsync(clients[i % clients.Count], p, trials)));
        var finished = await Task.WhenAll(created.Select((id, i) => WaitDoneAsync(clients[i % clients.Count], p, id)));
        burst.Stop();

        // 3. Dispatch latency as NFR-07 means it: an idle worker, one run at a time (queue → worker start, no capacity wait).
        var idle = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            var run = await WaitDoneAsync(http, p, await CreateAsync(http, p, 1));
            idle.Add((run["startedUtc"]!.GetValue<DateTime>() - run["createdUtc"]!.GetValue<DateTime>()).TotalSeconds);
        }

        var all = latencies.ToList();
        double Percentile(IEnumerable<double> values, double q)
        {
            var sorted = values.Order().ToArray();
            return sorted.Length == 0 ? double.NaN : sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(q * sorted.Length) - 1)];
        }

        var ok = all.Where(l => l.Status == 200).Select(l => l.Ms).ToList();
        var dispatch = finished.Select(e => (e["startedUtc"]!.GetValue<DateTime>() - e["createdUtc"]!.GetValue<DateTime>()).TotalSeconds).ToList();
        var items = finished.Sum(e => e["counters"]!["total"]!.GetValue<int>());
        var report = new JsonObject
        {
            ["stack"] = "deployment/compose on one developer machine (SQL Server emulated x64 on Apple Silicon, one worker, MaxConcurrency 4); not production sizing",
            ["measuredUtc"] = DateTime.UtcNow,
            ["reads"] = new JsonObject
            {
                ["concurrentClients"] = users, ["thinkTimeMs"] = ThinkTime.TotalMilliseconds, ["rateLimited"] = all.Count(l => l.Status == 429), ["seconds"] = seconds, ["requests"] = all.Count, ["requestsPerSecond"] = Math.Round(all.Count / (double)seconds, 1),
                ["errors"] = all.Count(l => l.Status != 200),
                ["p50Ms"] = Math.Round(Percentile(ok, 0.50), 1), ["p95Ms"] = Math.Round(Percentile(ok, 0.95), 1), ["p99Ms"] = Math.Round(Percentile(ok, 0.99), 1),
                ["byPath"] = new JsonObject(all.GroupBy(l => l.Path.Replace(key, "{p}", StringComparison.Ordinal).Replace(seed.ToString(), "{id}", StringComparison.Ordinal))
                    .Select(g => KeyValuePair.Create(g.Key, (JsonNode?)new JsonObject
                    {
                        ["requests"] = g.Count(), ["p95Ms"] = Math.Round(Percentile(g.Where(l => l.Status == 200).Select(l => l.Ms), 0.95), 1),
                    }))),
            },
            ["executions"] = new JsonObject
            {
                ["executions"] = executions, ["itemsEach"] = trials, ["items"] = items, ["seconds"] = Math.Round(burst.Elapsed.TotalSeconds, 1),
                ["itemsPerMinute"] = Math.Round(items / burst.Elapsed.TotalMinutes, 1),
                ["verdicts"] = new JsonObject(finished.GroupBy(e => e["status"]!.GetValue<string>()).Select(g => KeyValuePair.Create(g.Key, (JsonNode?)g.Count()))),
                ["createdToStartedP50Seconds"] = Math.Round(Percentile(dispatch, 0.50), 2), ["createdToStartedP95Seconds"] = Math.Round(Percentile(dispatch, 0.95), 2),
                ["createdToStartedNote"] = "all runs queued at once on one worker: mostly waiting for capacity, not dispatch",
            },
            ["idleDispatch"] = new JsonObject
            {
                ["runs"] = idle.Count, ["createdToStartedSeconds"] = new JsonArray([.. idle.Select(x => (JsonNode?)Math.Round(x, 2))]),
                ["maxSeconds"] = Math.Round(idle.Max(), 2),
            },
            ["targets"] = "NFR-07 (proposal): API p95 < 500 ms for interactive reads; dispatch < 5 s from queue to worker start",
        };
        var dir = Path.Combine(ComposeStackTests.Root, "artifacts", "load");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "compose-load.json"), report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), Ct);
        TestContext.Current.SendDiagnosticMessage(report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        Assert.Equal(0, all.Count(l => l.Status != 200));
        Assert.All(finished, e => Assert.Equal("completed", e["status"]!.GetValue<string>()));
    }

    private static async Task<Guid> CreateAsync(HttpClient http, string p, int trials)
    {
        using var response = await http.PostAsJsonAsync($"{p}/executions",
            new { server = "inventory", environment = "dev", scenarios = new[] { Scenario }, trials }, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<JsonNode>(Ct))!["id"]!.GetValue<Guid>();
    }

    private static async Task<JsonNode> WaitDoneAsync(HttpClient http, string p, Guid id)
    {
        for (var i = 0; i < 1200; i++)
        {
            var e = (await http.GetFromJsonAsync<JsonNode>($"{p}/executions/{id}", Ct))!;
            if (e["status"]!.GetValue<string>() is "completed" or "failed" or "cancelled") return e;
            await Task.Delay(500, Ct);
        }

        Assert.Fail($"Execution {id} did not finish within 10 minutes.");
        return null!;
    }

    /// <summary>Signs in as alice (Chrome, Keycloak), sets up a project on pool "dev" with the fixture server, and returns a CI token.</summary>
    private static async Task<(string Key, List<string> Tokens)> SetUpAsync(string url, int users)
    {
        var env = ComposeStackTests.ReadEnv(ComposeStackTests.ComposeDir);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "chrome", Headless = true });
        var context = await browser.NewContextAsync(new BrowserNewContextOptions { IgnoreHTTPSErrors = true, Locale = "en-GB" });
        var page = await context.NewPageAsync();
        await page.GotoAsync(url + "/");
        await page.GetByRole(AriaRole.Link, new() { Name = "Sign in" }).ClickAsync();
        await page.WaitForURLAsync(u => u.StartsWith("https://keycloak.localhost:18444/", StringComparison.Ordinal));
        await page.Locator("#username").FillAsync("alice");
        await page.Locator("#password").FillAsync(env["ALICE_PASSWORD"]);
        await page.Locator("#kc-login").ClickAsync();
        await page.GetByText("Alice Admin").First.WaitForAsync(new() { Timeout = 30000 });

        async Task<JsonNode?> Ok(string method, string path, object? body = null, params int[] also)
        {
            var result = await page.EvaluateAsync<JsonElement>("""
                async ([method, path, body]) => {
                  const t = await (await fetch('/bff/antiforgery')).json();
                  const r = await fetch(path, { method, headers: { 'content-type': 'application/json', [t.headerName]: t.requestToken },
                                                body: body === null ? undefined : body });
                  return { status: r.status, text: await r.text() };
                }
                """, new object?[] { method, path, body is null ? null : JsonSerializer.Serialize(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)) });
            var status = result.GetProperty("status").GetInt32();
            var text = result.GetProperty("text").GetString();
            Assert.True(status is >= 200 and < 300 || also.Contains(status), $"{method} {path}: {status} {text}");
            return string.IsNullOrEmpty(text) ? null : JsonNode.Parse(text);
        }

        var me = (await Ok("GET", "/api/v1/me"))!;
        var key = "load-" + Guid.NewGuid().ToString("N")[..6];
        var p = $"/api/v1/projects/{key}";
        await Ok("POST", "/api/v1/teams", new { key, name = "Load test", externalGroupId = (string?)null });
        await Ok("POST", "/api/v1/projects", new { key, name = "Load test", teamKey = key, dataClassification = "internal",
            ownerUserId = me["userId"]!.GetValue<Guid>(), environments = new[] { new { key = "dev", isProductionLike = false } } });
        await Ok("POST", "/api/v1/worker-pools", new { key = "dev", name = "Development", networkZone = "compose" }, 409);
        await Ok("POST", "/api/v1/network-rules", new { purpose = "mcp", workerPool = "dev", hostPattern = "fixture-mcp", ports = "8080", allowHttp = true });
        await Ok("POST", $"{p}/servers", new { key = "inventory", name = "inventory" });
        await Ok("PUT", $"{p}/servers/inventory/environments/dev", new
        {
            connection = new { transport = "streamable-http", url = "http://fixture-mcp:8080/mcp" }, dataClassification = "internal", maxParallelItems = 4, workerPool = "dev",
        });
        await Ok("PUT", $"{p}/servers/inventory/environments/dev/tool-policies/get_stock", new { classification = "read-only", action = "allow", blockInvalidArguments = true });
        var tokens = new List<string>();
        for (var i = 0; i < users; i++)
            tokens.Add((await Ok("POST", $"{p}/ci-tokens", new { name = $"load-{i}", scopes = (string[]?)null, expiresInDays = 1 }))!["token"]!.GetValue<string>());
        return (key, tokens);
    }
}
