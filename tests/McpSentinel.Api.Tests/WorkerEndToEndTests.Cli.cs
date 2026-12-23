using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using McpSentinel.Cli;
using McpSentinel.Cli.Remote;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Iam;
using McpSentinel.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using static McpSentinel.Api.Tests.ApiTokenTests;

namespace McpSentinel.Api.Tests;

/// <summary>
/// <c>sentinel run --remote --wait</c> against the real platform (USER-WORKFLOWS §6): a CI token, the Api's scheduler and
/// finalizer, RabbitMQ and a worker running the scenarios against the fixture MCP server.
/// </summary>
public sealed partial class WorkerEndToEndTests
{
    private const string WrongQuantity = """
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: inventory.stock-wrong, title: get_stock with a wrong expectation, category: functional, type: functional }
        spec:
          server: inventory
          steps:
            - id: read-known
              call: get_stock
              arguments: { sku: AB-1234, warehouse: IST }
              assertions:
                - id: quantity
                  type: result-contains
                  path: $.structuredContent
                  expected: { quantity: 99 }
                  options: { subset: true }
        """;

    [Fact]
    public async Task Cli_run_remote_wait_runs_centrally_with_a_ci_token_and_exits_with_the_platform_verdict()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        await using var worker = await StartWorkerAsync(host, pool);
        var ci = await CiTokenAsync(owner);
        using var dir = new TempProject("stock", fixture.Url, ("functional.yaml", Functional), ("wrong.yaml", WrongQuantity));

        var (code, output, error) = await CliAsync(host, dir, ci,
            ["run", dir.Path, "--project", dir.ProjectFile, "--remote", "--wait", "--trials", "2", "--server-version", "build-42",
             "--report", $"junit:{dir.File("out/junit.xml")}", "--report", $"md:{dir.File("out/summary.md")}", "--report", $"json:{dir.File("out/run.json")}"],
            new() { ["CI"] = "true", ["GITHUB_SHA"] = "0123abcd" });

        Assert.True(code == ExitCodes.Failed, $"exit {code}\n{output}\n{error}");
        Assert.Contains("Central run ", output, StringComparison.Ordinal);
        // Before anything is sent: where the run goes, as whom (the token's origin, never the token), and what it runs.
        Assert.Contains("· central run (on the platform's workers; nothing runs on this machine)", output, StringComparison.Ordinal);
        Assert.Contains("  Project      stock", output, StringComparison.Ordinal);
        Assert.Contains("  Signed in    with SENTINEL_TOKEN", output, StringComparison.Ordinal);
        Assert.Contains("  Server       inventory", output, StringComparison.Ordinal);
        Assert.Contains("  Scenarios    2 file(s)", output, StringComparison.Ordinal);
        Assert.True(output.IndexOf("· central run", StringComparison.Ordinal) < output.IndexOf("Central run ", StringComparison.Ordinal));
        Assert.DoesNotContain(ci, output + error, StringComparison.Ordinal);
        Assert.Contains("✔ inventory.stock-functional: passed (2/2)", output, StringComparison.Ordinal);
        Assert.Contains("✘ inventory.stock-wrong: failed (0/2)", output, StringComparison.Ordinal);
        Assert.Contains("- quantity (result-contains): failed", output, StringComparison.Ordinal);
        Assert.Contains("Result: failed", output, StringComparison.Ordinal);

        // What the platform recorded: a CI-triggered execution by the token, with the CI context.
        await using (var db = host.Db())
        {
            var execution = await db.Executions.SingleAsync(Ct);
            Assert.Equal((Domain.Execution.ExecutionTrigger.Ci, Domain.Execution.ExecutionStatus.Completed), (execution.Trigger, execution.Status));
            Assert.NotNull(execution.RequestedByTokenId);
            var context = JsonNode.Parse(execution.CiContext!)!;
            Assert.Equal(("build-42", "0123abcd"), (context["serverVersion"]!.GetValue<string>(), context["commit"]!.GetValue<string>()));
        }

