using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Datasets;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Infrastructure.Tests;
using Microsoft.EntityFrameworkCore;
using static McpSentinel.Api.Tests.ApiTokenTests;

namespace McpSentinel.Api.Tests;

/// <summary>Executions of a test suite or a golden dataset version (DOMAIN-MODEL §4, §6–7): resolved now, frozen in the manifest.</summary>
public sealed class ExecutionSourceTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private const string Executions = "/api/v1/projects/stock/executions";
    private const string Scenarios = "/api/v1/projects/stock/scenarios";
    private const string Gold = "/api/v1/projects/stock/datasets/gold";

    private static string Scenario(string key, int quantity = 18) => $$"""
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: {{key}}, title: Stock read, category: functional, type: functional }
        spec:
          server: inventory
          steps:
            - id: read
              call: get_stock
              arguments: { sku: AB-1234, warehouse: IST }
              assertions:
                - { id: quantity, type: result-contains, path: $.structuredContent, expected: { quantity: {{quantity}} }, options: { subset: true } }
        """;

    [Fact]
    public async Task A_suite_runs_the_versions_it_resolves_to_now_and_records_whether_all_were_approved()
    {
        var (owner, author, lead) = await ProjectAsync();
        var a1 = await ApprovedAsync(author, lead, "inventory.a");
        var b1 = await ApprovedAsync(author, lead, "inventory.b");
        var a2 = await RevisedDraftAsync(author, "inventory.a", 19);
        await author.PostAsJsonAsync("/api/v1/projects/stock/suites", new CreateSuiteRequest("smoke", "Smoke", "inventory", null), Ct);
        await author.PutAsJsonAsync("/api/v1/projects/stock/suites/smoke/entries/inventory.a", new PutSuiteEntryRequest(null), Ct);
        await author.PutAsJsonAsync("/api/v1/projects/stock/suites/smoke/entries/inventory.b", new PutSuiteEntryRequest(1), Ct);

        // Floating: the current version (a draft) runs; pinned: version 1. Models are not used by a suite without agentic scenarios.
        var run = await CreateAsync(owner, Request(suite: "smoke") with { Models = ["any-default"] });
        Assert.Equal(("suite", "inventory"), (run.Kind, run.Server));
        Assert.Equal(new ExecutionSourceDto("suite", "smoke", null, null, null, false), run.Source);
        Assert.Equal([("inventory.a", 2, a2), ("inventory.b", 1, b1)], run.Scenarios.Select(s => (s.Key, s.Version ?? 0, s.ContentHash)));
        Assert.Equal([0], run.Targets.Select(t => t.Ordinal));
        await using (var db = Host.Db())
        {
            var manifest = JsonNode.Parse((await db.Executions.SingleAsync(e => e.Id == run.Id, Ct)).Manifest)!;
            Assert.Equal("""[{"key":"inventory.a","version":2,"state":"draft","pinned":false},{"key":"inventory.b","version":1,"state":"approved","pinned":true}]""",
                manifest["source"]!["entries"]!.ToJsonString());
            Assert.Null((await db.Executions.SingleAsync(e => e.Id == run.Id, Ct)).DatasetVersionId);
        }

        await author.PutAsJsonAsync("/api/v1/projects/stock/suites/smoke/entries/inventory.a", new PutSuiteEntryRequest(1), Ct);
        var approved = await CreateAsync(owner, Request(suite: "smoke"));
        Assert.Equal((true, a1), (approved.Source!.AllApproved, approved.Scenarios[0].ContentHash));

        await AssertProblemAsync(owner.PostAsJsonAsync(Executions, Request(suite: "smoke") with { Server = "billing" }, Ct), 400, "server-mismatch");
        await AssertProblemAsync(owner.PostAsJsonAsync(Executions, Request(suite: "nope"), Ct), 404, "suite-not-found");
        await AssertProblemAsync(owner.PostAsJsonAsync(Executions, Request(suite: "smoke") with { Dataset = "gold" }, Ct), 400, "invalid-source");
        await AssertProblemAsync(owner.PostAsJsonAsync(Executions, Request(), Ct), 400, "invalid-source");
        await AssertProblemAsync(owner.PostAsJsonAsync(Executions, Request(suite: "smoke") with { DatasetVersion = "1" }, Ct), 400, "invalid-source");
        await author.PostAsJsonAsync("/api/v1/projects/stock/suites", new CreateSuiteRequest("empty", "Empty", "inventory", null), Ct);
        await AssertProblemAsync(owner.PostAsJsonAsync(Executions, Request(suite: "empty"), Ct), 400, "empty-suite");
    }

    [Fact]
    public async Task A_dataset_execution_runs_a_published_version_and_never_a_draft_or_a_retired_one()
    {
        var (owner, author, lead) = await ProjectAsync();
        var a1 = await ApprovedAsync(author, lead, "inventory.a");
        await lead.PostAsJsonAsync("/api/v1/projects/stock/datasets", new CreateDatasetRequest("gold", "Gold", "inventory", null), Ct);
        await AssertProblemAsync(owner.PostAsJsonAsync(Executions, Request(dataset: "gold"), Ct), 409, "no-published-version");
        await AssertProblemAsync(owner.PostAsJsonAsync(Executions, Request(dataset: "gold", version: "1"), Ct), 409, "dataset-version-not-published");
        var v1 = await PublishAsync(lead, "inventory.a", 1, "q1");

        var run = await CreateAsync(owner, Request(dataset: "gold"));
        Assert.Equal(("dataset", new ExecutionSourceDto("dataset", "gold", 1, "q1", v1.ManifestHash, true)), (run.Kind, run.Source));
        Assert.Equal([("inventory.a", 1, a1)], run.Scenarios.Select(s => (s.Key, s.Version ?? 0, s.ContentHash)));
        await using (var db = Host.Db())
        {
            var version = await db.DatasetVersions.SingleAsync(v => v.VersionNumber == 1, Ct);
            Assert.Equal(version.Id, (await db.Executions.SingleAsync(e => e.Id == run.Id, Ct)).DatasetVersionId);
        }

        // By label or number; the default follows the latest published version; a retired version is not run.
        await ApprovedAsync(author, lead, "inventory.a", revision: true);
        await lead.PostAsync($"{Gold}/versions", null, Ct);
        await AssertProblemAsync(owner.PostAsJsonAsync(Executions, Request(dataset: "gold", version: "2"), Ct), 409, "dataset-version-not-published");
        Assert.Equal(1, (await CreateAsync(owner, Request(dataset: "gold"))).Source!.Version);   // the draft is not "latest"
        var v2 = await PublishAsync(lead, "inventory.a", 2, "q2");
        Assert.Equal((2, v2.ManifestHash), ((await CreateAsync(owner, Request(dataset: "gold"))).Source!.Version, (await CreateAsync(owner, Request(dataset: "gold"))).Source!.ManifestHash));
        Assert.Equal(1, (await CreateAsync(owner, Request(dataset: "gold", version: "q1"))).Source!.Version);
        await lead.PostAsJsonAsync($"{Gold}/versions/1/retire", new RetireDatasetVersionRequest("Superseded by q2."), Ct);
        await AssertProblemAsync(owner.PostAsJsonAsync(Executions, Request(dataset: "gold", version: "q1"), Ct), 409, "dataset-version-retired");
        await AssertProblemAsync(owner.PostAsJsonAsync(Executions, Request(dataset: "gold", version: "9"), Ct), 404, "dataset-version-not-found");
        await AssertProblemAsync(owner.PostAsJsonAsync(Executions, Request(dataset: "nope"), Ct), 404, "dataset-not-found");
    }

    [Fact]
    public async Task A_stored_version_that_no_longer_hashes_to_its_hash_is_not_run()
    {
        var (owner, author, _) = await ProjectAsync();
        await CreateScenarioAsync(author, Scenario("inventory.a"));
        await author.PostAsJsonAsync("/api/v1/projects/stock/suites", new CreateSuiteRequest("smoke", "Smoke", "inventory", null), Ct);
        await author.PutAsJsonAsync("/api/v1/projects/stock/suites/smoke/entries/inventory.a", new PutSuiteEntryRequest(null), Ct);

        // The draft's content changed behind the API (its hash did not): what would run is not what the platform recorded.
        await using (var db = Host.Db())
            await db.Database.ExecuteSqlRawAsync("UPDATE scenarios.ScenarioVersions SET Content = REPLACE(Content, '\"quantity\":18', '\"quantity\":99')", Ct);
        await AssertProblemAsync(owner.PostAsJsonAsync(Executions, Request(suite: "smoke"), Ct), 409, "content-hash-mismatch");
    }

    // ------------------------------------------------------------------ helpers

    private static CreateExecutionRequest Request(string? suite = null, string? dataset = null, string? version = null) =>
        new(null, "test", null, null, null, null, null, null) { Suite = suite, Dataset = dataset, DatasetVersion = version };

    /// <summary>Project "stock", server "inventory" with a runnable "test" environment: the owner runs, a tester writes, a QA lead approves and publishes.</summary>
    private async Task<(HttpClient Owner, HttpClient Author, HttpClient Lead)> ProjectAsync()
    {
        var project = await Host.ProjectAsync("stock");
        var (owner, _) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        var (author, _) = await Host.CallerWithRoleAsync("Tester", "tester", project);
        var (lead, _) = await Host.CallerWithRoleAsync("QA Lead", "qa-lead", project);
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        await admin.PostAsJsonAsync("/api/v1/worker-pools", new CreateWorkerPoolRequest("general", "General", "dmz"), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/environments", new EnvironmentRequest("test", false), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("inventory", "Inventory"), Ct);
        var put = await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test", new PutServerEnvironmentRequest(
            new JsonObject { ["transport"] = "streamable-http", ["url"] = "https://stock.test/mcp" }, "internal", null, null, "general"), Ct);
        Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync(Ct));
        return (owner, author, lead);
    }

    private static async Task<ExecutionDto> CreateAsync(HttpClient client, CreateExecutionRequest request) =>
        await ReadAsync<ExecutionDto>(client.PostAsJsonAsync(Executions, request, Ct), HttpStatusCode.Created);

    private static Task<ScenarioVersionDto> CreateScenarioAsync(HttpClient author, string content) =>
        ReadAsync<ScenarioVersionDto>(author.PostAsJsonAsync(Scenarios, new CreateScenarioRequest(content, null), Ct), HttpStatusCode.Created);

    private static async Task<string> RevisedDraftAsync(HttpClient author, string key, int quantity)
    {
        var draft = await ReadAsync<ScenarioVersionDto>(author.PostAsync($"{Scenarios}/{key}/revisions", null, Ct), HttpStatusCode.Created);
        return (await ReadAsync<ScenarioVersionDto>(Send(author, HttpMethod.Put, $"{Scenarios}/{key}/draft", draft.ETag, new UpdateDraftRequest(Scenario(key, quantity))))).ContentHash;
    }

    /// <summary>A version written by the author and approved by the lead; returns its content hash.</summary>
    private static async Task<string> ApprovedAsync(HttpClient author, HttpClient lead, string key, bool revision = false)
    {
        var draft = revision
            ? await ReadAsync<ScenarioVersionDto>(author.PostAsync($"{Scenarios}/{key}/revisions", null, Ct), HttpStatusCode.Created)
            : await CreateScenarioAsync(author, Scenario(key));
        if (revision) draft = await ReadAsync<ScenarioVersionDto>(Send(author, HttpMethod.Put, $"{Scenarios}/{key}/draft", draft.ETag, new UpdateDraftRequest(Scenario(key, 20))));
        var submitted = await ReadAsync<ScenarioVersionDto>(Send(author, HttpMethod.Post, $"{Scenarios}/{key}/draft/submit", draft.ETag, null));
        await ReadAsync<ScenarioVersionDto>(lead.PostAsJsonAsync($"{Scenarios}/{key}/versions/{submitted.Number}/approve", new DecideRequest(submitted.ContentHash, null), Ct));
        return submitted.ContentHash;
    }

    private static async Task<DatasetVersionDto> PublishAsync(HttpClient lead, string scenario, int version, string label)
    {
        var draft = await ReadAsync<DatasetVersionDto>(lead.PutAsJsonAsync($"{Gold}/draft/entries/{scenario}", new PutDatasetEntryRequest(version), Ct));
        return await ReadAsync<DatasetVersionDto>(lead.PostAsJsonAsync($"{Gold}/draft/publish", new PublishDatasetVersionRequest(draft.ManifestHash, label), Ct));
    }

    private static async Task<T> ReadAsync<T>(Task<HttpResponseMessage> call, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await call;
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string path, string etag, object? body)
    {
        var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(etag));
        return client.SendAsync(request, Ct);
    }
}
