using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using McpSentinel.Application.Dispatch;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Models;
using McpSentinel.Contracts.Secrets;
using McpSentinel.Contracts.Workers;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Execution;
using McpSentinel.Infrastructure.Tests;
using McpSentinel.Scenarios;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static McpSentinel.Api.Tests.ApiTokenTests;

namespace McpSentinel.Api.Tests;

/// <summary>The worker protocol (/internal/v1, ARCHITECTURE §8.2): worker identity, claim, lease, secrets, results, completion.</summary>
public sealed class WorkerProtocolTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private const string Protocol = """
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: inventory.protocol, title: Core conformance, category: protocol, type: negative }
        spec:
          server: inventory
          protocol: { rules: [PROTO-J-001] }
          assertions:
            - { id: ids-match, type: protocol-rule, rule: PROTO-J-001 }
        """;

    private const string Agentic = """
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: inventory.lookup, title: Stock lookup uses get_stock, category: agentic, type: tool-selection }
        spec:
          server: inventory
          input: { prompt: "How many AB-1234 are in stock in IST?" }
          assertions:
            - { id: uses-get-stock, type: tool-selected, tool: get_stock }
        """;

    private SqlServerFixture Sql { get; } = sql;

    [Fact]
    public async Task People_and_workers_are_kept_apart()
    {
        await using var host = await HostAsync();
        var worker = WorkerClient(host);
        Assert.Equal(HttpStatusCode.Unauthorized, (await worker.GetAsync("/api/v1/me", Ct)).StatusCode);
        var person = host.WithBearer(Idp.AccessToken(new IdpUser("ayse", "Ayşe")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await person.PostAsJsonAsync("/internal/v1/workers/register", Register("general"), Ct)).StatusCode);
        var stranger = host.WithBearer(Idp.AccessToken(new IdpUser("svc", "svc"), client: "other-app", roles: ["sentinel-worker"]));
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.PostAsJsonAsync("/internal/v1/workers/register", Register("general"), Ct)).StatusCode);
        var roleless = host.WithBearer(Idp.AccessToken(new IdpUser("svc", "svc"), client: "sentinel-worker"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await roleless.PostAsJsonAsync("/internal/v1/workers/register", Register("general"), Ct)).StatusCode);
    }

    [Fact]
    public async Task Criteria_results_show_each_criterion_per_trial_with_expected_and_actual()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host);
        const string WithCriteria = """
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: inventory.read, title: Read stock, category: functional, type: functional }
            spec:
              server: inventory
              acceptanceCriteria:
                - { id: ac-call, text: The stock can be read., verifiedBy: [read-ok] }
                - { id: ac-quantity, text: The quantity is 18., verifiedBy: [read-ok, quantity] }
                - { id: ac-tone, text: Reads naturally., verification: manual }
              steps:
                - id: read
                  call: get_stock
                  assertions:
                    - { id: read-ok, type: execution-succeeded }
                    - { id: quantity, type: result-contains, expected: "18" }
            """;
        var execution = await RunAsync(owner, [WithCriteria], trials: 3);
        await ScheduleAsync(host);
        // Trial 1 meets everything; trial 2 reads 17; trial 3 errors (not an evaluation of the criteria).
        var outcomes = new Queue<(string Outcome, string Quantity, string? Message)>([("passed", "passed", null), ("failed", "failed", "expected \"18\", got \"17\""), ("errored", "errored", null)]);
        await using (var db = host.Db())
        {
            foreach (var jobId in await db.Jobs.Where(j => j.ExecutionId == execution.Id).OrderBy(j => j.CreatedUtc).Select(j => j.Id).ToListAsync(Ct))
            {
                var (package, worker) = await ClaimAsync(host, jobId);
                foreach (var item in package.Items.OrderBy(i => i.Trial))
                {
                    var (outcome, quantity, message) = outcomes.Dequeue();
                    var result = new ItemResultRequest(package.JobId, package.LeaseToken, outcome, 10, null, null,
                        [new AssertionOutcome("read-ok", "execution-succeeded", true, outcome == "errored" ? "errored" : "passed", null),
                         new AssertionOutcome("quantity", "result-contains", true, quantity, message)], null);
                    Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/items/{item.ItemId}/results", result, Ct)).StatusCode);
                }

                await worker.PostAsJsonAsync($"/internal/v1/jobs/{jobId}/complete", new CompleteJobRequest(package.LeaseToken, null), Ct);
            }
        }

        var criteria = (await owner.GetFromJsonAsync<ExecutionCriteriaDto>($"/api/v1/projects/stock/executions/{execution.Id}/criteria", Ct))!;
        var scenario = Assert.Single(criteria.Scenarios);
        Assert.Equal(("inventory.read", 0), (scenario.Scenario, scenario.TargetOrdinal));
        Assert.Equal([("ac-call", "passed", 2, 2), ("ac-quantity", "partial", 1, 2), ("ac-tone", "manual", 0, 0)],
            scenario.Criteria.Select(c => (c.Id, c.Outcome, c.TrialsMet, c.TrialsEvaluated)));
        var quantityCheck = scenario.Criteria[1].Checks.Single(c => c.Assertion == "quantity");
        Assert.Equal([(1, "passed", (string?)null), (2, "failed", "expected \"18\", got \"17\"")], quantityCheck.Trials.Select(t => (t.Trial, t.Outcome, t.Message)));
        Assert.Equal(("result-contains", true), (quantityCheck.Type, quantityCheck.Blocking));
    }

    [Fact]
    public async Task A_worker_registers_only_for_pools_its_client_may_serve()
    {
        await using var host = await HostAsync();
        var (_, admin) = await SetUpAsync(host);
        await admin.PostAsJsonAsync("/api/v1/worker-pools", new CreateWorkerPoolRequest("orders-zone", "Orders", "orders"), Ct);
        var worker = WorkerClient(host);
        await AssertProblemAsync(worker.PostAsJsonAsync("/internal/v1/workers/register", Register("orders-zone"), Ct), 403, "pool-not-allowed");
        var registered = await (await worker.PostAsJsonAsync("/internal/v1/workers/register", Register("general"), Ct)).Content.ReadFromJsonAsync<RegisteredWorker>(Ct);
        Assert.Equal(("general", 60, 15), (registered!.Pool, registered.LeaseSeconds, registered.HeartbeatSeconds));
    }

    [Fact]
    public async Task The_token_broker_grants_one_refresh_at_a_time_caches_the_access_token_and_keeps_the_rotated_credential()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host);
        const string path = "/api/v1/projects/stock/servers/inventory";
        async Task ReconnectAsync(JsonObject auth)
        {
            var environment = (await owner.GetFromJsonAsync<ServerDto>(path, Ct))!.Environments.Single();
            var request = new HttpRequestMessage(HttpMethod.Put, path + "/environments/test")
            {
                Content = JsonContent.Create(new PutServerEnvironmentRequest(new JsonObject { ["transport"] = "streamable-http", ["url"] = "https://stock.test/mcp", ["auth"] = auth },
                    "internal", null, 10, "general")),
            };
            request.Headers.IfMatch.ParseAdd(environment.ETag);
            Assert.True((await owner.SendAsync(request, Ct)).IsSuccessStatusCode);
        }

        await ReconnectAsync(new JsonObject { ["type"] = "oauth", ["refreshToken"] = "${secret:STOCK}" });
        await owner.PostAsJsonAsync($"{path}/environments/test/secret-bindings", new BindSecretRequest("STOCK"), Ct);
        var execution = await RunAsync(owner, [Protocol]);
        await ScheduleAsync(host);
        var (package, worker) = await ClaimAsync(host, await QueuedJobAsync(host, execution.Id));
        string Token(string name = "STOCK") => $"/internal/v1/jobs/{package.JobId}/oauth/{name}/token";

        // The refresh credential is never released to the job; the broker hands it out with a grant only.
        Assert.Empty(package.SecretNames);
        Assert.DoesNotContain("STOCK", (await ReadAsync<SecretValues>(worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/secrets", new LeaseRequest(package.LeaseToken), Ct))).Values.Keys);
        var granted = await ReadAsync<OAuthTokenResponse>(worker.PostAsJsonAsync(Token(), new LeaseRequest(package.LeaseToken), Ct));
        Assert.Equal(("s3cr3t-value", (string?)null), (granted.Credential, granted.AccessToken));
        await AssertProblemAsync(worker.PostAsJsonAsync(Token(), new LeaseRequest(package.LeaseToken), Ct), 409, "token-refresh-in-progress");   // single flight
        await AssertProblemAsync(worker.PostAsJsonAsync(Token("OTHER"), new LeaseRequest(package.LeaseToken), Ct), 403, "oauth-not-for-job");
        await AssertProblemAsync(worker.PostAsJsonAsync(Token(), new LeaseRequest(Guid.NewGuid()), Ct), 409, "lease-lost");
        await AssertProblemAsync(worker.PostAsJsonAsync(Token() + "/complete",
            new OAuthTokenCompletion(package.LeaseToken, Guid.NewGuid(), "acc", DateTime.UtcNow.AddMinutes(10), null, null), Ct), 409, "oauth-grant-stale");

        // Completed: the rotated credential is the secret's next version; the access token is served from the cache.
        const string rotated = """{"resource":"https://stock.test/mcp","issuer":"https://as/","tokenEndpoint":"https://as/token","clientId":"c","refreshToken":"rotated-1"}""";
        Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync(Token() + "/complete",
            new OAuthTokenCompletion(package.LeaseToken, granted.GrantId!.Value, "access-1", DateTime.UtcNow.AddMinutes(10), rotated, null), Ct)).StatusCode);
        var cached = await ReadAsync<OAuthTokenResponse>(worker.PostAsJsonAsync(Token(), new LeaseRequest(package.LeaseToken), Ct));
        Assert.Equal(("access-1", (Guid?)null, (string?)null), (cached.AccessToken, cached.GrantId, cached.Credential));
        await using (var db = host.Db())
        {
            Assert.Equal(2, (await db.Secrets.SingleAsync(x => x.Name == "STOCK", Ct)).Version);
            Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "secret.rotated" && e.Changes!.Contains("oauth-refresh-token-rotation"), Ct));
            await db.OAuthTokenStates.ExecuteUpdateAsync(u => u.SetProperty(x => x.AccessTokenExpiresUtc, DateTime.UtcNow.AddSeconds(30)), Ct);   // under a minute left
        }

        // Almost expired: a new grant, with the rotated credential; a refused sign-in is then remembered.
        var regranted = await ReadAsync<OAuthTokenResponse>(worker.PostAsJsonAsync(Token(), new LeaseRequest(package.LeaseToken), Ct));
        Assert.Equal(rotated, regranted.Credential);
        Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync(Token() + "/complete",
            new OAuthTokenCompletion(package.LeaseToken, regranted.GrantId!.Value, null, null, null, "invalid_grant"), Ct)).StatusCode);
        await AssertProblemAsync(worker.PostAsJsonAsync(Token(), new LeaseRequest(package.LeaseToken), Ct), 409, "oauth-sign-in-invalid");

        // A person stores a new credential (a new secret version): the broker starts over.
        await owner.PutAsJsonAsync("/api/v1/projects/stock/secrets/STOCK", new PutSecretRequest("new-sign-in", null), Ct);
        Assert.Equal("new-sign-in", (await ReadAsync<OAuthTokenResponse>(worker.PostAsJsonAsync(Token(), new LeaseRequest(package.LeaseToken), Ct))).Credential);
    }

    [Fact]
    public async Task An_operator_drains_disables_and_reactivates_a_worker_which_learns_it_at_its_heartbeat()
    {
        await using var host = await HostAsync();
        var (owner, admin) = await SetUpAsync(host);
        var draining = await RegisterAsync(host);
        var other = await RegisterAsync(host);
        var execution = await RunAsync(owner, [Protocol]);
        await ScheduleAsync(host);
        var jobId = await QueuedJobAsync(host, execution.Id);

        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/workers", Ct)).StatusCode);   // workers.manage is global
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsync($"/api/v1/workers/{draining}/drain", null, Ct)).StatusCode);
        var listed = await ReadAsync<List<WorkerDto>>(admin.GetAsync("/api/v1/workers", Ct));
        Assert.Equal([(draining, "general", "active", true), (other, "general", "active", true)],
            listed.Select(w => (w.Id, w.Pool, w.Status, w.Live)).OrderBy(w => w.Id == other));

        // Drained: its heartbeat says so (the worker stops consuming), and a claim is refused at once.
        var drained = await ReadAsync<WorkerDto>(admin.PostAsync($"/api/v1/workers/{draining}/drain", null, Ct));
        Assert.Equal("draining", drained.Status);
        Assert.Equal("draining", (await ReadAsync<WorkerHeartbeatResponse>(WorkerClient(host).PostAsJsonAsync($"/internal/v1/workers/{draining}/heartbeat", new WorkerHeartbeatRequest(0), Ct))).Status);
        await AssertProblemAsync(WorkerClient(host).PostAsJsonAsync($"/internal/v1/jobs/{jobId}/claim", new ClaimJobRequest(draining), Ct), 409, "worker-not-active");
        Assert.Equal("disabled", (await ReadAsync<WorkerDto>(admin.PostAsync($"/api/v1/workers/{draining}/disable", null, Ct))).Status);
        await AssertProblemAsync(WorkerClient(host).PostAsJsonAsync($"/internal/v1/jobs/{jobId}/claim", new ClaimJobRequest(draining), Ct), 409, "worker-not-active");

        // Reactivated: it claims again, and the list shows the running job.
        Assert.Equal("active", (await ReadAsync<WorkerDto>(admin.PostAsync($"/api/v1/workers/{draining}/activate", null, Ct))).Status);
        Assert.Equal("active", (await ReadAsync<WorkerHeartbeatResponse>(WorkerClient(host).PostAsJsonAsync($"/internal/v1/workers/{draining}/heartbeat", new WorkerHeartbeatRequest(1), Ct))).Status);
        Assert.Equal(HttpStatusCode.OK, (await WorkerClient(host).PostAsJsonAsync($"/internal/v1/jobs/{jobId}/claim", new ClaimJobRequest(draining), Ct)).StatusCode);
        var running = (await ReadAsync<List<WorkerDto>>(admin.GetAsync("/api/v1/workers", Ct))).Single(w => w.Id == draining);
        Assert.Equal((1, 1), (running.RunningJobs, running.CurrentLoad));

        // A worker that stopped heartbeating is listed as not live, after the live ones; long gone ones drop out of the window.
        await using (var db = host.Db())
        {
            await db.Workers.Where(w => w.Id == other).ExecuteUpdateAsync(u => u.SetProperty(w => w.LastHeartbeatUtc, DateTime.UtcNow.AddMinutes(-5)), Ct);
        }

        Assert.Equal([(draining, true), (other, false)], (await ReadAsync<List<WorkerDto>>(admin.GetAsync("/api/v1/workers", Ct))).Select(w => (w.Id, w.Live)));
        await using (var db = host.Db())
        {
            await db.Workers.Where(w => w.Id == other).ExecuteUpdateAsync(u => u.SetProperty(w => w.LastHeartbeatUtc, DateTime.UtcNow.AddDays(-2)), Ct);
        }

        Assert.Equal([draining], (await ReadAsync<List<WorkerDto>>(admin.GetAsync("/api/v1/workers", Ct))).Select(w => w.Id));
        Assert.Equal([draining, other], (await ReadAsync<List<WorkerDto>>(admin.GetAsync("/api/v1/workers?hours=72", Ct))).Select(w => w.Id));
        await AssertProblemAsync(admin.GetAsync("/api/v1/workers?hours=0", Ct), 400, "hours-invalid");
        await AssertProblemAsync(admin.PostAsync($"/api/v1/workers/{Guid.NewGuid()}/drain", null, Ct), 404, "worker-not-found");
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/v1/workers/{draining}/delete", null, Ct)).StatusCode);

        // Removing a registration: refused while the worker is alive; a gone one leaves the list and never comes back.
        await AssertProblemAsync(admin.DeleteAsync($"/api/v1/workers/{draining}", Ct), 409, "worker-live");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/workers/{other}", Ct)).StatusCode);   // no heartbeat for two days
        Assert.DoesNotContain(other, (await ReadAsync<List<WorkerDto>>(admin.GetAsync("/api/v1/workers?hours=72", Ct))).Select(w => w.Id));
        await AssertProblemAsync(admin.PostAsync($"/api/v1/workers/{other}/activate", null, Ct), 404, "worker-not-found");

        await using (var db = host.Db())
        {
            Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "worker.removed", Ct));
            Assert.Equal(["worker.activated", "worker.disabled", "worker.drained"],
                (await db.AuditEvents.Where(e => e.Action.StartsWith("worker.") && e.Action != "worker.registered" && e.Action != "worker.removed").Select(e => e.Action).ToListAsync(Ct)).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public async Task A_server_that_does_not_answer_is_shown_down_and_its_tests_are_refused_until_it_answers()
    {
        await using var host = await HostAsync();
        var (owner, admin) = await SetUpAsync(host);
        var worker = WorkerClient(host);
        var id = await RegisterAsync(host);
        async Task<DueServerChecks> DueAsync() => (await (await worker.PostAsJsonAsync($"/internal/v1/workers/{id}/server-checks/due", new { }, Ct)).Content.ReadFromJsonAsync<DueServerChecks>(Ct))!;
        async Task ReportAsync(Guid environment, string url, string? error) => Assert.Equal(HttpStatusCode.NoContent,
            (await worker.PostAsJsonAsync($"/internal/v1/workers/{id}/server-checks", new ServerCheckResults([new(environment, url, error)]), Ct)).StatusCode);
        async Task<ServerHealthDto> HealthAsync() =>
            (await owner.GetFromJsonAsync<ServerDto>("/api/v1/projects/stock/servers/inventory", Ct))!.Environments.Single().Health!;
        async Task AgeAsync(int seconds)
        {
            await using var db = host.Db();
            await db.ServerChecks.ExecuteUpdateAsync(s => s.SetProperty(c => c.CheckedUtc, c => c.CheckedUtc.AddSeconds(-seconds)), Ct);
        }

        Task<HttpResponseMessage> TryRunAsync() =>
            owner.PostAsJsonAsync("/api/v1/projects/stock/executions", new CreateExecutionRequest("inventory", "test", [Protocol], null, null, 1, null, null), Ct);

        Assert.Equal("unknown", (await HealthAsync()).Status);
        Assert.Equal("unknown", (await HealthAsync()).Status);
        var due = Assert.Single((await DueAsync()).Servers);
        Assert.Equal("https://stock.test/mcp", due.Url);

        // Down: shown with the reason, and a run is refused before anything is created.
        await ReportAsync(due.ServerEnvironmentId, due.Url, "Connection refused");
        var down = await HealthAsync();
        Assert.Equal(("down", "Connection refused"), (down.Status, down.Error));
        Assert.Empty((await DueAsync()).Servers);   // looked at just now
        var refused = await TryRunAsync();
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("server-unreachable", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        await using (var db = host.Db()) Assert.Equal(0, await db.Executions.CountAsync(Ct));

        // Since when it is down does not move with every check.
        await AgeAsync(30);
        Assert.Single((await DueAsync()).Servers);
        await ReportAsync(due.ServerEnvironmentId, due.Url, "Connection refused");
        Assert.Equal(down.SinceUtc, (await HealthAsync()).SinceUtc);

        // An answer about another address says nothing about this one.
        await ReportAsync(due.ServerEnvironmentId, "https://elsewhere.test/mcp", null);
        Assert.Equal("down", (await HealthAsync()).Status);

        // It answers again: up, and tests run. Without a recent check nothing is known, and nothing refused.
        await ReportAsync(due.ServerEnvironmentId, due.Url, null);
        Assert.Equal(("up", (string?)null), ((await HealthAsync()).Status, (await HealthAsync()).Error));
        Assert.Equal(HttpStatusCode.Created, (await TryRunAsync()).StatusCode);
        await ReportAsync(due.ServerEnvironmentId, due.Url, "Connection refused");
        await AgeAsync(600);
        Assert.Equal("unknown", (await HealthAsync()).Status);
        Assert.Equal(HttpStatusCode.Created, (await TryRunAsync()).StatusCode);

        // A person cannot report a check, and deleting a server deletes its checks.
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.PostAsJsonAsync($"/internal/v1/workers/{id}/server-checks/due", new { }, Ct)).StatusCode);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("spare", "Spare"), Ct);
        await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/spare/environments/test", new PutServerEnvironmentRequest(
            new JsonObject { ["transport"] = "streamable-http", ["url"] = "https://spare.test/mcp" }, "internal", null, 1, "general"), Ct);
        var spare = Assert.Single((await DueAsync()).Servers, s => s.Url == "https://spare.test/mcp");
        await ReportAsync(spare.ServerEnvironmentId, spare.Url, null);
        var deleted = await owner.DeleteAsync("/api/v1/projects/stock/servers/spare", Ct);
        Assert.True(deleted.IsSuccessStatusCode, await deleted.Content.ReadAsStringAsync(Ct));
        await using (var db = host.Db()) Assert.Equal(1, await db.ServerChecks.CountAsync(Ct));
    }

    [Fact]
    public async Task A_job_is_claimed_exactly_once_and_its_package_runs_through_the_engine_loader()
    {
        await using var host = await HostAsync();
        var (owner, admin) = await SetUpAsync(host);
        await admin.PostAsJsonAsync("/api/v1/worker-pools", new CreateWorkerPoolRequest("orders-zone", "Orders", "orders"), Ct);
        foreach (var rule in new[]
        {
            new CreateNetworkRuleRequest("mcp", "general", "stock.test", null, null, null),
            new CreateNetworkRuleRequest("llm", null, null, "10.20.0.0/16", "11434", true),
            new CreateNetworkRuleRequest("mcp", "orders-zone", "*.orders.example.com", null, null, null),   // another pool's: not in the package
        })
            Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/network-rules", rule, Ct)).StatusCode);
        await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test/tool-policies/delete_stock",
            new PutToolPolicyRequest("destructive", "block", false), Ct);
        var execution = await RunAsync(owner, [Protocol, Agentic], models: ["qwen"]);
        // Pinned in the manifest: a policy changed after creation does not change this execution.
        await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test/tool-policies/delete_stock",
            new PutToolPolicyRequest("destructive", "stub", false), Ct);
        await ScheduleAsync(host);
        var workers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => RegisterAsync(host)));
        var jobId = await QueuedJobAsync(host, execution.Id, agentic: true);

        var claims = await Task.WhenAll(workers.Select(w => WorkerClient(host).PostAsJsonAsync($"/internal/v1/jobs/{jobId}/claim", new ClaimJobRequest(w), Ct)));
        Assert.Equal(1, claims.Count(c => c.StatusCode == HttpStatusCode.OK));
        Assert.All(claims.Where(c => c.StatusCode != HttpStatusCode.OK), c => Assert.Equal(HttpStatusCode.Conflict, c.StatusCode));
        var package = (await claims.Single(c => c.StatusCode == HttpStatusCode.OK).Content.ReadFromJsonAsync<JobPackage>(Ct))!;

        Assert.Equal((1, "test"), (package.Attempt, package.Environment));
        var project = DocumentLoader.LoadProject(package.Project.ToJsonString(), "package");
        Assert.True(project.Succeeded, string.Join("; ", project.Errors));
        Assert.Equal("qwen.v1", Assert.Single(project.Value!.Document.Models).Key);
        // The project's default: the model is told the server's instructions, as MCP hosts do.
        Assert.Equal("prepend", Assert.Single(project.Value.Document.AgentProfiles).ServerInstructions);
        Assert.Equal("${secret:STOCK}", project.Value.Document.Servers[0].Environments["test"].Auth!.Token);
        var item = Assert.Single(package.Items);
        Assert.Equal("qwen.v1", item.Target);
        Assert.True(DocumentLoader.LoadScenario(item.Scenario.ToJsonString(), "item").Succeeded);
        Assert.Equal(["STOCK"], package.SecretNames);
        Assert.DoesNotContain("s3cr3t", package.Project.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(
            [new JobEgressRule("llm", null, "10.20.0.0/16", "11434", true), new JobEgressRule("mcp", "stock.test", null, "443", false)],
            package.Egress.OrderBy(r => r.Purpose, StringComparer.Ordinal));
        Assert.Equal("block", package.ToolPolicies.DefaultAction);   // SECURITY §11: unclassified tools are blocked unless an owner allows them
        Assert.Equal(new JobToolPolicy("delete_stock", "block", false), Assert.Single(package.ToolPolicies.Tools));

        await using var db = host.Db();
        Assert.Equal((JobStatus.Running, 1), await db.Jobs.Where(j => j.Id == jobId).Select(j => ValueTuple.Create(j.Status, j.Attempt)).SingleAsync(Ct));
        Assert.Equal(AttemptStatus.Running, (await db.Attempts.SingleAsync(a => a.ExecutionItemId == item.ItemId, Ct)).Status);
    }

    [Fact]
    public async Task Workers_of_another_pool_or_not_active_cannot_claim()
    {
        await using var host = await HostAsync(pools: "*");
        var (owner, admin) = await SetUpAsync(host);
        await admin.PostAsJsonAsync("/api/v1/worker-pools", new CreateWorkerPoolRequest("orders-zone", "Orders", "orders"), Ct);
        var execution = await RunAsync(owner, [Protocol]);
        await ScheduleAsync(host);
        var jobId = await QueuedJobAsync(host, execution.Id);
        var ordersWorker = (await (await WorkerClient(host).PostAsJsonAsync("/internal/v1/workers/register", Register("orders-zone"), Ct)).Content.ReadFromJsonAsync<RegisteredWorker>(Ct))!.WorkerId;
        await AssertProblemAsync(WorkerClient(host).PostAsJsonAsync($"/internal/v1/jobs/{jobId}/claim", new ClaimJobRequest(ordersWorker), Ct), 403, "wrong-pool");

        var draining = await RegisterAsync(host);
        await using (var db = host.Db())
        {
            (await db.Workers.SingleAsync(w => w.Id == draining, Ct)).Drain();
            await db.SaveChangesAsync(Ct);
        }

        await AssertProblemAsync(WorkerClient(host).PostAsJsonAsync($"/internal/v1/jobs/{jobId}/claim", new ClaimJobRequest(draining), Ct), 409, "worker-not-active");
        var beat = await (await WorkerClient(host).PostAsJsonAsync($"/internal/v1/workers/{draining}/heartbeat", new WorkerHeartbeatRequest(0), Ct)).Content.ReadFromJsonAsync<WorkerHeartbeatResponse>(Ct);
        Assert.Equal("draining", beat!.Status);
    }

    [Fact]
    public async Task The_lease_is_extended_reports_cancellation_and_is_lost_after_the_reaper()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host);
        var execution = await RunAsync(owner, [Protocol], trials: 2);
        await ScheduleAsync(host);
        var (package, worker) = await ClaimAsync(host, await QueuedJobAsync(host, execution.Id));

        var beat = await (await worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/heartbeat", new LeaseRequest(package.LeaseToken), Ct)).Content.ReadFromJsonAsync<LeaseResponse>(Ct);
        Assert.False(beat!.CancelRequested);
        Assert.True(beat.LeaseExpiresUtc >= package.LeaseExpiresUtc);
        await AssertProblemAsync(worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/heartbeat", new LeaseRequest(Guid.NewGuid()), Ct), 409, "lease-lost");

        await owner.PostAsync($"/api/v1/projects/stock/executions/{execution.Id}/cancel", null, Ct);
        beat = await (await worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/heartbeat", new LeaseRequest(package.LeaseToken), Ct)).Content.ReadFromJsonAsync<LeaseResponse>(Ct);
        Assert.True(beat!.CancelRequested);

        // The worker went silent; the reaper takes the job back; the old worker's late result is refused.
        await using (var db = host.Db())
            await db.Database.ExecuteSqlAsync($"UPDATE execution.Jobs SET LeaseExpiresUtc = DATEADD(minute, -1, SYSUTCDATETIME()) WHERE Id = {package.JobId}", Ct);
        await using (var scope = host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<Reaper>().RunOnceAsync(Ct);
        await AssertProblemAsync(worker.PostAsJsonAsync($"/internal/v1/items/{package.Items[0].ItemId}/results",
            Result(package, "passed"), Ct), 409, "lease-lost");
    }

    [Fact]
    public async Task Secrets_are_released_only_for_the_jobs_bound_targets_and_audited_by_name()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host);
        var execution = await RunAsync(owner, [Protocol]);
        await ScheduleAsync(host);
        var (package, worker) = await ClaimAsync(host, await QueuedJobAsync(host, execution.Id));

        await AssertProblemAsync(worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/secrets", new LeaseRequest(package.LeaseToken), Ct), 403, "secret-not-bound");
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test/secret-bindings", new BindSecretRequest("STOCK"), Ct);
        var secrets = await (await worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/secrets", new LeaseRequest(package.LeaseToken), Ct)).Content.ReadFromJsonAsync<SecretValues>(Ct);
        Assert.Equal("s3cr3t-value", secrets!.Values["STOCK"]);
        await AssertProblemAsync(worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/secrets", new LeaseRequest(Guid.NewGuid()), Ct), 409, "lease-lost");

        await using var db = host.Db();
        var released = await db.AuditEvents.SingleAsync(e => e.Action == "secret.released", Ct);
        Assert.Equal((Domain.Audit.ActorType.Worker, "sentinel-worker"), (released.ActorType, released.ActorId));
        Assert.Contains("STOCK", released.Changes, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t-value", string.Join("", await db.AuditEvents.Select(e => e.Changes ?? "").ToListAsync(Ct)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Results_are_recorded_once_and_the_execution_completes_when_every_item_is_done()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host);
        var execution = await RunAsync(owner, [Protocol], trials: 2);
        await ScheduleAsync(host);
        await using var db0 = host.Db();
        var jobs = await db0.Jobs.Where(j => j.ExecutionId == execution.Id).Select(j => j.Id).ToListAsync(Ct);

        // First job: a result with evidence, posted twice (a retry after a timeout), then completed.
        var (first, worker) = await ClaimAsync(host, jobs[0]);
        var evidence = new JsonObject { ["outcome"] = "passed", ["note"] = "Türkçe karakterler: ığüşöç" };
        var result = Result(first, "passed", evidence);
        Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/items/{first.Items[0].ItemId}/results", result, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/items/{first.Items[0].ItemId}/results", result, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/jobs/{first.JobId}/complete", new CompleteJobRequest(first.LeaseToken, null), Ct)).StatusCode);

        // Second job: the harness fails before any result.
        var (second, worker2) = await ClaimAsync(host, jobs[1]);
        Assert.Equal(HttpStatusCode.NoContent, (await worker2.PostAsJsonAsync($"/internal/v1/jobs/{second.JobId}/complete",
            new CompleteJobRequest(second.LeaseToken, "MCP server unreachable"), Ct)).StatusCode);

        await using (var before = host.Db())
            Assert.Equal(ExecutionStatus.Finalizing, (await before.Executions.SingleAsync(x => x.Id == execution.Id, Ct)).Status);   // every item terminal
        Assert.Equal(1, await FinalizeAsync(host));
        Assert.Equal(0, await FinalizeAsync(host));   // once

        await using var db = host.Db();
        var e = await db.Executions.SingleAsync(x => x.Id == execution.Id, Ct);
        Assert.Equal((ExecutionStatus.Completed, 2, 1, 1), (e.Status, e.CompletedItems, e.PassedItems, e.ErroredItems));
        Assert.Equal((ExecutionVerdict.Errored, 1), (e.Verdict, e.EvaluationRevision));   // one of two trials errored: the scenario cannot be judged
        var assertion = await db.AssertionResults.SingleAsync(Ct);
        Assert.Equal(("ids-match", "passed"), (assertion.AssertionKey, assertion.Outcome));
        var artifact = await db.ExecutionArtifacts.SingleAsync(Ct);
        Assert.Equal("Türkçe karakterler: ığüşöç", JsonNode.Parse(Encoding.UTF8.GetString(artifact.Decompress()))!["note"]!.GetValue<string>());
        Assert.True(artifact.Content.Length > 0);
        var failed = await db.Jobs.SingleAsync(j => j.Id == second.JobId, Ct);
        Assert.Equal((JobStatus.Failed, "MCP server unreachable"), (failed.Status, failed.LastError));
        Assert.Equal(AttemptStatus.Abandoned, (await db.Attempts.SingleAsync(a => a.JobId == second.JobId, Ct)).Status);
        Assert.Equal("harness-error", (await db.ExecutionItems.SingleAsync(i => i.Id == second.Items[0].ItemId, Ct)).FailureCategory);
    }

    [Fact]
    public async Task The_finalizer_aggregates_trials_and_metrics_with_the_engine_and_completes_the_execution()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host);
        var majority = Protocol.Replace("  protocol: { rules: [PROTO-J-001] }", "  protocol: { rules: [PROTO-J-001] }\n  evaluation: { passPolicy: majority }", StringComparison.Ordinal);
        var tolerant = Agentic.Replace("  input:", "  evaluation: { maxErroredRate: 0.5 }\n  input:", StringComparison.Ordinal);
        var execution = await RunAsync(owner, [majority, tolerant], models: ["qwen"], trials: 3);
        await ScheduleAsync(host);

        // Planned outcomes per scenario and trial; agentic items carry tool metrics, protocol items none.
        var plan = new Dictionary<(string, int), (string? Outcome, JsonObject Metrics)>
        {
            [("inventory.protocol", 0)] = ("passed", new JsonObject()),
            [("inventory.protocol", 1)] = ("failed", new JsonObject()),
            [("inventory.protocol", 2)] = ("passed", new JsonObject()),
            [("inventory.lookup", 0)] = ("passed", AgentMetrics(1, 100, 50)),
            [("inventory.lookup", 1)] = ("failed", AgentMetrics(0, 300, 70)),
            [("inventory.lookup", 2)] = (null, new JsonObject()),   // the harness fails: errored
        };
        await using (var db = host.Db())
        {
            var jobs = await (from j in db.Jobs
                              where j.ExecutionId == execution.Id
                              from ji in j.Items
                              join sc in db.ExecutionScenarios on ji.Item.ScenarioId equals sc.Id
                              select new { j.Id, sc.Key, ji.Item.TrialIndex }).ToListAsync(Ct);
            foreach (var job in jobs)
            {
                var (package, worker) = await ClaimAsync(host, job.Id);
                var (outcome, metrics) = plan[(job.Key, job.TrialIndex)];
                if (outcome is not null)
                    Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/items/{package.Items[0].ItemId}/results",
                        Result(package, outcome, new JsonObject { ["outcome"] = outcome, ["metrics"] = metrics }), Ct)).StatusCode);
                await worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/complete", new CompleteJobRequest(package.LeaseToken, outcome is null ? "boom" : null), Ct);
            }
        }

        Assert.Equal(1, await FinalizeAsync(host));
        var done = await owner.GetFromJsonAsync<ExecutionDto>($"/api/v1/projects/stock/executions/{execution.Id}", Ct);
        Assert.Equal(("completed", "failed", "1 of 2 scenario run(s) failed."), (done!.Status, done.Verdict, done.VerdictReason));

        var results = await owner.GetFromJsonAsync<ExecutionResultsDto>($"/api/v1/projects/stock/executions/{execution.Id}/results", Ct);
        Assert.Equal(1, results!.EvaluationRevision);
        var lookup = results.Scenarios.Single(r => r.Scenario == "inventory.lookup");
        Assert.Equal((1, "qwen", "failed", 3, 1, 1, 1, true, "all"), (lookup.TargetOrdinal, lookup.ModelConfiguration, lookup.Verdict, lookup.Trials, lookup.Passed,
            lookup.Failed, lookup.Errored, lookup.Flaky, lookup.Policy));
        var protocol = results.Scenarios.Single(r => r.Scenario == "inventory.protocol");
        Assert.Equal((0, null, "passed", 2, 1, true, "majority"), (protocol.TargetOrdinal, protocol.ModelConfiguration, protocol.Verdict, protocol.Passed, protocol.Failed,
            protocol.Flaky, protocol.Policy));
        Assert.Equal(2.0 / 3, protocol.PassRate!.Value, 6);
        Assert.True(protocol.WilsonLow < protocol.PassRate && protocol.WilsonHigh > protocol.PassRate);

        MetricValueDto Metric(string scope, int? target, string? scenario, string key) =>
            results.Metrics.Single(m => m.Scope == scope && m.TargetOrdinal == target && m.Scenario == scenario && m.Key == key);
        Assert.Equal((0.5, 1, 2, 2), Tuple(Metric("target", 1, null, "tool-selection")));       // the errored trial is not counted
        Assert.Equal((1.0, 2, 2, 2), Tuple(Metric("scenario", 1, "inventory.lookup", "execution-success")));
        Assert.Equal(200, Metric("target", 1, null, "tool-latency-median-ms").Value);
        Assert.Equal(300, Metric("target", 1, null, "tool-latency-max-ms").Value);
        Assert.Equal(120, Metric("target", 1, null, "input-tokens").Value);
        // A token total only when every item reports tokens: protocol items have no model, so the execution has none.
        Assert.DoesNotContain(results.Metrics, m => m.Scope == "execution" && m.Key == "input-tokens");
        Assert.Equal(5, Metric("execution", null, null, "evaluated-items").Value);              // 3 protocol + 2 agentic
        Assert.Equal(3, Metric("target", 0, null, "evaluated-items").Value);
        Assert.DoesNotContain(results.Metrics, m => m.TargetOrdinal == 0 && m.Key == "tool-selection");   // not applicable: absent, never 0 %
        Assert.DoesNotContain(results.Metrics, m => m.Key.Contains("p95", StringComparison.Ordinal));     // < 20 samples
    }

    private static (double, int?, int?, int) Tuple(MetricValueDto m) => (m.Value, m.Numerator, m.Denominator, m.Samples);

    private static JsonObject AgentMetrics(int selected, double latencyMs, int inputTokens) => new()
    {
        ["toolSelection"] = new JsonObject { ["numerator"] = selected, ["denominator"] = 1, ["value"] = selected },
        ["executionSuccess"] = new JsonObject { ["numerator"] = 1, ["denominator"] = 1, ["value"] = 1.0 },
        ["toolLatenciesMs"] = new JsonArray(latencyMs),
        ["modelToolCalls"] = 1,
        ["turns"] = 2,
        ["inputTokens"] = inputTokens,
    };

    [Fact]
    public async Task A_connection_changed_after_creation_is_refused_at_claim()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host);
        var execution = await RunAsync(owner, [Protocol]);
        await ScheduleAsync(host);
        var etag = (await owner.GetFromJsonAsync<ServerDto>("/api/v1/projects/stock/servers/inventory", Ct))!.Environments[0].ETag;
        var change = new HttpRequestMessage(HttpMethod.Put, "/api/v1/projects/stock/servers/inventory/environments/test")
        {
            Content = JsonContent.Create(new PutServerEnvironmentRequest(new JsonObject { ["transport"] = "streamable-http", ["url"] = "https://stock.test/v2/mcp" }, "internal", null, null)),
        };
        change.Headers.IfMatch.ParseAdd(etag);
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(change, Ct)).StatusCode);

        var worker = await RegisterAsync(host);
        var jobId = await QueuedJobAsync(host, execution.Id);
        await AssertProblemAsync(WorkerClient(host).PostAsJsonAsync($"/internal/v1/jobs/{jobId}/claim", new ClaimJobRequest(worker), Ct), 409, "environment-changed");
        await FinalizeAsync(host);
        await using var db = host.Db();
        Assert.Equal(ExecutionStatus.Completed, (await db.Executions.SingleAsync(x => x.Id == execution.Id, Ct)).Status);
        Assert.Equal("environment-changed", (await db.ExecutionItems.SingleAsync(i => i.ExecutionId == execution.Id, Ct)).FailureCategory);
    }

    [Fact]
    public async Task A_gate_whose_pinned_policy_cannot_be_used_is_inconclusive_never_passed()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host);
        const string tolerant = """
            apiVersion: sentinel/v1
            kind: QualityGatePolicy
            metadata: { key: tolerant, title: Tolerant }
            spec:
              rules:
                - { id: reliability, metric: erroredRate, op: "<=", value: 1 }
            """;
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/projects/stock/gate-policies", new GatePolicyContentRequest(tolerant), Ct)).StatusCode);

        // Control: the item errors (the harness fails), which this policy tolerates — the gate passes.
        Assert.Equal("passed", (await GatedRunAsync(host, owner)).GateVerdict);

        // The pinned version's content no longer matches its hash (written behind the immutability trigger): the gate is
        // not evaluated with it — inconclusive, with a stored evaluation and no rules.
        await using (var db = host.Db())
            await db.Database.ExecuteSqlRawAsync(
                "DISABLE TRIGGER eval.TR_QualityGatePolicyVersions_Immutable ON eval.QualityGatePolicyVersions; " +
                "UPDATE eval.QualityGatePolicyVersions SET Content = REPLACE(Content, N'value: 1', N'value: 0'); " +
                "ENABLE TRIGGER eval.TR_QualityGatePolicyVersions_Immutable ON eval.QualityGatePolicyVersions;", Ct);
        var tampered = await GatedRunAsync(host, owner);
        Assert.Equal("inconclusive", tampered.GateVerdict);
        var gate = Assert.Single((await owner.GetFromJsonAsync<List<GateEvaluationDto>>($"/api/v1/projects/stock/executions/{tampered.Id}/gate", Ct))!);
        Assert.Equal(("tolerant", 1, "inconclusive", 0), (gate.Policy, gate.PolicyVersion, gate.Verdict, gate.Rules.Count));
        Assert.StartsWith("The gate could not be evaluated", gate.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Triage_labels_a_failing_scenario_persists_on_later_runs_until_resolved_and_checks_flaky_against_the_trials()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host);
        Domain.Workspace.Project project;
        await using (var db = host.Db()) project = await db.Projects.SingleAsync(p => p.Key == "stock", Ct);
        var (tester, _) = await host.CallerWithRoleAsync("Tester", "tester", project);
        var (viewer, _) = await host.CallerWithRoleAsync("Viewer", "viewer", project);
        const string items = "/api/v1/projects/stock/executions/{0}/items/{1}/{2}/{3}/triage";

        // Run A: two of three trials fail — the scenario fails and is flaky. Nobody triaged it yet.
        var a = await RunWithOutcomesAsync(host, owner, Protocol, null, ["failed", "failed", "passed"]);
        var failure = Assert.Single(await FailuresAsync(owner, a));
        Assert.Equal(("inventory.protocol", 0, "failed", 3, 1, true, 1, (TriageDto?)null),
            (failure.Scenario, failure.TargetOrdinal, failure.Verdict, failure.Trials, failure.Passed, failure.Flaky, failure.FirstFailingTrial, failure.Triage));

        // results.triage only; a passed item is not triaged; a defect reference is an issue key or an http(s) link.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(string.Format(items, a, "inventory.protocol", 0, 1), new TriageRequest("flaky", null, null), Ct)).StatusCode);
        await AssertProblemAsync(tester.PostAsJsonAsync(string.Format(items, a, "inventory.protocol", 0, 3), new TriageRequest("flaky", null, null), Ct), 409, "item-not-failed");
        await AssertProblemAsync(tester.PostAsJsonAsync(string.Format(items, a, "inventory.protocol", 0, 1), new TriageRequest("flaky", "javascript:alert(1)", null), Ct),
            400, "invalid-defect-ref");
        await AssertProblemAsync(tester.PostAsJsonAsync(string.Format(items, a, "inventory.protocol", 0, 1), new TriageRequest("unlucky", null, null), Ct), 400, "invalid-label");
        var flaky = await ReadAsync<TriageDto>(tester.PostAsJsonAsync(string.Format(items, a, "inventory.protocol", 0, 1),
            new TriageRequest("flaky", "https://issues.example/INV-7", "Times out under load."), Ct));
        Assert.Equal(("inventory.protocol", (string?)null, "flaky", "https://issues.example/INV-7", new TriageItemRefDto(a, "inventory.protocol", 0, 1), "Tester", true),
            (flaky.Scenario, flaky.Target, flaky.Label, flaky.DefectRef, flaky.Item, flaky.TriagedBy.DisplayName, flaky.Active));
        Assert.Empty(flaky.Warnings);   // the trials varied: the statistics support it

        // Run B fails every trial: the label from run A shows on it — a known issue is not triaged again.
        var b = await RunWithOutcomesAsync(host, owner, Protocol, null, ["failed", "failed"]);
        Assert.Equal(flaky.Id, Assert.Single(await FailuresAsync(owner, b)).Triage!.Id);
        // Relabelled from run B: flaky is not what its trials show (a warning); then as a server defect, which resolves the flaky one.
        var notFlaky = await ReadAsync<TriageDto>(tester.PostAsJsonAsync(string.Format(items, b, "inventory.protocol", 0, 2), new TriageRequest("flaky", null, null), Ct));
        Assert.Equal(["The run's trials did not vary (0/2 passed): its statistics do not show flakiness."], notFlaky.Warnings);
        var defect = await ReadAsync<TriageDto>(tester.PostAsJsonAsync(string.Format(items, b, "inventory.protocol", 0, 1),
            new TriageRequest("server-defect", "INV-42", null), Ct));
        Assert.Equal(defect.Id, Assert.Single(await FailuresAsync(owner, a)).Triage!.Id);   // the active label, on every run
        Assert.Equal([defect.Id], (await ReadAsync<List<TriageDto>>(owner.GetAsync("/api/v1/projects/stock/triage", Ct))).Select(t => t.Id));
        var history = await ReadAsync<List<TriageDto>>(owner.GetAsync("/api/v1/projects/stock/triage?scenario=inventory.protocol&resolved=true", Ct));
        Assert.Equal([(defect.Id, true, (string?)null), (notFlaky.Id, false, "Relabelled as server-defect."), (flaky.Id, false, "Relabelled as flaky.")],
            history.Select(t => (t.Id, t.Active, t.Resolution)));

        // A model limitation applies to the model configuration it was seen on; an every-target label covers the rest.
        var c = await RunWithOutcomesAsync(host, owner, Agentic, ["qwen"], ["failed"]);
        Assert.Null(Assert.Single(await FailuresAsync(owner, c)).Triage);
        var limitation = await ReadAsync<TriageDto>(tester.PostAsJsonAsync(string.Format(items, c, "inventory.lookup", 1, 1),
            new TriageRequest("model-limitation", null, "qwen3:8b skips the tool."), Ct));
        Assert.Equal("qwen", limitation.Target);
        Assert.Equal(("qwen", limitation.Id), Assert.Single(await FailuresAsync(owner, c)) is var f ? (f.ModelConfiguration, f.Triage!.Id) : default);

        // Resolved: no longer shown on runs; resolving twice is refused; every change is audited.
        var resolved = await ReadAsync<TriageDto>(tester.PostAsJsonAsync($"/api/v1/projects/stock/triage/{defect.Id}/resolve", new ResolveTriageRequest("Fixed in 2.4.1."), Ct));
        Assert.Equal((false, "Fixed in 2.4.1.", "Tester"), (resolved.Active, resolved.Resolution, resolved.ResolvedBy!.DisplayName));
        Assert.Null(Assert.Single(await FailuresAsync(owner, b)).Triage);
        await AssertProblemAsync(tester.PostAsJsonAsync($"/api/v1/projects/stock/triage/{defect.Id}/resolve", new ResolveTriageRequest(null), Ct), 400, "triage-resolved");
        await using (var db = host.Db())
        {
            Assert.Equal(4, await db.AuditEvents.CountAsync(e => e.Action == "triage.recorded", Ct));
            Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "triage.resolved", Ct));
        }
    }

    [Fact]
    public async Task Release_readiness_blocks_an_ungated_failing_version_and_a_version_without_any_gated_run()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host);
        const string readiness = "/api/v1/projects/stock/servers/inventory/release-readiness?version=";

        // 2.0.0: one ungated run that failed — the failure blocks, and so does the absence of any gated run.
        var failed = await RunWithOutcomesAsync(host, owner, Protocol, null, ["failed"], serverVersion: "2.0.0");
        var r200 = await ReadAsync<ReleaseReadinessDto>(owner.GetAsync(readiness + "2.0.0", Ct));
        Assert.Equal("not-ready", r200.Recommendation);
        Assert.Equal(["gate:none", $"run:{failed}"], r200.BlockingIssues.Select(i => i.Id));
        Assert.Null(Assert.Single(r200.Runs).GateVerdict);

        // 2.0.1: an ungated passing run still has no gate behind it.
        await RunWithOutcomesAsync(host, owner, Protocol, null, ["passed"], serverVersion: "2.0.1");
        Assert.Equal(["gate:none"], (await ReadAsync<ReleaseReadinessDto>(owner.GetAsync(readiness + "2.0.1", Ct))).BlockingIssues.Select(i => i.Id));
        // Runs without the label are not evidence of any version.
        await RunWithOutcomesAsync(host, owner, Protocol, null, ["passed"]);
        Assert.Equal(["2.0.1", "2.0.0"], (await ReadAsync<List<ReleaseVersionDto>>(owner.GetAsync("/api/v1/projects/stock/servers/inventory/release-versions", Ct)))
            .Select(v => v.Version));
    }

    [Fact]
    public async Task Runs_are_estimated_refused_over_budget_stopped_when_spent_and_keep_raw_messages_by_policy()
    {
        await using var host = await HostAsync();
        var (owner, admin) = await SetUpAsync(host);
        const string settings = "/api/v1/projects/stock/settings";
        async Task<ProjectSettingsDto> Settings(int percent, long? tokens, decimal? cost, string currency = "USD") =>
            await ReadAsync<ProjectSettingsDto>(owner.PutAsJsonAsync(settings, new ProjectSettingsDto(percent, tokens, cost, currency), Ct));
        var agentic = new CreateExecutionRequest("inventory", "test", [Agentic], ["qwen"], null, 2, null, null);

        // Defaults; validation.
        // The model is told the server's instructions unless the project says otherwise.
        Assert.Equal(new ProjectSettingsDto(10, null, null, "USD", "prepend"), await ReadAsync<ProjectSettingsDto>(owner.GetAsync(settings, Ct)));
        await AssertProblemAsync(owner.PutAsJsonAsync(settings, new ProjectSettingsDto(10, null, null, "USD", "always"), Ct), 400, "invalid-settings");
        Assert.Equal("ignore", (await ReadAsync<ProjectSettingsDto>(owner.PutAsJsonAsync(settings, new ProjectSettingsDto(10, null, null, "USD", "ignore"), Ct))).ServerInstructions);
        Assert.Equal("ignore", (await Settings(10, null, null)).ServerInstructions);   // a request without it (an older client) keeps the choice
        await ReadAsync<ProjectSettingsDto>(owner.PutAsJsonAsync(settings, new ProjectSettingsDto(10, null, null, "USD", "prepend"), Ct));
        await AssertProblemAsync(owner.PutAsJsonAsync(settings, new ProjectSettingsDto(101, null, null, "USD"), Ct), 400, "invalid-settings");
        await AssertProblemAsync(owner.PutAsJsonAsync(settings, new ProjectSettingsDto(10, null, null, "dollars"), Ct), 400, "invalid-settings");

        // No history and no price: assumed tokens per item, no cost — and the estimate says so.
        var estimate = await ReadAsync<ExecutionEstimateDto>(owner.PostAsJsonAsync("/api/v1/projects/stock/executions/estimate", agentic, Ct));
        Assert.Equal((2, 2, 6000L, 800L, (decimal?)null), (estimate.Items, estimate.AgenticItems, estimate.InputTokens, estimate.OutputTokens, estimate.Cost));
        Assert.Equal(("qwen", "assumed", (int?)null), (estimate.Targets[0].ModelConfiguration, estimate.Targets[0].Basis, estimate.Targets[0].HistoryItems));
        Assert.Equal(2, estimate.Notes.Count);   // assumed tokens; no price
        // An incomplete choice is estimated with what is missing; creating it is still refused.
        var noModels = agentic with { Models = null };
        Assert.Contains((await ReadAsync<ExecutionEstimateDto>(owner.PostAsJsonAsync("/api/v1/projects/stock/executions/estimate", noModels, Ct))).Notes,
            n => n.StartsWith("Agentic scenarios need at least one model configuration", StringComparison.Ordinal));
        await AssertProblemAsync(owner.PostAsJsonAsync("/api/v1/projects/stock/executions", noModels, Ct), 400, "models-required");
        await using (var db = host.Db()) Assert.Empty(await db.Executions.ToListAsync(Ct));   // nothing was created

        // Budgets refuse before anything is created.
        await Settings(10, 5000, null);
        await AssertProblemAsync(owner.PostAsJsonAsync("/api/v1/projects/stock/executions", agentic, Ct), 409, "over-token-budget");
        await Settings(10, null, 1m);
        await AssertProblemAsync(owner.PostAsJsonAsync("/api/v1/projects/stock/executions", agentic, Ct), 409, "cost-unknown");
        var models = (await admin.GetFromJsonAsync<List<AllowedModelDto>>("/api/v1/allowed-models", Ct))!;
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/v1/allowed-models/{models.Single().Id}", new UpdateAllowedModelRequest(true, null,
            new JsonObject { ["currency"] = "USD", ["inputPerMillionTokens"] = 1.0, ["outputPerMillionTokens"] = 2.0 }), Ct)).StatusCode);
        Assert.Equal(0.0076m, (await ReadAsync<ExecutionEstimateDto>(owner.PostAsJsonAsync("/api/v1/projects/stock/executions/estimate", agentic, Ct))).Cost);
        await Settings(10, null, 0.005m);
        await AssertProblemAsync(owner.PostAsJsonAsync("/api/v1/projects/stock/executions", agentic, Ct), 409, "over-cost-budget");
        await Settings(10, null, 0.005m, "EUR");
        await AssertProblemAsync(owner.PostAsJsonAsync("/api/v1/projects/stock/executions", agentic, Ct), 409, "cost-unknown");   // priced in USD only

        // Within budget: the estimate is pinned; the run stops once its actual tokens pass the token budget.
        await Settings(10, 7000, null);
        var run = await ReadAsync<ExecutionDto>(owner.PostAsJsonAsync("/api/v1/projects/stock/executions", agentic, Ct));
        Assert.Equal((6800L, 0L), (run.Estimate!.InputTokens + run.Estimate.OutputTokens, run.InputTokens));
        await ScheduleAsync(host);
        var (package, worker) = await ClaimAsync(host, await QueuedJobAsync(host, run.Id, agentic: true));
        var metrics = AgentMetrics(1, 100, 5000);
        metrics["outputTokens"] = 3000;
        Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/items/{package.Items[0].ItemId}/results",
            Result(package, "passed", new JsonObject { ["metrics"] = metrics }), Ct)).StatusCode);
        var stopped = (await owner.GetFromJsonAsync<ExecutionDto>($"/api/v1/projects/stock/executions/{run.Id}", Ct))!;
        Assert.Equal((5000L, 3000L, "budget-exceeded"), (stopped.InputTokens, stopped.OutputTokens, stopped.CancelReason));
        Assert.NotNull(stopped.CancelRequestedUtc);
        await using (var db = host.Db())
            Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "execution.budget-exceeded", Ct));

        // Raw messages: kept for failed items; for passed items of non-dataset runs only by the pinned share.
        var message = new JsonObject { ["trace"] = new JsonObject { ["messages"] = new JsonArray(new JsonObject { ["sequence"] = 1, ["text"] = "{\"jsonrpc\":\"2.0\"}" }) } };
        async Task<JsonObject> StoredAsync(int percent, string outcome)
        {
            await Settings(percent, null, null);
            var e = await ReadAsync<ExecutionDto>(owner.PostAsJsonAsync("/api/v1/projects/stock/executions",
                new CreateExecutionRequest("inventory", "test", [Protocol], null, null, 1, null, null), Ct));
            await ScheduleAsync(host);
            var (p2, w2) = await ClaimAsync(host, await QueuedJobAsync(host, e.Id));
            Assert.Equal(HttpStatusCode.NoContent, (await w2.PostAsJsonAsync($"/internal/v1/items/{p2.Items[0].ItemId}/results", Result(p2, outcome, message.DeepClone().AsObject()), Ct)).StatusCode);
            await using var db = host.Db();
            var artifact = await (from a in db.ExecutionArtifacts join t in db.Attempts on a.AttemptId equals t.Id where t.ExecutionItemId == p2.Items[0].ItemId select a).SingleAsync(Ct);
            return JsonNode.Parse(Encoding.UTF8.GetString(artifact.Decompress()))!.AsObject();
        }

        var dropped = await StoredAsync(0, "passed");
        Assert.Empty(dropped["trace"]!["messages"]!.AsArray());
        Assert.Equal((false, 1), (dropped["capture"]!["rawMessages"]!.GetValue<bool>(), dropped["capture"]!["droppedMessages"]!.GetValue<int>()));
        Assert.Single((await StoredAsync(0, "failed"))["trace"]!["messages"]!.AsArray());   // failures always keep them
        Assert.Single((await StoredAsync(100, "passed"))["trace"]!["messages"]!.AsArray());
        await using (var db = host.Db())
            Assert.Equal(11, await db.AuditEvents.CountAsync(e => e.Action == "project.settings-updated", Ct));   // 8, and the three server-instruction changes above

        // A finished run that reported tokens becomes the basis of the next estimate (mean per evaluated item).
        var measured = await ReadAsync<ExecutionDto>(owner.PostAsJsonAsync("/api/v1/projects/stock/executions",
            new CreateExecutionRequest("inventory", "test", [Agentic], ["qwen"], null, 1, null, null), Ct));
        await ScheduleAsync(host);
        var (p3, w3) = await ClaimAsync(host, await QueuedJobAsync(host, measured.Id, agentic: true));
        var used = AgentMetrics(1, 100, 1200);
        used["outputTokens"] = 300;
        Assert.Equal(HttpStatusCode.NoContent, (await w3.PostAsJsonAsync($"/internal/v1/items/{p3.Items[0].ItemId}/results", Result(p3, "passed", new JsonObject { ["metrics"] = used }), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w3.PostAsJsonAsync($"/internal/v1/jobs/{p3.JobId}/complete", new CompleteJobRequest(p3.LeaseToken, null), Ct)).StatusCode);
        Assert.True(await FinalizeAsync(host) >= 1);   // with the capture runs above
        var informed = await ReadAsync<ExecutionEstimateDto>(owner.PostAsJsonAsync("/api/v1/projects/stock/executions/estimate", agentic, Ct));
        Assert.Equal(("history", (int?)1, 1200L, 300L, 0.0036m), (informed.Targets[0].Basis, informed.Targets[0].HistoryItems, informed.Targets[0].InputTokensPerItem,
            informed.Targets[0].OutputTokensPerItem, informed.Cost));
        Assert.Empty(informed.Notes);   // measured tokens and a price: nothing assumed
    }

    [Fact]
    public async Task Retention_purges_old_evidence_in_batches_and_keeps_what_is_held()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host);
        Domain.Workspace.Project project;
        await using (var db = host.Db()) project = await db.Projects.SingleAsync(p => p.Key == "stock", Ct);
        var (viewer, _) = await host.CallerWithRoleAsync("Viewer", "viewer", project);

        // Three finished runs with evidence and assertion results.
        async Task<Guid> RunAsync()
        {
            var e = await ReadAsync<ExecutionDto>(owner.PostAsJsonAsync("/api/v1/projects/stock/executions",
                new CreateExecutionRequest("inventory", "test", [Protocol], null, null, 1, null, null), Ct));
            await ScheduleAsync(host);
            var (package, worker) = await ClaimAsync(host, await QueuedJobAsync(host, e.Id));
            Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/items/{package.Items[0].ItemId}/results",
                Result(package, "failed", new JsonObject
                {
                    ["metrics"] = new JsonObject(),
                    ["trace"] = new JsonObject
                    {
                        ["steps"] = new JsonArray(new JsonObject { ["tool"] = "get_stock" }),
                        ["messages"] = new JsonArray(new JsonObject { ["direction"] = "out" }, new JsonObject { ["direction"] = "in" }),
                    },
                }), Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/complete", new CompleteJobRequest(package.LeaseToken, null), Ct)).StatusCode);
            return e.Id;
        }

        var plain = await RunAsync();
        var plain2 = await RunAsync();
        var held = await RunAsync();
        var signedOff = await RunAsync();
        var superseded = await RunAsync();
        var comparedTo = await RunAsync();
        var baselined = await RunAsync();
        Assert.Equal(7, await FinalizeAsync(host));

        // A legal hold needs project.manage and a reason; a release assessment's evidence runs and an active baseline are held too.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync($"/api/v1/projects/stock/executions/{held}/legal-hold", new LegalHoldRequest(true, "Audit 2026-17"), Ct)).StatusCode);
        await AssertProblemAsync(owner.PutAsJsonAsync($"/api/v1/projects/stock/executions/{held}/legal-hold", new LegalHoldRequest(true, " "), Ct), 400, "reason-required");
        var placed = await ReadAsync<ExecutionDto>(owner.PutAsJsonAsync($"/api/v1/projects/stock/executions/{held}/legal-hold", new LegalHoldRequest(true, "Audit 2026-17"), Ct));
        Assert.Equal((true, "Audit 2026-17"), (placed.LegalHold, placed.LegalHoldReason));
        await using (var db = host.Db())
        {
            var server = await db.McpServers.SingleAsync(Ct);
            var user = await db.Users.FirstAsync(Ct);
            db.ReleaseAssessments.Add(ReleaseAssessment.Record(project.Id, server.Id, "1.0.0", ReleaseDecision.Approved, "Seeded sign-off.", "{\"waivers\":[]}",
                $$$"""{"runs":[{"execution":"{{{signedOff}}}","regression":{"baselineExecution":"{{{comparedTo}}}"} }],"superseded":["{{{superseded}}}"]}""",
                new byte[32], user.Id, DateTime.UtcNow));
            var dataset = Domain.Datasets.GoldenDataset.Create(project.Id, "gold", "Gold", null, server.Id, DateTime.UtcNow);
            db.GoldenDatasets.Add(dataset);
            db.Baselines.Add(Baseline.Promote(project.Id, dataset.Id, baselined, Baseline.DefaultTag, user.Id, DateTime.UtcNow));
            await db.SaveChangesAsync(Ct);
        }

        async Task<(int Artifacts, int Assertions)> CountsAsync(Guid execution)
        {
            await using var db = host.Db();
            var items = await db.ExecutionItems.Where(i => i.ExecutionId == execution).Select(i => i.Id).ToListAsync(Ct);
            return (await (from a in db.ExecutionArtifacts join t in db.Attempts on a.AttemptId equals t.Id where items.Contains(t.ExecutionItemId) select a).CountAsync(Ct),
                await db.AssertionResults.CountAsync(r => items.Contains(r.ExecutionItemId), Ct));
        }

        Guid[] keep = [held, signedOff, superseded, comparedTo, baselined];
        foreach (var id in keep.Append(plain).Append(plain2)) Assert.Equal((1, 1), await CountsAsync(id));
        async Task<JsonObject> EvidenceAsync(Guid execution)
        {
            await using var db = host.Db();
            var artifact = await (from a in db.ExecutionArtifacts join t in db.Attempts on a.AttemptId equals t.Id
                                  join i in db.ExecutionItems on t.ExecutionItemId equals i.Id where i.ExecutionId == execution select a).SingleAsync(Ct);
            return JsonNode.Parse(artifact.Decompress())!.AsObject();
        }

        async Task<Application.Executions.RetentionRound> PurgeAsync(int daysLater, bool enabled = true, int maxBatches = 20)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            var service = new Application.Executions.RetentionService(sp.GetRequiredService<Application.Executions.IRetentionStore>(),
                sp.GetRequiredService<Application.Common.IUnitOfWork>(), new ShiftedClock(TimeSpan.FromDays(daysLater)),
                new Application.Executions.RetentionOptions { Enabled = enabled, BatchSize = 1, MaxBatchesPerRound = maxBatches }, new Application.Executions.RetentionSchedule(),
                sp.GetRequiredService<Application.Audit.AuditLog>(), Microsoft.Extensions.Logging.Abstractions.NullLogger<Application.Executions.RetentionService>.Instance);
            return await service.RunOnceAsync(Ct, force: true);
        }

        Assert.Equal(2, (await EvidenceAsync(plain))["trace"]!["messages"]!.AsArray().Count);
        Assert.Equal(Application.Executions.RetentionRound.None, await PurgeAsync(10));   // nothing is old enough
        Assert.Equal(Application.Executions.RetentionRound.None, await PurgeAsync(31, enabled: false));
        Assert.Equal(new(1, 0, 0), await PurgeAsync(31, maxBatches: 1));   // one batch of one row per round at most
        Assert.Equal(new(1, 0, 0), await PurgeAsync(31));                  // the rest in the next round
        Assert.Equal(Application.Executions.RetentionRound.None, await PurgeAsync(31));   // already stripped: nothing to do

        // After 30 days the raw messages are gone and the evidence says why; the trace and the assertions stay until day 90.
        var stripped = await EvidenceAsync(plain);
        Assert.Empty(stripped["trace"]!["messages"]!.AsArray());
        Assert.Equal("get_stock", stripped["trace"]!["steps"]![0]!["tool"]!.GetValue<string>());
        Assert.Equal((false, 2), (stripped["capture"]!["rawMessages"]!.GetValue<bool>(), stripped["capture"]!["droppedMessages"]!.GetValue<int>()));
        Assert.Contains("retention after 30 days", stripped["capture"]!["reason"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal((1, 1), await CountsAsync(plain));
        Assert.Equal(2, (await EvidenceAsync(held))["trace"]!["messages"]!.AsArray().Count);   // held: untouched

        Assert.Equal(new(0, 2, 2), await PurgeAsync(91));                  // batches of one, looped
        Assert.Equal((0, 0), await CountsAsync(plain));
        Assert.Equal((0, 0), await CountsAsync(plain2));
        foreach (var id in keep) Assert.Equal((1, 1), await CountsAsync(id));   // legal hold, sign-off evidence, superseded, compared-to, baseline
        await using (var db = host.Db())
        {
            Assert.Equal(3, await db.AuditEvents.CountAsync(e => e.Action == "retention.purged", Ct));   // only rounds that changed something
            Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "execution.legal-hold-set", Ct));
            Assert.Equal(7, await db.Executions.CountAsync(Ct));   // summaries stay
        }

        // Released: the next round purges it too.
        await ReadAsync<ExecutionDto>(owner.PutAsJsonAsync($"/api/v1/projects/stock/executions/{held}/legal-hold", new LegalHoldRequest(false, null), Ct));
        Assert.Equal(new(1, 1, 1), await PurgeAsync(91));
        await using (var db = host.Db()) Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "execution.legal-hold-released", Ct));
    }

    private sealed class ShiftedClock(TimeSpan shift) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + shift;
    }

    private static Task<List<ExecutionFailureDto>> FailuresAsync(HttpClient client, Guid execution) =>
        ReadAsync<List<ExecutionFailureDto>>(client.GetAsync($"/api/v1/projects/stock/executions/{execution}/failures", Ct));

    private static async Task<T> ReadAsync<T>(Task<HttpResponseMessage> call)
    {
        var response = await call;
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    /// <summary>A run whose trials end with <paramref name="outcomes"/> (in trial order), played by the test as the worker, then finalized.</summary>
    private async Task<Guid> RunWithOutcomesAsync(ApiHost host, HttpClient owner, string scenario, string[]? models, string[] outcomes, string? serverVersion = null)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/projects/stock/executions", new CreateExecutionRequest("inventory", "test", [scenario], models, null, outcomes.Length,
            null, serverVersion is null ? null : new JsonObject { ["serverVersion"] = serverVersion }), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var execution = (await response.Content.ReadFromJsonAsync<ExecutionDto>(Ct))!;
        await ScheduleAsync(host);
        List<Guid> jobs;
        await using (var db = host.Db()) jobs = await db.Jobs.Where(j => j.ExecutionId == execution.Id).Select(j => j.Id).ToListAsync(Ct);
        foreach (var job in jobs)
        {
            var (package, worker) = await ClaimAsync(host, job);
            foreach (var item in package.Items)
            {
                int trial;
                await using (var db = host.Db()) trial = (await db.ExecutionItems.SingleAsync(i => i.Id == item.ItemId, Ct)).TrialIndex;
                Assert.Equal(HttpStatusCode.NoContent,
                    (await worker.PostAsJsonAsync($"/internal/v1/items/{item.ItemId}/results", Result(package, outcomes[trial]), Ct)).StatusCode);
            }

            Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/complete", new CompleteJobRequest(package.LeaseToken, null), Ct)).StatusCode);
        }

        Assert.Equal(1, await FinalizeAsync(host));
        return execution.Id;
    }

    /// <summary>A protocol run gated by 'tolerant' whose only item errors in the harness; finalized and read back.</summary>
    private async Task<ExecutionDto> GatedRunAsync(ApiHost host, HttpClient owner)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/projects/stock/executions",
            new CreateExecutionRequest("inventory", "test", [Protocol], null, null, 1, null, null) { Gate = "tolerant" }, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var execution = (await response.Content.ReadFromJsonAsync<ExecutionDto>(Ct))!;
        await ScheduleAsync(host);
        var (package, worker) = await ClaimAsync(host, await QueuedJobAsync(host, execution.Id));
        Assert.Equal(HttpStatusCode.NoContent, (await worker.PostAsJsonAsync($"/internal/v1/jobs/{package.JobId}/complete",
            new CompleteJobRequest(package.LeaseToken, "MCP server unreachable"), Ct)).StatusCode);
        Assert.Equal(1, await FinalizeAsync(host));
        return (await owner.GetFromJsonAsync<ExecutionDto>($"/api/v1/projects/stock/executions/{execution.Id}", Ct))!;
    }

    private static async Task<int> FinalizeAsync(ApiHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<Application.Executions.ExecutionFinalizer>().RunOnceAsync(Ct);
    }

    private async Task<ApiHost> HostAsync(string pools = "general") =>
        new(await Sql.CreateMigratedDatabaseAsync(Ct), Idp, new Dictionary<string, string>
        {
            ["Sentinel:Workers:Clients:0:ClientId"] = "sentinel-worker",
            ["Sentinel:Workers:Clients:0:Pools:0"] = pools,
            ["Sentinel:Dispatch:LoopsEnabled"] = "false",   // the tests drive scheduling and finalization themselves
        });

    private HttpClient WorkerClient(ApiHost host) =>
        host.WithBearer(Idp.AccessToken(new IdpUser("service-account-sentinel-worker", "worker"), client: "sentinel-worker", roles: ["sentinel-worker"]));

    private static RegisterWorkerRequest Register(string pool) => new(pool, "worker-1", "1.0.0", new JsonObject { ["transports"] = new JsonArray("streamable-http") });

    private async Task<Guid> RegisterAsync(ApiHost host) =>
        (await (await WorkerClient(host).PostAsJsonAsync("/internal/v1/workers/register", Register("general"), Ct)).Content.ReadFromJsonAsync<RegisteredWorker>(Ct))!.WorkerId;

    private async Task<(JobPackage Package, HttpClient Worker)> ClaimAsync(ApiHost host, Guid jobId)
    {
        var worker = WorkerClient(host);
        var response = await worker.PostAsJsonAsync($"/internal/v1/jobs/{jobId}/claim", new ClaimJobRequest(await RegisterAsync(host)), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return ((await response.Content.ReadFromJsonAsync<JobPackage>(Ct))!, worker);
    }

    private static ItemResultRequest Result(JobPackage package, string outcome, JsonObject? evidence = null) =>
        new(package.JobId, package.LeaseToken, outcome, 1234, null, "sha256:abc", [new AssertionOutcome("ids-match", "protocol-rule", true, outcome, null)], evidence);

    private static async Task ScheduleAsync(ApiHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<JobScheduler>().RunOnceAsync(Ct);
    }

    private static async Task<Guid> QueuedJobAsync(ApiHost host, Guid executionId, bool agentic = false)
    {
        await using var db = host.Db();
        return await (from j in db.Jobs
                      where j.ExecutionId == executionId && j.Status == JobStatus.Queued
                      from i in j.Items
                      join s in db.ExecutionScenarios on i.Item.ScenarioId equals s.Id
                      where (s.Category == "agentic") == agentic
                      select j.Id).FirstAsync(Ct);
    }

    private static async Task<ExecutionDto> RunAsync(HttpClient owner, string[] scenarios, string[]? models = null, int trials = 1)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/projects/stock/executions", new CreateExecutionRequest("inventory", "test", scenarios, models, null, trials, null, null), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ExecutionDto>(Ct))!;
    }

    private static async Task<(HttpClient Owner, HttpClient Admin)> SetUpAsync(ApiHost host)
    {
        var project = await host.ProjectAsync("stock");
        var (owner, _) = await host.CallerWithRoleAsync("owner", "project-owner", project);
        var (admin, _) = await host.CallerWithRoleAsync("admin", "platform-admin");
        await admin.PostAsJsonAsync("/api/v1/worker-pools", new CreateWorkerPoolRequest("general", "General", "dmz"), Ct);
        await admin.PostAsJsonAsync("/api/v1/model-providers", new CreateProviderRequest("local", "ollama", "http://ollama.test:11434", null, "on-prem", "restricted"), Ct);
        var qwen = await (await admin.PostAsJsonAsync("/api/v1/model-providers/local/models", new AllowModelRequest("qwen3:8b", null, null), Ct)).Content.ReadFromJsonAsync<AllowedModelDto>(Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/model-configurations", new CreateModelConfigurationRequest("qwen", qwen!.Id, new JsonObject { ["temperature"] = 0 }), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/environments", new EnvironmentRequest("test", false), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("inventory", "Inventory"), Ct);
        await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test", new PutServerEnvironmentRequest(
            new JsonObject { ["transport"] = "streamable-http", ["url"] = "https://stock.test/mcp", ["auth"] = new JsonObject { ["type"] = "bearer", ["token"] = "${secret:STOCK}" } },
            "internal", null, 10, "general"), Ct);
        await owner.PutAsJsonAsync("/api/v1/projects/stock/secrets/STOCK", new PutSecretRequest("s3cr3t-value", null), Ct);
        return (owner, admin);
    }
}