        var junit = XDocument.Load(dir.File("out/junit.xml"));
        var cases = junit.Descendants("testcase").ToDictionary(c => (string)c.Attribute("name")!);
        Assert.Equal(2, cases.Count);
        Assert.Null(cases["inventory.stock-functional"].Element("failure"));
        var failure = cases["inventory.stock-wrong"].Element("failure")!;
        Assert.Contains("failed", (string)failure.Attribute("message")!, StringComparison.Ordinal);
        Assert.Contains("quantity (result-contains): failed", failure.Value, StringComparison.Ordinal);
        Assert.Equal("1", (string)junit.Root!.Attribute("failures")!);
        var markdown = await File.ReadAllTextAsync(dir.File("out/summary.md"), Ct);
        Assert.Contains("## ❌ MCP TestLab — central run failed", markdown, StringComparison.Ordinal);
        Assert.Contains("| `inventory.stock-wrong` | — | failed | 0/2 |", markdown, StringComparison.Ordinal);
        var json = JsonNode.Parse(await File.ReadAllTextAsync(dir.File("out/run.json"), Ct))!;
        Assert.Equal(("CentralRunReport", 4), (json["kind"]!.GetValue<string>(), json["items"]!.AsArray().Count));

        // The CI token reads results but not raw payloads (SECURITY §4.2); the project owner can.
        var id = json["execution"]!["id"]!.GetValue<Guid>();
        var token = host.WithBearer(ci);
        var items = (await token.GetFromJsonAsync<List<ExecutionItemDto>>($"/api/v1/projects/stock/executions/{id}/items", Ct))!;
        var failed = items.First(i => i.Outcome == "failed");
        var address = $"items/{failed.Scenario}/{failed.TargetOrdinal}/{failed.Trial}";
        Assert.Equal(("inventory.stock-wrong", 0), (failed.Scenario, failed.TargetOrdinal));
        Assert.Equal(HttpStatusCode.Forbidden, (await token.GetAsync($"/api/v1/projects/stock/executions/{id}/{address}/trace", Ct)).StatusCode);
        var trace = (await owner.GetFromJsonAsync<JsonObject>($"/api/v1/projects/stock/executions/{id}/{address}/trace", Ct))!;
        Assert.Equal("failed", trace["outcome"]!.GetValue<string>());
        Assert.NotEmpty(trace["trace"]!["toolCalls"]!.AsArray());

