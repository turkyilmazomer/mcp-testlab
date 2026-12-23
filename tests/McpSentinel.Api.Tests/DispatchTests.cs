using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using McpSentinel.Application.Dispatch;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Execution;
using McpSentinel.Infrastructure.Dispatch;
using McpSentinel.Infrastructure.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;

[assembly: AssemblyFixture(typeof(McpSentinel.Api.Tests.RabbitMqFixture))]

namespace McpSentinel.Api.Tests;

/// <summary>RabbitMQ 4.4.2 for the whole test assembly (the version spike S5 measured), with the management API for topology checks.</summary>
public sealed class RabbitMqFixture : IAsyncLifetime
{
    private RabbitMqContainer? _container;

    public string? Unavailable { get; private set; }

    public string Uri => _container!.GetConnectionString();

    public Uri Management => new($"http://{_container!.Hostname}:{_container.GetMappedPublicPort(15672)}/api/");

    public async ValueTask InitializeAsync()
    {
        try
        {
            _container = new RabbitMqBuilder("rabbitmq:4.4.2-management-alpine").WithPortBinding(15672, true).Build();
            await _container.StartAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Unavailable = $"RabbitMQ container unavailable (Docker needed): {ex.Message}";
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null) await _container.DisposeAsync();
    }

    public HttpClient ManagementClient()
    {
        var client = new HttpClient { BaseAddress = Management };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes("rabbitmq:rabbitmq")));
        return client;
    }
}

