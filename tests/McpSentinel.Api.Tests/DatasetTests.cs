using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using McpSentinel.Contracts.Datasets;
using McpSentinel.Contracts.Iam;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Infrastructure.Tests;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using static McpSentinel.Api.Tests.ApiTokenTests;

namespace McpSentinel.Api.Tests;

/// <summary>Golden datasets (DOMAIN-MODEL §6) and test suites (§4).</summary>
public sealed class DatasetTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private const string Scenarios = "/api/v1/projects/stock/scenarios";
    private const string Datasets = "/api/v1/projects/stock/datasets";
    private const string Suites = "/api/v1/projects/stock/suites";
    private const string Gold = Datasets + "/inventory-golden";

    private static string Scenario(string key, int quantity = 18, string server = "inventory") => $$"""
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: {{key}}, title: Stock read {{quantity}}, category: functional, type: functional, tags: [stock] }
        spec:
          server: {{server}}
          steps:
            - id: read
              call: get_stock
              arguments: { sku: AB-1234, warehouse: IST }
              assertions:
                - { id: quantity, type: result-contains, path: $.structuredContent, expected: { quantity: {{quantity}} }, options: { subset: true } }
        """;

    [Fact]
    public async Task A_dataset_version_of_approved_scenarios_is_published_bound_to_its_manifest_and_later_retired()
    {
        var (author, lead, _) = await ProjectAsync();
        var a = await ApprovedAsync(author, lead, "inventory.a");
        var b = await ApprovedAsync(author, lead, "inventory.b");
        await CreateScenarioAsync(author, Scenario("inventory.draft-only"));

        var created = await ReadAsync<DatasetDto>(lead.PostAsJsonAsync(Datasets, new CreateDatasetRequest("inventory-golden", "Inventory golden", "inventory", null), Ct), HttpStatusCode.Created);
        Assert.Equal([(1, "draft", 0)], created.Versions.Select(v => (v.Number, v.State, v.Entries)));
        await AssertProblemAsync(lead.PostAsJsonAsync(Datasets, new CreateDatasetRequest("inventory-golden", "Again", "inventory", null), Ct), 409, "dataset-exists");

        // Only approved versions join; one entry per scenario.
        var draft = await PutEntryAsync(lead, "inventory.a", 1);
        await AssertProblemAsync(lead.PutAsJsonAsync($"{Gold}/draft/entries/inventory.draft-only", new PutDatasetEntryRequest(1), Ct), 400, "not-approved");
        await AssertProblemAsync(lead.PutAsJsonAsync($"{Gold}/draft/entries/inventory.missing", new PutDatasetEntryRequest(1), Ct), 404, "scenario-not-found");
        Assert.Equal(Manifest(("inventory.a", a)), draft.ManifestHash);   // the documented algorithm, computed independently
        var both = await PutEntryAsync(lead, "inventory.b", 1);
        Assert.Equal(Manifest(("inventory.a", a), ("inventory.b", b)), both.ManifestHash);

        // Publishing binds to the reviewed manifest; only a signed-in person with datasets.publish publishes.
        await AssertProblemAsync(lead.PostAsJsonAsync($"{Gold}/draft/publish", new PublishDatasetVersionRequest(draft.ManifestHash, null), Ct), 400, "manifest-changed");
        await AssertProblemAsync(author.PostAsJsonAsync($"{Gold}/draft/publish", new PublishDatasetVersionRequest(both.ManifestHash, null), Ct), 403, "permission-required");
        var token = await (await lead.PostAsJsonAsync("/api/v1/me/tokens", new CreateTokenRequest("ci", ["scenarios.read", "datasets.publish"], 1), Ct))
            .Content.ReadFromJsonAsync<CreatedToken>(Ct);
        await AssertProblemAsync(Host.WithBearer(token!.Token).PostAsJsonAsync($"{Gold}/draft/publish", new PublishDatasetVersionRequest(both.ManifestHash, null), Ct),
            403, "interactive-sign-in-required");
        var v1 = await ReadAsync<DatasetVersionDto>(lead.PostAsJsonAsync($"{Gold}/draft/publish", new PublishDatasetVersionRequest(both.ManifestHash, "2027-Q1"), Ct));
        Assert.Equal(("published", "2027-Q1", both.ManifestHash, "QA Lead"), (v1.State, v1.Label, v1.ManifestHash, v1.PublishedBy!.DisplayName));
        await AssertProblemAsync(lead.PutAsJsonAsync($"{Gold}/draft/entries/inventory.a", new PutDatasetEntryRequest(1), Ct), 409, "no-draft");

        // The next version starts from the published entries; one draft at a time.
        var v2 = await ReadAsync<DatasetVersionDto>(lead.PostAsync($"{Gold}/versions", null, Ct), HttpStatusCode.Created);
        Assert.Equal((2, "draft", 1, both.ManifestHash), (v2.Number, v2.State, v2.BasedOn, v2.ManifestHash));
        await AssertProblemAsync(lead.PostAsync($"{Gold}/versions", null, Ct), 409, "draft-exists");

        // A newer approved version is offered, and taken by "update to latest".
        var a2 = await ApprovedAsync(author, lead, "inventory.a", revision: true);
        var offered = await lead.GetFromJsonAsync<DatasetVersionDto>($"{Gold}/versions/2", Ct);
        Assert.Equal((1, 2, "update-available"), (offered!.Entries[0].Version, offered.Entries[0].LatestApprovedVersion ?? 0, string.Join(",", offered.Entries[0].Issues)));
        var updated = await ReadAsync<DatasetVersionDto>(lead.PostAsync($"{Gold}/draft/update-to-latest", null, Ct));
        Assert.Equal([("inventory.a", 2), ("inventory.b", 1)], updated.Entries.Select(e => (e.Scenario, e.Version)));
        var removed = await ReadAsync<DatasetVersionDto>(lead.DeleteAsync($"{Gold}/draft/entries/inventory.b", Ct));
        Assert.Equal(Manifest(("inventory.a", a2)), removed.ManifestHash);

        var diff = await lead.GetFromJsonAsync<DatasetDiffDto>($"{Gold}/diff?from=1&to=2", Ct);
        Assert.Empty(diff!.Added);
        Assert.Equal(["inventory.b"], diff.Removed.Select(r => r.Scenario));
        Assert.Equal([new DatasetEntryChangeDto("inventory.a", 1, 2, a, a2)], diff.Updated);
        Assert.Equal(0, diff.Unchanged);

        await AssertProblemAsync(lead.PostAsJsonAsync($"{Gold}/draft/publish", new PublishDatasetVersionRequest(removed.ManifestHash, "2027-Q1"), Ct), 409, "label-exists");
        await ReadAsync<DatasetVersionDto>(lead.PostAsJsonAsync($"{Gold}/draft/publish", new PublishDatasetVersionRequest(removed.ManifestHash, "2027-Q2"), Ct));
        var retired = await ReadAsync<DatasetVersionDto>(lead.PostAsJsonAsync($"{Gold}/versions/1/retire", new RetireDatasetVersionRequest("Replaced by 2027-Q2."), Ct));
        Assert.Equal(("retired", "Replaced by 2027-Q2.", "QA Lead"), (retired.State, retired.RetirementReason, retired.RetiredBy!.DisplayName));
        await AssertProblemAsync(lead.PostAsJsonAsync($"{Gold}/versions/1/retire", new RetireDatasetVersionRequest("again"), Ct), 400, "invalid-state");

        var list = await lead.GetFromJsonAsync<List<DatasetSummaryDto>>(Datasets, Ct);
        Assert.Equal([new DatasetSummaryDto("inventory-golden", "Inventory golden", "inventory", 2, "2027-Q2", null)], list);
        await using var db = Host.Db();
        var actions = await db.AuditEvents.Where(e => e.EntityType == "dataset").OrderBy(e => e.ChainSequence).Select(e => e.Action).ToListAsync(Ct);
        Assert.Equal(["dataset.created", "dataset.entry-put", "dataset.entry-put", "dataset.published", "dataset.version-started", "dataset.entries-updated",
            "dataset.entry-removed", "dataset.published", "dataset.retired"], actions);
    }

    [Fact]
    public async Task Publishing_reverifies_every_approval_and_refuses_deprecated_scenarios()
    {
        var (author, lead, owner) = await ProjectAsync();
        await ApprovedAsync(author, lead, "inventory.a");
        await ApprovedAsync(author, lead, "inventory.b");
        await lead.PostAsJsonAsync(Datasets, new CreateDatasetRequest("inventory-golden", "Inventory golden", "inventory", null), Ct);
        await PutEntryAsync(lead, "inventory.a", 1);
        await PutEntryAsync(lead, "inventory.b", 1);

        // A draft entry whose content is not what was approved (written behind the API's back) is not published.
        await using (var db = Host.Db())
        {
            var forged = SHA256.HashData("forged"u8.ToArray());
            await db.Database.ExecuteSqlAsync($"UPDATE e SET ContentHash = {forged} FROM datasets.DatasetVersionEntries e JOIN scenarios.Scenarios s ON s.Id = e.ScenarioId WHERE s.[Key] = 'inventory.b'", Ct);
        }

        var draft = await lead.GetFromJsonAsync<DatasetVersionDto>($"{Gold}/versions/1", Ct);
        var refused = await lead.PostAsJsonAsync($"{Gold}/draft/publish", new PublishDatasetVersionRequest(draft!.ManifestHash, null), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("'inventory.b' v1 has no approval of this content", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        await PutEntryAsync(lead, "inventory.b", 1);   // the entry again from the approved version
        await (await owner.PostAsJsonAsync($"{Scenarios}/inventory.a/deprecate", new DeprecateScenarioRequest("Obsolete."), Ct)).Content.ReadAsStringAsync(Ct);
        draft = await lead.GetFromJsonAsync<DatasetVersionDto>($"{Gold}/versions/1", Ct);
        Assert.Equal(["deprecated"], draft!.Entries.Single(e => e.Scenario == "inventory.a").Issues);
        refused = await lead.PostAsJsonAsync($"{Gold}/draft/publish", new PublishDatasetVersionRequest(draft.ManifestHash, null), Ct);
        Assert.Contains("Scenario 'inventory.a' is deprecated", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        await AssertProblemAsync(lead.PutAsJsonAsync($"{Gold}/draft/entries/inventory.a", new PutDatasetEntryRequest(1), Ct), 400, "scenario-deprecated");

        var ready = await ReadAsync<DatasetVersionDto>(lead.DeleteAsync($"{Gold}/draft/entries/inventory.a", Ct));
        Assert.Equal("published", (await ReadAsync<DatasetVersionDto>(lead.PostAsJsonAsync($"{Gold}/draft/publish", new PublishDatasetVersionRequest(ready.ManifestHash, null), Ct))).State);
    }

    [Fact]
    public async Task Datasets_and_suites_hold_scenarios_of_their_own_server_only()
    {
        var (author, lead, owner) = await ProjectAsync();
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("billing", "Billing"), Ct);
        await CreateScenarioAsync(author, Scenario("billing.read", server: "billing"));
        await lead.PostAsJsonAsync(Datasets, new CreateDatasetRequest("inventory-golden", "Inventory golden", "inventory", null), Ct);
        await AssertProblemAsync(lead.PutAsJsonAsync($"{Gold}/draft/entries/billing.read", new PutDatasetEntryRequest(1), Ct), 400, "server-mismatch");
        await AssertProblemAsync(lead.PostAsJsonAsync(Datasets, new CreateDatasetRequest("other", "Other", "nope", null), Ct), 400, "server-not-found");
        await AssertProblemAsync(lead.PostAsJsonAsync($"{Gold}/draft/publish", new PublishDatasetVersionRequest(Manifest(), null), Ct), 400, "empty-dataset");

        await author.PostAsJsonAsync(Suites, new CreateSuiteRequest("smoke", "Smoke", "inventory", null), Ct);
        await AssertProblemAsync(author.PutAsJsonAsync($"{Suites}/smoke/entries/billing.read", new PutSuiteEntryRequest(null), Ct), 400, "server-mismatch");
    }

    [Fact]
    public async Task A_suite_resolves_floating_entries_to_the_current_version_and_pinned_entries_to_theirs()
    {
        var (author, lead, _) = await ProjectAsync();
        var a1 = await ApprovedAsync(author, lead, "inventory.a");
        var a2 = await ReadAsync<ScenarioVersionDto>(author.PostAsync($"{Scenarios}/inventory.a/revisions", null, Ct), HttpStatusCode.Created);   // v2: a draft
        await CreateScenarioAsync(author, Scenario("inventory.b"));

        var suite = await ReadAsync<SuiteDto>(author.PostAsJsonAsync(Suites, new CreateSuiteRequest("smoke", "Smoke", "inventory", "Daily smoke."), Ct), HttpStatusCode.Created);
        Assert.Equal(("smoke", "inventory", false, 0), (suite.Key, suite.Server, suite.AllApproved, suite.Entries.Count));
        await AssertProblemAsync(author.PostAsJsonAsync(Suites, new CreateSuiteRequest("smoke", "Again", "inventory", null), Ct), 409, "suite-exists");

        suite = await ReadAsync<SuiteDto>(author.PutAsJsonAsync($"{Suites}/smoke/entries/inventory.a", new PutSuiteEntryRequest(null), Ct));
        Assert.Equal([new SuiteEntryDto("inventory.a", "Stock read 18", null, 2, "draft", a2.ContentHash, "approved-newer-draft")], suite.Entries);
        suite = await ReadAsync<SuiteDto>(author.PutAsJsonAsync($"{Suites}/smoke/entries/inventory.a", new PutSuiteEntryRequest(1), Ct));
        Assert.Equal((1, 1, "approved", a1, true), (suite.Entries[0].PinnedVersion ?? 0, suite.Entries[0].ResolvedVersion, suite.Entries[0].ResolvedState,
            suite.Entries[0].ResolvedContentHash, suite.AllApproved));
        await AssertProblemAsync(author.PutAsJsonAsync($"{Suites}/smoke/entries/inventory.a", new PutSuiteEntryRequest(9), Ct), 404, "version-not-found");

        suite = await ReadAsync<SuiteDto>(author.PutAsJsonAsync($"{Suites}/smoke/entries/inventory.b", new PutSuiteEntryRequest(null), Ct));
        Assert.Equal(("inventory.a,inventory.b", false), (string.Join(",", suite.Entries.Select(e => e.Scenario)), suite.AllApproved));   // a draft: not release evidence
        suite = await ReadAsync<SuiteDto>(author.DeleteAsync($"{Suites}/smoke/entries/inventory.b", Ct));
        Assert.True(suite.AllApproved);

        suite = await ReadAsync<SuiteDto>(author.PutAsJsonAsync($"{Suites}/smoke", new UpdateSuiteRequest("Smoke tests", null), Ct));
        Assert.Equal(("Smoke tests", (string?)null), (suite.Name, suite.Description));
        Assert.Equal([("smoke", 1)], (await author.GetFromJsonAsync<List<SuiteSummaryDto>>(Suites, Ct))!.Select(s => (s.Key, s.Entries)));
        Assert.Equal(HttpStatusCode.NoContent, (await author.DeleteAsync($"{Suites}/smoke", Ct)).StatusCode);
        await AssertProblemAsync(author.GetAsync($"{Suites}/smoke", Ct), 404, "suite-not-found");
    }

    [Fact]
    public async Task A_deleted_scenario_leaves_with_its_approvals_suites_and_draft_entries_but_not_a_published_dataset()
    {
        var (author, lead, _) = await ProjectAsync();
        await ApprovedAsync(author, lead, "inventory.a");
        var b = await ApprovedAsync(author, lead, "inventory.b");
        await author.PostAsJsonAsync(Suites, new CreateSuiteRequest("smoke", "Smoke", "inventory", null), Ct);
        await ReadAsync<SuiteDto>(author.PutAsJsonAsync($"{Suites}/smoke/entries/inventory.a", new PutSuiteEntryRequest(1), Ct));
        await ReadAsync<SuiteDto>(author.PutAsJsonAsync($"{Suites}/smoke/entries/inventory.b", new PutSuiteEntryRequest(null), Ct));
        await lead.PostAsJsonAsync(Datasets, new CreateDatasetRequest("inventory-golden", "Inventory golden", "inventory", null), Ct);
        await PutEntryAsync(lead, "inventory.a", 1);
        await PutEntryAsync(lead, "inventory.b", 1);

        // As production runs: a login in the sentinel_app role, which may not delete an approval itself.
        await using var production = new ApiHost(await AuditTests.AppLoginAsync(Host.ConnectionString), Idp);
        var leadThere = production.WithBearer(Idp.AccessToken(new IdpUser("QA Lead", "QA Lead")));
        Assert.Equal(HttpStatusCode.NoContent, (await leadThere.DeleteAsync($"{Scenarios}/inventory.a", Ct)).StatusCode);

        await AssertProblemAsync(author.GetAsync($"{Scenarios}/inventory.a", Ct), 404, "scenario-not-found");
        await AssertProblemAsync(leadThere.DeleteAsync($"{Scenarios}/inventory.a", Ct), 404, "scenario-not-found");
        Assert.Equal(["inventory.b"], (await author.GetFromJsonAsync<SuiteDto>($"{Suites}/smoke", Ct))!.Entries.Select(e => e.Scenario));
        var draft = await lead.GetFromJsonAsync<DatasetVersionDto>($"{Gold}/versions/1", Ct);
        Assert.Equal((1, Manifest(("inventory.b", b))), (draft!.Entries.Count, draft.ManifestHash));
        await using (var db = Host.Db())
        {
            Assert.Equal((1, 1, 1), (await db.Scenarios.CountAsync(Ct), await db.ScenarioVersions.CountAsync(Ct), await db.ScenarioApprovals.CountAsync(Ct)));
            var deleted = await db.AuditEvents.SingleAsync(e => e.Action == "scenario.deleted", Ct);
            Assert.Equal(("inventory.a", "QA Lead"), (deleted.EntityId, deleted.ActorDisplay));
        }

        // What a release decision may rest on stays, and the answer names the test set; the database holds to it by itself too.
        await ReadAsync<DatasetVersionDto>(lead.PostAsJsonAsync($"{Gold}/draft/publish", new PublishDatasetVersionRequest(draft.ManifestHash, null), Ct));
        var refused = await leadThere.DeleteAsync($"{Scenarios}/inventory.b", Ct);
        Assert.Contains("'inventory-golden'", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        await AssertProblemAsync(leadThere.DeleteAsync($"{Scenarios}/inventory.b", Ct), 409, "scenario-in-dataset");
        await using (var db = Host.Db())
        {
            var id = await db.Scenarios.Select(s => s.Id).SingleAsync(Ct);
            Assert.Equal(51000, (await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlAsync($"EXEC scenarios.PurgeScenario {id}", Ct))).Number);
            Assert.Equal((1, 1), (await db.Scenarios.CountAsync(Ct), await db.DatasetVersions.SelectMany(v => v.Entries).CountAsync(Ct)));
        }

        // Its key is free again.
        await CreateScenarioAsync(author, Scenario("inventory.a", 5));
    }

    [Fact]
    public async Task The_database_refuses_to_change_a_published_version_or_its_entries()
    {
        var (author, lead, _) = await ProjectAsync();
        await ApprovedAsync(author, lead, "inventory.a");
        await CreateScenarioAsync(author, Scenario("inventory.b"));
        await lead.PostAsJsonAsync(Datasets, new CreateDatasetRequest("inventory-golden", "Inventory golden", "inventory", null), Ct);
        var draft = await PutEntryAsync(lead, "inventory.a", 1);
        await ReadAsync<DatasetVersionDto>(lead.PostAsJsonAsync($"{Gold}/draft/publish", new PublishDatasetVersionRequest(draft.ManifestHash, null), Ct));

        await using var db = Host.Db();
        async Task<int> ErrorOf(string statement) =>
            (await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlRawAsync(statement, Ct))).Number;
        Assert.Equal(51000, await ErrorOf("UPDATE datasets.DatasetVersionEntries SET ContentHash = 0x" + new string('A', 64)));
        Assert.Equal(51000, await ErrorOf("DELETE datasets.DatasetVersionEntries"));
        Assert.Equal(51000, await ErrorOf("INSERT datasets.DatasetVersionEntries (DatasetVersionId, ScenarioId, ScenarioVersionId, ContentHash) " +
                                          "SELECT e.DatasetVersionId, s.Id, v.Id, v.ContentHash FROM datasets.DatasetVersionEntries e CROSS JOIN scenarios.Scenarios s " +
                                          "JOIN scenarios.ScenarioVersions v ON v.ScenarioId = s.Id WHERE s.Id <> e.ScenarioId"));   // inventory.b added afterwards
        Assert.Equal(51000, await ErrorOf("UPDATE datasets.DatasetVersions SET ManifestHash = 0x" + new string('B', 64)));
        Assert.Equal(51000, await ErrorOf("UPDATE datasets.DatasetVersions SET Label = N'forged'"));
        Assert.Equal(51000, await ErrorOf("UPDATE datasets.DatasetVersions SET State = 'Draft'"));
        Assert.Equal(1, await db.Database.ExecuteSqlRawAsync("UPDATE datasets.DatasetVersions SET State = 'Retired', RetiredUtc = SYSUTCDATETIME()", Ct));   // retiring is allowed
        Assert.Equal(51000, await ErrorOf("UPDATE datasets.DatasetVersions SET State = 'Published'"));                                                       // and final
    }

    [Fact]
    public async Task Two_simultaneous_new_versions_create_one_draft()
    {
        var (author, lead, _) = await ProjectAsync();
        await ApprovedAsync(author, lead, "inventory.a");
        await lead.PostAsJsonAsync(Datasets, new CreateDatasetRequest("inventory-golden", "Inventory golden", "inventory", null), Ct);
        var draft = await PutEntryAsync(lead, "inventory.a", 1);
        await ReadAsync<DatasetVersionDto>(lead.PostAsJsonAsync($"{Gold}/draft/publish", new PublishDatasetVersionRequest(draft.ManifestHash, null), Ct));

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => lead.PostAsync($"{Gold}/versions", null, Ct)));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.Created), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        await using var db = Host.Db();
        Assert.Equal(1, await db.DatasetVersions.CountAsync(v => v.State == Domain.Datasets.DatasetVersionState.Draft, Ct));
        // The filtered unique index is the last guard: even a second draft with another number is refused.
        Assert.Equal(2601, (await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlRawAsync(
            "INSERT datasets.DatasetVersions (Id, DatasetId, VersionNumber, State, CreatedByUserId, CreatedUtc, UpdatedUtc) " +
            "SELECT NEWID(), DatasetId, 99, 'Draft', CreatedByUserId, CreatedUtc, UpdatedUtc FROM datasets.DatasetVersions WHERE State = 'Draft'", Ct))).Number);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Project "stock" with server "inventory": a tester (author), a QA lead (reviewer and publisher) and the owner.</summary>
    private async Task<(HttpClient Author, HttpClient Lead, HttpClient Owner)> ProjectAsync()
    {
        var project = await Host.ProjectAsync("stock");
        var (owner, _) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        var (author, _) = await Host.CallerWithRoleAsync("Tester", "tester", project);
        var (lead, _) = await Host.CallerWithRoleAsync("QA Lead", "qa-lead", project);
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("inventory", "Inventory"), Ct)).StatusCode);
        return (author, lead, owner);
    }

    private static Task<ScenarioVersionDto> CreateScenarioAsync(HttpClient author, string content) =>
        ReadAsync<ScenarioVersionDto>(author.PostAsJsonAsync(Scenarios, new CreateScenarioRequest(content, null), Ct), HttpStatusCode.Created);

    /// <summary>A scenario version written by the author and approved by the lead; returns its content hash.</summary>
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

    private static Task<DatasetVersionDto> PutEntryAsync(HttpClient client, string scenario, int version) =>
        ReadAsync<DatasetVersionDto>(client.PutAsJsonAsync($"{Gold}/draft/entries/{scenario}", new PutDatasetEntryRequest(version), Ct));

    /// <summary>DOMAIN-MODEL §6, written out: SHA-256 of the RFC 8785 JSON of the entries sorted by key.</summary>
    private static string Manifest(params (string Key, string ContentHash)[] entries)
    {
        var json = "[" + string.Join(",", entries.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => $$"""{"contentHash":"{{e.ContentHash}}","key":"{{e.Key}}"}""")) + "]";
        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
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