        // An item is only reachable through its own execution; a trial beyond the execution's does not exist.
        var other = await RunAsync(owner, [Functional, WrongQuantity], trials: 1);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/v1/projects/stock/executions/{other.Id}/items/{failed.Scenario}/0/1", Ct)).StatusCode);
        await AssertProblemAsync(owner.GetAsync($"/api/v1/projects/stock/executions/{other.Id}/items/{failed.Scenario}/0/2", Ct), 404, "item-not-found");
        await AssertProblemAsync(owner.GetAsync($"/api/v1/projects/stock/executions/{id}/items/{failed.Scenario}/1/1/trace", Ct), 404, "item-not-found");
        await AssertProblemAsync(owner.GetAsync($"/api/v1/projects/stock/executions/{id}/items/no.such-scenario/0/1", Ct), 404, "item-not-found");
    }

    [Fact]
    public async Task Cli_run_remote_dataset_runs_the_published_version_by_label_without_local_files()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        await using var worker = await StartWorkerAsync(host, pool);
        Domain.Workspace.Project project;
        await using (var db = host.Db()) project = await db.Projects.SingleAsync(p => p.Key == "stock", Ct);
        var (lead, _) = await host.CallerWithRoleAsync("QA Lead", "qa-lead", project);

        // The owner writes the scenario, the QA lead approves it and publishes dataset version 1 as "q1".
        var created = await owner.PostAsJsonAsync("/api/v1/projects/stock/scenarios", new Contracts.Scenarios.CreateScenarioRequest(Functional, null), Ct);
        var draft = (await created.Content.ReadFromJsonAsync<Contracts.Scenarios.ScenarioVersionDto>(Ct))!;
        using (var submit = new HttpRequestMessage(HttpMethod.Post, "/api/v1/projects/stock/scenarios/inventory.stock-functional/draft/submit"))
        {
            submit.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(draft.ETag));
            Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(submit, Ct)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await lead.PostAsJsonAsync("/api/v1/projects/stock/scenarios/inventory.stock-functional/versions/1/approve",
            new Contracts.Scenarios.DecideRequest(draft.ContentHash, null), Ct)).StatusCode);
        await lead.PostAsJsonAsync("/api/v1/projects/stock/datasets", new Contracts.Datasets.CreateDatasetRequest("gold", "Gold", "inventory", null), Ct);
        var entries = await (await lead.PutAsJsonAsync("/api/v1/projects/stock/datasets/gold/draft/entries/inventory.stock-functional",
            new Contracts.Datasets.PutDatasetEntryRequest(1), Ct)).Content.ReadFromJsonAsync<Contracts.Datasets.DatasetVersionDto>(Ct);
        Assert.Equal(HttpStatusCode.OK, (await lead.PostAsJsonAsync("/api/v1/projects/stock/datasets/gold/draft/publish",
            new Contracts.Datasets.PublishDatasetVersionRequest(entries!.ManifestHash, "q1"), Ct)).StatusCode);

        var ci = await CiTokenAsync(owner);
        using var dir = new TempProject("stock", fixture.Url);   // no scenario files: the platform's dataset is the source
        var (code, output, error) = await CliAsync(host, dir, ci,
            ["run", "--project", dir.ProjectFile, "--remote", "--wait", "--dataset", "gold@q1", "--report", $"json:{dir.File("out/run.json")}"]);
        Assert.True(code == ExitCodes.Passed, $"exit {code}\n{output}\n{error}");
        Assert.Contains("of dataset gold v1 (q1) on inventory/test", output, StringComparison.Ordinal);
        Assert.Contains("✔ inventory.stock-functional: passed (1/1)", output, StringComparison.Ordinal);
        var report = JsonNode.Parse(await File.ReadAllTextAsync(dir.File("out/run.json"), Ct))!;
        Assert.Contains("\"dataset\"", report.ToJsonString(), StringComparison.Ordinal);
        await using (var db = host.Db())
            Assert.Equal(Domain.Execution.ExecutionKind.Dataset, (await db.Executions.SingleAsync(Ct)).Kind);

        // Platform sources run centrally only, and never alongside files.
        Assert.Equal(ExitCodes.InvalidInput, (await CliAsync(host, dir, ci, ["run", "--project", dir.ProjectFile, "--dataset", "gold"])).Code);
        Assert.Equal(ExitCodes.InvalidInput, (await CliAsync(host, dir, ci, ["run", "--project", dir.ProjectFile, "--remote", "--suite", "s", "--dataset", "gold"])).Code);
        var retired = await lead.PostAsJsonAsync("/api/v1/projects/stock/datasets/gold/versions/1/retire", new Contracts.Datasets.RetireDatasetVersionRequest("Replaced."), Ct);
        Assert.Equal(HttpStatusCode.OK, retired.StatusCode);
        var refused = await CliAsync(host, dir, ci, ["run", "--project", dir.ProjectFile, "--remote", "--dataset", "gold@q1"]);
        Assert.Equal(ExitCodes.InvalidInput, refused.Code);
        Assert.Contains("dataset-version-retired", refused.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_execution_etag_answers_304_until_the_execution_changes()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url);

        var execution = await RunAsync(owner, [Functional], trials: 1);
        var first = await owner.GetAsync($"/api/v1/projects/stock/executions/{execution.Id}", Ct);
        var etag = first.Headers.ETag!;
        Assert.Equal(etag.ToString(), (await first.Content.ReadFromJsonAsync<ExecutionDto>(Ct))!.ETag);
        Assert.Equal(HttpStatusCode.NotModified, (await ConditionalGetAsync(owner, execution.Id, etag)).StatusCode);

        await using var worker = await StartWorkerAsync(host, pool);
        await WaitAsync(owner, execution.Id, e => e.Status == "completed");
        var changed = await ConditionalGetAsync(owner, execution.Id, etag);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.NotEqual(etag, changed.Headers.ETag);
        Assert.Equal("passed", (await changed.Content.ReadFromJsonAsync<ExecutionDto>(Ct))!.Verdict);
    }

    [Fact]
    public async Task Cancelling_the_waiting_cli_cancels_the_central_run()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        await using var worker = await StartWorkerAsync(host, pool);
        var ci = await CiTokenAsync(owner);
        using var dir = new TempProject("stock", fixture.Url, ("slow.yaml", Slow));

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var run = CliAsync(host, ci, ["run", dir.Path, "--project", dir.ProjectFile, "--remote", "--wait"], [], stop.Token);
        for (var i = 0; i < 150; i++)   // until the worker is inside the 60 s call
        {
            await using var db = host.Db();
            if (await db.Attempts.AnyAsync(Ct)) break;
            await Task.Delay(100, Ct);
        }

        await stop.CancelAsync();   // the pipeline is cancelled (Ctrl+C / SIGTERM)
        var (code, _, error) = await run;
        Assert.Equal(ExitCodes.Cancelled, code);
        Assert.True(error.Contains("was asked to stop", StringComparison.Ordinal), error);
        Guid id;
        await using (var db = host.Db()) id = (await db.Executions.SingleAsync(Ct)).Id;
        var done = await WaitAsync(owner, id, e => e.Status is "cancelled" or "completed" or "failed");
        Assert.Equal("cancelled", done.Status);
    }

    [Fact]
    public async Task Cli_remote_failures_map_to_the_documented_exit_codes()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host, fixture.Url);
        var ci = await CiTokenAsync(owner);
        using var dir = new TempProject("stock", fixture.Url, ("functional.yaml", Functional));
        using var unknown = new TempProject("no-such-project", fixture.Url, ("functional.yaml", Functional));
        string[] Args(TempProject p, params string[] extra) => ["run", p.Path, "--project", p.ProjectFile, "--remote", .. extra];

        // 4: no token, an unknown token, a token without the permission (read-only personal token).
        Assert.Equal(ExitCodes.AuthenticationFailed, (await CliAsync(host, dir, null, Args(dir))).Code);
        Assert.Equal(ExitCodes.AuthenticationFailed, (await CliAsync(host, dir, "sntc_" + new string('a', 60), Args(dir))).Code);
        var readOnly = await owner.PostAsJsonAsync("/api/v1/me/tokens", new CreateTokenRequest("read", ["results.read"], 1), Ct);
        var readToken = (await readOnly.Content.ReadFromJsonAsync<CreatedToken>(Ct))!.Token;
        var denied = await CliAsync(host, dir, readToken, Args(dir));
        Assert.Equal(ExitCodes.AuthenticationFailed, denied.Code);
        Assert.Contains("Not allowed", denied.Error, StringComparison.Ordinal);

        // 3: the platform refuses the input (unknown project, unknown environment); local checks before any call.
        var notFound = await CliAsync(host, unknown, ci, Args(unknown));
        Assert.Equal(ExitCodes.InvalidInput, notFound.Code);
        Assert.Contains("project-not-found", notFound.Error, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.InvalidInput, (await CliAsync(host, dir, ci, Args(dir, "--env", "prod"))).Code);
        Assert.Equal(ExitCodes.InvalidInput, (await CliAsync(host, dir, ci, Args(dir, "--report", "pdf:x.pdf", "--wait"))).Code);   // an unknown format
        Assert.Equal(ExitCodes.InvalidInput, (await CliAsync(host, dir, ci, Args(dir, "--report", "json:x.json"))).Code);   // reports need --wait
        Assert.Equal(ExitCodes.InvalidInput, (await CliAsync(host, dir, ci, Args(dir, "--gate", "gate.yaml"))).Code);
        var plainHttp = await CliAsync(host, dir, ci, Args(dir, "--platform", "http://sentinel.example.internal"));
        Assert.Equal(ExitCodes.InvalidInput, plainHttp.Code);
        Assert.Contains("Refusing to send a token over http", plainHttp.Error, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.InvalidInput, (await CliAsync(host, dir, ci, ["run", dir.Path, "--project", dir.ProjectFile, "--wait"])).Code);   // --wait without --remote

        // 5: unreachable platform.
        var unreachable = await new CliRunner(new CliHost
        {
            Environment = Env(ci, []), PlatformHandler = () => new FailingHandler(), PollInterval = TimeSpan.FromMilliseconds(50),
        }).RunAsync(Args(dir), Ct);
        Assert.Equal(ExitCodes.PlatformUnreachable, unreachable.Code);

        // None of these created an execution.
        await using var db = host.Db();
        Assert.Empty(await db.Executions.ToListAsync(Ct));
    }

    private static async Task<HttpResponseMessage> ConditionalGetAsync(HttpClient client, Guid id, EntityTagHeaderValue etag)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/projects/stock/executions/{id}");
        request.Headers.IfNoneMatch.Add(etag);
        return await client.SendAsync(request, Ct);
    }

    private static async Task<string> CiTokenAsync(HttpClient owner)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/projects/stock/ci-tokens", new CreateTokenRequest("pipeline", null, 30), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CreatedToken>(Ct))!.Token;
    }

    private static Task<(int Code, string Output, string Error)> CliAsync(ApiHost host, TempProject dir, string? token, string[] args,
        Dictionary<string, string>? env = null) => CliAsync(host, token, args, env ?? [], Ct);

    private static Task<(int Code, string Output, string Error)> CliAsync(ApiHost host, string? token, string[] args, Dictionary<string, string> env,
        CancellationToken ct) =>
        new CliRunner(new CliHost
        {
            Environment = Env(token, env), PlatformHandler = host.Server.CreateHandler, PollInterval = TimeSpan.FromMilliseconds(200),
        }).RunAsync(args, ct);

    /// <summary>Only what the test sets: the machine's own CI variables must not leak into the run.</summary>
    private static Func<string, string?> Env(string? token, Dictionary<string, string> extra)
    {
        var values = new Dictionary<string, string>(extra) { ["SENTINEL_URL"] = "https://localhost" };
        if (token is not null) values["SENTINEL_TOKEN"] = token;
        return name => values.GetValueOrDefault(name);
    }

    private sealed class CliRunner(CliHost host)
    {
        public async Task<(int Code, string Output, string Error)> RunAsync(string[] args, CancellationToken ct)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var code = await SentinelCli.InvokeAsync(args, output, error, host, ct);
            return (code, output.ToString(), error.ToString());
        }
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Connection refused (sentinel.example.internal:443)");
    }

    /// <summary>A sentinel.yaml naming the platform project and the server, and scenario files, in a temporary directory.</summary>
    private sealed class TempProject : IDisposable
    {
        public TempProject(string project, Uri mcpUrl, params (string Name, string Content)[] scenarios)
        {
            Path = Directory.CreateTempSubdirectory("sentinel-remote-").FullName;
            ProjectFile = File("sentinel.yaml");
            System.IO.File.WriteAllText(ProjectFile, $"""
                apiVersion: sentinel/v1
                kind: Project
                metadata: {"{"} project: {project} {"}"}
                servers:
                  - key: inventory
                    environments:
                      test: {"{"} transport: streamable-http, url: "{mcpUrl}" {"}"}
                defaults: {"{"} environment: test {"}"}
                """);
            foreach (var (name, content) in scenarios) System.IO.File.WriteAllText(File(name), content);
        }

        public string Path { get; }

        public string ProjectFile { get; }

        public string File(string name) => System.IO.Path.Combine(Path, name);

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
