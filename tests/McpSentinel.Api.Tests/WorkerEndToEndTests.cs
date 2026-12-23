using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Execution;
using McpSentinel.Infrastructure.Tests;
using McpSentinel.Tests.Shared;
using McpSentinel.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using RabbitMQ.Client;

namespace McpSentinel.Api.Tests;

/// <summary>
/// Central execution end to end (ARCHITECTURE §8.2): Api (scheduler, outbox, RabbitMQ) → worker (claim, secrets, engine,
/// results) → a real MCP server (the .NET fixture over Streamable HTTP) → execution completed with evaluated results.
/// </summary>
public sealed partial class WorkerEndToEndTests(SqlServerFixture sql, RabbitMqFixture rabbit) : ApiTestBase(sql)
{
    private const string Functional = """
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: inventory.stock-functional, title: get_stock returns structured stock, category: functional, type: functional }
        spec:
          server: inventory
          steps:
            - id: read-known
              call: get_stock
              arguments: { sku: AB-1234, warehouse: IST }
              assertions:
                - { id: read-ok, type: execution-succeeded }
                - id: quantity
                  type: result-contains
                  path: $.structuredContent
                  expected: { sku: AB-1234, warehouse: IST, quantity: 18 }
                  options: { subset: true }
        """;

    private const string Protocol = """
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: inventory.protocol, title: Core conformance, category: protocol, type: negative }
        spec:
          server: inventory
          protocol: { rules: [PROTO-J-001, PROTO-J-002, PROTO-TL-002] }
          assertions:
            - { id: ids-match, type: protocol-rule, rule: PROTO-J-001 }
            - { id: unknown-method, type: protocol-rule, rule: PROTO-J-002 }
            - { id: schemas-valid, type: protocol-rule, rule: PROTO-TL-002 }
        """;

    private const string Slow = """
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: inventory.slow, title: A slow call, category: functional, type: functional }
        spec:
          server: inventory
          evaluation: { timeouts: { item: 5m, toolCall: 5m } }
          steps:
            - id: wait
              call: slow
              arguments: { ms: 60000 }
              assertions:
                - { id: done, type: execution-succeeded }
        """;

    private const string Wait4s = """
        apiVersion: sentinel/v1
        kind: Scenario
        metadata: { key: inventory.wait, title: A four-second call, category: functional, type: functional }
        spec:
          server: inventory
          steps:
            - id: wait
              call: slow
              arguments: { ms: 4000 }
              assertions:
                - { id: done, type: execution-succeeded }
        """;

    private SqlServerFixture Sql { get; } = sql;

    [Fact]
    public async Task An_execution_runs_on_a_worker_against_a_real_mcp_server_and_completes_with_results()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        await using var worker = await StartWorkerAsync(host, pool);

        var execution = await RunAsync(owner, [Functional, Protocol], trials: 2);
        var done = await WaitAsync(owner, execution.Id, e => e.Status is "completed" or "failed" or "cancelled");
        Assert.Equal("completed", done.Status);
        Assert.Equal(new ExecutionCounters(4, 4, 4, 0, 0), done.Counters);

