using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using McpSentinel.Application.Dispatch;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Models;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Contracts.Secrets;
using McpSentinel.Contracts.Workers;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Execution;
using McpSentinel.Infrastructure.Tests;
using McpSentinel.Orchestration;
using McpSentinel.Scenarios;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static McpSentinel.Api.Tests.ApiTokenTests;

namespace McpSentinel.Api.Tests;

/// <summary>
/// Central scenario generation (M5.5) through the worker protocol, the worker played by the test: what a generation job
/// gets (and does not get), and that the platform keeps only drafts that pass its own checks.
/// </summary>
public sealed class GenerationTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private const string Generations = "/api/v1/projects/stock/generation-requests";
    private SqlServerFixture Sql { get; } = sql;

    private static readonly JsonObject GetStock = JsonNode.Parse("""
        { "name": "get_stock", "description": "Stock of a SKU in a warehouse.", "annotations": { "readOnlyHint": true },
          "inputSchema": { "type": "object", "required": ["sku", "warehouse"],
            "properties": { "sku": { "type": "string", "pattern": "^[A-Z]{2}-[0-9]{4}$" }, "warehouse": { "type": "string", "enum": ["IST", "ANK"] } } } }
        """)!.AsObject();

    private static readonly JsonObject Add = JsonNode.Parse("""
        { "name": "add", "description": "Adds two numbers.", "annotations": { "readOnlyHint": true },
          "inputSchema": { "type": "object", "required": ["a", "b"], "properties": { "a": { "type": "integer", "minimum": 0, "maximum": 100 }, "b": { "type": "integer" } } } }
        """)!.AsObject();

    private const string Existing = """
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: inventory.read, title: Read stock, category: functional, type: functional }
        spec:
          server: inventory
          steps:
            - id: read
              call: get_stock
              arguments: { sku: AB-1234, warehouse: IST }
              assertions: [{ id: ok, type: execution-succeeded }]
        """;

    [Fact]
    public async Task A_generation_works_from_the_latest_catalog_without_server_credentials_and_keeps_only_drafts_that_pass_the_platforms_checks()
    {
        await using var host = await HostAsync();
        var (owner, tester) = await SetUpAsync(host);
        var request = new CreateGenerationRequest("inventory", "test", null, ["tool-selection", "boundary", "error-handling"], 2, "qwen",
            "Warehouse staff ask how many units are in stock.", false, "tr");

        // No catalog yet: generation works only from a discovered catalog, never by contacting the server itself.
        await AssertProblemAsync(tester.PostAsJsonAsync(Generations, request, Ct), 409, "no-catalog");
        await DiscoverAsync(host, owner, [GetStock, Add]);
        await AssertProblemAsync(tester.PostAsJsonAsync(Generations, request with { Tools = ["delete_everything"] }, Ct), 400, "unknown-tool");
        await AssertProblemAsync(tester.PostAsJsonAsync(Generations, request with { Types = ["chit-chat"] }, Ct), 400, "invalid-type");
        await AssertProblemAsync(tester.PostAsJsonAsync(Generations, request with { Count = 0 }, Ct), 400, "invalid-count");
        await AssertProblemAsync(tester.PostAsJsonAsync(Generations, request with { Language = "de" }, Ct), 400, "invalid-language");
        await AssertProblemAsync(tester.PostAsJsonAsync(Generations, request with { Model = "missing" }, Ct), 404, "model-configuration-not-found");
        // The requirement text and the tools go to the model: one not cleared for the environment's data is refused (SECURITY §7).
        await AssertProblemAsync(tester.PostAsJsonAsync(Generations, request with { Model = "cloud" }, Ct), 400, "classification-not-permitted");
        Assert.Equal(HttpStatusCode.Created, (await tester.PostAsJsonAsync("/api/v1/projects/stock/scenarios", new CreateScenarioRequest(Existing, null), Ct)).StatusCode);
        // A person's classification (not the server's own hint) says which tools may be called with test inputs; a
        // deprecated scenario keeps its key.
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test/tool-policies/get_stock",
            new Contracts.Workspace.PutToolPolicyRequest("read-only", "allow", true), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await tester.PostAsJsonAsync("/api/v1/projects/stock/scenarios",
            new CreateScenarioRequest(Existing.Replace("inventory.read", "inventory.retired", StringComparison.Ordinal), null), Ct)).StatusCode);
        Assert.True((await owner.PostAsJsonAsync("/api/v1/projects/stock/scenarios/inventory.retired/deprecate", new DeprecateScenarioRequest("Replaced."), Ct)).IsSuccessStatusCode);

        var created = await ReadAsync<GenerationRequestDto>(tester.PostAsJsonAsync(Generations, request, Ct), HttpStatusCode.Created);
        var catalogHash = Evaluation.Traces.ToolDefinition.CatalogHash([GetStock, Add]);   // computed independently of the platform
        Assert.Equal(("pending", "qwen.v1", catalogHash, "Tester"), (created.Status, created.Model, created.CatalogHash, created.RequestedBy.DisplayName));
        Assert.StartsWith("sha256:", created.RequirementsHash, StringComparison.Ordinal);

        // The job's package: the snapshot's tools, the server's scenarios, the model — and none of the server's credentials.
        var (package, worker) = await ClaimGenerationAsync(host);
        var input = package.Generation!;
        Assert.Equal(("scenario-generation", "inventory", created.Id), (package.Type, package.Server, input.RequestId));
        Assert.Equal(["add", "get_stock"], input.Catalog.Select(t => t["name"]!.GetValue<string>()));
        Assert.Equal(["inventory.read"], input.Existing.Select(s => s["metadata"]!["key"]!.GetValue<string>()));
        Assert.Equal(["get_stock"], input.ReadOnlyTools);
        Assert.Equal(["inventory.retired"], input.ReservedKeys);
        Assert.Equal("qwen.v1", input.ModelKey);
        Assert.Equal("tr", input.Language);   // the language the person works in reaches the worker
        Assert.Empty(package.SecretNames);
        Assert.Equal("block", package.ToolPolicies.DefaultAction);
        var released = await worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/secrets", new LeaseRequest(package.LeaseToken), Ct);
        Assert.Empty((await released.Content.ReadFromJsonAsync<SecretValues>(Ct))!.Values);

        // The worker runs the engine's generator (deterministic drafts here) — then the test adds drafts the platform must refuse.
        var project = DocumentLoader.LoadProject(package.Project.ToJsonString(), "package");
        Assert.True(project.Succeeded, string.Join("\n", project.Issues));
        var generated = await new ScenarioGenerator(new NoSecrets()).GenerateAsync(new GenerateRequest
        {
            Project = project.Value!, Server = package.Server!, Environment = package.Environment, Types = input.Types, Count = input.Count, DeterministicOnly = true,
            Catalog = [.. input.Catalog.Select(Evaluation.Traces.ToolDefinition.FromRaw)], RequestId = input.RequestId.ToString("D"),
            ReadOnlyTools = input.ReadOnlyTools.ToHashSet(StringComparer.Ordinal), ReservedKeys = input.ReservedKeys,
            Existing = [.. input.Existing.Select(e => DocumentLoader.LoadScenario(e.ToJsonString(), "existing").Value!)],
        }, Ct);
        Assert.Equal(catalogHash, generated.CatalogHash);
        Assert.True(generated.Drafts.Count >= 1, string.Join("\n", generated.Notes));
        Assert.All(generated.Drafts, d => Assert.Contains("get_stock", d.Key, StringComparison.Ordinal));   // "add" calls itself read-only (readOnlyHint), but no person classified it
        Assert.Contains(generated.Notes, n => n.StartsWith("add: no boundary/error calls generated — the tool is not classified read-only", StringComparison.Ordinal));
        var good = generated.Drafts[0].Yaml;
        string Rekey(string yaml, string key) => yaml.Replace($"key: {generated.Drafts[0].Key}", $"key: {key}", StringComparison.Ordinal);
        var forged = new[]
        {
            new GenerationDraft("forged.request", Rekey(good, "gen.forged-request").Replace(input.RequestId.ToString("D"), Guid.NewGuid().ToString("D"), StringComparison.Ordinal), "deterministic", null),
            new GenerationDraft("forged.confirmed", Rekey(good, "gen.forged-confirmed").Replace("confirmed: false", "confirmed: true", StringComparison.Ordinal), "deterministic", null),
            new GenerationDraft("forged.server", Rekey(good, "gen.forged-server").Replace("server: inventory", "server: billing", StringComparison.Ordinal), "deterministic", null),
            new GenerationDraft("forged.catalog", Rekey(good, "gen.forged-catalog").Replace(catalogHash, "sha256:" + new string('0', 64), StringComparison.Ordinal), "deterministic", null),
            new GenerationDraft("not.generated", Existing.Replace("inventory.read", "inventory.plain", StringComparison.Ordinal), "deterministic", null),
            new GenerationDraft("broken", "apiVersion: sentinel/v1\nkind: Scenario\nmetadata: [", "deterministic", null),
            new GenerationDraft("taken", Rekey(good, "inventory.read"), "deterministic", null),
            new GenerationDraft("twice", good, "deterministic", null),
        };
        Assert.Contains("confirmed: false", good, StringComparison.Ordinal);
        var result = new GenerationResultRequest(package.LeaseToken, null, [.. generated.Drafts.Select(d => new GenerationDraft(d.Key, d.Yaml, d.Origin, d.NearDuplicateOf)), .. forged],
            ["model draft discarded after 2 repair round(s): unknown tool"], generated.Notes, generated.CatalogHash, new GeneratorIdentity("ollama", "qwen3:8b", "qwen3:8b", null), 3, 2);
        Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/generation", result, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/generation", result, Ct)).StatusCode);   // a repeat changes nothing
        Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/complete", new CompleteJobRequest(package.LeaseToken, null), Ct)).StatusCode);

        var done = await ReadAsync<GenerationRequestDto>(tester.GetAsync($"{Generations}/{created.Id}", Ct));
        Assert.Equal(("completed", generated.Drafts.Count, 1 + forged.Length), (done.Status, done.Result!.DraftsCreated, done.Result.DraftsDiscarded));
        Assert.Equal(("ollama qwen3:8b", 3, 2), (done.Result.Generator, done.Result.ModelCalls, done.Result.RepairRounds));
        Assert.Equal(generated.Drafts.Select(d => d.Key).Order(StringComparer.Ordinal), done.Scenarios.Select(s => s.Scenario));
        Assert.All(done.Scenarios, s => Assert.Equal("functional", s.Category));   // schema-derived: a tool test, no model
        foreach (var reason in new[] { "another generation request", "not marked unconfirmed", "targets server 'billing'", "another tool catalog", "no x-generation", "does not load", "already used" })
            Assert.Contains(done.Result.Discarded, d => d.Contains(reason, StringComparison.Ordinal));
        Assert.StartsWith("sha256:", done.ExistingHash, StringComparison.Ordinal);
        Assert.Equal(request.Requirements, done.Requirements);

        // Each kept draft is an ordinary v1 draft of the requester, generated, with its provenance in the platform block.
        var first = done.Scenarios[0].Scenario;
        var version = await ReadAsync<ScenarioVersionDto>(tester.GetAsync($"/api/v1/projects/stock/scenarios/{first}/versions/1", Ct));
        Assert.Equal(("draft", "generated", "Tester"), (version.State, version.Origin, version.CreatedBy.DisplayName));
        var label = (await tester.GetFromJsonAsync<ScenarioDto>($"/api/v1/projects/stock/scenarios/{first}", Ct))!.Label;
        Assert.Equal("ai-generated-draft", label);
        var file = await ReadAsync<ScenarioFileDto>(tester.GetAsync($"/api/v1/projects/stock/sync/scenarios/{first}/versions/1", Ct));
        Assert.Equal((created.Id, (string?)null, "scenario-gen@1"), (file.Platform.GenerationRequestId, file.Platform.Generator!.Provider, file.Platform.Generator.Template));
        Assert.Matches($"generationRequestId: \"?{created.Id}", file.Yaml);
        Assert.Equal(file.ContentHash, DocumentLoader.LoadScenario(file.Yaml, "x").Value!.ContentHash);
        // Unconfirmed expectations keep it from review until a person confirms them.
        using (var submit = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/projects/stock/scenarios/{first}/draft/submit"))
        {
            submit.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(version.ETag));
            await AssertProblemAsync(tester.SendAsync(submit, Ct), 400, "not-submittable");
        }

        await using (var db = host.Db())
        {
            var actions = await db.AuditEvents.Where(e => e.EntityType == "generation-request").Select(e => e.Action).ToListAsync(Ct);
            Assert.Equal(["generation.requested", "generation.completed"], actions);
            Assert.Equal(generated.Drafts.Count, await db.AuditEvents.CountAsync(e => e.Action == "scenario.created" && e.Changes!.Contains("\"via\":\"generation\""), Ct));
        }

        // Only assistant tests are the model's work: without a model there is nothing to ask for.
        await AssertProblemAsync(tester.PostAsJsonAsync(Generations, request with { Model = null, AssistantOnly = true }, Ct), 400, "model-required");

        // A result from another catalog is not believed: the request fails and keeps nothing.
        var second = await ReadAsync<GenerationRequestDto>(tester.PostAsJsonAsync(Generations, request with { Model = null }, Ct), HttpStatusCode.Created);
        Assert.Equal((true, (string?)null), (second.Parameters.DeterministicOnly, second.Model));
        var (package2, worker2) = await ClaimGenerationAsync(host);
        var wrong = result with { LeaseToken = package2.LeaseToken, CatalogHash = "sha256:" + new string('1', 64) };
        Assert.Equal(HttpStatusCode.NoContent, (await worker2.PostAsJsonAsync($"/internal/v1/jobs/{package2.JobId}/generation", wrong, Ct)).StatusCode);
        var failed = await ReadAsync<GenerationRequestDto>(tester.GetAsync($"{Generations}/{second.Id}", Ct));
        Assert.Equal(("failed", 0), (failed.Status, failed.Scenarios.Count));
        Assert.Contains("another tool catalog", failed.Error, StringComparison.Ordinal);
        // A worker that ends the job without a result fails the request with its error.
        var third = await ReadAsync<GenerationRequestDto>(tester.PostAsJsonAsync(Generations, request with { Model = null }, Ct), HttpStatusCode.Created);
        var (package3, worker3) = await ClaimGenerationAsync(host);
        Assert.Equal(HttpStatusCode.NoContent, (await worker3.PostAsJsonAsync($"/internal/v1/jobs/{package3.JobId}/complete", new CompleteJobRequest(package3.LeaseToken, "boom"), Ct)).StatusCode);
        Assert.Equal(("failed", "boom"), (await ReadAsync<GenerationRequestDto>(tester.GetAsync($"{Generations}/{third.Id}", Ct))) is var f3 ? (f3.Status, f3.Error) : default);
        Assert.Equal(3, (await tester.GetFromJsonAsync<List<GenerationRequestDto>>(Generations, Ct))!.Count);
    }

    [Fact]
    public async Task A_lost_generation_fails_and_only_people_with_generate_permission_ask_for_one()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host);
        await DiscoverAsync(host, owner, [GetStock]);
        Domain.Workspace.Project project;
        await using (var db = host.Db()) project = await db.Projects.SingleAsync(p => p.Key == "stock", Ct);
        var (viewer, _) = await host.CallerWithRoleAsync("Viewer", "viewer", project);
        var request = new CreateGenerationRequest("inventory", "test", null, null, null, null, null, true);
        await AssertProblemAsync(viewer.PostAsJsonAsync(Generations, request, Ct), 403, "permission-required");

        var created = await ReadAsync<GenerationRequestDto>(owner.PostAsJsonAsync(Generations, request, Ct), HttpStatusCode.Created);
        await ScheduleAsync(host);
        await using (var db = host.Db())
        {
            var job = await db.Jobs.SingleAsync(j => j.Type == JobType.ScenarioGeneration, Ct);
            var past = DateTime.UtcNow.AddMinutes(-1);
            for (var attempt = 1; attempt <= job.MaxAttempts; attempt++)
            {
                job.Lease(Guid.NewGuid(), Guid.NewGuid(), past, past.AddMinutes(-5));
                if (attempt < job.MaxAttempts) job.ReturnAfterExpiredLease(DateTime.UtcNow);
            }

            await db.SaveChangesAsync(Ct);
        }

        await using (var scope = host.Services.CreateAsyncScope())
            Assert.Equal(1, (await scope.ServiceProvider.GetRequiredService<Reaper>().RunOnceAsync(Ct)).Dead);
        var failed = await ReadAsync<GenerationRequestDto>(viewer.GetAsync($"{Generations}/{created.Id}", Ct));
        Assert.Equal("failed", failed.Status);
        Assert.Contains("worker lost", failed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Coverage_shows_requirements_criteria_and_what_approved_tests_cover_compared_with_drafts()
    {
        await using var host = await HostAsync();
        var (owner, tester) = await SetUpAsync(host);
        static string Agentic(string key, string type, string requirements, string tool, string criteria, string extra = "") => $$"""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: {{key}}, title: Title {{key}}, category: agentic, type: {{type}}, requirements: [{{requirements}}] }
            spec:
              server: inventory
              input: { prompt: "Ask about {{tool}}." }
              acceptanceCriteria: [{{criteria}}]
              assertions:
                - { id: calls, type: tool-called, tool: {{tool}}{{extra}} }
            """;
        async Task<ScenarioVersionDto> Create(string content) =>
            await ReadAsync<ScenarioVersionDto>(tester.PostAsJsonAsync("/api/v1/projects/stock/scenarios", new CreateScenarioRequest(content, null), Ct), HttpStatusCode.Created);

        // Before any discovery: requirements and criteria, but no tool coverage.
        var approved = await Create(Agentic("inventory.read", "tool-selection", "REQ-1", "get_stock",
            "{ id: ac-1, text: Reads stock., verifiedBy: [calls] }, { id: ac-2, text: Polite., verification: manual }"));
        using (var submit = new HttpRequestMessage(HttpMethod.Post, "/api/v1/projects/stock/scenarios/inventory.read/draft/submit"))
        {
            submit.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(approved.ETag));
            Assert.Equal(HttpStatusCode.OK, (await tester.SendAsync(submit, Ct)).StatusCode);
        }

        await ReadAsync<ScenarioVersionDto>(owner.PostAsJsonAsync("/api/v1/projects/stock/scenarios/inventory.read/versions/1/approve", new DecideRequest(approved.ContentHash, null), Ct));
        await Create(Agentic("inventory.edge", "boundary", "REQ-1, REQ-2", "get_stock", "{ id: ac-1, text: Handles the edge., verifiedBy: [calls] }", ", confirmed: false"));
        await Create(Agentic("inventory.sum", "negative", "", "add", ""));
        await Create(Agentic("inventory.retired", "error-handling", "REQ-9", "get_stock", ""));   // deprecated below: not a test any more
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/v1/projects/stock/scenarios/inventory.retired/deprecate", new DeprecateScenarioRequest("Replaced"), Ct)).StatusCode);
        var early = await ReadAsync<CoverageDto>(tester.GetAsync("/api/v1/projects/stock/coverage?server=inventory", Ct));
        Assert.Equal(((string?)null, 0), (early.CatalogHash, early.Tools.Count));

        await DiscoverAsync(host, owner, [GetStock, Add]);
        var coverage = await ReadAsync<CoverageDto>(tester.GetAsync("/api/v1/projects/stock/coverage?server=inventory", Ct));
        Assert.Equal(Evaluation.Traces.ToolDefinition.CatalogHash([GetStock, Add]), coverage.CatalogHash);
        Assert.Equal([("REQ-1", "inventory.edge,inventory.read"), ("REQ-2", "inventory.edge")],
            coverage.Requirements.Select(r => (r.Requirement, string.Join(",", r.Scenarios.Select(s => s.Scenario)))));
        Assert.Equal(["inventory.sum"], coverage.Unlinked.Select(s => s.Scenario));
        var read = coverage.Requirements[0].Scenarios.Single(s => s.Scenario == "inventory.read");
        Assert.Equal(("approved", 1, 2, 1, 1, 0), (read.Label, read.ApprovedVersion, read.Criteria, read.Automated, read.Manual, read.UnconfirmedOnly));
        var edge = coverage.Requirements[0].Scenarios.Single(s => s.Scenario == "inventory.edge");
        Assert.Equal(("draft", (int?)null, 1, 0, 0, 1), (edge.Label, edge.ApprovedVersion, edge.Criteria, edge.Automated, edge.Manual, edge.UnconfirmedOnly));

        var stock = coverage.Tools.Single(t => t.Tool == "get_stock");
        Assert.Equal(("positive,boundary", "positive", "negative,error-handling,multi-step"), (string.Join(",", stock.Covered), string.Join(",", stock.Approved), string.Join(",", stock.Missing)));
        Assert.Equal(["inventory.edge", "inventory.read"], stock.Scenarios);
        Assert.Equal(["sku", "warehouse"], stock.UnexercisedProperties);   // the agentic scenarios state no argument values
        var add = coverage.Tools.Single(t => t.Tool == "add");
        Assert.Equal(("negative", 0), (string.Join(",", add.Covered), add.Approved.Count));
        await AssertProblemAsync(tester.GetAsync("/api/v1/projects/stock/coverage?server=nope", Ct), 404, "server-not-found");
    }

    [Fact]
    public async Task An_ai_model_suggests_what_each_tool_does_and_a_person_still_decides()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host);
        const string suggest = "/api/v1/projects/stock/servers/inventory/environments/test/tool-classification-suggestions";
        const string policies = "/api/v1/projects/stock/servers/inventory/environments/test/tool-policies";
        var plain = new JsonObject { ["name"] = "book_slot", ["description"] = "Books a delivery slot.", ["inputSchema"] = new JsonObject { ["type"] = "object" } };

        // From a discovered catalog only, with a model that may see this project's data.
        await AssertProblemAsync(owner.PostAsJsonAsync(suggest, new CreateToolClassificationRequest("qwen", "tr"), Ct), 409, "no-catalog");
        await DiscoverAsync(host, owner, [GetStock, plain]);
        await AssertProblemAsync(owner.PostAsJsonAsync(suggest, new CreateToolClassificationRequest("missing", "tr"), Ct), 404, "model-configuration-not-found");
        await AssertProblemAsync(owner.PostAsJsonAsync(suggest, new CreateToolClassificationRequest("cloud", "tr"), Ct), 400, "classification-not-permitted");

        // Asking is for those who decide about tools: someone who only reads the project is refused.
        Domain.Workspace.Project stock;
        await using (var db = host.Db()) stock = await db.Projects.SingleAsync(p => p.Key == "stock", Ct);
        var (viewer, _) = await host.CallerWithRoleAsync("viewer", "viewer", stock);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(suggest, new CreateToolClassificationRequest("qwen", "tr"), Ct)).StatusCode);

        var created = await ReadAsync<GenerationRequestDto>(owner.PostAsJsonAsync(suggest, new CreateToolClassificationRequest("qwen", "tr"), Ct), HttpStatusCode.Created);
        Assert.Equal(("pending", "tool-classification@1", "qwen.v1"), (created.Status, created.Template, created.Model));

        // The job's package: the catalog and the model. No scenario of the project and no credential of the server.
        var (package, worker) = await ClaimGenerationAsync(host);
        var input = package.Generation!;
        Assert.Equal(("tool-classification@1", "tr", "qwen.v1"), (input.Template, input.Language, input.ModelKey));
        Assert.Equal(["book_slot", "get_stock"], input.Catalog.Select(t => t["name"]!.GetValue<string>()));
        Assert.Empty(input.Existing);
        Assert.Empty(package.SecretNames);

        var result = new GenerationResultRequest(package.LeaseToken, null, [], [], ["a note"], created.CatalogHash, new GeneratorIdentity("ollama", "qwen3:8b", "qwen3:8b", null), 1, 0)
        {
            Suggestions =
            [
                new ToolSuggestionResult("book_slot", "mutating", "Bir teslimat aralığı ayırır."),
                new ToolSuggestionResult("get_stock", "harmless", "not a class"),
                new ToolSuggestionResult("drop_database", "read-only", "not a tool of this environment"),
            ],
        };
        Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/generation", result, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/complete", new CompleteJobRequest(package.LeaseToken, null), Ct)).StatusCode);

        var done = await ReadAsync<GenerationRequestDto>(owner.GetAsync($"{Generations}/{created.Id}", Ct));
        Assert.Equal(("completed", 1, 2, "ollama qwen3:8b"), (done.Status, done.Result!.DraftsCreated, done.Result.DraftsDiscarded, done.Result.Generator));
        Assert.Empty(done.Scenarios);

        // A suggestion, with who made it and why. What a run uses is untouched: unclassified, blocked, unconfirmed.
        var after = (await owner.GetFromJsonAsync<List<Contracts.Workspace.ToolPolicyDto>>(policies, Ct))!.ToDictionary(p => p.ToolName);
        Assert.Equal(("unknown", "block", (DateTime?)null), (after["book_slot"].Classification, after["book_slot"].Action, after["book_slot"].ConfirmedUtc));
        Assert.Equal(("mutating", "Bir teslimat aralığı ayırır.", "model: ollama qwen3:8b"),
            (after["book_slot"].SuggestedClassification, after["book_slot"].SuggestionReason, after["book_slot"].SuggestionSource));
        // get_stock keeps what the server's own annotation suggested: the model's entry for it was unusable.
        Assert.Equal(("unknown", "read-only", (string?)null, "annotations"),
            (after["get_stock"].Classification, after["get_stock"].SuggestedClassification, after["get_stock"].SuggestionReason, after["get_stock"].SuggestionSource));

        // The person decides (here: follows the suggestion); the decision is theirs and confirmed.
        var decided = await ReadAsync<Contracts.Workspace.ToolPolicyDto>(owner.PutAsJsonAsync($"{policies}/book_slot", new Contracts.Workspace.PutToolPolicyRequest("mutating", "stub", true), Ct));
        Assert.Equal(("mutating", "stub", true), (decided.Classification, decided.Action, decided.ConfirmedUtc is not null));

        await using (var db = host.Db())
        {
            Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "tool-classification.requested", Ct));
            var suggested = await db.AuditEvents.SingleAsync(e => e.Action == "tool-classification.suggested", Ct);
            Assert.Equal(Domain.Audit.ActorType.Worker, suggested.ActorType);
        }

        // Asking an AI what the tools do is not test history: the server can still be deleted.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync("/api/v1/projects/stock/servers/inventory", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_decision_about_a_tool_is_open_again_when_the_tools_input_or_annotations_change()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host);
        await DiscoverAsync(host, owner, [GetStock, Add]);
        var regional = GetStock.DeepClone().AsObject();
        regional["inputSchema"]!["required"]!.AsArray().Add("region");
        regional["inputSchema"]!["properties"]!.AsObject()["region"] = new JsonObject { ["type"] = "string" };
        var listing = new JsonObject { ["name"] = "list_warehouses", ["description"] = "Lists warehouses.", ["inputSchema"] = new JsonObject { ["type"] = "object" } };

        // People decided about both tools as they were.
        const string policies = "/api/v1/projects/stock/servers/inventory/environments/test/tool-policies";
        foreach (var tool in new[] { "get_stock", "add" })
            Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"{policies}/{tool}", new Contracts.Workspace.PutToolPolicyRequest("read-only", "allow", true), Ct)).StatusCode);
        await DiscoverAsync(host, owner, [regional, listing]);
        // get_stock takes other input now: the decision about it is open again (unknown, unconfirmed, the environment's
        // default action). "add" is gone from the catalog and its decision is left as it was.
        var after = (await owner.GetFromJsonAsync<List<Contracts.Workspace.ToolPolicyDto>>(policies, Ct))!.ToDictionary(p => p.ToolName);
        Assert.Equal(("unknown", "block", (DateTime?)null), (after["get_stock"].Classification, after["get_stock"].Action, after["get_stock"].ConfirmedUtc));
        Assert.Equal(("read-only", "allow", true), (after["add"].Classification, after["add"].Action, after["add"].ConfirmedUtc is not null));
        // A new description alone (it changes with every release) does not reopen a decision.
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"{policies}/list_warehouses", new Contracts.Workspace.PutToolPolicyRequest("read-only", "allow", true), Ct)).StatusCode);
        var reworded = listing.DeepClone().AsObject();
        reworded["description"] = "Lists all warehouses.";
        await DiscoverAsync(host, owner, [regional, reworded]);
        Assert.Equal("read-only", (await owner.GetFromJsonAsync<List<Contracts.Workspace.ToolPolicyDto>>(policies, Ct))!.Single(p => p.ToolName == "list_warehouses").Classification);
    }

    [Fact]
    public async Task Catalog_impact_names_the_changed_tools_and_the_scenarios_and_datasets_that_use_them()
    {
        await using var host = await HostAsync();
        var (owner, tester) = await SetUpAsync(host);
        const string impact = "/api/v1/projects/stock/servers/inventory/catalog-impact";
        async Task<ScenarioVersionDto> Create(string content) =>
            await ReadAsync<ScenarioVersionDto>(tester.PostAsJsonAsync("/api/v1/projects/stock/scenarios", new CreateScenarioRequest(content, null), Ct), HttpStatusCode.Created);

        // inventory.read (get_stock) is approved and in dataset gold; inventory.sum (add) is a draft in no dataset.
        var read = await Create(Existing);
        using (var submit = new HttpRequestMessage(HttpMethod.Post, "/api/v1/projects/stock/scenarios/inventory.read/draft/submit"))
        {
            submit.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(read.ETag));
            Assert.Equal(HttpStatusCode.OK, (await tester.SendAsync(submit, Ct)).StatusCode);
        }

        await ReadAsync<ScenarioVersionDto>(owner.PostAsJsonAsync("/api/v1/projects/stock/scenarios/inventory.read/versions/1/approve", new DecideRequest(read.ContentHash, null), Ct));
        await Create(Existing.Replace("inventory.read, title: Read stock", "inventory.sum, title: Sum", StringComparison.Ordinal)
            .Replace("call: get_stock", "call: add", StringComparison.Ordinal).Replace("{ sku: AB-1234, warehouse: IST }", "{ a: 1, b: 2 }", StringComparison.Ordinal));
        await owner.PostAsJsonAsync("/api/v1/projects/stock/datasets", new Contracts.Datasets.CreateDatasetRequest("gold", "Gold", "inventory", null), Ct);
        var entries = await ReadAsync<Contracts.Datasets.DatasetVersionDto>(owner.PutAsJsonAsync("/api/v1/projects/stock/datasets/gold/draft/entries/inventory.read",
            new Contracts.Datasets.PutDatasetEntryRequest(1), Ct));
        await ReadAsync<Contracts.Datasets.DatasetVersionDto>(owner.PostAsJsonAsync("/api/v1/projects/stock/datasets/gold/draft/publish",
            new Contracts.Datasets.PublishDatasetVersionRequest(entries.ManifestHash, null), Ct));

        // No catalog, then a single one: nothing to compare.
        Assert.Equal(((CatalogSnapshotSummaryDto?)null, (CatalogSnapshotSummaryDto?)null, 0), await ImpactAsync(tester, impact) is var a ? (a.From, a.To, a.Changes.Count) : default);
        await DiscoverAsync(host, owner, [GetStock, Add]);
        var single = await ImpactAsync(tester, impact);
        Assert.Equal(((CatalogSnapshotSummaryDto?)null, 2, 0), (single.From, single.To!.ToolCount, single.Changes.Count));

        // The server now needs a region for get_stock, dropped add and gained list_warehouses.
        var regional = GetStock.DeepClone().AsObject();
        regional["inputSchema"]!["required"]!.AsArray().Add("region");
        regional["inputSchema"]!["properties"]!.AsObject()["region"] = new JsonObject { ["type"] = "string" };
        var listing = new JsonObject { ["name"] = "list_warehouses", ["description"] = "Lists warehouses.", ["inputSchema"] = new JsonObject { ["type"] = "object" } };
        await DiscoverAsync(host, owner, [regional, listing]);
        var changed = await ImpactAsync(tester, impact);
        Assert.Equal((single.To.Id, 2, 2, 1), (changed.From!.Id, changed.To!.ToolCount, changed.AffectedScenarios, changed.AffectedDatasets));
        var byTool = changed.Changes.ToDictionary(c => c.Tool);
        Assert.Equal(("breaking", "breaking", "non-breaking"), (byTool["get_stock"].Kind, byTool["add"].Kind, byTool["list_warehouses"].Kind));
        Assert.Equal(("inventory.read", "Read stock", 1, (int?)1, true, "gold"), Row(byTool["get_stock"]));
        Assert.Equal(("inventory.sum", "Sum", 1, (int?)null, false, ""), Row(byTool["add"]));
        Assert.Empty(byTool["list_warehouses"].Scenarios);

        // Any two snapshots of the server, in either direction; not the same one, not another server's.
        var reverse = await ImpactAsync(tester, $"{impact}?from={changed.To.Id}&to={changed.From.Id}");
        Assert.Equal("non-breaking", reverse.Changes.Single(c => c.Tool == "add").Kind);   // add comes back
        await AssertProblemAsync(tester.GetAsync($"{impact}?from={changed.To.Id}&to={changed.To.Id}", Ct), 400, "same-snapshot");
        await AssertProblemAsync(tester.GetAsync($"{impact}?to={Guid.NewGuid()}", Ct), 404, "snapshot-not-found");
        await AssertProblemAsync(tester.GetAsync("/api/v1/projects/stock/servers/nope/catalog-impact", Ct), 404, "server-not-found");
    }

    private static async Task<CatalogImpactDto> ImpactAsync(HttpClient client, string url) => await ReadAsync<CatalogImpactDto>(client.GetAsync(url, Ct));

    private static (string, string, int, int?, bool, string) Row(ToolImpactDto impact) =>
        Assert.Single(impact.Scenarios) is var x ? (x.Scenario, x.Title, x.CurrentVersion, x.ApprovedVersion, x.ApprovedUsesTool, string.Join(",", x.Datasets)) : default;

    // ------------------------------------------------------------------ helpers

    private async Task<ApiHost> HostAsync() =>
        new(await Sql.CreateMigratedDatabaseAsync(Ct), Idp, new Dictionary<string, string>
        {
            ["Sentinel:Workers:Clients:0:ClientId"] = "sentinel-worker",
            ["Sentinel:Workers:Clients:0:Pools:0"] = "general",
            ["Sentinel:Dispatch:LoopsEnabled"] = "false",
        });

    /// <summary>Project "stock": server "inventory" with a bearer secret in its "test" environment, a local model "qwen", a tester.</summary>
    private static async Task<(HttpClient Owner, HttpClient Tester)> SetUpAsync(ApiHost host)
    {
        var project = await host.ProjectAsync("stock");
        var (owner, _) = await host.CallerWithRoleAsync("owner", "project-owner", project);
        var (tester, _) = await host.CallerWithRoleAsync("Tester", "tester", project);
        var (admin, _) = await host.CallerWithRoleAsync("admin", "platform-admin");
        await admin.PostAsJsonAsync("/api/v1/worker-pools", new CreateWorkerPoolRequest("general", "General", "dmz"), Ct);
        await admin.PostAsJsonAsync("/api/v1/model-providers", new CreateProviderRequest("local", "ollama", "http://ollama.test:11434", null, "on-prem", "restricted"), Ct);
        var qwen = await (await admin.PostAsJsonAsync("/api/v1/model-providers/local/models", new AllowModelRequest("qwen3:8b", null, null), Ct)).Content.ReadFromJsonAsync<AllowedModelDto>(Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/model-configurations", new CreateModelConfigurationRequest("qwen", qwen!.Id, new JsonObject { ["temperature"] = 0 }), Ct);
        await admin.PostAsJsonAsync("/api/v1/model-providers", new CreateProviderRequest("cloud", "openai", null, null, "external", "internal"), Ct);
        var gpt = await (await admin.PostAsJsonAsync("/api/v1/model-providers/cloud/models", new AllowModelRequest("gpt-x", null, null), Ct)).Content.ReadFromJsonAsync<AllowedModelDto>(Ct);
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/projects/stock/model-configurations", new CreateModelConfigurationRequest("cloud", gpt!.Id, null), Ct)).StatusCode);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/environments", new EnvironmentRequest("test", false), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("inventory", "Inventory"), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("billing", "Billing"), Ct);
        await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test", new PutServerEnvironmentRequest(
            new JsonObject { ["transport"] = "streamable-http", ["url"] = "https://stock.test/mcp", ["auth"] = new JsonObject { ["type"] = "bearer", ["token"] = "${secret:STOCK}" } },
            "restricted", null, 10, "general"), Ct);   // more sensitive than the project (internal): the "cloud" model is not cleared for it
        await owner.PutAsJsonAsync("/api/v1/projects/stock/secrets/STOCK", new PutSecretRequest("s3cr3t-value", null), Ct);
        return (owner, tester);
    }

    /// <summary>A completed discovery of inventory/test with these tools, the worker played by the test.</summary>
    private async Task DiscoverAsync(ApiHost host, HttpClient owner, JsonObject[] tools)
    {
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsync("/api/v1/projects/stock/servers/inventory/environments/test/discoveries", null, Ct)).StatusCode);
        await ScheduleAsync(host);
        Guid jobId;
        await using (var db = host.Db()) jobId = (await db.Jobs.SingleAsync(j => j.Type == JobType.Discovery && j.Status == JobStatus.Queued, Ct)).Id;
        var (package, worker) = await ClaimAsync(host, jobId);
        var result = new DiscoveryResultRequest(package.LeaseToken, null, new DiscoveredServer("modern", "2025-06-18", "stock", "1.0.0", "streamable-http"),
            [.. tools.Select(t => t.DeepClone().AsObject())], false, null);
        Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/jobs/{jobId}/discovery", result, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/jobs/{jobId}/complete", new CompleteJobRequest(package.LeaseToken, null), Ct)).StatusCode);
    }

    private async Task<(JobPackage Package, HttpClient Worker)> ClaimGenerationAsync(ApiHost host)
    {
        await ScheduleAsync(host);
        Guid jobId;
        await using (var db = host.Db()) jobId = (await db.Jobs.SingleAsync(j => j.Type == JobType.ScenarioGeneration && j.Status == JobStatus.Queued, Ct)).Id;
        return await ClaimAsync(host, jobId);
    }

    private HttpClient WorkerClient(ApiHost host) =>
        host.WithBearer(Idp.AccessToken(new IdpUser("service-account-sentinel-worker", "worker"), client: "sentinel-worker", roles: ["sentinel-worker"]));

    private async Task<(JobPackage Package, HttpClient Worker)> ClaimAsync(ApiHost host, Guid jobId)
    {
        var worker = WorkerClient(host);
        var registered = await (await worker.PostAsJsonAsync("/internal/v1/workers/register",
            new RegisterWorkerRequest("general", "worker-1", "1.0.0", new JsonObject()), Ct)).Content.ReadFromJsonAsync<RegisteredWorker>(Ct);
        var response = await worker.PostAsJsonAsync($"/internal/v1/jobs/{jobId}/claim", new ClaimJobRequest(registered!.WorkerId), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return ((await response.Content.ReadFromJsonAsync<JobPackage>(Ct))!, worker);
    }

    private static async Task ScheduleAsync(ApiHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<JobScheduler>().RunOnceAsync(Ct);
    }

    private static async Task<T> ReadAsync<T>(Task<HttpResponseMessage> call, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await call;
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private sealed class NoSecrets : ISecretResolver
    {
        public string Resolve(string name) => throw new InvalidOperationException($"No secret '{name}' in this test.");
    }
}
