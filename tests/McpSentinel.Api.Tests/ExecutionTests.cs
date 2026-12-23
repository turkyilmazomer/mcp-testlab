using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Iam;
using McpSentinel.Contracts.Models;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Execution;
using McpSentinel.Infrastructure.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static McpSentinel.Api.Tests.ApiTokenTests;

namespace McpSentinel.Api.Tests;

/// <summary>Execution creation (ARCHITECTURE §8.2 steps 1–4, DOMAIN-MODEL §7): validation, policy, manifest, items, jobs, idempotency, cancellation.</summary>
public sealed class ExecutionTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private const string Path = "/api/v1/projects/stock/executions";

    private static readonly string Agentic = """
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: inventory.lookup, title: Stock lookup uses get_stock, category: agentic, type: tool-selection }
        spec:
          server: inventory
          input: { prompt: "How many AB-1234 are in stock in IST?" }
          assertions:
            - { id: uses-get-stock, type: tool-selected, tool: get_stock }
        """;

    private static readonly string Protocol = """
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: inventory.protocol, title: Core conformance, category: protocol, type: negative }
        spec:
          server: inventory
          protocol: { rules: [PROTO-J-001] }
          assertions:
            - { id: ids-match, type: protocol-rule, rule: PROTO-J-001 }
        """;

    [Fact]
    public async Task An_ad_hoc_execution_pins_a_manifest_and_creates_items_and_pending_jobs()
    {
        var (owner, ownerUser) = await StockProjectAsync();
        var response = await owner.PostAsJsonAsync(Path, Request([Protocol, Agentic], models: ["qwen"], trials: 2), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var execution = (await response.Content.ReadFromJsonAsync<ExecutionDto>(Ct))!;
        Assert.EndsWith($"/executions/{execution.Id}", response.Headers.Location!.ToString(), StringComparison.Ordinal);

        Assert.Equal(("ad-hoc", "pending", "api", "inventory", "test"), (execution.Kind, execution.Status, execution.Trigger, execution.Server, execution.Environment));
        Assert.Equal(4, execution.Counters.Total);   // protocol × 2 trials (no model) + agentic × 1 model × 2 trials
        Assert.Equal([0, 1], execution.Targets.Select(t => t.Ordinal));
        Assert.Equal(("qwen", 1), (execution.Targets[1].ModelConfiguration, execution.Targets[1].ModelConfigurationVersion!.Value));
        Assert.All(execution.Scenarios, s => Assert.StartsWith("sha256:", s.ContentHash, StringComparison.Ordinal));
        Assert.Equal(ownerUser.Id, execution.RequestedByUserId);

        await using var db = Host.Db();
        Assert.Equal(4, await db.ExecutionItems.CountAsync(i => i.ExecutionId == execution.Id && i.Status == ItemStatus.Pending, Ct));
        var jobs = await db.Jobs.Include(j => j.Items).Where(j => j.ExecutionId == execution.Id).ToListAsync(Ct);
        Assert.Equal(4, jobs.Count);
        Assert.All(jobs, j => Assert.Equal((JobStatus.Pending, 1, 3), (j.Status, j.Items.Count, j.MaxAttempts)));
        var pool = await db.WorkerPools.SingleAsync(p => p.Key == "general", Ct);
        Assert.All(jobs, j => Assert.Equal(pool.Id, j.PoolId));

        // The manifest pins versions and hashes, but no connection details or secret references.
        var manifest = (await db.Executions.SingleAsync(e => e.Id == execution.Id, Ct)).Manifest;
        var m = JsonNode.Parse(manifest)!;
        Assert.Equal("internal", m["dataClassification"]!.GetValue<string>());
        Assert.Equal("general", m["workerPool"]!.GetValue<string>());
        Assert.Equal("get_stock", m["toolPolicies"]![0]!["tool"]!.GetValue<string>());
        Assert.DoesNotContain("${secret:", manifest, StringComparison.Ordinal);
        Assert.DoesNotContain("stock.test/mcp", manifest, StringComparison.Ordinal);
        Assert.Single(await db.AuditEvents.Where(a => a.Action == "execution.created").ToListAsync(Ct));
    }

    [Fact]
    public async Task The_same_idempotency_key_creates_one_execution_and_rejects_a_different_request()
    {
        var (owner, _) = await StockProjectAsync();
        var first = await PostAsync(owner, Request([Protocol]), "ci-run-42");
        var retry = await PostAsync(owner, Request([Protocol]), "ci-run-42");
        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.OK), (first.StatusCode, retry.StatusCode));
        Assert.Equal((await first.Content.ReadFromJsonAsync<ExecutionDto>(Ct))!.Id, (await retry.Content.ReadFromJsonAsync<ExecutionDto>(Ct))!.Id);
        await AssertProblemAsync(PostAsync(owner, Request([Protocol], trials: 3), "ci-run-42"), 409, "idempotency-key-reused");

        var parallel = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => PostAsync(owner, Request([Protocol]), "parallel-key")));
        Assert.All(parallel, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, r.StatusCode.ToString()));
        Assert.Equal(1, parallel.Count(r => r.StatusCode == HttpStatusCode.Created));
        await using var db = Host.Db();
        Assert.Equal(2, await db.Executions.CountAsync(Ct));
    }

    [Fact]
    public async Task Invalid_requests_are_refused_with_their_reason()
    {
        var (owner, _) = await StockProjectAsync();
        await AssertProblemAsync(owner.PostAsJsonAsync(Path, Request(["kind: Scenario\nnot: valid"]), Ct), 400, "invalid-scenario");
        await AssertProblemAsync(owner.PostAsJsonAsync(Path, Request([Protocol.Replace("server: inventory", "server: billing", StringComparison.Ordinal)]), Ct), 400, "invalid-scenario");
        await AssertProblemAsync(owner.PostAsJsonAsync(Path, Request([Protocol, Protocol]), Ct), 400, "invalid-scenario");
        await AssertProblemAsync(owner.PostAsJsonAsync(Path, Request([Agentic]), Ct), 400, "models-required");
        await AssertProblemAsync(owner.PostAsJsonAsync(Path, Request([Protocol], models: ["qwen"]), Ct), 400, "models-not-used");
        await AssertProblemAsync(owner.PostAsJsonAsync(Path, Request([Agentic], models: ["nope"]), Ct), 404, "model-configuration-not-found");
        await AssertProblemAsync(owner.PostAsJsonAsync(Path, Request([Protocol], trials: 0), Ct), 400, "invalid-trials");
        await AssertProblemAsync(owner.PostAsJsonAsync(Path, Request([Protocol], trials: 101), Ct), 400, "invalid-trials");
        await AssertProblemAsync(owner.PostAsJsonAsync(Path, new CreateExecutionRequest("inventory", "prod", [Protocol], null, null, null, null, null), Ct), 404, "environment-not-found");

        // An environment saved without a worker pool ("any worker"): with several pools a person must choose, and the
        // answer names them; with exactly one, that one runs it and is kept on the environment.
        await owner.PostAsJsonAsync("/api/v1/projects/stock/environments", new EnvironmentRequest("staging", false), Ct);
        await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/staging",
            new PutServerEnvironmentRequest(new JsonObject { ["transport"] = "streamable-http", ["url"] = "https://stock.test/mcp" }, "internal", null, null), Ct);
        var single = await owner.PostAsJsonAsync(Path, new CreateExecutionRequest("inventory", "staging", [Protocol], null, null, null, null, null), Ct);
        Assert.True(single.StatusCode == HttpStatusCode.Created, await single.Content.ReadAsStringAsync(Ct));
        Assert.Equal("general", (await owner.GetFromJsonAsync<ServerDto>("/api/v1/projects/stock/servers/inventory", Ct))!.Environments.Single(e => e.Environment == "staging").WorkerPool);

        var (admin, _) = await Host.CallerWithRoleAsync("pool-admin", "platform-admin");
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/worker-pools", new CreateWorkerPoolRequest("partner-zone", "Partner", "dmz"), Ct)).StatusCode);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/environments", new EnvironmentRequest("uat", false), Ct);
        await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/uat",
            new PutServerEnvironmentRequest(new JsonObject { ["transport"] = "streamable-http", ["url"] = "https://stock.test/mcp" }, "internal", null, null), Ct);
        var choose = await owner.PostAsJsonAsync(Path, new CreateExecutionRequest("inventory", "uat", [Protocol], null, null, null, null, null), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, choose.StatusCode);
        Assert.Contains("general, partner-zone", await choose.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_item_limit_is_enforced()
    {
        await using var host = new ApiHost(await Sql.CreateMigratedDatabaseAsync(Ct), Idp, new Dictionary<string, string> { ["Sentinel:Executions:MaxItems"] = "5" });
        var (owner, _) = await StockProjectAsync(host);
        await AssertProblemAsync(owner.PostAsJsonAsync(Path, Request([Protocol], trials: 6), Ct), 400, "too-many-items");
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync(Path, Request([Protocol], trials: 5), Ct)).StatusCode);
    }

    [Fact]
    public async Task Models_must_be_allowed_to_receive_the_effective_classification()
    {
        var (owner, _) = await StockProjectAsync(environmentClassification: "confidential");   // project is internal
        await AssertProblemAsync(owner.PostAsJsonAsync(Path, Request([Agentic], models: ["cloud"]), Ct), 400, "classification-not-permitted");
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync(Path, Request([Agentic], models: ["qwen"]), Ct)).StatusCode);
    }

    [Fact]
    public async Task A_scenario_that_names_its_models_gets_items_for_those_models_only()
    {
        var (owner, _) = await StockProjectAsync();
        var only = Agentic.Replace("  assertions:", "  evaluation: { models: { include: [qwen] } }\n  assertions:", StringComparison.Ordinal);
        var created = await owner.PostAsJsonAsync(Path, Request([only], models: ["qwen", "cloud"]), Ct);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var execution = (await created.Content.ReadFromJsonAsync<ExecutionDto>(Ct))!;
        Assert.Equal(1, execution.Counters.Total);   // not one per chosen model
        await using (var db = Host.Db())
        {
            // The items themselves, not only the counter: one item and one job, for the named model.
            Assert.Equal(1, await db.ExecutionItems.CountAsync(i => i.ExecutionId == execution.Id, Ct));
            Assert.Equal(1, await db.Jobs.CountAsync(j => j.ExecutionId == execution.Id, Ct));
        }

        await AssertProblemAsync(owner.PostAsJsonAsync(Path, Request([only], models: ["cloud"]), Ct), 400, "model-not-included");
    }

    [Fact]
    public async Task Live_runs_against_tools_classified_mutating_need_the_explicit_permission()
    {
        var (owner, _) = await StockProjectAsync();
        await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test/tool-policies/reserve_stock",
            new PutToolPolicyRequest("mutating", "allow", true), Ct);
        var developer = (await Host.CallerWithRoleAsync("dev", "developer", await ProjectAsync())).Client;

        await AssertProblemAsync(developer.PostAsJsonAsync(Path, Request([Agentic], models: ["qwen"]), Ct), 403, "live-mutating-requires-permission");
        var stubbed = Agentic.Replace("  assertions:", "  toolExecution: { mode: stub }\n  assertions:", StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Created, (await developer.PostAsJsonAsync(Path, Request([stubbed], models: ["qwen"]), Ct)).StatusCode);
        // Stub mode still calls live where the scenario says so: setup steps always run live, and "onUnmatched: live" does for the rest.
        var withSetup = stubbed.Replace("  assertions:", "  setup:\n    - { id: seed, call: reserve_stock, arguments: { sku: AB-1234, quantity: 1 } }\n  assertions:", StringComparison.Ordinal);
        await AssertProblemAsync(developer.PostAsJsonAsync(Path, Request([withSetup], models: ["qwen"]), Ct), 403, "live-mutating-requires-permission");
        var fallsBack = Agentic.Replace("  assertions:", "  toolExecution: { mode: stub, onUnmatched: live }\n  assertions:", StringComparison.Ordinal);
        await AssertProblemAsync(developer.PostAsJsonAsync(Path, Request([fallsBack], models: ["qwen"]), Ct), 403, "live-mutating-requires-permission");
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync(Path, Request([Agentic], models: ["qwen"]), Ct)).StatusCode);   // Project Owner holds it
    }

    [Fact]
    public async Task A_tool_try_follows_the_tool_policy_asks_before_a_change_and_stays_out_of_the_runs()
    {
        const string tries = "/api/v1/projects/stock/tool-tries", policies = "/api/v1/projects/stock/servers/inventory/environments/test/tool-policies";
        var (owner, _) = await StockProjectAsync();
        var developer = (await Host.CallerWithRoleAsync("dev", "developer", await ProjectAsync())).Client;
        var viewer = (await Host.CallerWithRoleAsync("viewer", "viewer", await ProjectAsync())).Client;
        ToolTryRequest Try(string tool, bool confirmed = false) => new("inventory", "test", tool, new JsonObject { ["sku"] = "AB-1234" }, confirmed);

        // A project default gate judges every other run; a try is only looked at.
        await owner.PostAsJsonAsync("/api/v1/projects/stock/gate-policies", new GatePolicyContentRequest("""
            apiVersion: sentinel/v1
            kind: QualityGatePolicy
            metadata: { key: all-pass, title: Everything passes }
            spec: { rules: [ { id: all, metric: scenarioPassRate, op: ">=", value: 1 } ] }
            """), Ct);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync("/api/v1/projects/stock/gate-policies/all-pass/project-default", new SetProjectDefaultGateRequest(true), Ct)).StatusCode);

        var response = await developer.PostAsJsonAsync(tries, Try("get_stock"), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var attempt = (await response.Content.ReadFromJsonAsync<ExecutionDto>(Ct))!;
        Assert.Equal(("tool-try", "get_stock", "tool-try", 1, (ExecutionGateDto?)null),
            (attempt.Kind, attempt.Source!.Key, Assert.Single(attempt.Scenarios).Key, attempt.Counters.Total, attempt.Gate));
        var run = (await (await owner.PostAsJsonAsync(Path, Request([Protocol]), Ct)).Content.ReadFromJsonAsync<ExecutionDto>(Ct))!;
        Assert.Equal("all-pass", run.Gate!.Policy);
        Assert.Equal(run.Id, Assert.Single((await owner.GetFromJsonAsync<ExecutionPage>(Path, Ct))!.Items).Id);   // the try is not in the list
        Assert.Equal(attempt.Id, (await owner.GetFromJsonAsync<ExecutionDto>($"{Path}/{attempt.Id}", Ct))!.Id);   // and is read by its id

        // Refused before anything is created: unknown, blocked, only stubbed, not known to be harmless, not permitted.
        await AssertProblemAsync(developer.PostAsJsonAsync(tries, Try("nope"), Ct), 404, "tool-not-found");
        await owner.PutAsJsonAsync($"{policies}/reserve_stock", new PutToolPolicyRequest("mutating", "block", true), Ct);
        await AssertProblemAsync(owner.PostAsJsonAsync(tries, Try("reserve_stock", confirmed: true), Ct), 409, "tool-not-allowed");
        await owner.PutAsJsonAsync($"{policies}/reserve_stock", new PutToolPolicyRequest("mutating", "stub", true), Ct);
        await AssertProblemAsync(owner.PostAsJsonAsync(tries, Try("reserve_stock", confirmed: true), Ct), 409, "tool-not-allowed");
        await owner.PutAsJsonAsync($"{policies}/reserve_stock", new PutToolPolicyRequest("mutating", "allow", true), Ct);
        await AssertProblemAsync(owner.PostAsJsonAsync(tries, Try("reserve_stock"), Ct), 409, "confirmation-required");
        await AssertProblemAsync(developer.PostAsJsonAsync(tries, Try("reserve_stock", confirmed: true), Ct), 403, "live-mutating-requires-permission");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(tries, Try("get_stock"), Ct)).StatusCode);
        // Another tool that may change data does not get in the way of trying one that only reads.
        Assert.Equal(HttpStatusCode.Created, (await developer.PostAsJsonAsync(tries, Try("get_stock"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync(tries, Try("reserve_stock", confirmed: true), Ct)).StatusCode);

        await using var db = Host.Db();
        Assert.Equal(3, await db.Executions.CountAsync(e => e.Kind == ExecutionKind.ToolTry, Ct));
        var job = await db.Jobs.SingleAsync(j => j.ExecutionId == attempt.Id, Ct);
        Assert.Equal((1, 100), (job.MaxAttempts, job.Priority));   // never repeated on its own, and ahead of a long run
        Assert.Contains("tool-try", (await db.AuditEvents.FirstAsync(a => a.Action == "execution.created" && a.EntityId == attempt.Id.ToString(), Ct)).Changes!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Jobs_are_not_retried_where_live_calls_may_change_data_and_the_error_tolerance_is_pinned()
    {
        var (owner, _) = await StockProjectAsync();
        async Task<ExecutionDto> CreateAsync(CreateExecutionRequest request)
        {
            var response = await owner.PostAsJsonAsync(Path, request, Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<ExecutionDto>(Ct))!;
        }

        var safe = await CreateAsync(Request([Agentic], models: ["qwen"]) with { MaxErrorRate = 0.25 });
        await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test/tool-policies/reserve_stock",
            new PutToolPolicyRequest("mutating", "allow", true), Ct);
        var live = await CreateAsync(Request([Agentic], models: ["qwen"]));
        var stubbed = Agentic.Replace("  assertions:", "  toolExecution: { mode: stub }\n  assertions:", StringComparison.Ordinal);
        var stub = await CreateAsync(Request([stubbed], models: ["qwen"]));
        await AssertProblemAsync(owner.PostAsJsonAsync(Path, Request([Agentic], models: ["qwen"]) with { MaxErrorRate = 1.5 }, Ct), 400, "invalid-max-error-rate");

        await using var db = Host.Db();
        async Task<(int Attempts, double Tolerance)> PinnedAsync(Guid id)
        {
            var m = JsonNode.Parse((await db.Executions.SingleAsync(e => e.Id == id, Ct)).Manifest)!;
            var job = await db.Jobs.SingleAsync(j => j.ExecutionId == id, Ct);
            Assert.Equal(job.MaxAttempts, m["maxAttempts"]!.GetValue<int>());
            return (job.MaxAttempts, m["maxErrorRate"]!.GetValue<double>());
        }

        Assert.Equal((3, 0.25), await PinnedAsync(safe.Id));
        Assert.Equal((1, 0.0), await PinnedAsync(live.Id));   // a re-run after a lost worker would repeat its tool calls
        Assert.Equal((3, 0.0), await PinnedAsync(stub.Id));   // stubbed: nothing live to repeat
    }

    [Fact]
    public async Task Cancelling_before_any_worker_claimed_ends_the_execution_at_once()
    {
        var (owner, _) = await StockProjectAsync();
        var execution = (await (await owner.PostAsJsonAsync(Path, Request([Protocol], trials: 3), Ct)).Content.ReadFromJsonAsync<ExecutionDto>(Ct))!;
        var cancelled = await (await owner.PostAsync($"{Path}/{execution.Id}/cancel", null, Ct)).Content.ReadFromJsonAsync<ExecutionDto>(Ct);
        Assert.Equal("cancelled", cancelled!.Status);
        Assert.NotNull(cancelled.CancelRequestedUtc);
        await AssertProblemAsync(owner.PostAsync($"{Path}/{execution.Id}/cancel", null, Ct), 400, "execution-finished");

        await using var db = Host.Db();
        Assert.All(await db.Jobs.Where(j => j.ExecutionId == execution.Id).ToListAsync(Ct), j => Assert.Equal(JobStatus.Cancelled, j.Status));
        Assert.All(await db.ExecutionItems.Where(i => i.ExecutionId == execution.Id).ToListAsync(Ct), i => Assert.Equal(ItemOutcome.Cancelled, i.Outcome));
    }

    [Fact]
    public async Task Without_the_cancel_permission_only_the_requesting_token_or_person_may_cancel()
    {
        var (owner, _) = await StockProjectAsync();
        var project = await ProjectAsync();
        async Task<string> CiTokenAsync(string name) => (await (await owner.PostAsJsonAsync("/api/v1/projects/stock/ci-tokens",
            new CreateTokenRequest(name, null, 30), Ct)).Content.ReadFromJsonAsync<CreatedToken>(Ct))!.Token;
        var pipeline = Host.WithBearer(await CiTokenAsync("pipeline"));
        var otherPipeline = Host.WithBearer(await CiTokenAsync("other"));
        async Task<ExecutionDto> StartAsync(HttpClient client) =>
            (await (await client.PostAsJsonAsync(Path, Request([Protocol]), Ct)).Content.ReadFromJsonAsync<ExecutionDto>(Ct))!;

        // CI Service has no executions.cancel: another pipeline's run, or a person's run, is refused; its own is not.
        var byPipeline = await StartAsync(pipeline);
        await AssertProblemAsync(otherPipeline.PostAsync($"{Path}/{byPipeline.Id}/cancel", null, Ct), 403, "permission-required");
        var byOwner = await StartAsync(owner);
        await AssertProblemAsync(pipeline.PostAsync($"{Path}/{byOwner.Id}/cancel", null, Ct), 403, "permission-required");
        var (viewer, _) = await Host.CallerWithRoleAsync("viewer", "viewer", project);
        await AssertProblemAsync(viewer.PostAsync($"{Path}/{byPipeline.Id}/cancel", null, Ct), 403, "permission-required");
        Assert.Equal("cancelled", (await (await pipeline.PostAsync($"{Path}/{byPipeline.Id}/cancel", null, Ct)).Content.ReadFromJsonAsync<ExecutionDto>(Ct))!.Status);

        // A person with executions.cancel stops anyone's run, including a pipeline's.
        var second = await StartAsync(pipeline);
        var (developer, _) = await Host.CallerWithRoleAsync("dev", "developer", project);
        Assert.Equal(HttpStatusCode.OK, (await developer.PostAsync($"{Path}/{second.Id}/cancel", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Executions_are_listed_newest_first_and_scoped_to_their_project()
    {
        var (owner, _) = await StockProjectAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++) ids.Add((await (await owner.PostAsJsonAsync(Path, Request([Protocol]), Ct)).Content.ReadFromJsonAsync<ExecutionDto>(Ct))!.Id);

        var first = (await owner.GetFromJsonAsync<ExecutionPage>(Path + "?limit=2", Ct))!;
        Assert.Equal([ids[2], ids[1]], first.Items.Select(e => e.Id));
        var rest = (await owner.GetFromJsonAsync<ExecutionPage>($"{Path}?limit=2&before={first.NextBefore:O}", Ct))!;
        Assert.Equal([ids[0]], rest.Items.Select(e => e.Id));
        Assert.Null(rest.NextBefore);

        var other = await Host.ProjectAsync("billing");
        var (billingOwner, _) = await Host.CallerWithRoleAsync("billing-owner", "project-owner", other);
        await AssertProblemAsync(billingOwner.GetAsync($"/api/v1/projects/billing/executions/{ids[0]}", Ct), 404, "execution-not-found");
    }

    private SqlServerFixture Sql { get; } = sql;

    private static CreateExecutionRequest Request(string[] scenarios, string[]? models = null, int? trials = null) =>
        new("inventory", "test", scenarios, models, null, trials, null, null);

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, CreateExecutionRequest request, string key)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, Path) { Content = JsonContent.Create(request) };
        message.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(message, Ct);
    }

    [Fact]
    public async Task A_stdio_environment_is_refused_for_central_execution()
    {
        var (owner, _) = await StockProjectAsync();
        await owner.PostAsJsonAsync("/api/v1/projects/stock/environments", new EnvironmentRequest("local", false), Ct);
        var put = await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/local", new PutServerEnvironmentRequest(
            new JsonObject { ["transport"] = "stdio", ["command"] = "inventory-mcp" }, "internal", null, null, "general"), Ct);
        Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync(Ct));   // registered for the CLI, which runs it locally
        await AssertProblemAsync(owner.PostAsJsonAsync(Path, new CreateExecutionRequest("inventory", "local", [Protocol], null, null, null, null, null), Ct),
            400, "stdio-not-central");
    }

    [Fact]
    public async Task A_discovery_is_a_scheduled_job_and_stdio_environments_are_refused()
    {
        var (owner, _) = await StockProjectAsync();
        await owner.PostAsJsonAsync("/api/v1/projects/stock/environments", new EnvironmentRequest("local", false), Ct);
        await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/local", new PutServerEnvironmentRequest(
            new JsonObject { ["transport"] = "stdio", ["command"] = "inventory-mcp" }, "internal", null, null, "general"), Ct);
        await AssertProblemAsync(owner.PostAsync("/api/v1/projects/stock/servers/inventory/environments/local/discoveries", null, Ct), 400, "stdio-not-central");

        var response = await owner.PostAsync("/api/v1/projects/stock/servers/inventory/environments/test/discoveries", null, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var discovery = (await response.Content.ReadFromJsonAsync<DiscoveryDto>(Ct))!;
        Assert.Equal(("pending", "inventory", "test"), (discovery.Status, discovery.Server, discovery.Environment));
        await using (var scope = Host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<Application.Dispatch.JobScheduler>().RunOnceAsync(Ct);

        await using var db = Host.Db();
        var row = await db.Discoveries.SingleAsync(Ct);
        var job = await db.Jobs.SingleAsync(j => j.Id == row.JobId, Ct);
        Assert.Equal((JobType.Discovery, JobStatus.Queued, (Guid?)null), (job.Type, job.Status, job.ExecutionId));
        Assert.Equal(1, await db.OutboxMessages.CountAsync(m => m.JobId == job.Id, Ct));
        Assert.Single(await db.AuditEvents.Where(a => a.Action == "discovery.requested").ToListAsync(Ct));
    }

    [Fact]
    public async Task Network_rules_are_validated_normalized_and_audited()
    {
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        await admin.PostAsJsonAsync("/api/v1/worker-pools", new CreateWorkerPoolRequest("orders-zone", "Orders", "orders"), Ct);
        const string rules = "/api/v1/network-rules";
        foreach (var (request, code) in new[]
        {
            (new CreateNetworkRuleRequest("mcp", null, null, null, null, null), "one-target"),
            (new CreateNetworkRuleRequest("mcp", null, "a.example.com", "10.0.0.0/8", null, null), "one-target"),
            (new CreateNetworkRuleRequest("mcp", null, "*", null, null, null), "invalid-host-pattern"),
            (new CreateNetworkRuleRequest("mcp", null, "*.com", null, null, null), "invalid-host-pattern"),
            (new CreateNetworkRuleRequest("mcp", null, "bad host", null, null, null), "invalid-host-pattern"),
            (new CreateNetworkRuleRequest("mcp", null, null, "10.1.2.3/16", null, null), "invalid-cidr"),
            (new CreateNetworkRuleRequest("mcp", null, null, "0.0.0.0/0", null, null), "invalid-cidr"),
            (new CreateNetworkRuleRequest("mcp", null, "a.example.com", null, "0", null), "invalid-ports"),
            (new CreateNetworkRuleRequest("mcp", null, "a.example.com", null, "443,x", null), "invalid-ports"),
            (new CreateNetworkRuleRequest("ftp", null, "a.example.com", null, null, null), "invalid-purpose"),
        })
            await AssertProblemAsync(admin.PostAsJsonAsync(rules, request, Ct), 400, code);
        await AssertProblemAsync(admin.PostAsJsonAsync(rules, new CreateNetworkRuleRequest("mcp", "nope", "a.example.com", null, null, null), Ct), 404, "worker-pool-not-found");

        var orders = await (await admin.PostAsJsonAsync(rules, new CreateNetworkRuleRequest("mcp", "orders-zone", "*.Orders.Example.com", null, "8443, 443", null), Ct))
            .Content.ReadFromJsonAsync<NetworkRuleDto>(Ct);
        Assert.Equal(("orders-zone", "*.orders.example.com", "443,8443", false), (orders!.WorkerPool, orders.HostPattern, orders.Ports, orders.AllowHttp));
        var llm = await (await admin.PostAsJsonAsync(rules, new CreateNetworkRuleRequest("llm", null, null, "10.20.0.0/16", "*", true), Ct))
            .Content.ReadFromJsonAsync<NetworkRuleDto>(Ct);
        Assert.Equal(("10.20.0.0/16", "*", true, null), (llm!.Cidr, llm.Ports, llm.AllowHttp, llm.WorkerPool));
        var other = await (await admin.PostAsJsonAsync(rules, new CreateNetworkRuleRequest("mcp", null, "other.example.com", null, null, null), Ct))
            .Content.ReadFromJsonAsync<NetworkRuleDto>(Ct);
        Assert.Equal(3, (await admin.GetFromJsonAsync<List<NetworkRuleDto>>(rules, Ct))!.Count);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{rules}/{other!.Id}", Ct)).StatusCode);
        await AssertProblemAsync(admin.DeleteAsync($"{rules}/{other.Id}", Ct), 404, "network-rule-not-found");
        Assert.Equal(2, (await admin.GetFromJsonAsync<List<NetworkRuleDto>>(rules, Ct))!.Count);
        await using var db = Host.Db();
        Assert.Equal(3, await db.AuditEvents.CountAsync(a => a.Action == "network-rule.created", Ct));
        Assert.Equal(1, await db.AuditEvents.CountAsync(a => a.Action == "network-rule.deleted", Ct));
    }

    private async Task<Domain.Workspace.Project> ProjectAsync()
    {
        await using var db = Host.Db();
        return await db.Projects.SingleAsync(p => p.Key == "stock", Ct);
    }

    /// <summary>Project "stock" (internal) with server "inventory" in environment "test" on pool "general", and model configurations.</summary>
    private async Task<(HttpClient Owner, Domain.Iam.User User)> StockProjectAsync(ApiHost? on = null, string environmentClassification = "internal")
    {
        var host = on ?? Host;
        var project = await host.ProjectAsync("stock");
        var (owner, user) = await host.CallerWithRoleAsync("owner", "project-owner", project);
        var (admin, _) = await host.CallerWithRoleAsync("admin", "platform-admin");
        await admin.PostAsJsonAsync("/api/v1/worker-pools", new CreateWorkerPoolRequest("general", "General", "dmz"), Ct);
        await admin.PostAsJsonAsync("/api/v1/model-providers", new CreateProviderRequest("local", "ollama", null, null, "on-prem", "restricted"), Ct);
        await admin.PostAsJsonAsync("/api/v1/model-providers", new CreateProviderRequest("cloud", "anthropic", null, "KEY", "external", "internal"), Ct);
        var qwen = await (await admin.PostAsJsonAsync("/api/v1/model-providers/local/models", new AllowModelRequest("qwen3:8b", null, null), Ct)).Content.ReadFromJsonAsync<AllowedModelDto>(Ct);
        var claude = await (await admin.PostAsJsonAsync("/api/v1/model-providers/cloud/models", new AllowModelRequest("claude-opus-5-5", null, null), Ct)).Content.ReadFromJsonAsync<AllowedModelDto>(Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/model-configurations", new CreateModelConfigurationRequest("qwen", qwen!.Id, null), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/model-configurations", new CreateModelConfigurationRequest("cloud", claude!.Id, null), Ct);

        await owner.PostAsJsonAsync("/api/v1/projects/stock/environments", new EnvironmentRequest("test", false), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("inventory", "Inventory"), Ct);
        var put = await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test", new PutServerEnvironmentRequest(
            new JsonObject { ["transport"] = "streamable-http", ["url"] = "https://stock.test/mcp", ["auth"] = new JsonObject { ["type"] = "bearer", ["token"] = "${secret:STOCK}" } },
            environmentClassification, null, null, "general"), Ct);
        Assert.Equal("general", (await put.Content.ReadFromJsonAsync<ServerEnvironmentDto>(Ct))!.WorkerPool);
        await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test/tool-policies/get_stock", new PutToolPolicyRequest("read-only", "allow", true), Ct);
        return (owner, user);
    }
}
