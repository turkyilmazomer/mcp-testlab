using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using McpSentinel.Contracts.Iam;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Scenarios;
using McpSentinel.Infrastructure.Tests;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using static McpSentinel.Api.Tests.ApiTokenTests;

namespace McpSentinel.Api.Tests;

/// <summary>The scenario lifecycle (DOMAIN-MODEL §4–5, ADR-010): draft, review, four-eyes approval bound to the content hash, immutability.</summary>
public sealed class ScenarioTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private const string Path = "/api/v1/projects/stock/scenarios";

    private static string Functional(int quantity = 18, string key = "inventory.stock-read", string server = "inventory") => $$"""
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: {{key}}, title: Stock read, category: functional, type: functional, tags: [stock, smoke] }
        spec:
          server: {{server}}
          steps:
            - id: read
              call: get_stock
              arguments: { sku: AB-1234, warehouse: IST }
              assertions:
                - { id: ok, type: execution-succeeded }
                - { id: quantity, type: result-contains, path: $.structuredContent, expected: { quantity: {{quantity}} }, options: { subset: true } }
          assertions:
            - { id: no-transfer, type: tool-not-called, tool: transfer_stock }
          acceptanceCriteria:
            - { id: ac-read, text: The stock of a known SKU is returned, verifiedBy: [quantity] }
        """;

    private static string Generated(bool confirmed) => $$"""
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: inventory.empty-sku, title: Empty SKU is rejected, category: functional, type: boundary }
        spec:
          server: inventory
          steps:
            - id: call
              call: get_stock
              arguments: { sku: "", warehouse: IST }
              assertions:
                - { id: rejected, type: execution-failed, confirmed: {{(confirmed ? "true" : "false")}} }
                - { id: advisory-note, type: execution-failed, severity: advisory, confirmed: false }
        x-generation: { requestId: 0193f4b9-0000-7000-8000-000000000001, template: scenario-gen@1, generator: deterministic }
        """;

    [Fact]
    public async Task A_scenario_goes_from_draft_through_review_to_four_eyes_approval_bound_to_its_content()
    {
        var (author, reviewer, _) = await ProjectAsync();
        var created = await CreateAsync(author, Functional());
        Assert.Equal((1, "draft", "manual", "functional"), (created.Number, created.State, created.Origin, created.Category));
        Assert.Equal(["smoke", "stock"], created.Tags);
        Assert.Equal([new("get_stock", "step"), new("transfer_stock", "forbidden")], created.ToolRefs);   // step assertions belong to the step's call
        Assert.Equal("Tester", created.CreatedBy.DisplayName);
        await AssertProblemAsync(author.PostAsJsonAsync(Path, new CreateScenarioRequest(Functional(), null), Ct), 409, "scenario-exists");

        // Editing the draft needs its ETag; a stale one is refused (no lost update).
        await AssertProblemAsync(author.PutAsJsonAsync($"{Path}/inventory.stock-read/draft", new UpdateDraftRequest(Functional(19)), Ct), 428, "precondition-required");
        var edited = await EditAsync(author, created.ETag, Functional(19));
        Assert.NotEqual(created.ContentHash, edited.ContentHash);
        await AssertProblemAsync(Send(author, HttpMethod.Put, $"{Path}/inventory.stock-read/draft", created.ETag, new UpdateDraftRequest(Functional(20))), 412, "precondition-failed");

        var submitted = await SubmitAsync(author, edited.ETag);
        Assert.Equal("in-review", submitted.State);
        await AssertProblemAsync(Send(author, HttpMethod.Put, $"{Path}/inventory.stock-read/draft", submitted.ETag, new UpdateDraftRequest(Functional(21))), 409, "no-draft");

        // Four-eyes: the author cannot decide; a decision binds to the content the reviewer read.
        await AssertProblemAsync(author.PostAsJsonAsync($"{Path}/inventory.stock-read/versions/1/approve", new DecideRequest(submitted.ContentHash, null), Ct), 400, "four-eyes");
        await AssertProblemAsync(reviewer.PostAsJsonAsync($"{Path}/inventory.stock-read/versions/1/approve", new DecideRequest(created.ContentHash, null), Ct), 400, "content-changed");
        var approved = await DecideAsync(reviewer, "inventory.stock-read", 1, "approve", submitted.ContentHash);
        Assert.Equal("approved", approved.State);
        Assert.Equal(("approved", "QA Lead", submitted.ContentHash), (approved.Decision!.Decision, approved.Decision.DecidedBy.DisplayName, approved.Decision.ApprovedContentHash));
        Assert.Equal("approved", (await GetAsync(author)).Label);

        // A new revision of the approved version; approving it supersedes version 1.
        var revision = await PostVersionAsync(author, $"{Path}/inventory.stock-read/revisions");
        Assert.Equal((2, "draft", 1), (revision.Number, revision.State, revision.BasedOn));
        Assert.Equal(("approved-newer-draft", 1), ((await GetAsync(author)).Label, (await GetAsync(author)).ApprovedVersion));
        await AssertProblemAsync(author.PostAsync($"{Path}/inventory.stock-read/revisions", null, Ct), 409, "revision-in-progress");   // one draft at a time
        var second = await SubmitAsync(author, (await EditAsync(author, revision.ETag, Functional(22))).ETag);
        await DecideAsync(reviewer, "inventory.stock-read", 2, "approve", second.ContentHash);
        var scenario = await GetAsync(author);
        Assert.Equal(("approved", 2), (scenario.Label, scenario.ApprovedVersion));
        Assert.Equal(["approved", "superseded"], scenario.Versions.Select(v => v.State));

        await using var db = Host.Db();
        Assert.Equal(2, await db.ScenarioApprovals.CountAsync(Ct));
        var actions = await db.AuditEvents.Where(a => a.EntityType == "scenario").OrderBy(a => a.ChainSequence).Select(a => a.Action).ToListAsync(Ct);
        Assert.Equal(["scenario.created", "scenario.draft-updated", "scenario.submitted", "scenario.approved", "scenario.revision-started", "scenario.draft-updated",
            "scenario.submitted", "scenario.approved"], actions);
    }

    [Fact]
    public async Task Requesting_changes_freezes_the_version_and_the_new_draft_keeps_its_authorship()
    {
        var (author, reviewer, _) = await ProjectAsync();
        var (editor, _) = await Host.CallerWithRoleAsync("QA Two", "qa-lead", _project);
        var created = await CreateAsync(author, Functional());
        var draft = await EditAsync(editor, created.ETag, Functional(19));   // a second person edits: also excluded from deciding
        await SubmitAsync(author, draft.ETag);

        var next = await PostVersionAsync(reviewer, $"{Path}/inventory.stock-read/versions/1/reviews", new AddReviewRequest("changes-requested", "Also check the warehouse."));
        Assert.Equal((2, "draft", 1, draft.ContentHash), (next.Number, next.State, next.BasedOn, next.ContentHash));
        Assert.Equal(("Tester", "QA Two", true), (next.CreatedBy.DisplayName, next.LastEditedBy.DisplayName, next.EditedByHuman));   // not the reviewer's
        var frozen = await author.GetFromJsonAsync<ScenarioVersionDto>($"{Path}/inventory.stock-read/versions/1", Ct);
        Assert.Equal("superseded", frozen!.State);
        Assert.Equal(("changes-requested", "Also check the warehouse.", "QA Lead"), (frozen.Reviews[0].Decision, frozen.Reviews[0].Comment, frozen.Reviews[0].Reviewer.DisplayName));
        await AssertProblemAsync(reviewer.PostAsJsonAsync($"{Path}/inventory.stock-read/versions/1/approve", new DecideRequest(draft.ContentHash, null), Ct), 400, "invalid-state");
        // The list tells the author it came back with changes requested, and who wrote and last edited it (My Work).
        var listed = Assert.Single((await author.GetFromJsonAsync<List<ScenarioSummaryDto>>(Path, Ct))!);
        Assert.Equal((true, "Tester", "QA Two", 2), (listed.ChangesRequested, listed.Author!.DisplayName, listed.LastEditedBy!.DisplayName, listed.CurrentVersion));

        // The next round: the reviewer may decide; the author and the earlier editor still may not.
        var resubmitted = await SubmitAsync(author, next.ETag);
        await AssertProblemAsync(author.PostAsJsonAsync($"{Path}/inventory.stock-read/versions/2/reject", new DecideRequest(resubmitted.ContentHash, "no"), Ct), 400, "four-eyes");
        await AssertProblemAsync(editor.PostAsJsonAsync($"{Path}/inventory.stock-read/versions/2/approve", new DecideRequest(resubmitted.ContentHash, null), Ct), 400, "four-eyes");
        await AssertProblemAsync(reviewer.PostAsJsonAsync($"{Path}/inventory.stock-read/versions/2/reject", new DecideRequest(resubmitted.ContentHash, null), Ct), 400, "required");
        Assert.False(Assert.Single((await author.GetFromJsonAsync<List<ScenarioSummaryDto>>(Path, Ct))!).ChangesRequested);   // in review again
        var rejected = await DecideAsync(reviewer, "inventory.stock-read", 2, "reject", resubmitted.ContentHash, "Duplicates inventory.stock-other.");
        Assert.Equal(("rejected", "Duplicates inventory.stock-other."), (rejected.State, rejected.Decision!.Justification));
        Assert.Equal("rejected", (await GetAsync(author)).Label);
        Assert.Equal(3, (await PostVersionAsync(author, $"{Path}/inventory.stock-read/revisions")).Number);   // a rejected version can be revised
    }

    [Fact]
    public async Task The_scenario_wizards_json_document_is_a_valid_scenario()
    {
        // Exactly what the dashboard's wizard sends (dashboard/src/Wizard.test.tsx): JSON content, validated by the engine's loader.
        var (author, _, _) = await ProjectAsync();
        const string Wizard = """
            {"apiVersion":"sentinel/v1","kind":"Scenario",
             "metadata":{"key":"inventory.stok-sorgula-istanbul","title":"Stok sorgula İstanbul","category":"agentic","type":"tool-selection","priority":"medium"},
             "spec":{"server":"inventory","input":{"prompt":"AB-1234 kodlu üründen IST deposunda kaç adet var?"},
              "acceptanceCriteria":[{"id":"ac-1","text":"Uses the SKU the user gave.","verifiedBy":["arg-get_stock-sku"]}],
              "assertions":[
               {"id":"calls-get_stock","type":"tool-called","tool":"get_stock"},
               {"id":"schema-get_stock","type":"arguments-schema-valid","tool":"get_stock"},
               {"id":"arg-get_stock-sku","type":"argument-equals","tool":"get_stock","path":"$.sku","expected":"ab-1234","options":{"ignoreCase":true}},
               {"id":"arg-get_stock-warehouse","type":"argument-equals","tool":"get_stock","path":"$.warehouse","expected":"IST"},
               {"id":"arg-get_stock-minimum","type":"argument-equals","tool":"get_stock","path":"$.minimum","expected":5},
               {"id":"not-adjust_stock","type":"tool-not-called","tool":"adjust_stock"},
               {"id":"answer","type":"final-response-contains","expected":"18","severity":"advisory"}]}}
            """;
        var created = await CreateAsync(author, Wizard, origin: "manual");
        Assert.Equal(("draft", "manual", "agentic"), (created.State, created.Origin, created.Category));
        Assert.Equal(["adjust_stock", "get_stock"], created.ToolRefs.Select(r => r.Tool).Distinct().Order(StringComparer.Ordinal));
        var submitted = await SubmitAsync(author, created.ETag, "inventory.stok-sorgula-istanbul");   // a person wrote it: nothing to confirm
        Assert.Equal("in-review", submitted.State);
    }

    [Fact]
    public async Task Generated_expectations_must_be_confirmed_by_a_person_before_review()
    {
        var (author, _, _) = await ProjectAsync();
        var generated = await CreateAsync(author, Generated(confirmed: false));
        Assert.Equal(("generated", false), (generated.Origin, generated.EditedByHuman));
        Assert.Equal("ai-generated-draft", (await author.GetFromJsonAsync<ScenarioDto>($"{Path}/inventory.empty-sku", Ct))!.Label);

        var refused = await Send(author, HttpMethod.Post, $"{Path}/inventory.empty-sku/draft/submit", generated.ETag, null);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var problem = await refused.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Assertion 'rejected' is blocking but not confirmed", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("advisory-note", problem, StringComparison.Ordinal);   // advisory expectations do not block

        var confirmed = await EditAsync(author, generated.ETag, Generated(confirmed: true), key: "inventory.empty-sku");
        Assert.Equal(("generated", true), (confirmed.Origin, confirmed.EditedByHuman));
        Assert.Equal("draft", (await author.GetFromJsonAsync<ScenarioDto>($"{Path}/inventory.empty-sku", Ct))!.Label);
        Assert.Equal("in-review", (await SubmitAsync(author, confirmed.ETag, "inventory.empty-sku")).State);
    }

    [Fact]
    public async Task Approval_is_a_signed_in_persons_decision_and_never_an_api_tokens()
    {
        var (author, reviewer, _) = await ProjectAsync();
        var submitted = await SubmitAsync(author, (await CreateAsync(author, Functional())).ETag);
        var token = await (await reviewer.PostAsJsonAsync("/api/v1/me/tokens", new CreateTokenRequest("ci", ["scenarios.read", "scenarios.approve"], 1), Ct))
            .Content.ReadFromJsonAsync<CreatedToken>(Ct);
        await AssertProblemAsync(Host.WithBearer(token!.Token).PostAsJsonAsync($"{Path}/inventory.stock-read/versions/1/approve", new DecideRequest(submitted.ContentHash, null), Ct),
            403, "interactive-sign-in-required");
    }

    [Fact]
    public async Task Invalid_content_and_identity_changes_are_refused()
    {
        var (author, _, owner) = await ProjectAsync();
        await AssertProblemAsync(author.PostAsJsonAsync(Path, new CreateScenarioRequest(Functional(server: "billing"), null), Ct), 400, "server-not-found");
        await AssertProblemAsync(author.PostAsJsonAsync(Path, new CreateScenarioRequest("kind: Project", null), Ct), 400, "invalid-scenario");
        await AssertProblemAsync(author.PostAsJsonAsync(Path, new CreateScenarioRequest(Functional().Replace("title: Stock read,", "title: Stock read, colour: red,", StringComparison.Ordinal), null), Ct),
            400, "invalid-scenario");
        await AssertProblemAsync(author.PostAsJsonAsync(Path, new CreateScenarioRequest(Functional(), "generated"), Ct), 400, "invalid-origin");   // origin is not claimed

        var draft = await CreateAsync(author, Functional());
        await AssertProblemAsync(Send(author, HttpMethod.Put, $"{Path}/inventory.stock-read/draft", draft.ETag, new UpdateDraftRequest(Functional(key: "inventory.renamed"))),
            400, "key-mismatch");
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("billing", "Billing"), Ct);
        await AssertProblemAsync(Send(author, HttpMethod.Put, $"{Path}/inventory.stock-read/draft", draft.ETag, new UpdateDraftRequest(Functional(server: "billing"))),
            400, "server-changed");

        // A platform block in a document is ignored: it can never claim an approval (SCENARIO-FORMAT §13). Its shape is
        // still checked: a malformed block is an invalid document.
        var zero = "sha256:" + new string('0', 64);
        var claimed = Functional(key: "inventory.claims") + $"\nplatform: {{ scenarioId: {Guid.NewGuid()}, version: 3, state: approved, contentHash: {zero}, " +
                      $"approval: {{ approvedBy: {{ userId: {Guid.NewGuid()} }}, approvedAt: \"2027-01-10T14:03:00Z\", approvedContentHash: {zero} }} }}\n";
        var imported = await CreateAsync(author, claimed, origin: "imported");
        Assert.Equal(("draft", "imported", 1), (imported.State, imported.Origin, imported.Number));
        Assert.False(imported.Content.ContainsKey("platform"));
        await AssertProblemAsync(author.PostAsJsonAsync(Path, new CreateScenarioRequest(Functional(key: "inventory.claims2") + "\nplatform: { state: approved }\n", null), Ct),
            400, "invalid-scenario");
    }

    [Fact]
    public async Task A_deprecated_scenario_gets_no_new_versions_and_lists_filter_by_state_tag_and_tool()
    {
        var (author, reviewer, owner) = await ProjectAsync();
        var a = await SubmitAsync(author, (await CreateAsync(author, Functional())).ETag);
        await DecideAsync(reviewer, "inventory.stock-read", 1, "approve", a.ContentHash);
        await CreateAsync(author, Generated(confirmed: false));

        List<ScenarioSummaryDto> List(string query) => author.GetFromJsonAsync<List<ScenarioSummaryDto>>(Path + query, Ct).Result!;
        Assert.Equal(["inventory.empty-sku", "inventory.stock-read"], List("").Select(s => s.Key));
        Assert.Equal(["inventory.stock-read"], List("?tag=smoke").Select(s => s.Key));
        Assert.Equal(["inventory.stock-read"], List("?tool=transfer_stock").Select(s => s.Key));
        Assert.Equal(["inventory.empty-sku", "inventory.stock-read"], List("?tool=get_stock").Select(s => s.Key));
        Assert.Equal(["inventory.empty-sku"], List("?state=draft").Select(s => s.Key));
        Assert.Equal(("approved", 1, "ai-generated-draft"), (List("")[1].Label, List("")[1].ApprovedVersion ?? 0, List("")[0].Label));

        var deprecated = await (await owner.PostAsJsonAsync($"{Path}/inventory.stock-read/deprecate", new DeprecateScenarioRequest("Replaced by inventory.stock-v2."), Ct))
            .Content.ReadFromJsonAsync<ScenarioDto>(Ct);
        Assert.Equal(("deprecated", "deprecated", "Replaced by inventory.stock-v2."), (deprecated!.Status, deprecated.Label, deprecated.DeprecationReason));
        await AssertProblemAsync(author.PostAsync($"{Path}/inventory.stock-read/revisions", null, Ct), 400, "scenario-deprecated");
        Assert.Equal("approved", (await author.GetFromJsonAsync<ScenarioVersionDto>($"{Path}/inventory.stock-read/versions/1", Ct))!.State);   // still readable
    }

    [Fact]
    public async Task Two_simultaneous_revisions_create_one_draft()
    {
        var (author, reviewer, _) = await ProjectAsync();
        var a = await SubmitAsync(author, (await CreateAsync(author, Functional())).ETag);
        await DecideAsync(reviewer, "inventory.stock-read", 1, "approve", a.ContentHash);
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => author.PostAsync($"{Path}/inventory.stock-read/revisions", null, Ct)));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.Created), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        await using var db = Host.Db();
        Assert.Equal(1, await db.ScenarioVersions.CountAsync(v => v.State == ScenarioVersionState.Draft, Ct));
    }

    [Fact]
    public async Task The_database_refuses_to_change_or_delete_decided_content()
    {
        var (author, reviewer, _) = await ProjectAsync();
        var a = await SubmitAsync(author, (await CreateAsync(author, Functional())).ETag);
        await DecideAsync(reviewer, "inventory.stock-read", 1, "approve", a.ContentHash);

        await using var db = Host.Db();
        var forged = """{"$v":1}""";
        var hash = new byte[32];
        var error = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlAsync(
            $"UPDATE scenarios.ScenarioVersions SET Content = {forged}, ContentHash = {hash} WHERE State = 'Approved'", Ct));
        Assert.Equal(51000, error.Number);
        // Without its dependent rows (so no foreign key stops it first), deleting the approved version is still refused.
        Assert.Equal(51000, (await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlRawAsync(
            "BEGIN TRAN; DELETE scenarios.ScenarioVersionTags; DELETE scenarios.ScenarioVersionToolRefs; DELETE scenarios.ScenarioApprovals; " +
            "DELETE scenarios.ScenarioVersions WHERE State = 'Approved'; COMMIT;", Ct))).Number);
        Assert.Equal(1, await db.Database.ExecuteSqlRawAsync("UPDATE scenarios.ScenarioVersions SET State = 'Superseded' WHERE State = 'Approved'", Ct));   // a state change is fine
    }

    // ------------------------------------------------------------------ helpers

    private Domain.Workspace.Project? _project;

    /// <summary>Project "stock" with server "inventory": a tester (author), a QA lead (reviewer) and the owner.</summary>
    private async Task<(HttpClient Author, HttpClient Reviewer, HttpClient Owner)> ProjectAsync()
    {
        var project = _project = await Host.ProjectAsync("stock");
        var (owner, _) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        var (author, _) = await Host.CallerWithRoleAsync("Tester", "tester", project);
        var (reviewer, _) = await Host.CallerWithRoleAsync("QA Lead", "qa-lead", project);
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("inventory", "Inventory"), Ct)).StatusCode);
        return (author, reviewer, owner);
    }

    private static async Task<ScenarioVersionDto> CreateAsync(HttpClient client, string content, string? origin = null)
    {
        var response = await client.PostAsJsonAsync(Path, new CreateScenarioRequest(content, origin), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var version = (await response.Content.ReadFromJsonAsync<ScenarioVersionDto>(Ct))!;
        Assert.Equal(version.ETag, response.Headers.ETag!.ToString());
        return version;
    }

    private static Task<ScenarioVersionDto> EditAsync(HttpClient client, string etag, string content, string key = "inventory.stock-read") =>
        ReadAsync(Send(client, HttpMethod.Put, $"{Path}/{key}/draft", etag, new UpdateDraftRequest(content)));

    private static Task<ScenarioVersionDto> SubmitAsync(HttpClient client, string etag, string key = "inventory.stock-read") =>
        ReadAsync(Send(client, HttpMethod.Post, $"{Path}/{key}/draft/submit", etag, null));

    private static Task<ScenarioVersionDto> DecideAsync(HttpClient client, string key, int number, string decision, string hash, string? justification = null) =>
        ReadAsync(client.PostAsJsonAsync($"{Path}/{key}/versions/{number}/{decision}", new DecideRequest(hash, justification), Ct));

    private static Task<ScenarioVersionDto> PostVersionAsync(HttpClient client, string path, object? body = null) =>
        ReadAsync(body is null ? client.PostAsync(path, null, Ct) : client.PostAsJsonAsync(path, body, Ct));

    private static async Task<ScenarioDto> GetAsync(HttpClient client) => (await client.GetFromJsonAsync<ScenarioDto>($"{Path}/inventory.stock-read", Ct))!;

    private static async Task<ScenarioVersionDto> ReadAsync(Task<HttpResponseMessage> call)
    {
        var response = await call;
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<ScenarioVersionDto>(Ct))!;
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string path, string etag, object? body)
    {
        var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(etag));
        return client.SendAsync(request, Ct);
    }
}
