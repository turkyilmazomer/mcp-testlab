using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Models;
using McpSentinel.Tests.Shared;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace McpSentinel.Api.Tests;

/// <summary>
/// M5's acceptance test: a tester completes the scenario lifecycle in the browser, without YAML or
/// VS Code — writes a scenario with the wizard and submits it; a QA lead reviews and approves it, assembles a golden
/// dataset and publishes it; the tester runs the published version on a real worker (MCP fixture server, an
/// OpenAI-compatible model) and reads each acceptance criterion's result. Real Chrome, the built dashboard, the strict CSP.
/// </summary>
public sealed partial class WorkerEndToEndTests
{
    [Fact]
    public async Task A_tester_and_a_qa_lead_complete_the_scenario_lifecycle_in_the_browser_without_yaml()
    {
        var dist = Path.Combine(RepoRoot(), "dashboard", "dist");
        Assert.SkipUnless(File.Exists(Path.Combine(dist, "index.html")), "dashboard/dist not built (npm run build).");
        Assert.SkipUnless(File.Exists("/Applications/Google Chrome.app/Contents/MacOS/Google Chrome") || File.Exists("/usr/bin/google-chrome"),
            "Google Chrome is not installed.");

        // The platform: Api on Kestrel serving the dashboard, a worker, the MCP fixture server, a model that looks the stock up.
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var model = ChatModel.Start();
        await using var host = await HostAsync(extra: new() { ["Sentinel:Dashboard:Root"] = dist });
        // HTTPS for the browser, as deployed (the session and anti-forgery cookies are Secure, and anti-forgery refuses to
        // issue tokens over plain HTTP); plain HTTP on another port for the test's Api clients and the worker.
        using var certificate = LocalhostCertificate();
        host.UseKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, 0);
            k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(certificate));
        });
        host.StartServer();
        var addresses = host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.ToList();
        host.KestrelAddress = new Uri(addresses.Single(a => a.StartsWith("http://", StringComparison.Ordinal)));
        var address = addresses.Single(a => a.StartsWith("https://", StringComparison.Ordinal)).Replace("127.0.0.1", "localhost", StringComparison.Ordinal);
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        Domain.Workspace.Project project;
        await using (var db = host.Db()) project = await db.Projects.SingleAsync(p => p.Key == "stock", Ct);
        // Administration is not part of the tester's journey: the model and its network rule are set up through the Api.
        var (admin, _) = await host.CallerWithRoleAsync("platform admin", "platform-admin");
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/network-rules", new CreateNetworkRuleRequest("llm", pool, null, "127.0.0.1/32", "*", true), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/model-providers",
            new CreateProviderRequest("gateway", "openai-compatible", model.Url + "v1", null, "on-prem", "restricted"), Ct)).StatusCode);
        var allowed = await (await admin.PostAsJsonAsync("/api/v1/model-providers/gateway/models", new AllowModelRequest("assistant-1", null, null), Ct)).Content.ReadFromJsonAsync<AllowedModelDto>(Ct);
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/projects/stock/model-configurations",
            new CreateModelConfigurationRequest("assistant", allowed!.Id, new JsonObject { ["temperature"] = 0 }), Ct)).StatusCode);
        await host.CallerWithRoleAsync("ayse.tester", "tester", project);
        await host.CallerWithRoleAsync("mehmet.lead", "qa-lead", project);
        await using var worker = await StartWorkerAsync(host, pool);
        Assert.Equal("completed", (await DiscoverAsync(owner)).Status);   // the catalog the wizard offers

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "chrome", Headless = true });
        var problems = new List<string>();
        var tester = await SignedInAsync(browser, address, "ayse.tester", "/projects/stock/tests", problems);
        const string Title = "Stock of an item in Istanbul";

        // 1. The tester writes the scenario with the wizard and submits it for review.
        await tester.GetByRole(AriaRole.Link, new() { Name = "Write by hand" }).ClickAsync();
        Assert.Equal("inventory", await tester.GetByLabel("MCP server").InputValueAsync());   // the server it was opened from
        await tester.GetByLabel("Title").FillAsync(Title);
        await tester.GetByLabel("The user's message").FillAsync("How many units of item AB-1234 are in stock in the Istanbul warehouse (code IST)?");
        // The tool is chosen from the server's catalog; its values appear with it. Acceptance criteria are optional settings.
        await tester.GetByLabel("Tool the assistant should use").SelectOptionAsync("get_stock", new() { Timeout = 20000 });
        await tester.GetByLabel("get_stock sku").FillAsync("AB-1234");
        await tester.GetByLabel("The answer must contain").FillAsync("18");
        await tester.Locator("summary", new() { HasText = "Other settings" }).ClickAsync();
        await tester.GetByRole(AriaRole.Button, new() { Name = "Add criterion" }).ClickAsync();
        await tester.GetByLabel("Criterion 1").FillAsync("The assistant looks the item up with exactly the SKU the user gave.");
        await tester.GetByRole(AriaRole.Checkbox, new() { Name = "arg-get_stock-sku" }).CheckAsync();
        await tester.GetByRole(AriaRole.Button, new() { Name = "Save and send for approval" }).ClickAsync();
        await Shown(tester, tester.GetByRole(AriaRole.Heading, new() { Name = Title }));
        await tester.GetByText("In review").First.WaitForAsync();
        Assert.Contains("get_stock is called with sku = AB-1234.", await tester.GetByRole(AriaRole.List, new() { Name = "Expected behaviour" }).InnerTextAsync(), StringComparison.Ordinal);

        // 2. The QA lead finds it in the review queue, works through the checklist and approves it.
        var lead = await SignedInAsync(browser, address, "mehmet.lead", "/projects/stock/work", problems);
        await lead.GetByRole(AriaRole.Table, new() { Name = "Waiting for my review" }).GetByRole(AriaRole.Link, new() { Name = Title }).ClickAsync(new() { Timeout = 20000 });
        await lead.GetByRole(AriaRole.Link, new() { Name = "Review this version" }).ClickAsync();
        await lead.GetByText("No approved version yet").WaitForAsync();
        foreach (var box in await lead.GetByRole(AriaRole.Checkbox).AllAsync()) await box.CheckAsync();
        await lead.GetByLabel("Comment").FillAsync("Matches the stock enquiry requirement.");
        await lead.GetByRole(AriaRole.Button, new() { Name = "Approve" }).ClickAsync();
        await lead.GetByText("Decision recorded.").WaitForAsync(new() { Timeout = 20000 });

        // 3. The QA lead assembles the test set from the approved scenario and publishes it.
        await lead.GotoAsync($"{address}/projects/stock/datasets");
        await lead.GetByRole(AriaRole.Button, new() { Name = "Create test set" }).ClickAsync();   // opens the form in a dialog
        var create = lead.GetByRole(AriaRole.Dialog);
        await create.GetByLabel("Key").FillAsync("stock-golden");
        await create.GetByLabel("Name").FillAsync("Stock golden set");
        await create.GetByLabel("Server").SelectOptionAsync("inventory");
        await create.GetByRole(AriaRole.Button, new() { Name = "Create test set" }).ClickAsync();
        var scenarioKey = "inventory.stock-of-an-item-in-istanbul";
        await lead.GetByRole(AriaRole.Checkbox, new() { Name = $"Choose {Title}" }).CheckAsync(new() { Timeout = 20000 });
        await lead.GetByRole(AriaRole.Button, new() { Name = "Add (1)", Exact = true }).ClickAsync();
        await lead.GetByRole(AriaRole.Table, new() { Name = "Entries" }).GetByText(scenarioKey).First.WaitForAsync();
        await lead.GetByLabel("Label (optional)").FillAsync("2027-Q1");
        await lead.GetByRole(AriaRole.Button, new() { Name = "Publish v1" }).ClickAsync();
        await lead.GetByRole(AriaRole.Alertdialog).GetByRole(AriaRole.Button, new() { Name = "Publish v1" }).ClickAsync();   // publishing freezes the version: asked first
        await lead.GetByRole(AriaRole.Button, new() { Name = "Run v1" }).WaitForAsync(new() { Timeout = 20000 });

        // 4. The tester runs the published version and reads the result per acceptance criterion.
        await tester.GotoAsync($"{address}/projects/stock/run");
        var dataset = tester.GetByRole(AriaRole.Combobox, new() { Name = "Test set" });
        await dataset.Locator("option[value='stock-golden']").WaitForAsync(new() { State = WaitForSelectorState.Attached, Timeout = 20000 });
        await dataset.SelectOptionAsync("stock-golden");
        await tester.GetByLabel("Environment").SelectOptionAsync("test");
        await tester.GetByRole(AriaRole.Checkbox, new() { Name = "assistant" }).CheckAsync();
        await tester.GetByRole(AriaRole.Button, new() { Name = "Start run" }).ClickAsync();
        // The result page shows the verdict and the run's tests; the criteria are with the measurements, opened on request.
        await tester.GetByRole(AriaRole.Table, new() { Name = "Tests of this run" }).GetByRole(AriaRole.Link, new() { Name = Title }).WaitForAsync(new() { Timeout = 90000 });
        await tester.GetByText("Details and measurements").ClickAsync();
        var criteria = tester.GetByRole(AriaRole.Region, new() { NameRegex = new System.Text.RegularExpressions.Regex($"^{Title} on assistant") });
        await criteria.WaitForAsync(new() { Timeout = 90000 });
        var text = await criteria.InnerTextAsync();
        Assert.Equal(1, await criteria.GetByText("met", new() { Exact = true }).CountAsync());   // the badge, not "not met"
        Assert.Equal(0, await criteria.GetByText("not met", new() { Exact = true }).CountAsync());
        Assert.Contains("The assistant looks the item up with exactly the SKU the user gave.", text, StringComparison.Ordinal);
        Assert.Contains("1/1 trials", text, StringComparison.Ordinal);
        Assert.Equal("passed", await tester.Locator("h1 .fui-Badge").Last.InnerTextAsync());

        // 5. The QA lead tries a tool from the server's page, sees its answer under it, and keeps the call as a draft test.
        await lead.GotoAsync($"{address}/projects/stock/servers");
        await lead.GetByRole(AriaRole.Button, new() { Name = "Try get_stock", Exact = true }).ClickAsync(new() { Timeout = 20000 });
        var panel = lead.GetByRole(AriaRole.Region, new() { Name = "Try get_stock", Exact = true });
        await panel.GetByLabel("sku (string)").FillAsync("AB-1234");
        await panel.GetByLabel("warehouse (string)").FillAsync("IST");
        await panel.GetByRole(AriaRole.Button, new() { Name = "Call the tool" }).ClickAsync();
        await Shown(lead, panel.GetByText("The tool answered", new() { Exact = true }), 30000);
        Assert.Contains("\"quantity\": 18", await panel.GetByLabel("Answer", new() { Exact = true }).InnerTextAsync(), StringComparison.Ordinal);
        await panel.GetByRole(AriaRole.Button, new() { Name = "Turn into a test" }).ClickAsync();
        await panel.GetByRole(AriaRole.Checkbox, new() { Name = "quantity is 18" }).CheckAsync();
        await panel.GetByRole(AriaRole.Button, new() { Name = "Save the draft" }).ClickAsync();
        await panel.GetByRole(AriaRole.Link, new() { Name = "Open the test" }).ClickAsync(new() { Timeout = 20000 });
        await Shown(lead, lead.GetByRole(AriaRole.Heading, new() { Name = "get_stock: AB-1234, IST" }));
        // The saved test does what the try did when it runs; the try itself is not among the project's runs.
        var kept = await owner.GetFromJsonAsync<JsonObject>("/api/v1/projects/stock/scenarios/inventory.get-stock-ab-1234-ist/versions/1", Ct);
        var again = await RunAsync(owner, [kept!["content"]!.ToJsonString()], trials: 1);
        Assert.Equal("passed", (await WaitAsync(owner, again.Id, e => e.Status is "completed" or "failed")).Verdict);
        Assert.Equal(2, (await owner.GetFromJsonAsync<ExecutionPage>("/api/v1/projects/stock/executions", Ct))!.Items.Count);

        // What the browser did is what the platform recorded: a dataset run of the approved version, decided by four eyes.
        await using (var db = host.Db())
        {
            var run = await db.Executions.SingleAsync(e => e.Kind == Domain.Execution.ExecutionKind.Dataset, Ct);
            Assert.Equal(Domain.Execution.ExecutionTrigger.Ui, run.Trigger);
            var users = await db.Users.Where(u => u.Subject == "ayse.tester" || u.Subject == "mehmet.lead").ToDictionaryAsync(u => u.Subject, u => u.Id, Ct);
            Assert.Equal(users["ayse.tester"], run.RequestedByUserId);
            var approval = await db.ScenarioApprovals.SingleAsync(Ct);
            Assert.Equal(users["mehmet.lead"], approval.DecidedByUserId);
            Assert.Contains("Checklist confirmed", approval.Justification, StringComparison.Ordinal);
        }

        Assert.True(model.Requests >= 2, "the model was asked to choose a tool and then to answer");
        foreach (var page in new[] { tester, lead }) Assert.Empty(await page.EvaluateAsync<string[]>("window.__violations"));
        Assert.Empty(problems);
    }

    private static System.Security.Cryptography.X509Certificates.X509Certificate2 LocalhostCertificate()
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=localhost", rsa,
            System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        var names = new System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Exported and re-imported so the private key is usable by the TLS stack on every platform.
        return System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(created.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pkcs12, ""), "");
    }

    /// <summary>Waits for <paramref name="target"/>; when it does not appear, the failure shows what the page says instead.</summary>
    private static async Task Shown(IPage page, ILocator target, int timeout = 20000)
    {
        try
        {
            await target.WaitForAsync(new() { Timeout = timeout });
        }
        catch (TimeoutException)
        {
            Assert.Fail($"Not shown on {page.Url}:\n{await page.Locator("main").InnerTextAsync()}");
        }
    }

    /// <summary>A browser context signed in as <paramref name="subject"/> through the BFF (the fake IdP answers the challenge).</summary>
    private async Task<IPage> SignedInAsync(IBrowser browser, string address, string subject, string returnUrl, List<string> problems)
    {
        var context = await browser.NewContextAsync(new() { IgnoreHTTPSErrors = true });   // the test's self-signed localhost certificate
        var page = await context.NewPageAsync();
        page.Console += (_, m) => { if (m.Type == "error") lock (problems) problems.Add($"{subject}: {m.Text}"); };
        page.Response += (_, r) => { if (r.Status >= 400) lock (problems) problems.Add($"{subject}: HTTP {r.Status} {r.Request.Method} {new Uri(r.Url).PathAndQuery}"); };
        page.PageError += (_, e) => { lock (problems) problems.Add($"{subject}: {e}"); };
        await page.AddInitScriptAsync("""
            window.__violations = [];
            document.addEventListener('securitypolicyviolation', e => window.__violations.push(e.violatedDirective + ' ' + e.blockedURI));
            """);
        await page.RouteAsync("**/bff/login**", async route =>
        {
            var challenge = await route.FetchAsync(new() { MaxRedirects = 0 });
            var authorize = new Uri(challenge.Headers["location"]);
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(authorize.Query);
            var code = Idp.Authorize(authorize, new IdpUser(subject, subject));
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
        await page.GotoAsync($"{address}/bff/login?returnUrl={Uri.EscapeDataString(returnUrl)}");
        await page.GetByText(subject).First.WaitForAsync(new() { Timeout = 20000 });   // the shell shows who is signed in
        return page;
    }

    /// <summary>
    /// An OpenAI-compatible chat endpoint playing the assistant: it calls get_stock with the user's SKU and warehouse, and
    /// once the tool result is in the conversation it answers with the quantity it read.
    /// </summary>
    private sealed class ChatModel : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _loop;
        private int _requests;

        private ChatModel()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Url = $"http://127.0.0.1:{port}/";
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _loop = Task.Run(ServeAsync);
        }

        public string Url { get; }

        public int Requests => _requests;

        public static ChatModel Start() => new();

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }

                Interlocked.Increment(ref _requests);
                using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                var request = JsonNode.Parse(await reader.ReadToEndAsync())!;
                var tool = request["messages"]!.AsArray().LastOrDefault(m => m!["role"]!.GetValue<string>() == "tool");
                var message = tool is null
                    ? new JsonObject
                    {
                        ["role"] = "assistant", ["content"] = null,
                        ["tool_calls"] = new JsonArray(new JsonObject
                        {
                            ["id"] = "call_1", ["type"] = "function",
                            ["function"] = new JsonObject { ["name"] = "get_stock", ["arguments"] = """{"sku":"AB-1234","warehouse":"IST"}""" },
                        }),
                    }
                    : new JsonObject { ["role"] = "assistant", ["content"] = $"There are {Quantity(tool["content"]?.ToString())} units of AB-1234 in Istanbul." };
                var body = new JsonObject
                {
                    ["id"] = "chatcmpl-1", ["model"] = "assistant-1",
                    ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["finish_reason"] = tool is null ? "tool_calls" : "stop", ["message"] = message }),
                    ["usage"] = new JsonObject { ["prompt_tokens"] = 50, ["completion_tokens"] = 20 },
                };
                var bytes = Encoding.UTF8.GetBytes(body.ToJsonString());
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        }

        /// <summary>The quantity in the tool result the platform sent back (so the answer is the server's, not the model's guess).</summary>
        private static string Quantity(string? toolResult) =>
            System.Text.RegularExpressions.Regex.Match(toolResult ?? "", "\"quantity\"\\s*:\\s*(\\d+)") is { Success: true } m ? m.Groups[1].Value : "an unknown number of";

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            _listener.Close();
            await _loop;
        }
    }
}