        await using var db = host.Db();
        var assertions = await db.AssertionResults.ToListAsync(Ct);
        Assert.Equal(2 * 2 + 2 * 3, assertions.Count);
        Assert.All(assertions, a => Assert.Equal("passed", a.Outcome));
        Assert.All(await db.Attempts.ToListAsync(Ct), a => Assert.Equal((AttemptStatus.Completed, 1), (a.Status, a.AttemptNumber)));
        Assert.All(await db.Jobs.ToListAsync(Ct), j => Assert.Equal(JobStatus.Completed, j.Status));
        var evidence = Encoding.UTF8.GetString((await db.ExecutionArtifacts.FirstAsync(Ct)).Decompress());
        Assert.Contains("\"outcome\"", evidence, StringComparison.Ordinal);
        Assert.Single(await db.Workers.ToListAsync(Ct));
    }

    [Fact]
    public async Task A_worker_started_before_its_pool_exists_keeps_trying_and_runs_jobs_once_it_does()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync();
        var pool = "late-" + Guid.NewGuid().ToString("N")[..8];
        var token = Idp.AccessToken(new IdpUser("service-account-sentinel-worker", "worker"), client: "sentinel-worker", roles: ["sentinel-worker"], lifetime: TimeSpan.FromHours(1));
        var platform = new PlatformClient(new HttpClient(host.Server.CreateHandler()) { BaseAddress = new Uri("https://localhost") }, _ => Task.FromResult(token));
        var options = new WorkerOptions { Pool = pool, RabbitMqUri = Rabbit.Uri, MaxConcurrency = 1, InstanceName = "early" };
        var consumer = new JobConsumer(platform, new JobRunner(platform, NullLogger<JobRunner>.Instance, TimeSpan.FromSeconds(1)), options, NullLogger<JobConsumer>.Instance);
        await consumer.StartAsync(Ct);
        await using var running = new RunningWorker(consumer);

        await Task.Delay(1500, Ct);
        Assert.Null(consumer.WorkerId);   // the pool does not exist yet: registration was refused, the worker is still up
        Assert.False(consumer.ExecuteTask!.IsCompleted, "the worker must keep retrying, not stop");

        var (owner, _) = await SetUpAsync(host, fixture.Url, poolKey: pool);
        for (var i = 0; i < 200 && consumer.WorkerId is null; i++) await Task.Delay(50, Ct);
        Assert.NotNull(consumer.WorkerId);
        var execution = await RunAsync(owner, [Functional], trials: 1);
        Assert.Equal("passed", (await WaitAsync(owner, execution.Id, e => e.Status == "completed")).Verdict);
    }

    [Fact]
    public async Task Cancelling_reaches_the_running_job_through_its_heartbeat()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        await using var worker = await StartWorkerAsync(host, pool);

        var execution = await RunAsync(owner, [Slow], trials: 1);
        for (var i = 0; i < 150; i++)   // until the worker is inside the slow call
        {
            await using var db = host.Db();
            if (await db.Attempts.AnyAsync(Ct)) break;
            await Task.Delay(100, Ct);
        }

        var started = DateTime.UtcNow;
        await owner.PostAsync($"/api/v1/projects/stock/executions/{execution.Id}/cancel", null, Ct);
        var done = await WaitAsync(owner, execution.Id, e => e.Status is "cancelled" or "completed" or "failed");
        Assert.Equal("cancelled", done.Status);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(30), "cancellation should arrive within a few heartbeats, not after the 60 s call");

        await using var check = host.Db();
        Assert.Equal(ItemOutcome.Cancelled, (await check.ExecutionItems.SingleAsync(Ct)).Outcome);
        Assert.Equal(AttemptStatus.Abandoned, (await check.Attempts.SingleAsync(Ct)).Status);
    }

    [Fact]
    public async Task A_malformed_message_is_dead_lettered_not_requeued()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        await using var worker = await StartWorkerAsync(host, pool);
        await RunAsync(owner, [Protocol], trials: 1);   // makes sure the pool queue exists and the worker consumes

        var factory = new ConnectionFactory { Uri = new Uri(Rabbit.Uri) };
        await using var connection = await factory.CreateConnectionAsync(Ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: Ct);
        var before = await DeadLetterCountAsync(channel);
        await channel.BasicPublishAsync("sentinel.jobs", pool, mandatory: true, new BasicProperties { MessageId = "poison" }, Encoding.UTF8.GetBytes("not json"), Ct);

        for (var i = 0; i < 100 && await DeadLetterCountAsync(channel) == before; i++) await Task.Delay(100, Ct);
        Assert.Equal(before + 1, await DeadLetterCountAsync(channel));
    }

    [Fact]
    public async Task Without_a_network_rule_the_worker_refuses_the_connection_and_the_item_is_errored()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url, egress: false);
        await using var worker = await StartWorkerAsync(host, pool);

        var execution = await RunAsync(owner, [Functional], trials: 1);
        var done = await WaitAsync(owner, execution.Id, e => e.Status is "completed" or "failed" or "cancelled");
        Assert.Equal(new ExecutionCounters(1, 1, 0, 0, 1), done.Counters);

        await using var db = host.Db();
        var evidence = Encoding.UTF8.GetString((await db.ExecutionArtifacts.SingleAsync(Ct)).Decompress());
        Assert.Contains("Egress denied: no mcp network rule allows 127.0.0.1", evidence, StringComparison.Ordinal);

        // The reason is readable without raw-payload permission (CI tokens): on the item, not only inside the trace.
        var item = Assert.Single((await owner.GetFromJsonAsync<List<ExecutionItemDto>>($"/api/v1/projects/stock/executions/{execution.Id}/items", Ct))!);
        Assert.Equal(("errored", "completed", 1, 1), (item.Outcome, item.Status, item.Trial, item.Attempts));
        Assert.Contains("Egress denied: no mcp network rule allows 127.0.0.1", item.Reason, StringComparison.Ordinal);
        var address = $"/api/v1/projects/stock/executions/{execution.Id}/items/inventory.stock-functional/0/1";
        var detail = (await owner.GetFromJsonAsync<ExecutionItemDetailDto>(address, Ct))!;
        Assert.Equal(("completed", "e2e"), (Assert.Single(detail.Attempts).Status, detail.Attempts[0].Worker));
        Assert.True(detail.HasTrace);
        Assert.Equal(("get_stock returns structured stock", null), (detail.Title, detail.UserInput));   // a test that calls the tool directly: nobody says anything
        var trace = (await owner.GetFromJsonAsync<JsonObject>(address + "/trace", Ct))!;
        Assert.Equal("errored", trace["outcome"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_blocked_tool_is_not_called_on_the_worker()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        var block = await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test/tool-policies/get_stock",
            new PutToolPolicyRequest("mutating", "block", true), Ct);
        Assert.Equal(HttpStatusCode.OK, block.StatusCode);
        await using var worker = await StartWorkerAsync(host, pool);

        var execution = await RunAsync(owner, [Functional], trials: 1);
        var done = await WaitAsync(owner, execution.Id, e => e.Status is "completed" or "failed" or "cancelled");
        // The call never reached the server, so nothing can be said about the server: errored (policy-blocked), not failed.
        Assert.Equal(new ExecutionCounters(1, 1, 0, 0, 1), done.Counters);

        await using var db = host.Db();
        var evidence = Encoding.UTF8.GetString((await db.ExecutionArtifacts.SingleAsync(Ct)).Decompress());
        Assert.Contains("policy: blocked", evidence, StringComparison.Ordinal);
        var call = Assert.Single(JsonNode.Parse(evidence)!["trace"]!["toolCalls"]!.AsArray());
        Assert.Equal("blocked", call!["decision"]!.GetValue<string>());   // the gateway never forwarded it
    }

    [Fact]
    public async Task A_worker_that_dies_mid_job_loses_its_lease_and_another_worker_finishes_the_job()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync(leaseSeconds: 3);
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        var first = await StartWorkerAsync(host, pool, "doomed");

        var execution = await RunAsync(owner, [Wait4s], trials: 1);
        await UntilAsync(host, db => db.Attempts.AnyAsync(Ct));
        await first.DisposeAsync();   // stops without completing the job or renewing its lease: a crash, as the platform sees it
        await using var second = await StartWorkerAsync(host, pool, "survivor");

        var done = await WaitAsync(owner, execution.Id, e => e.Status is "completed" or "failed" or "cancelled");
        Assert.Equal(("completed", "passed"), (done.Status, done.Verdict));
        Assert.Equal(new ExecutionCounters(1, 1, 1, 0, 0), done.Counters);
        await using var db = host.Db();
        var attempts = await db.Attempts.OrderBy(a => a.AttemptNumber).ToListAsync(Ct);
        Assert.Equal([(1, AttemptStatus.Abandoned), (2, AttemptStatus.Completed)], attempts.Select(a => (a.AttemptNumber, a.Status)));
        Assert.Equal("lease expired (attempt 1)", attempts[0].TerminationReason);
        Assert.NotEqual(attempts[0].WorkerId, attempts[1].WorkerId);
        Assert.Equal((JobStatus.Completed, 2), await db.Jobs.Select(j => ValueTuple.Create(j.Status, j.Attempt)).SingleAsync(Ct));
    }

    [Fact]
    public async Task A_duplicate_delivery_of_a_finished_job_changes_nothing()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        await using var worker = await StartWorkerAsync(host, pool);
        var execution = await RunAsync(owner, [Functional], trials: 1);
        await WaitAsync(owner, execution.Id, e => e.Status is "completed" or "failed" or "cancelled");
        Guid jobId;
        await using (var db = host.Db()) jobId = await db.Jobs.Select(j => j.Id).SingleAsync(Ct);

        var deadBefore = await DeadLetterCountAsync(null!);
        await using (var connection = await new ConnectionFactory { Uri = new Uri(Rabbit.Uri) }.CreateConnectionAsync(Ct))
        await using (var channel = await connection.CreateChannelAsync(cancellationToken: Ct))
            for (var i = 0; i < 2; i++)
                await channel.BasicPublishAsync("sentinel.jobs", pool, mandatory: true, new BasicProperties { MessageId = "duplicate-" + i },
                    Encoding.UTF8.GetBytes($$"""{"jobId":"{{jobId}}"}"""), Ct);
        await UntilQueueEmptyAsync(pool);
        await Task.Delay(500, Ct);   // the claims (409) and acks

        await using var check = host.Db();
        Assert.Equal(1, await check.Attempts.CountAsync(Ct));
        Assert.Equal((JobStatus.Completed, 1), await check.Jobs.Select(j => ValueTuple.Create(j.Status, j.Attempt)).SingleAsync(Ct));
        Assert.Equal(1, (await check.Executions.SingleAsync(Ct)).EvaluationRevision);
        Assert.Equal(deadBefore, await DeadLetterCountAsync(null!));   // acked, not dead-lettered
    }

    [Fact]
    public async Task A_worker_whose_broker_connection_is_closed_reconnects_and_keeps_consuming()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        var instance = "resilient-" + Guid.NewGuid().ToString("N")[..6];
        await using var worker = await StartWorkerAsync(host, pool, instance);
        var first = await RunAsync(owner, [Functional], trials: 1);
        Assert.Equal("completed", (await WaitAsync(owner, first.Id, e => e.Status is "completed" or "failed" or "cancelled")).Status);

        using var management = Rabbit.ManagementClient();
        // The management API lists connections from periodic statistics: wait until the worker's appears.
        var name = await ConnectionNameAsync(management, instance);
        for (var i = 0; i < 100 && name is null; i++)
        {
            await Task.Delay(200, Ct);
            name = await ConnectionNameAsync(management, instance);
        }

        Assert.NotNull(name);
        var close = new HttpRequestMessage(HttpMethod.Delete, "connections/" + Uri.EscapeDataString(name));
        close.Headers.Add("X-Reason", "failure injection");
        Assert.True((await management.SendAsync(close, Ct)).IsSuccessStatusCode);
        var current = name;
        for (var i = 0; i < 100 && (current is null || current == name); i++)
        {
            await Task.Delay(200, Ct);
            current = await ConnectionNameAsync(management, instance);
        }

        Assert.NotNull(current);
        Assert.NotEqual(name, current);   // a new connection (automatic recovery)

        var second = await RunAsync(owner, [Functional], trials: 1);
        var done = await WaitAsync(owner, second.Id, e => e.Status is "completed" or "failed" or "cancelled");
        Assert.Equal(("completed", "passed"), (done.Status, done.Verdict));
    }

    [Fact]
    public async Task Discovery_runs_on_a_worker_stores_a_deduplicated_snapshot_and_detects_a_changed_catalog()
    {
        await using var v1 = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var v2 = await Fixtures.StartHttpAsync(Fixtures.Modern, "--catalog-v2");
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, v1.Url);
        await using var worker = await StartWorkerAsync(host, pool);

        var first = await DiscoverAsync(owner);
        Assert.Equal(("completed", "1.0.0", false, false), (first.Status, first.ServerVersion, first.LabelDrift, first.CatalogChanged));
        // The platform's hash, recomputed from the raw definitions, is the engine's own catalog hash.
        var (engineHash, engineTools) = await EngineCatalogAsync(v1.Url);
        Assert.Equal((engineHash, engineTools), (first.Snapshot!.ContentHash, first.Snapshot.ToolCount));
        Assert.Equal(("sentinel-fixture-modern", "1.0.0"), (first.Snapshot.ServerName, first.Snapshot.ServerVersion));
        Assert.Equal(engineTools, (await SnapshotAsync(owner, first)).Tools.Count);
        Assert.Contains(first.Findings!["rules"]!.AsArray(), r => r!["ruleId"]!.GetValue<string>() == "PROTO-J-001");

        // New tools start unknown and unconfirmed with the environment's default action; annotations only suggest.
        var policies = (await owner.GetFromJsonAsync<List<ToolPolicyDto>>("/api/v1/projects/stock/servers/inventory/environments/test/tool-policies", Ct))!
            .ToDictionary(p => p.ToolName);
        Assert.Equal(("read-only", "allow"), (policies["get_stock"].Classification, policies["get_stock"].Action));   // a person's policy is kept
        Assert.NotNull(policies["get_stock"].ConfirmedByUserId);
        Assert.Equal(("unknown", "allow", "mutating", true, (Guid?)null), (policies["adjust_stock"].Classification, policies["adjust_stock"].Action,
            policies["adjust_stock"].SuggestedClassification, policies["adjust_stock"].BlockInvalidArguments, policies["adjust_stock"].ConfirmedByUserId));
        Assert.Equal("read-only", policies["list_warehouses"].SuggestedClassification);

        var again = await DiscoverAsync(owner);
        Assert.Equal((first.Snapshot.Id, false), (again.Snapshot!.Id, again.CatalogChanged));   // deduplicated
        Assert.Single((await owner.GetFromJsonAsync<List<ServerVersionDto>>("/api/v1/projects/stock/servers/inventory/versions", Ct))!);

        // The server changes its catalog but not its version.
        var etag = (await owner.GetFromJsonAsync<ServerDto>("/api/v1/projects/stock/servers/inventory", Ct))!.Environments[0].ETag;
        var change = new HttpRequestMessage(HttpMethod.Put, "/api/v1/projects/stock/servers/inventory/environments/test")
        {
            Content = JsonContent.Create(new PutServerEnvironmentRequest(new JsonObject { ["transport"] = "streamable-http", ["url"] = v2.Url.ToString() }, "internal", null, 4, pool)),
        };
        change.Headers.IfMatch.ParseAdd(etag);
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(change, Ct)).StatusCode);
        var changed = await DiscoverAsync(owner);
        Assert.Equal(("completed", "1.0.0", true, true), (changed.Status, changed.ServerVersion, changed.LabelDrift, changed.CatalogChanged));
        Assert.Equal(first.Snapshot.ToolCount + 1, changed.Snapshot!.ToolCount);
        var snapshot = await SnapshotAsync(owner, changed);
        Assert.Equal(first.Snapshot.Id, snapshot.ChangedFromSnapshotId);
        Assert.Equal(new CatalogChangeDto("non-breaking", "transfer_stock", "Tool added (may change model tool selection)."), Assert.Single(snapshot.Changes));
        var versions = await owner.GetFromJsonAsync<List<ServerVersionDto>>("/api/v1/projects/stock/servers/inventory/versions", Ct);
        Assert.Equal([true, false], versions!.Select(v => v.LabelDrift));   // newest first: the drifted one
        var transfer = (await owner.GetFromJsonAsync<List<ToolPolicyDto>>("/api/v1/projects/stock/servers/inventory/environments/test/tool-policies", Ct))!
            .Single(p => p.ToolName == "transfer_stock");
        Assert.Equal(("unknown", "destructive"), (transfer.Classification, transfer.SuggestedClassification));

        await using var db = host.Db();
        Assert.Equal(2, await db.ToolCatalogSnapshots.CountAsync(Ct));
        Assert.Equal(first.Snapshot.ToolCount + 1, await db.ToolDefinitionContents.CountAsync(Ct));   // unchanged tools stored once
        Assert.Equal(3, await db.AuditEvents.CountAsync(a => a.Action == "discovery.completed", Ct));
    }

    [Fact]
    public async Task A_server_only_discovered_is_removed_and_one_with_test_runs_is_deleted_with_its_runs()
    {
        await using var v1 = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var v2 = await Fixtures.StartHttpAsync(Fixtures.Modern, "--catalog-v2");
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, v1.Url);
        await using var worker = await StartWorkerAsync(host, pool);

        // Discovered twice with a changed catalog: snapshots, their tools, a version, a catalog diff and tool policies.
        Assert.Equal("completed", (await DiscoverAsync(owner)).Status);
        var etag = (await owner.GetFromJsonAsync<ServerDto>("/api/v1/projects/stock/servers/inventory", Ct))!.Environments[0].ETag;
        var change = new HttpRequestMessage(HttpMethod.Put, "/api/v1/projects/stock/servers/inventory/environments/test")
        {
            Content = JsonContent.Create(new PutServerEnvironmentRequest(new JsonObject { ["transport"] = "streamable-http", ["url"] = v2.Url.ToString() }, "internal", "allow", 4, pool)),
        };
        change.Headers.IfMatch.ParseAdd(etag);
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(change, Ct)).StatusCode);
        Assert.True((await DiscoverAsync(owner)).CatalogChanged);
        await using (var before = host.Db())
            Assert.True(await before.CatalogDiffs.AnyAsync(Ct) && await before.SnapshotTools.AnyAsync(Ct) && await before.ToolPolicies.AnyAsync(Ct));

        var deleted = await owner.DeleteAsync("/api/v1/projects/stock/servers/inventory", Ct);
        Assert.True(deleted.StatusCode == HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/api/v1/projects/stock/servers/inventory", Ct)).StatusCode);
        await using (var after = host.Db())
        {
            Assert.False(await after.McpServers.AnyAsync(Ct));
            Assert.False(await after.ServerEnvironments.AnyAsync(Ct));
            Assert.False(await after.Discoveries.AnyAsync(Ct) || await after.ToolCatalogSnapshots.AnyAsync(Ct) || await after.SnapshotTools.AnyAsync(Ct));
            Assert.False(await after.ServerVersions.AnyAsync(Ct) || await after.CatalogDiffs.AnyAsync(Ct) || await after.ToolPolicies.AnyAsync(Ct));
            Assert.Equal(1, await after.AuditEvents.CountAsync(a => a.Action == "server.deleted" && a.EntityId == "inventory", Ct));
        }

        // The key is free again. A server that has run tests can be deleted too, and its runs go with it.
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("inventory", "Inventory"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test", new PutServerEnvironmentRequest(
            new JsonObject { ["transport"] = "streamable-http", ["url"] = v1.Url.ToString() }, "internal", "allow", 4, pool), Ct)).StatusCode);
        var execution = await RunAsync(owner, [Functional], trials: 1);
        Assert.Equal("completed", (await WaitAsync(owner, execution.Id, e => e.Status is "completed" or "failed" or "cancelled")).Status);
        // Results refer to the server by its key: once it has any, only the name may change.
        var etagNow = (await owner.GetFromJsonAsync<ServerDto>("/api/v1/projects/stock/servers/inventory", Ct))!.ETag;
        var rekey = new HttpRequestMessage(HttpMethod.Put, "/api/v1/projects/stock/servers/inventory") { Content = JsonContent.Create(new UpdateServerRequest("Inventory", "stock-mcp")) };
        rekey.Headers.IfMatch.ParseAdd(etagNow);
        var rekeyed = await owner.SendAsync(rekey, Ct);
        Assert.Equal(HttpStatusCode.Conflict, rekeyed.StatusCode);
        Assert.Contains("server-in-use", await rekeyed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        var archived = await owner.PostAsync("/api/v1/projects/stock/servers/inventory/archive", null, Ct);
        Assert.Equal("archived", (await archived.Content.ReadFromJsonAsync<ServerDto>(Ct))!.Status);
        var rerun = await owner.PostAsJsonAsync("/api/v1/projects/stock/executions", new CreateExecutionRequest("inventory", "test", [Functional], null, null, 1, null, null), Ct);
        Assert.False(rerun.IsSuccessStatusCode);   // an archived server is not tested any more

        var deletedWithHistory = await owner.DeleteAsync("/api/v1/projects/stock/servers/inventory", Ct);
        Assert.True(deletedWithHistory.StatusCode == HttpStatusCode.NoContent, await deletedWithHistory.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/api/v1/projects/stock/servers/inventory", Ct)).StatusCode);
        Assert.DoesNotContain((await owner.GetFromJsonAsync<List<ServerDto>>("/api/v1/projects/stock/servers", Ct))!, s => s.Key == "inventory");
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/projects/stock/executions/{execution.Id}", Ct)).StatusCode);
        await using (var gone = host.Db())
        {
            Assert.False(await gone.McpServers.AnyAsync(Ct));
            Assert.False(await gone.Executions.AnyAsync(Ct) || await gone.ExecutionItems.AnyAsync(Ct) || await gone.Attempts.AnyAsync(Ct) || await gone.Jobs.AnyAsync(Ct));
            Assert.False(await gone.Scenarios.AnyAsync(Ct) || await gone.ScenarioVersions.AnyAsync(Ct));
            Assert.Equal(2, await gone.AuditEvents.CountAsync(a => a.Action == "server.deleted" && a.EntityId == "inventory", Ct));
        }

        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("inventory", "Inventory"), Ct)).StatusCode);
    }

    [Fact]
    public async Task A_discovery_the_egress_policy_refuses_fails_with_the_reason()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url, egress: false);
        await using var worker = await StartWorkerAsync(host, pool);

        var discovery = await DiscoverAsync(owner);
        Assert.Equal(("failed", null), (discovery.Status, discovery.Snapshot));
        Assert.Contains("Egress denied: no mcp network rule allows 127.0.0.1", discovery.Error, StringComparison.Ordinal);
    }

    private static async Task<DiscoveryDto> DiscoverAsync(HttpClient owner)
    {
        var response = await owner.PostAsync("/api/v1/projects/stock/servers/inventory/environments/test/discoveries", null, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var discovery = (await response.Content.ReadFromJsonAsync<DiscoveryDto>(Ct))!;
        for (var i = 0; i < 600 && discovery.Status is "pending" or "running"; i++)
        {
            await Task.Delay(100, Ct);
            discovery = (await owner.GetFromJsonAsync<DiscoveryDto>($"/api/v1/projects/stock/discoveries/{discovery.Id}", Ct))!;
        }

        return discovery;
    }

    private static async Task<CatalogSnapshotDto> SnapshotAsync(HttpClient owner, DiscoveryDto discovery) =>
        (await owner.GetFromJsonAsync<CatalogSnapshotDto>($"/api/v1/projects/stock/servers/inventory/catalog-snapshots/{discovery.Snapshot!.Id}", Ct))!;

    /// <summary>An independent local discovery with the engine (as the CLI does it): its catalog hash and tool count.</summary>
    private static async Task<(string Hash, int Tools)> EngineCatalogAsync(Uri url)
    {
        var project = Scenarios.DocumentLoader.LoadProject($$"""
            apiVersion: sentinel/v1
            kind: Project
            servers:
              - key: inventory
                environments:
                  test: { transport: streamable-http, url: "{{url}}" }
            """, Path.Combine(Fixtures.RepoRoot, "sentinel.yaml")).Value!;
        var scenario = Scenarios.DocumentLoader.LoadScenario("""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: local.discover, title: Local discovery, category: protocol, type: negative }
            spec:
              server: inventory
              protocol: { rules: [PROTO-J-001] }
            """, "local").Value!;
        var report = await new Orchestration.RunCoordinator(new Orchestration.EnvironmentSecretResolver()).RunAsync(new Orchestration.RunRequest
        {
            Project = project, Scenarios = [scenario], Environment = "test", MaxErrorRate = 1,
        }, cancellationToken: Ct);
        var discovery = report.Scenarios.Single().Items.Single().Trace.Discovery!;
        return (discovery.CatalogHash!, discovery.Tools.Count);
    }

    private static async Task<string?> ConnectionNameAsync(HttpClient management, string instance)
    {
        var connections = await management.GetFromJsonAsync<JsonArray>("connections", Ct);
        return connections!.FirstOrDefault(c => c!["client_properties"]?["connection_name"]?.GetValue<string>() == $"mcp-sentinel-worker {instance}"
                                                && c["state"]?.GetValue<string>() == "running")?["name"]?.GetValue<string>();
    }

    private async Task UntilQueueEmptyAsync(string pool)
    {
        for (var i = 0; i < 100; i++)
        {
            await using var connection = await new ConnectionFactory { Uri = new Uri(Rabbit.Uri) }.CreateConnectionAsync(Ct);
            await using var channel = await connection.CreateChannelAsync(cancellationToken: Ct);
            if ((await channel.QueueDeclarePassiveAsync("sentinel.jobs." + pool, Ct)).MessageCount == 0) return;
            await Task.Delay(100, Ct);
        }

        Assert.Fail("The pool queue was not consumed.");
    }

    private static async Task UntilAsync(ApiHost host, Func<Infrastructure.Persistence.SentinelDbContext, Task<bool>> condition)
    {
        for (var i = 0; i < 150; i++)
        {
            await using var db = host.Db();
            if (await condition(db)) return;
            await Task.Delay(100, Ct);
        }

        Assert.Fail("Condition not reached.");
    }

    private RabbitMqFixture Rabbit { get; } = rabbit;

    private async Task<uint> DeadLetterCountAsync(IChannel _)
    {
        // A fresh channel per check: a passive declare of a missing queue closes the channel (404).
        await using var connection = await new ConnectionFactory { Uri = new Uri(Rabbit.Uri) }.CreateConnectionAsync(Ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: Ct);
        try
        {
            return (await channel.QueueDeclarePassiveAsync("sentinel.jobs.dead", Ct)).MessageCount;
        }
        catch (RabbitMQ.Client.Exceptions.OperationInterruptedException ex) when (ex.ShutdownReason?.ReplyCode == 404)
        {
            return 0;
        }
    }

    private async Task<ApiHost> HostAsync(int leaseSeconds = 60, Dictionary<string, string>? extra = null)
    {
        Assert.SkipWhen(Rabbit.Unavailable is not null, Rabbit.Unavailable ?? "");
        return new ApiHost(await Sql.CreateMigratedDatabaseAsync(Ct), Idp, new Dictionary<string, string>(extra ?? [])
        {
            ["Sentinel:Workers:LeaseSeconds"] = leaseSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Sentinel:RabbitMq:Uri"] = Rabbit.Uri,
            ["Sentinel:Dispatch:IntervalMilliseconds"] = "200",
            ["Sentinel:Workers:Clients:0:ClientId"] = "sentinel-worker",
            ["Sentinel:Workers:Clients:0:Pools:0"] = "*",
        });
    }

    private async Task<RunningWorker> StartWorkerAsync(ApiHost host, string pool, string instance = "e2e")
    {
        var token = Idp.AccessToken(new IdpUser("service-account-sentinel-worker", "worker"), client: "sentinel-worker", roles: ["sentinel-worker"], lifetime: TimeSpan.FromHours(1));
        var http = host.KestrelAddress is { } kestrel ? new HttpClient { BaseAddress = kestrel } : new HttpClient(host.Server.CreateHandler()) { BaseAddress = new Uri("https://localhost") };
        var platform = new PlatformClient(http, _ => Task.FromResult(token));
        var options = new WorkerOptions { Pool = pool, RabbitMqUri = Rabbit.Uri, MaxConcurrency = 2, InstanceName = instance };
        var consumer = new JobConsumer(platform, new JobRunner(platform, NullLogger<JobRunner>.Instance, TimeSpan.FromSeconds(1)), options, NullLogger<JobConsumer>.Instance);
        await consumer.StartAsync(Ct);
        for (var i = 0; i < 100 && consumer.WorkerId is null; i++) await Task.Delay(50, Ct);
        Assert.NotNull(consumer.WorkerId);
        return new RunningWorker(consumer);
    }

    private sealed class RunningWorker(JobConsumer consumer) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await consumer.StopAsync(CancellationToken.None);
            consumer.Dispose();
        }
    }

    /// <summary>With <paramref name="egress"/>, the pool may reach the loopback fixture over http (a CIDR rule names the denied range).</summary>
    private static async Task<(HttpClient Owner, string Pool)> SetUpAsync(ApiHost host, Uri mcpUrl, bool egress = true, string? poolKey = null)
    {
        var pool = poolKey ?? "e2e-" + Guid.NewGuid().ToString("N")[..8];
        var project = await host.ProjectAsync("stock");
        var (owner, _) = await host.CallerWithRoleAsync("owner", "project-owner", project);
        var (admin, _) = await host.CallerWithRoleAsync("admin", "platform-admin");
        await admin.PostAsJsonAsync("/api/v1/worker-pools", new CreateWorkerPoolRequest(pool, "E2E", "local"), Ct);
        if (egress)
        {
            var rule = await admin.PostAsJsonAsync("/api/v1/network-rules", new CreateNetworkRuleRequest("mcp", pool, null, "127.0.0.1/32", "*", true), Ct);
            Assert.Equal(HttpStatusCode.Created, rule.StatusCode);
        }

        await owner.PostAsJsonAsync("/api/v1/projects/stock/environments", new EnvironmentRequest("test", false), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("inventory", "Inventory"), Ct);
        var put = await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test", new PutServerEnvironmentRequest(
            new JsonObject { ["transport"] = "streamable-http", ["url"] = mcpUrl.ToString() }, "internal", "allow", 4, pool), Ct);   // the owner allows unclassified tools in this test environment
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test/tool-policies/get_stock",
            new PutToolPolicyRequest("read-only", "allow", true), Ct);
        return (owner, pool);
    }

    private static async Task<ExecutionDto> RunAsync(HttpClient owner, string[] scenarios, int trials)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/projects/stock/executions", new CreateExecutionRequest("inventory", "test", scenarios, null, null, trials, null, null), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ExecutionDto>(Ct))!;
    }

    private static async Task<ExecutionDto> WaitAsync(HttpClient owner, Guid id, Func<ExecutionDto, bool> until)
    {
        ExecutionDto? last = null;
        for (var i = 0; i < 600; i++)
        {
            last = await owner.GetFromJsonAsync<ExecutionDto>($"/api/v1/projects/stock/executions/{id}", Ct);
            if (until(last!)) return last!;
            await Task.Delay(100, Ct);
        }

        Assert.Fail($"Execution did not finish: {last?.Status} {last?.Counters}");
        return last!;
    }
}
