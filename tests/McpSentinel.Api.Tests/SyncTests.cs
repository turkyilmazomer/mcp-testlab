using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using McpSentinel.Contracts.Datasets;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Infrastructure.Tests;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Datasets;
using McpSentinel.Scenarios.Sync;
using Microsoft.EntityFrameworkCore;
using static McpSentinel.Api.Tests.ApiTokenTests;

namespace McpSentinel.Api.Tests;

/// <summary>YAML ↔ platform synchronization (USER-WORKFLOWS §5, ADR-010) and dataset pulls (SCENARIO-FORMAT §12).</summary>
public sealed class SyncTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private const string Scenarios = "/api/v1/projects/stock/scenarios";
    private const string Sync = "/api/v1/projects/stock/sync";

    private static string Scenario(string key, int quantity = 18, string server = "inventory") => $$"""
        # Written by hand: this comment stays in the file through push.
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: {{key}}, title: Stock read {{quantity}}, category: functional, type: functional }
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
    public async Task Push_creates_links_updates_and_revises_and_every_exported_file_round_trips()
    {
        var (author, lead, _) = await ProjectAsync();
        Assert.Empty(await IndexAsync(author));

        // A new file becomes v1, a draft imported by the author; the CLI writes the returned block into the file.
        var created = await PushAsync(author, Scenario("inventory.a"));
        Assert.Equal(("created", 1, "draft", "imported", (int?)null), (created.Outcome, created.Platform.Version, created.Platform.State, created.Platform.Origin, created.Platform.BasedOnVersion));
        var file = WithBlock(Scenario("inventory.a"), created.Platform);
        Assert.Contains("# Written by hand", file, StringComparison.Ordinal);
        var index = Assert.Single(await IndexAsync(author));
        Assert.Equal(("inventory.a", "inventory", "active", 1, "draft", created.Platform.ContentHash, (SyncVersionRefDto?)null),
            (index.Key, index.Server, index.Status, index.Current.Number, index.Current.State, index.Current.ContentHash, index.Approved));

        // The export is deterministic YAML that loads back to the stored hash; pushing it back changes nothing.
        var export = await ExportAsync(author, "inventory.a", 1);
        Assert.Equal(created.Platform, export.Platform);
        Assert.Equal(created.Platform.ContentHash, DocumentLoader.LoadScenario(export.Yaml, "export").Value!.ContentHash);
        Assert.Equal(export.Yaml, (await ExportAsync(author, "inventory.a", 1)).Yaml);
        Assert.Equal(("unchanged", 1), await OutcomeAsync(author, export.Yaml));
        Assert.Equal(("unchanged", 1), await OutcomeAsync(author, file));
        // The same content without a block (e.g. the original file elsewhere) is linked, not duplicated.
        Assert.Equal(("linked", 1), await OutcomeAsync(author, Scenario("inventory.a")));

        // Edited from the current draft: the draft is updated in place.
        var updated = await PushAsync(author, WithBlock(Scenario("inventory.a", 20), created.Platform));
        Assert.Equal(("updated", 1, "draft"), (updated.Outcome, updated.Platform.Version, updated.Platform.State));
        Assert.NotEqual(created.Platform.ContentHash, updated.Platform.ContentHash);
        file = WithBlock(Scenario("inventory.a", 20), updated.Platform);

        // Approved meanwhile: the unchanged file is still unchanged, and its block now says approved.
        var draft = await ReadAsync<ScenarioVersionDto>(author.GetAsync($"{Scenarios}/inventory.a/versions/1", Ct));
        var submitted = await ReadAsync<ScenarioVersionDto>(Send(author, HttpMethod.Post, $"{Scenarios}/inventory.a/draft/submit", draft.ETag, null));
        await ReadAsync<ScenarioVersionDto>(lead.PostAsJsonAsync($"{Scenarios}/inventory.a/versions/1/approve", new DecideRequest(submitted.ContentHash, null), Ct));
        var refreshed = await PushAsync(author, file);
        Assert.Equal(("unchanged", "approved"), (refreshed.Outcome, refreshed.Platform.State));
        var approval = refreshed.Platform.Approval!;
        Assert.Equal(("QA Lead", updated.Platform.ContentHash), (approval.ApprovedBy.DisplayName, approval.ApprovedContentHash));

        // The approved export carries the approval; the file's state says read-only.
        var approvedFile = await ExportAsync(author, "inventory.a", 1);
        Assert.Equal(refreshed.Platform, approvedFile.Platform);
        Assert.Contains("Read-only", approvedFile.Yaml, StringComparison.Ordinal);
        Assert.Equal(approvedFile.ContentHash, DocumentLoader.LoadScenario(approvedFile.Yaml, "x").Value!.ContentHash);

        // Edited from the approved version: a new draft based on it; the approval stays with v1.
        var revised = await PushAsync(author, WithBlock(Scenario("inventory.a", 25), refreshed.Platform));
        Assert.Equal(DocumentLoader.LoadScenario(Scenario("inventory.a", 25), "local").Value!.ContentHash, revised.Platform.ContentHash);
        Assert.Equal(("revised", 2, "draft", (int?)1, (PlatformApprovalDto?)null),
            (revised.Outcome, revised.Platform.Version, revised.Platform.State, revised.Platform.BasedOnVersion, revised.Platform.Approval));
        index = Assert.Single(await IndexAsync(author));
        Assert.Equal((2, "draft", 1, "approved"), (index.Current.Number, index.Current.State, index.Approved!.Number, index.Approved.State));
        var scenario = (await author.GetFromJsonAsync<ScenarioDto>($"{Scenarios}/inventory.a", Ct))!;
        Assert.Equal(("approved-newer-draft", 1), (scenario.Label, scenario.ApprovedVersion));

        // A generated document keeps its origin; the audit trail says the changes came through sync.
        var generated = await PushAsync(author, Scenario("inventory.gen").Replace("spec:", "x-generation: { generator: deterministic }\nspec:", StringComparison.Ordinal));
        Assert.Equal("generated", generated.Platform.Origin);
        await using var db = Host.Db();
        var via = db.AuditEvents.Where(e => e.EntityId == "inventory.a").AsEnumerable().Select(e => (e.Action, Sync: e.Changes != null && e.Changes.Contains("\"via\":\"sync\"", StringComparison.Ordinal))).ToList();
        Assert.Contains(("scenario.created", true), via);
        Assert.Contains(("scenario.draft-updated", true), via);
        Assert.Contains(("scenario.revision-started", true), via);
    }

    [Fact]
    public async Task Conflicts_states_and_false_claims_are_refused_and_change_nothing()
    {
        var (author, lead, owner) = await ProjectAsync();
        var created = await PushAsync(author, Scenario("inventory.a"));
        var mine = WithBlock(Scenario("inventory.a", 21), created.Platform);

        // Someone else edited the draft on the platform: my edit of the old draft is a conflict, not a lost update.
        var draft = await ReadAsync<ScenarioVersionDto>(lead.GetAsync($"{Scenarios}/inventory.a/versions/1", Ct));
        var theirs = await ReadAsync<ScenarioVersionDto>(Send(lead, HttpMethod.Put, $"{Scenarios}/inventory.a/draft", draft.ETag, new UpdateDraftRequest(Scenario("inventory.a", 30))));
        await AssertProblemAsync(Push(author, mine), 409, "sync-conflict");
        // A file without a block for an existing key with other content is a conflict too.
        await AssertProblemAsync(Push(author, Scenario("inventory.a", 22)), 409, "sync-conflict");

        // An edited base hash never matches the platform's current hash, so it is only ever a conflict.
        var zero = "sha256:" + new string('0', 64);
        await AssertProblemAsync(Push(author, WithBlock(Scenario("inventory.a", 21), created.Platform with { ContentHash = zero })), 409, "sync-conflict");
        // Unchanged from a base that moved on: nothing changes and the file's block is returned as it is (pull updates it).
        var stale = await PushAsync(author, WithBlock(Scenario("inventory.a"), created.Platform));
        Assert.Equal(("unchanged", created.Platform), (stale.Outcome, stale.Platform));

        // Claims the records do not support: an approval that never happened, another scenario, an unknown version.
        var current = (await ExportAsync(author, "inventory.a", 1)).Platform;
        var forged = current with { Approval = new PlatformApprovalDto(new PlatformUserDto(Guid.NewGuid(), "Me"), DateTime.UtcNow, current.ContentHash) };
        await AssertProblemAsync(Push(author, WithBlock(Scenario("inventory.a", 30), forged)), 400, "platform-block-mismatch");
        await AssertProblemAsync(Push(author, WithBlock(Scenario("inventory.a", 31), current with { State = "approved" })), 400, "platform-block-mismatch");
        await AssertProblemAsync(Push(author, WithBlock(Scenario("inventory.a", 31), current with { ScenarioId = Guid.NewGuid() })), 400, "platform-block-mismatch");
        await AssertProblemAsync(Push(author, WithBlock(Scenario("inventory.a", 31), current with { Version = 9 })), 400, "platform-block-mismatch");
        await AssertProblemAsync(Push(author, WithBlock(Scenario("inventory.new"), current)), 400, "platform-block-mismatch");

        // The scenario's server never changes through a push.
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("billing", "Billing"), Ct)).StatusCode);
        await AssertProblemAsync(Push(author, WithBlock(Scenario("inventory.a", 31, server: "billing"), current)), 400, "server-changed");

        // In review: nothing changes until it is decided.
        var submitted = await ReadAsync<ScenarioVersionDto>(Send(author, HttpMethod.Post, $"{Scenarios}/inventory.a/draft/submit", theirs.ETag, null));
        var inReview = (await ExportAsync(author, "inventory.a", 1)).Platform;
        await AssertProblemAsync(Push(author, WithBlock(Scenario("inventory.a", 32), inReview)), 409, "version-in-review");

        // Deprecated: no new versions. (The lead edited this version, so four-eyes lets the owner decide.)
        await ReadAsync<ScenarioVersionDto>(owner.PostAsJsonAsync($"{Scenarios}/inventory.a/versions/1/approve", new DecideRequest(submitted.ContentHash, null), Ct));
        var approved = (await ExportAsync(author, "inventory.a", 1)).Platform;
        // An approval the records do hold, but claimed by someone else or for other content, is refused too.
        await AssertProblemAsync(Push(author, WithBlock(Scenario("inventory.a", 30),
            approved with { Approval = approved.Approval! with { ApprovedBy = new PlatformUserDto(Guid.NewGuid(), "QA Lead") } })), 400, "platform-block-mismatch");
        await AssertProblemAsync(Push(author, WithBlock(Scenario("inventory.a", 30), approved with { Approval = approved.Approval! with { ApprovedContentHash = zero } })),
            400, "platform-block-mismatch");
        Assert.Equal("unchanged", (await PushAsync(author, WithBlock(Scenario("inventory.a", 30), approved))).Outcome);
        await ReadAsync<ScenarioDto>(lead.PostAsJsonAsync($"{Scenarios}/inventory.a/deprecate", new DeprecateScenarioRequest("Replaced"), Ct));
        await AssertProblemAsync(Push(author, WithBlock(Scenario("inventory.a", 33), approved)), 400, "scenario-deprecated");

        var after = (await author.GetFromJsonAsync<ScenarioDto>($"{Scenarios}/inventory.a", Ct))!;
        Assert.Equal([(1, "approved", theirs.ContentHash)], after.Versions.Select(v => (v.Number, v.State, v.ContentHash)));
        Assert.Equal(["inventory.a"], (await IndexAsync(author)).Select(i => i.Key));

        // Content changed outside the API is never exported as if it were the stored version.
        var other = await PushAsync(author, Scenario("inventory.b"));
        await using (var db = Host.Db())
            await db.Database.ExecuteSqlRawAsync("UPDATE scenarios.ScenarioVersions SET Content = REPLACE(Content, '\"quantity\":18', '\"quantity\":99') WHERE State = 'Draft'", Ct);
        await AssertProblemAsync(author.GetAsync($"{Sync}/scenarios/inventory.b/versions/{other.Platform.Version}", Ct), 409, "content-hash-mismatch");
    }

    [Fact]
    public async Task Concurrent_pushes_from_the_same_base_apply_once_and_the_other_conflicts()
    {
        var (author, lead, _) = await ProjectAsync();
        var created = await PushAsync(author, Scenario("inventory.a"));

        // Two edits of the same draft: one updates it, the other is told to merge.
        var drafts = await Task.WhenAll(Enumerable.Range(0, 2).Select(i => Push(author, WithBlock(Scenario("inventory.a", 40 + i), created.Platform))));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], drafts.Select(r => r.StatusCode).Order());
        foreach (var r in drafts.Where(r => r.StatusCode == HttpStatusCode.Conflict))
            Assert.Contains("urn:mcp-sentinel:problem:sync-conflict", await r.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        // Two edits of the same approved version: one new draft, never two.
        var current = (await ExportAsync(author, "inventory.a", 1)).Platform;
        var v1 = await ReadAsync<ScenarioVersionDto>(author.GetAsync($"{Scenarios}/inventory.a/versions/1", Ct));
        var submitted = await ReadAsync<ScenarioVersionDto>(Send(author, HttpMethod.Post, $"{Scenarios}/inventory.a/draft/submit", v1.ETag, null));
        await ReadAsync<ScenarioVersionDto>(lead.PostAsJsonAsync($"{Scenarios}/inventory.a/versions/1/approve", new DecideRequest(submitted.ContentHash, null), Ct));
        var approved = (await ExportAsync(author, "inventory.a", 1)).Platform;
        Assert.Equal(current.ContentHash, approved.ContentHash);
        var revisions = await Task.WhenAll(Enumerable.Range(0, 2).Select(i => Push(author, WithBlock(Scenario("inventory.a", 50 + i), approved))));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], revisions.Select(r => r.StatusCode).Order());
        var scenario = (await author.GetFromJsonAsync<ScenarioDto>($"{Scenarios}/inventory.a", Ct))!;
        Assert.Equal([2, 1], scenario.Versions.Select(v => v.Number));
    }

    [Fact]
    public async Task A_dataset_export_is_the_published_version_and_verifies_independently()
    {
        var (author, lead, _) = await ProjectAsync();
        var hashes = new Dictionary<string, string>();
        foreach (var key in new[] { "inventory.b", "inventory.a" })
        {
            var draft = await ReadAsync<ScenarioVersionDto>(author.PostAsJsonAsync(Scenarios, new CreateScenarioRequest(Scenario(key), null), Ct), HttpStatusCode.Created);
            var submitted = await ReadAsync<ScenarioVersionDto>(Send(author, HttpMethod.Post, $"{Scenarios}/{key}/draft/submit", draft.ETag, null));
            await ReadAsync<ScenarioVersionDto>(lead.PostAsJsonAsync($"{Scenarios}/{key}/versions/1/approve", new DecideRequest(submitted.ContentHash, null), Ct));
            hashes[key] = submitted.ContentHash;
        }

        const string Gold = "/api/v1/projects/stock/datasets/gold";
        await ReadAsync<DatasetDto>(lead.PostAsJsonAsync("/api/v1/projects/stock/datasets", new CreateDatasetRequest("gold", "Gold", "inventory", null), Ct), HttpStatusCode.Created);
        await AssertProblemAsync(author.GetAsync($"{Sync}/datasets/gold", Ct), 409, "no-published-version");
        await AssertProblemAsync(author.GetAsync($"{Sync}/datasets/gold?version=1", Ct), 409, "dataset-version-not-published");
        foreach (var key in hashes.Keys) await ReadAsync<DatasetVersionDto>(lead.PutAsJsonAsync($"{Gold}/draft/entries/{key}", new PutDatasetEntryRequest(1), Ct));
        var reviewed = await ReadAsync<DatasetVersionDto>(lead.GetAsync($"{Gold}/versions/1", Ct));
        await ReadAsync<DatasetVersionDto>(lead.PostAsJsonAsync($"{Gold}/draft/publish", new PublishDatasetVersionRequest(reviewed.ManifestHash, "q1"), Ct));

        var export = await ReadAsync<DatasetExportDto>(author.GetAsync($"{Sync}/datasets/gold", Ct));
        var canonical = "[" + string.Join(",", hashes.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => $$"""{"contentHash":"{{h.Value}}","key":"{{h.Key}}"}""")) + "]";
        Assert.Equal(("gold", 1, "q1", "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))),
            (export.Dataset, export.Version, export.Label, export.ManifestHash));
        Assert.Equal(["scenarios/inventory.a.v1.yaml", "scenarios/inventory.b.v1.yaml"], export.Files.Select(f => f.Path));
        Assert.All(export.Files, f => Assert.Equal(("approved", "QA Lead"), (f.File.Platform.State, f.File.Platform.Approval!.ApprovedBy.DisplayName)));
        Assert.Equal(export.Manifest, (await ReadAsync<DatasetExportDto>(author.GetAsync($"{Sync}/datasets/gold?version=q1", Ct))).Manifest);
        Assert.Equal(export.Manifest, (await ReadAsync<DatasetExportDto>(author.GetAsync($"{Sync}/datasets/gold?version=1", Ct))).Manifest);

        // Written as the CLI writes it, the lock file verifies with the engine's own checks.
        var dir = Directory.CreateTempSubdirectory("sentinel-sync-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "scenarios"));
            File.WriteAllText(Path.Combine(dir, DatasetManifests.FileName), export.Manifest);
            foreach (var f in export.Files) File.WriteAllText(Path.Combine(dir, f.Path), f.File.Yaml);
            var manifest = DocumentLoader.LoadDatasetManifestFile(Path.Combine(dir, DatasetManifests.FileName));
            Assert.True(manifest.Succeeded, string.Join("\n", manifest.Issues));
            var (scenarios, issues) = DatasetManifests.Verify(manifest.Value!);
            Assert.Empty(issues);
            Assert.Equal(hashes.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => h.Value), scenarios.Select(s => s.ContentHash));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        // Retired versions are not pulled for new work; unknown ones are not found.
        await ReadAsync<DatasetVersionDto>(lead.PostAsJsonAsync($"{Gold}/versions/1/retire", new RetireDatasetVersionRequest("Superseded by q2"), Ct));
        await AssertProblemAsync(author.GetAsync($"{Sync}/datasets/gold?version=q1", Ct), 409, "dataset-version-retired");
        await AssertProblemAsync(author.GetAsync($"{Sync}/datasets/gold?version=q9", Ct), 404, "dataset-version-not-found");
        await AssertProblemAsync(author.GetAsync($"{Sync}/datasets/none", Ct), 404, "dataset-not-found");
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Project "stock" with server "inventory": a tester (author), a QA lead and the owner.</summary>
    private async Task<(HttpClient Author, HttpClient Lead, HttpClient Owner)> ProjectAsync()
    {
        var project = await Host.ProjectAsync("stock");
        var (owner, _) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        var (author, _) = await Host.CallerWithRoleAsync("Tester", "tester", project);
        var (lead, _) = await Host.CallerWithRoleAsync("QA Lead", "qa-lead", project);
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("inventory", "Inventory"), Ct)).StatusCode);
        return (author, lead, owner);
    }

    /// <summary>The file as the CLI leaves it after a push: the person's text with the returned platform block.</summary>
    private static string WithBlock(string text, PlatformBlockDto b) =>
        ScenarioFiles.ReplacePlatformBlock(text, new PlatformBlock(b.ScenarioId, b.Version, b.State, b.BasedOnVersion, b.ContentHash, b.Origin,
            b.Approval is { } a ? new PlatformApproval(new PlatformUser(a.ApprovedBy.UserId, a.ApprovedBy.DisplayName), a.ApprovedAt, a.ApprovedContentHash) : null))
        ?? throw new InvalidOperationException("The block could not be written.");

    private static Task<HttpResponseMessage> Push(HttpClient client, string content) => client.PostAsJsonAsync($"{Sync}/push", new SyncPushRequest(content), Ct);

    private static Task<SyncPushResultDto> PushAsync(HttpClient client, string content) => ReadAsync<SyncPushResultDto>(Push(client, content));

    private static async Task<(string, int)> OutcomeAsync(HttpClient client, string content) => await PushAsync(client, content) is var r ? (r.Outcome, r.Platform.Version) : default;

    private static async Task<List<SyncScenarioDto>> IndexAsync(HttpClient client) => (await client.GetFromJsonAsync<List<SyncScenarioDto>>($"{Sync}/scenarios", Ct))!;

    private static Task<ScenarioFileDto> ExportAsync(HttpClient client, string key, int version) =>
        ReadAsync<ScenarioFileDto>(client.GetAsync($"{Sync}/scenarios/{key}/versions/{version}", Ct));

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