/// <summary>Scheduler, outbox publisher, reaper and leader election (ARCHITECTURE §8.2–8.3, spikes S3 and S5).</summary>
public sealed class DispatchTests(SqlServerFixture sql, RabbitMqFixture rabbit) : ApiTestBase(sql)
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

    private SqlServerFixture Sql { get; } = sql;

    [Fact]
    public async Task The_scheduler_queues_within_the_environment_window_and_the_outbox_reaches_the_pool_queue()
    {
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, maxParallelItems: 2);
        var execution = await RunAsync(owner, trials: 6);

        Assert.Equal(2, await StepAsync<JobScheduler>(host, s => s.RunOnceAsync(Ct)));
        Assert.Equal(0, await StepAsync<JobScheduler>(host, s => s.RunOnceAsync(Ct)));   // window full
        Assert.Equal(2, await StepAsync<OutboxPublisher>(host, s => s.RunOnceAsync(Ct)));

        var messages = await DrainAsync(pool);
        await using (var db = host.Db())
        {
            var queued = await db.Jobs.Where(j => j.ExecutionId == execution.Id && j.Status == JobStatus.Queued).Select(j => j.Id).ToListAsync(Ct);
            Assert.Equal(queued.Order(), messages.Select(m => m["jobId"]!.GetValue<Guid>()).Order());
            Assert.Equal(ExecutionStatus.Running, (await db.Executions.SingleAsync(e => e.Id == execution.Id, Ct)).Status);
            Assert.All(await db.OutboxMessages.ToListAsync(Ct), m => Assert.NotNull(m.SentUtc));

            // One job finishes: exactly one more fits the window.
            await db.Database.ExecuteSqlAsync($"UPDATE execution.Jobs SET Status = 'Completed' WHERE Id = {queued[0]}", Ct);
        }

        Assert.Equal(1, await StepAsync<JobScheduler>(host, s => s.RunOnceAsync(Ct)));
    }

    [Fact]
    public async Task Jobs_of_an_execution_being_cancelled_are_not_scheduled()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host, maxParallelItems: 1);
        var execution = await RunAsync(owner, trials: 3);
        // The cancel use case cancels unclaimed jobs itself; this covers the race where a cancel request is recorded while
        // jobs are still pending (e.g. between the request and its job updates): the scheduler must not queue them.
        await using (var db = host.Db())
            await db.Database.ExecuteSqlAsync($"UPDATE execution.Executions SET CancelRequestedUtc = SYSUTCDATETIME() WHERE Id = {execution.Id}", Ct);
        Assert.Equal(0, await StepAsync<JobScheduler>(host, s => s.RunOnceAsync(Ct)));
    }

    [Fact]
    public async Task An_unreachable_broker_keeps_messages_in_the_outbox_and_readiness_degraded()
    {
        var cs = await Sql.CreateMigratedDatabaseAsync(Ct);
        var closedPort = FreePort();
        await using var down = new ApiHost(cs, Idp, Settings($"amqp://rabbitmq:rabbitmq@127.0.0.1:{closedPort}/"));
        var (owner, pool) = await SetUpAsync(down, maxParallelItems: 4);
        await RunAsync(owner, trials: 2);
        await StepAsync<JobScheduler>(down, s => s.RunOnceAsync(Ct));

        Assert.Equal(0, await StepAsync<OutboxPublisher>(down, s => s.RunOnceAsync(Ct)));
        await using (var db = down.Db())
        {
            var unsent = await db.OutboxMessages.Where(m => m.SentUtc == null).OrderBy(m => m.Id).ToListAsync(Ct);
            Assert.Equal(2, unsent.Count);
            Assert.Equal(1, unsent[0].PublishAttempts);   // the batch stops at the first unavailable result
            Assert.StartsWith("Unavailable", unsent[0].LastError, StringComparison.Ordinal);
        }

        var ready = JsonNode.Parse(await down.Browser().GetStringAsync("/health/ready", Ct))!;
        Assert.Equal("Degraded", ready["checks"]!["message-broker"]!["status"]!.GetValue<string>());

        // The broker is back (an instance with the right address): everything waiting is published, nothing lost.
        await using var up = new ApiHost(cs, Idp, Settings(Rabbit.Uri));
        Assert.Equal(2, await StepAsync<OutboxPublisher>(up, s => s.RunOnceAsync(Ct)));
        Assert.Equal(2, (await DrainAsync(pool)).Count);
    }

    [Fact]
    public async Task An_unroutable_message_stays_unsent_and_goes_out_once_the_queue_exists_again()
    {
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, maxParallelItems: 1);
        var execution = await RunAsync(owner, trials: 2);
        await StepAsync<JobScheduler>(host, s => s.RunOnceAsync(Ct));
        Assert.Equal(1, await StepAsync<OutboxPublisher>(host, s => s.RunOnceAsync(Ct)));   // declares the pool queue
        await DrainAsync(pool);

        using (var management = Rabbit.ManagementClient())
            Assert.True((await management.DeleteAsync($"queues/%2F/{RabbitMqDispatcher.QueueOf(pool)}", Ct)).IsSuccessStatusCode);   // an operator deletes it

        await using (var db = host.Db())
            await db.Database.ExecuteSqlAsync($"UPDATE execution.Jobs SET Status = 'Completed' WHERE ExecutionId = {execution.Id} AND Status = 'Queued'", Ct);
        await StepAsync<JobScheduler>(host, s => s.RunOnceAsync(Ct));
        Assert.Equal(0, await StepAsync<OutboxPublisher>(host, s => s.RunOnceAsync(Ct)));
        await using (var db = host.Db())
            Assert.StartsWith("Unroutable", (await db.OutboxMessages.SingleAsync(m => m.SentUtc == null, Ct)).LastError, StringComparison.Ordinal);

        Assert.Equal(1, await StepAsync<OutboxPublisher>(host, s => s.RunOnceAsync(Ct)));   // queue declared again, message delivered
        Assert.Single(await DrainAsync(pool));
    }

    [Fact]
    public async Task The_reaper_requeues_expired_leases_kills_exhausted_jobs_and_republishes_lost_messages()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host, maxParallelItems: 10);
        var execution = await RunAsync(owner, trials: 4);
        await StepAsync<JobScheduler>(host, s => s.RunOnceAsync(Ct));
        await StepAsync<OutboxPublisher>(host, s => s.RunOnceAsync(Ct));

        Guid retry, exhausted, lost, waiting;
        await using (var db = host.Db())
        {
            var jobs = await db.Jobs.Where(j => j.ExecutionId == execution.Id).OrderBy(j => j.CreatedUtc).ThenBy(j => j.Id).ToListAsync(Ct);
            (retry, exhausted, lost, waiting) = (jobs[0].Id, jobs[1].Id, jobs[2].Id, jobs[3].Id);
            var past = DateTime.UtcNow.AddMinutes(-1);
            jobs[0].Lease(Guid.NewGuid(), Guid.NewGuid(), past, past.AddMinutes(-5));               // attempt 1 of 3, lease expired
            for (var attempt = 1; attempt <= 3; attempt++)                                          // attempt 3 of 3, lease expired
            {
                jobs[1].Lease(Guid.NewGuid(), Guid.NewGuid(), past, past.AddMinutes(-5));
                if (attempt < 3) jobs[1].ReturnAfterExpiredLease(DateTime.UtcNow);
            }

            await db.SaveChangesAsync(Ct);
            await db.Database.ExecuteSqlAsync($"UPDATE execution.Jobs SET QueuedUtc = DATEADD(minute, -30, SYSUTCDATETIME()) WHERE Id IN ({lost}, {waiting})", Ct);
            // "waiting" still has an unsent message (broker down): it must not get a second one.
            db.OutboxMessages.Add(OutboxMessage.JobDispatch(await db.Jobs.SingleAsync(j => j.Id == waiting, Ct), "general", DateTime.UtcNow));
            await db.SaveChangesAsync(Ct);
        }

        var (requeued, dead, republished) = await StepAsync<Reaper, (int, int, int)>(host, r => r.RunOnceAsync(Ct));
        Assert.Equal((1, 1, 1), (requeued, dead, republished));

        await using (var db = host.Db())
        {
            var byId = await db.Jobs.Include(j => j.Items).ThenInclude(i => i.Item).Where(j => j.ExecutionId == execution.Id).ToDictionaryAsync(j => j.Id, Ct);
            Assert.Equal((JobStatus.Queued, null), (byId[retry].Status, byId[retry].LeaseToken));
            Assert.Equal(JobStatus.Dead, byId[exhausted].Status);
            Assert.All(byId[exhausted].Items, i => Assert.Equal((ItemOutcome.Errored, "worker-lost"), (i.Item.Outcome!.Value, i.Item.FailureCategory)));
            var counters = await db.Executions.SingleAsync(e => e.Id == execution.Id, Ct);
            Assert.Equal((1, 1), (counters.ErroredItems, counters.CompletedItems));
            var unsent = await db.OutboxMessages.Where(m => m.SentUtc == null).Select(m => m.JobId).ToListAsync(Ct);
            Assert.Equal(3, unsent.Count);   // retry + lost (new) + waiting (the one it already had)
            Assert.Equal(1, unsent.Count(id => id == waiting));
        }
    }

    [Fact]
    public async Task The_reaper_abandons_the_lost_attempt_and_ends_jobs_of_a_cancelled_execution()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host, maxParallelItems: 10);
        var running = await RunAsync(owner, trials: 1);
        var cancelled = await RunAsync(owner, trials: 1);
        await StepAsync<JobScheduler>(host, s => s.RunOnceAsync(Ct));

        await using (var db = host.Db())
        {
            var pool = await db.Jobs.Where(j => j.ExecutionId == running.Id).Select(j => j.PoolId).FirstAsync(Ct);
            var worker = Domain.Execution.Worker.Register(pool, "sentinel-worker", "crashed", "1.0.0", "{}", DateTime.UtcNow);
            db.Workers.Add(worker);
            var past = DateTime.UtcNow.AddMinutes(-1);
            foreach (var job in await db.Jobs.Include(j => j.Items).Where(j => j.ExecutionId == running.Id || j.ExecutionId == cancelled.Id).ToListAsync(Ct))
            {
                job.Lease(worker.Id, Guid.NewGuid(), past, past.AddMinutes(-5));
                db.Attempts.Add(Attempt.Start(job.Items[0].ExecutionItemId, job.Id, job.Attempt, worker.Id, past.AddMinutes(-5)));
            }

            await db.SaveChangesAsync(Ct);
            // Cancelled while its only job was held by the worker that then disappeared.
            (await db.Executions.SingleAsync(e => e.Id == cancelled.Id, Ct)).RequestCancel(DateTime.UtcNow);
            await db.SaveChangesAsync(Ct);
        }

        var (requeued, dead, _) = await StepAsync<Reaper, (int, int, int)>(host, r => r.RunOnceAsync(Ct));
        Assert.Equal((1, 0), (requeued, dead));

        await using (var db = host.Db())
        {
            var attempts = await db.Attempts.ToListAsync(Ct);
            Assert.All(attempts, a => Assert.Equal((AttemptStatus.Abandoned, "lease expired (attempt 1)"), (a.Status, a.TerminationReason)));
            Assert.Equal(JobStatus.Queued, (await db.Jobs.SingleAsync(j => j.ExecutionId == running.Id, Ct)).Status);
            Assert.Equal(JobStatus.Cancelled, (await db.Jobs.SingleAsync(j => j.ExecutionId == cancelled.Id, Ct)).Status);
            Assert.Equal(ItemOutcome.Cancelled, (await db.ExecutionItems.SingleAsync(i => i.ExecutionId == cancelled.Id, Ct)).Outcome);
            Assert.Equal(ExecutionStatus.Cancelled, (await db.Executions.SingleAsync(e => e.Id == cancelled.Id, Ct)).Status);
            // The scheduler's message (never published here) plus the reaper's new one.
            Assert.Equal(2, await db.OutboxMessages.CountAsync(m => m.SentUtc == null && db.Jobs.Any(j => j.Id == m.JobId && j.ExecutionId == running.Id), Ct));
        }
    }

    [Fact]
    public async Task An_item_that_already_has_its_result_is_not_counted_again_when_its_job_dies()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host, maxParallelItems: 10);
        var execution = await RunAsync(owner, trials: 2);
        await StepAsync<JobScheduler>(host, s => s.RunOnceAsync(Ct));
        await StepAsync<OutboxPublisher>(host, s => s.RunOnceAsync(Ct));

        await using (var db = host.Db())
        {
            var job = await db.Jobs.Include(j => j.Items).ThenInclude(i => i.Item).Where(j => j.ExecutionId == execution.Id).OrderBy(j => j.CreatedUtc).ThenBy(j => j.Id).FirstAsync(Ct);
            var past = DateTime.UtcNow.AddMinutes(-1);
            for (var attempt = 1; attempt <= job.MaxAttempts; attempt++)
            {
                job.Lease(Guid.NewGuid(), Guid.NewGuid(), past, past.AddMinutes(-5));
                if (attempt < job.MaxAttempts) job.ReturnAfterExpiredLease(DateTime.UtcNow);
            }

            // The worker stored the item's result and vanished before it could complete the job.
            Assert.True(job.Items.Single().Item.Complete(ItemOutcome.Passed, 5, null, "All 1 blocking assertion(s) passed.", DateTime.UtcNow));
            await db.SaveChangesAsync(Ct);
            await db.Database.ExecuteSqlAsync($"UPDATE execution.Executions SET CompletedItems = 1, PassedItems = 1 WHERE Id = {execution.Id}", Ct);
        }

        var (_, dead, _) = await StepAsync<Reaper, (int, int, int)>(host, r => r.RunOnceAsync(Ct));
        Assert.Equal(1, dead);
        await using (var db = host.Db())
        {
            var counters = await db.Executions.SingleAsync(e => e.Id == execution.Id, Ct);
            Assert.Equal((1, 1, 0), (counters.CompletedItems, counters.PassedItems, counters.ErroredItems));   // it used to become 2 completed, 1 errored
            Assert.Equal(1, await db.ExecutionItems.CountAsync(i => i.ExecutionId == execution.Id && i.Outcome == ItemOutcome.Passed, Ct));
        }
    }

    [Fact]
    public async Task A_discovery_that_no_worker_ever_takes_is_ended_with_the_reason_instead_of_waiting_for_ever()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host, maxParallelItems: 10);
        var response = await owner.PostAsync("/api/v1/projects/stock/servers/inventory/environments/test/discoveries", null, Ct);
        var discovery = (await response.Content.ReadFromJsonAsync<DiscoveryDto>(Ct))!;
        var execution = await RunAsync(owner, trials: 1);   // a run may wait in a long queue: it is not ended this way
        await StepAsync<JobScheduler>(host, s => s.RunOnceAsync(Ct));

        // Twenty minutes: still waiting.
        await using (var db = host.Db())
            await db.Database.ExecuteSqlAsync($"UPDATE execution.Jobs SET CreatedUtc = DATEADD(minute, -20, SYSUTCDATETIME())", Ct);
        Assert.Equal(0, (await StepAsync<Reaper, (int, int, int)>(host, r => r.RunOnceAsync(Ct))).Item2);
        Assert.Equal("pending", (await owner.GetFromJsonAsync<DiscoveryDto>($"/api/v1/projects/stock/discoveries/{discovery.Id}", Ct))!.Status);

        await using (var db = host.Db())
            await db.Database.ExecuteSqlAsync($"UPDATE execution.Jobs SET CreatedUtc = DATEADD(minute, -31, SYSUTCDATETIME())", Ct);
        Assert.Equal(1, (await StepAsync<Reaper, (int, int, int)>(host, r => r.RunOnceAsync(Ct))).Item2);
        var failed = await owner.GetFromJsonAsync<DiscoveryDto>($"/api/v1/projects/stock/discoveries/{discovery.Id}", Ct);
        Assert.Equal("failed", failed!.Status);
        Assert.Contains("No worker took this job within 30 minutes", failed.Error, StringComparison.Ordinal);
        await using (var db = host.Db())
        {
            Assert.Equal(JobStatus.Failed, (await db.Jobs.SingleAsync(j => j.Type == JobType.Discovery, Ct)).Status);
            Assert.Equal(JobStatus.Queued, (await db.Jobs.SingleAsync(j => j.ExecutionId == execution.Id, Ct)).Status);
        }
    }

    [Fact]
    public async Task A_discovery_whose_workers_all_vanish_fails_instead_of_staying_running()
    {
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host, maxParallelItems: 10);
        var response = await owner.PostAsync("/api/v1/projects/stock/servers/inventory/environments/test/discoveries", null, Ct);
        var discovery = (await response.Content.ReadFromJsonAsync<DiscoveryDto>(Ct))!;
        await StepAsync<JobScheduler>(host, s => s.RunOnceAsync(Ct));

        await using (var db = host.Db())
        {
            var job = await db.Jobs.SingleAsync(j => j.Type == JobType.Discovery, Ct);
            var past = DateTime.UtcNow.AddMinutes(-1);
            for (var attempt = 1; attempt <= job.MaxAttempts; attempt++)
            {
                job.Lease(Guid.NewGuid(), Guid.NewGuid(), past, past.AddMinutes(-5));
                if (attempt < job.MaxAttempts) job.ReturnAfterExpiredLease(DateTime.UtcNow);
            }

            await db.SaveChangesAsync(Ct);
        }

        var (_, dead, _) = await StepAsync<Reaper, (int, int, int)>(host, r => r.RunOnceAsync(Ct));
        Assert.Equal(1, dead);
        var failed = await owner.GetFromJsonAsync<DiscoveryDto>($"/api/v1/projects/stock/discoveries/{discovery.Id}", Ct);
        Assert.Equal("failed", failed!.Status);
        Assert.Contains("worker lost", failed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Exactly_one_instance_leads_and_another_takes_over_when_it_goes()
    {
        var cs = await Sql.CreateMigratedDatabaseAsync(Ct);
        // Two instances = two processes = two connection pools (the application name is part of the pool key).
        var a = new SqlLeaderLock(cs, "instance-a");
        var b = new SqlLeaderLock(cs, "instance-b");
        var leader = await a.TryAcquireAsync("mcp-sentinel/test-lock", Ct);
        Assert.NotNull(leader);
        Assert.True(await leader.IsHeldAsync(Ct));
        Assert.Null(await b.TryAcquireAsync("mcp-sentinel/test-lock", Ct));

        await leader.DisposeAsync();   // S3: with Pooling=false the session ends and the lock is released at once
        var next = await b.TryAcquireAsync("mcp-sentinel/test-lock", Ct);
        Assert.NotNull(next);
        Assert.False(await leader.IsHeldAsync(Ct));
        await next.DisposeAsync();
    }

    [Fact]
    public async Task The_leader_loop_dispatches_new_executions_without_help()
    {
        var cs = await Sql.CreateMigratedDatabaseAsync(Ct);
        await using var host = new ApiHost(cs, Idp, Settings(Rabbit.Uri, loops: true));
        var (owner, pool) = await SetUpAsync(host, maxParallelItems: 3);
        await RunAsync(owner, trials: 3);

        var received = new List<JsonNode>();
        for (var i = 0; i < 100 && received.Count < 3; i++)
        {
            received.AddRange(await DrainAsync(pool));
            await Task.Delay(200, Ct);
        }

        Assert.Equal(3, received.Count);
    }

    [Fact]
    public async Task Every_pool_queue_is_a_quorum_queue_with_a_dead_letter_exchange()
    {
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, maxParallelItems: 1);
        await RunAsync(owner, trials: 1);
        await StepAsync<JobScheduler>(host, s => s.RunOnceAsync(Ct));
        await StepAsync<OutboxPublisher>(host, s => s.RunOnceAsync(Ct));

        using var management = Rabbit.ManagementClient();
        var queue = JsonNode.Parse(await management.GetStringAsync($"queues/%2F/{RabbitMqDispatcher.QueueOf(pool)}", Ct))!;
        Assert.Equal("quorum", queue["type"]!.GetValue<string>());
        Assert.Equal(RabbitMqDispatcher.DeadLetterExchange, queue["arguments"]!["x-dead-letter-exchange"]!.GetValue<string>());
        Assert.True(queue["durable"]!.GetValue<bool>());
        var dead = JsonNode.Parse(await management.GetStringAsync($"queues/%2F/{RabbitMqDispatcher.DeadLetterQueue}", Ct))!;
        Assert.Equal("quorum", dead["type"]!.GetValue<string>());
        await DrainAsync(pool);
    }

    private RabbitMqFixture Rabbit { get; } = rabbit;

    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static Dictionary<string, string> Settings(string uri, bool loops = false) => new()
    {
        ["Sentinel:RabbitMq:Uri"] = uri,
        ["Sentinel:Dispatch:LoopsEnabled"] = loops ? "true" : "false",
        ["Sentinel:Dispatch:IntervalMilliseconds"] = "200",
    };

    private async Task<ApiHost> HostAsync()
    {
        Assert.SkipWhen(Rabbit.Unavailable is not null, Rabbit.Unavailable ?? "");
        return new ApiHost(await Sql.CreateMigratedDatabaseAsync(Ct), Idp, Settings(Rabbit.Uri));
    }

    /// <summary>A unique pool per test (queues are shared across the assembly's broker).</summary>
    private static async Task<(HttpClient Owner, string Pool)> SetUpAsync(ApiHost host, int maxParallelItems)
    {
        var pool = "pool-" + Guid.NewGuid().ToString("N")[..8];
        var project = await host.ProjectAsync("stock");
        var (owner, _) = await host.CallerWithRoleAsync("owner", "project-owner", project);
        var (admin, _) = await host.CallerWithRoleAsync("admin", "platform-admin");
        await admin.PostAsJsonAsync("/api/v1/worker-pools", new CreateWorkerPoolRequest(pool, "Pool", "dmz"), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/environments", new EnvironmentRequest("test", false), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("inventory", "Inventory"), Ct);
        var put = await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test", new PutServerEnvironmentRequest(
            new JsonObject { ["transport"] = "streamable-http", ["url"] = "https://stock.test/mcp" }, "internal", null, maxParallelItems, pool), Ct);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        return (owner, pool);
    }

    private static async Task<ExecutionDto> RunAsync(HttpClient owner, int trials)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/projects/stock/executions",
            new CreateExecutionRequest("inventory", "test", [Protocol], null, null, trials, null, null), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ExecutionDto>(Ct))!;
    }

    private static async Task<T> StepAsync<TService, T>(ApiHost host, Func<TService, Task<T>> step) where TService : notnull
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await step(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private static Task<int> StepAsync<TService>(ApiHost host, Func<TService, Task<int>> step) where TService : notnull => StepAsync<TService, int>(host, step);

    private async Task<List<JsonNode>> DrainAsync(string pool)
    {
        var factory = new ConnectionFactory { Uri = new Uri(Rabbit.Uri) };
        await using var connection = await factory.CreateConnectionAsync(Ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: Ct);
        var messages = new List<JsonNode>();
        try
        {
            while (await channel.BasicGetAsync(RabbitMqDispatcher.QueueOf(pool), autoAck: true, Ct) is { } delivery)
                messages.Add(JsonNode.Parse(Encoding.UTF8.GetString(delivery.Body.Span))!);
        }
        catch (RabbitMQ.Client.Exceptions.OperationInterruptedException ex) when (ex.ShutdownReason?.ReplyCode == 404)
        {
            // The publisher declares a pool's queue with its first message; before that there is nothing to read.
        }

        return messages;
    }
}
