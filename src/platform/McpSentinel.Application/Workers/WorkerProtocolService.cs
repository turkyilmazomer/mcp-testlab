using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using McpSentinel.Application.Common;
using McpSentinel.Application.Executions;
using McpSentinel.Application.Models;
using McpSentinel.Application.Registry;
using McpSentinel.Application.Secrets;
using McpSentinel.Contracts.Workers;
using McpSentinel.Domain.Audit;
using McpSentinel.Domain.Execution;

namespace McpSentinel.Application.Workers;

public sealed class WorkerProtocolOptions
{
    public int LeaseSeconds { get; set; } = 60;
    public int HeartbeatSeconds { get; set; } = 15;

    /// <summary>IdP clients allowed to act as workers, and the pools each may serve ("*": any pool).</summary>
    public List<WorkerClient> Clients { get; set; } = [];

    public sealed class WorkerClient
    {
        public string ClientId { get; set; } = "";
        public List<string> Pools { get; set; } = [];
    }
}

/// <summary>
/// The worker side of ARCHITECTURE §8.2: register, claim (exactly once; ack after claim), heartbeat with cancellation,
/// lease-scoped secrets, item results (idempotent per attempt) and completion. Every call is bound to the worker's IdP
/// client and, for job calls, to the current lease token.
/// </summary>
public sealed partial class WorkerProtocolService(
    IWorkerStore store, IExecutionStore executions, IModelStore models, SecretResolver secrets, IUnitOfWork unitOfWork, TimeProvider clock,
    WorkerProtocolOptions options, Audit.AuditLog audit, ICatalogStore catalog, DiscoveryService discoveries, Scenarios.IGenerationStore generations,
    Scenarios.GenerationService generationService, IOAuthTokenStore oauthTokens, Secrets.ISecretRepository secretRepository, Secrets.ISecretProtector protector,
    Registry.IOAuthSignInStore signIns, Registry.OAuthSignInService signInService, IRegistryStore registry)
{
    /// <param name="keyPools">The pools of the worker key the caller authenticated with (null for IdP client credentials).</param>
    public async Task<RegisteredWorker> RegisterAsync(string clientId, RegisterWorkerRequest request, CancellationToken ct, IReadOnlyCollection<string>? keyPools = null)
    {
        var pool = await executions.FindPoolAsync(request.Pool, ct);
        if (pool is not { Enabled: true }) throw new NotFoundException("worker-pool-not-found", $"No enabled worker pool '{request.Pool}'.");
        RequirePoolAllowed(clientId, pool.Key, keyPools);
        var worker = Worker.Register(pool.Id, clientId, request.InstanceName, request.Version, (request.Capabilities ?? new JsonObject()).ToJsonString(), Now());
        store.Add(worker);
        await audit.RecordAsync("worker.registered", "worker", worker.Id.ToString(), null, new { pool = pool.Key, request.InstanceName, request.Version },
            actor: Actor(clientId), ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return new RegisteredWorker(worker.Id, pool.Key, options.HeartbeatSeconds, options.LeaseSeconds);
    }

    public async Task<WorkerHeartbeatResponse> HeartbeatAsync(string clientId, Guid workerId, WorkerHeartbeatRequest request, CancellationToken ct)
    {
        var worker = await RequireWorkerAsync(clientId, workerId, ct);
        worker.Heartbeat(request.Load, Now());
        await unitOfWork.SaveChangesAsync(ct);
        return new WorkerHeartbeatResponse(ApiEnum.Format(worker.Status));
    }

    /// <summary>Which servers of the worker's pool to look at now: those nobody looked at in the last 20 seconds.</summary>
    public async Task<DueServerChecks> DueServerChecksAsync(string clientId, Guid workerId, CancellationToken ct)
    {
        var worker = await RequireWorkerAsync(clientId, workerId, ct);
        if (worker.Status != WorkerStatus.Active) return new DueServerChecks([], []);
        var environments = await store.ServerEnvironmentsOfPoolAsync(worker.PoolId, ct);
        var checks = await registry.ServerChecksAsync([.. environments.Select(e => e.Id)], ct);
        var recent = Now().AddSeconds(-20);
        var due = environments
            // An address with a secret in it is not tried: a check sends no credential.
            .Where(e => e.Url is { } url && !url.Contains("${", StringComparison.Ordinal) && !(checks.GetValueOrDefault(e.Id) is { } c && c.Url == url && c.CheckedUtc > recent))
            .Select(e => new DueServerCheck(e.Id, e.Url!)).ToList();
        return due.Count == 0 ? new DueServerChecks([], []) : new DueServerChecks(due, await EgressAsync(worker.PoolId, ct));
    }

    /// <summary>What the worker saw. Not audited: it happens every half minute and decides nothing about a person.</summary>
    public async Task ServerChecksAsync(string clientId, Guid workerId, ServerCheckResults results, CancellationToken ct)
    {
        var worker = await RequireWorkerAsync(clientId, workerId, ct);
        var environments = (await store.ServerEnvironmentsOfPoolAsync(worker.PoolId, ct)).ToDictionary(e => e.Id);
        var checks = await registry.ServerChecksAsync([.. environments.Keys], ct);
        foreach (var r in results.Servers.DistinctBy(r => r.ServerEnvironmentId))
        {
            // Deleted, moved to another pool or given another address meanwhile: that answer is about something else.
            if (environments.GetValueOrDefault(r.ServerEnvironmentId)?.Url != r.Url || r.Url is null) continue;
            if (checks.GetValueOrDefault(r.ServerEnvironmentId) is { } check) check.Record(r.Url, r.Error, Now());
            else registry.AddServerCheck(Domain.Registry.ServerCheck.First(r.ServerEnvironmentId, r.Url, r.Error, Now()));
        }

        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is DuplicateKeyException or ConcurrencyConflictException)
        {
            unitOfWork.DiscardChanges();   // another worker of the pool was first, or the server was deleted: the next round writes it
        }
    }

    /// <summary>
    /// Exactly-once claim (rowversion): a duplicate delivery or a second worker gets 409 and simply acks its message.
    /// Refused when the execution is being cancelled, or when the environment's connection changed since the manifest
    /// was written (the result would not match the manifest).
    /// </summary>
    public Task<JobPackage> ClaimAsync(string clientId, Guid jobId, ClaimJobRequest request, CancellationToken ct) =>
        ConcurrencyRetry.RunAsync(unitOfWork, () => ClaimOnceAsync(clientId, jobId, request, ct));

    private async Task<JobPackage> ClaimOnceAsync(string clientId, Guid jobId, ClaimJobRequest request, CancellationToken ct)
    {
        var worker = await RequireWorkerAsync(clientId, request.WorkerId, ct);
        if (worker.Status != WorkerStatus.Active) throw new ConflictException("worker-not-active", $"The worker is {ApiEnum.Format(worker.Status)}.");
        var job = await store.GetJobAsync(jobId, ct) ?? throw new NotFoundException("job-not-found", "No such job.");
        if (job.PoolId != worker.PoolId) throw new AccessDeniedException("wrong-pool", "The job belongs to another worker pool.");
        if (job.Status != JobStatus.Queued) throw new ConflictException("job-not-claimable", $"The job is {ApiEnum.Format(job.Status)}.");
        if (job.Type == JobType.Discovery) return await ClaimDiscoveryAsync(worker, job, ct);
        if (job.Type == JobType.ScenarioGeneration) return await ClaimGenerationAsync(worker, job, ct);
        if (job.Type == JobType.OAuthSignIn) return await ClaimOAuthSignInAsync(worker, job, ct);

        var now = Now();
        var execution = await store.GetExecutionAsync(job.ExecutionId!.Value, ct);
        if (execution.CancelRequestedUtc is not null)
        {
            job.CancelIfNotRunning(now);
            execution.CountCancelled(job.Items.Count(i => i.Item.Cancel(now)));
            execution.CompleteIfDone(now);
            await unitOfWork.SaveChangesAsync(ct);
            throw new ConflictException("job-not-claimable", "The execution is being cancelled.");
        }

        var manifest = JsonNode.Parse(execution.Manifest)!;
        var environment = await store.GetServerEnvironmentAsync(execution.ServerEnvironmentId, ct);
        if (ConfigHash(environment) != manifest["server"]!["endpointConfigHash"]!.GetValue<string>())
        {
            job.FailBeforeStart("environment-changed", now);
            var refused = job.Items.Count(i => i.Item.MarkErrored("environment-changed", "The server environment's connection changed after the execution was created; the run was not started.", now));
            if (refused > 0) execution.CountErrored(refused);
            execution.CompleteIfDone(now);
            await unitOfWork.SaveChangesAsync(ct);
            throw new ConflictException("environment-changed", "The server environment's connection changed after the execution was created.");
        }

        var token = Guid.NewGuid();
        job.Lease(worker.Id, token, now.AddSeconds(options.LeaseSeconds), now);
        foreach (var i in job.Items)
        {
            i.Item.Start();
            store.Add(Attempt.Start(i.Item.Id, job.Id, job.Attempt, worker.Id, now));
        }

        execution.MarkRunning(now);
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException)
        {
            // Lost the race to another worker (the attempt row exists). A rowversion conflict is retried from the start:
            // it may come from another writer of the execution, and a retry re-reads the job (claimed → 409 then).
            unitOfWork.DiscardChanges();
            throw new ConflictException("job-not-claimable", "Another worker claimed the job first.");
        }

        return await PackageAsync(job, execution, manifest, environment, token, ct);
    }

    /// <summary>A discovery: the environment's connection and the pool's egress rules; no tool is called (block all).</summary>
    private async Task<JobPackage> ClaimDiscoveryAsync(Worker worker, Job job, CancellationToken ct)
    {
        var discovery = await catalog.DiscoveryOfJobAsync(job.Id, ct) ?? throw new InvalidOperationException("A discovery job without its discovery.");
        var environment = await store.GetServerEnvironmentAsync(discovery.ServerEnvironmentId, ct);
        var (serverKey, environmentKey) = await store.ServerEnvironmentKeysAsync(environment.Id, ct);
        var now = Now();
        var token = Guid.NewGuid();
        job.Lease(worker.Id, token, now.AddSeconds(options.LeaseSeconds), now);
        discovery.Start();
        await unitOfWork.SaveChangesAsync(ct);   // a rowversion conflict (another worker) is retried from the start → 409
        var project = ProjectDocument(await store.ProjectKeyAsync(job.ProjectId, ct), serverKey, environmentKey, environment);
        return new JobPackage(job.Id, Guid.Empty, job.Attempt, token, job.LeaseExpiresUtc!.Value, environmentKey, project, [],
            [.. SecretNames(environment.AuthConfig).Order(StringComparer.Ordinal)], await EgressAsync(job, ct), new JobToolPolicies("block", []))
        {
            Type = "discovery", Server = serverKey,
        };
    }

    /// <summary>
    /// One step of a dashboard OAuth sign-in: the environment's address and the pool's egress rules, no secret of the
    /// environment (the step talks to the authorization server only). The exchange step carries the single-use code and
    /// its PKCE verifier, under the lease.
    /// </summary>
    private async Task<JobPackage> ClaimOAuthSignInAsync(Worker worker, Job job, CancellationToken ct)
    {
        var signIn = await signIns.OAuthSignInOfJobAsync(job.Id, ct) ?? throw new InvalidOperationException("A sign-in job without its sign-in.");
        var environment = await store.GetServerEnvironmentAsync(signIn.ServerEnvironmentId, ct);
        var (serverKey, environmentKey) = await store.ServerEnvironmentKeysAsync(environment.Id, ct);
        var now = Now();
        if (signIn.IsExpired(now) || signIn.IsFinished)
        {
            signIn.Fail("The sign-in was not finished within 15 minutes; start it again.", now);
            job.FailBeforeStart("oauth-sign-in-expired", now);
            await unitOfWork.SaveChangesAsync(ct);
            throw new ConflictException("job-not-claimable", "The sign-in has expired.");
        }

        var step = signInService.StepFor(signIn, JsonNode.Parse(environment.AuthConfig)?["clientId"]?.GetValue<string>());
        var token = Guid.NewGuid();
        job.Lease(worker.Id, token, now.AddSeconds(options.LeaseSeconds), now);
        await unitOfWork.SaveChangesAsync(ct);   // a rowversion conflict (another worker) is retried from the start → 409
        var project = ProjectDocument(await store.ProjectKeyAsync(job.ProjectId, ct), serverKey, environmentKey, environment);
        return new JobPackage(job.Id, Guid.Empty, job.Attempt, token, job.LeaseExpiresUtc!.Value, environmentKey, project, [], [], await EgressAsync(job, ct),
            new JobToolPolicies("block", []))
        {
            Type = "oauth-sign-in", Server = serverKey, OAuthSignIn = step,
        };
    }

    /// <summary>What a sign-in step produced; a repeat after the step was recorded changes nothing.</summary>
    public Task OAuthSignInResultAsync(string clientId, Guid jobId, OAuthSignInResultRequest request, CancellationToken ct) =>
        ConcurrencyRetry.RunAsync(unitOfWork, async () =>
        {
            var (job, _) = await RequireLeaseAsync(clientId, jobId, request.LeaseToken, ct);
            if (job.Type != JobType.OAuthSignIn) throw new ConflictException("not-an-oauth-sign-in", "This job is not an OAuth sign-in step.");
            var signIn = await signIns.OAuthSignInOfJobAsync(job.Id, ct) ?? throw new InvalidOperationException("A sign-in job without its sign-in.");
            await signInService.RecordAsync(signIn, request, Actor(clientId), ct);
            await unitOfWork.SaveChangesAsync(ct);
        });

    /// <summary>
    /// A scenario generation: the catalog snapshot and the server's scenarios, the model with its credential reference, the
    /// pool's egress rules. No connection to the server under test, so none of its credentials (least privilege).
    /// </summary>
    private async Task<JobPackage> ClaimGenerationAsync(Worker worker, Job job, CancellationToken ct)
    {
        var generation = await generations.GenerationOfJobAsync(job.Id, ct) ?? throw new InvalidOperationException("A generation job without its request.");
        var environment = await store.GetServerEnvironmentAsync(generation.ServerEnvironmentId, ct);
        var (serverKey, environmentKey) = await store.ServerEnvironmentKeysAsync(environment.Id, ct);
        var project = ProjectDocument(await store.ProjectKeyAsync(job.ProjectId, ct), serverKey, environmentKey, environment);
        var secretNames = new List<string>();
        string? modelKey = null;
        if (generation.ModelConfigurationVersionId is { } versionId)
        {
            var (doc, secret) = await ModelDocumentAsync(versionId, ct);
            project["models"] = new JsonArray(doc);
            modelKey = doc["key"]!.GetValue<string>();
            if (secret is not null) secretNames.Add(secret);
        }

        var input = await generationService.InputAsync(generation, modelKey, ct);
        var now = Now();
        var token = Guid.NewGuid();
        job.Lease(worker.Id, token, now.AddSeconds(options.LeaseSeconds), now);
        await unitOfWork.SaveChangesAsync(ct);   // a rowversion conflict (another worker) is retried from the start → 409
        return new JobPackage(job.Id, Guid.Empty, job.Attempt, token, job.LeaseExpiresUtc!.Value, environmentKey, project, [], secretNames, await EgressAsync(job, ct),
            new JobToolPolicies("block", []))
        {
            Type = "scenario-generation", Server = serverKey, Generation = input,
        };
    }

    /// <summary>What a generation produced: every draft is validated by the platform; a repeat after it finished changes nothing.</summary>
    public async Task GenerationResultAsync(string clientId, Guid jobId, GenerationResultRequest request, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await ConcurrencyRetry.RunAsync(unitOfWork, () => GenerationResultOnceAsync(clientId, jobId, request, ct));
                return;
            }
            catch (DuplicateKeyException) when (attempt < 3)
            {
                // A scenario key was taken meanwhile: the next pass sees it and refuses that draft only.
                unitOfWork.DiscardChanges();
            }
        }
    }

    private async Task GenerationResultOnceAsync(string clientId, Guid jobId, GenerationResultRequest request, CancellationToken ct)
    {
        var (job, _) = await RequireLeaseAsync(clientId, jobId, request.LeaseToken, ct);
        if (job.Type != JobType.ScenarioGeneration) throw new ConflictException("not-a-generation", "This job is not a scenario generation.");
        var generation = await generations.GenerationOfJobAsync(job.Id, ct) ?? throw new InvalidOperationException("A generation job without its request.");
        if (generation.IsFinished) return;
        await generationService.RecordAsync(generation, request, Actor(clientId), ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>What a discovery observed; a repeat after the discovery finished changes nothing.</summary>
    public async Task DiscoveryResultAsync(string clientId, Guid jobId, DiscoveryResultRequest request, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await ConcurrencyRetry.RunAsync(unitOfWork, () => DiscoveryResultOnceAsync(clientId, jobId, request, ct));
                return;
            }
            catch (DuplicateKeyException) when (attempt < 3)
            {
                // A parallel discovery of the same server stored the same snapshot, definition or version first: read it.
                unitOfWork.DiscardChanges();
            }
        }
    }

    private async Task DiscoveryResultOnceAsync(string clientId, Guid jobId, DiscoveryResultRequest request, CancellationToken ct)
    {
        var (job, _) = await RequireLeaseAsync(clientId, jobId, request.LeaseToken, ct);
        if (job.Type != JobType.Discovery) throw new ConflictException("not-a-discovery", "This job is not a discovery.");
        var discovery = await catalog.DiscoveryOfJobAsync(job.Id, ct) ?? throw new InvalidOperationException("A discovery job without its discovery.");
        if (discovery.IsFinished) return;
        var environment = await store.GetServerEnvironmentAsync(discovery.ServerEnvironmentId, ct);
        await discoveries.RecordAsync(discovery, environment, request, Actor(clientId), ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    public Task<LeaseResponse> ExtendLeaseAsync(string clientId, Guid jobId, LeaseRequest request, CancellationToken ct) =>
        ConcurrencyRetry.RunAsync(unitOfWork, () => ExtendLeaseOnceAsync(clientId, jobId, request, ct));

    private async Task<LeaseResponse> ExtendLeaseOnceAsync(string clientId, Guid jobId, LeaseRequest request, CancellationToken ct)
    {
        var (job, _) = await RequireLeaseAsync(clientId, jobId, request.LeaseToken, ct);
        var expires = Now().AddSeconds(options.LeaseSeconds);
        job.ExtendLease(request.LeaseToken, expires);
        await unitOfWork.SaveChangesAsync(ct);
        if (job.ExecutionId is not { } executionId) return new LeaseResponse(expires, false);   // a discovery is not cancelled
        var execution = await store.GetExecutionAsync(executionId, ct);
        return new LeaseResponse(expires, execution.CancelRequestedUtc is not null);
    }

    /// <summary>Secret values for this job's targets only, through their bindings (SECURITY §6); names are audited, values never.</summary>
    public async Task<SecretValues> SecretsAsync(string clientId, Guid jobId, LeaseRequest request, CancellationToken ct)
    {
        var (job, _) = await RequireLeaseAsync(clientId, jobId, request.LeaseToken, ct);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (job.Type == JobType.OAuthSignIn) return new SecretValues(values);   // talks to the authorization server only
        // A generation never connects to the server: it gets the model's credential only.
        var environmentId = job.Type == JobType.ScenarioGeneration ? (Guid?)null
            : job.ExecutionId is { } executionId ? (await store.GetExecutionAsync(executionId, ct)).ServerEnvironmentId
            : (await catalog.DiscoveryOfJobAsync(job.Id, ct))!.ServerEnvironmentId;
        if (environmentId is { } envId)
        {
            var environment = await store.GetServerEnvironmentAsync(envId, ct);
            foreach (var name in SecretNames(environment.AuthConfig))
                values[name] = await secrets.ResolveForServerEnvironmentAsync(environment.Id, name, ct);
        }

        foreach (var (providerId, name) in await ProviderCredentialsAsync(job, ct))
            AddProviderCredential(values, name, await secrets.ResolveProviderCredentialAsync(providerId, ct));

        await audit.RecordAsync("secret.released", "job", job.Id.ToString(), job.ProjectId, new { secrets = values.Keys.Order(StringComparer.Ordinal) },
            actor: Actor(clientId), ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return new SecretValues(values);
    }

    /// <summary>
    /// Secrets travel to the worker by name. A project secret bound to the server under the name of a provider's global
    /// credential would be replaced by that credential, and the worker would send the model provider's key to the MCP
    /// server as its bearer. Nothing is released under an ambiguous name (the same provider's credential twice is fine).
    /// </summary>
    public static void AddProviderCredential(Dictionary<string, string> values, string name, string value)
    {
        if (values.TryGetValue(name, out var existing) && existing != value)
            throw new ConflictException("secret-name-collision",
                $"The secret name '{name}' is used both by this server environment and by a model provider's credential. Rename the project's secret and bind it again.");
        values[name] = value;
    }

    /// <summary>Records one item's result for the current attempt; a repeat for an item already finished changes nothing.</summary>
    public Task ResultAsync(string clientId, long itemId, ItemResultRequest request, CancellationToken ct) =>
        ConcurrencyRetry.RunAsync(unitOfWork, () => ResultOnceAsync(clientId, itemId, request, ct));

    private async Task ResultOnceAsync(string clientId, long itemId, ItemResultRequest request, CancellationToken ct)
    {
        var (job, _) = await RequireLeaseAsync(clientId, request.JobId, request.LeaseToken, ct);
        var item = job.Items.SingleOrDefault(i => i.ExecutionItemId == itemId)?.Item ?? throw new NotFoundException("item-not-found", "The item is not part of this job.");
        var outcome = ApiEnum.Parse<ItemOutcome>(request.Outcome, "Outcome");
        var now = Now();
        if (!item.Complete(outcome, request.DurationMs, request.FailureCategory, request.Reason, now)) return;   // idempotent repeat

        var attempt = await store.GetAttemptAsync(item.Id, job.Attempt, ct) ?? throw new InvalidOperationException("Claimed item without attempt.");
        attempt.Complete(request.CatalogHash, now);   // created at claim: its id is known, one transaction for everything
        foreach (var a in request.Assertions)
            store.Add(AssertionResult.Record(attempt.Id, item.Id, a.Key, a.Type, a.Blocking, a.Outcome, a.Message));
        var execution = await store.GetExecutionAsync(job.ExecutionId!.Value, ct);
        var manifest = JsonNode.Parse(execution.Manifest)!;
        if (request.Evidence is not null)
        {
            var evidence = ApplyCapturePolicy(request.Evidence, outcome, item.Id, execution.Kind, manifest);
            store.Add(ExecutionArtifact.Gzip(attempt.Id, "item-evaluation", Encoding.UTF8.GetBytes(evidence.ToJsonString())));
            var metrics = evidence["metrics"];
            execution.AddTokens(Int(metrics?["inputTokens"]), Int(metrics?["outputTokens"]));
        }

        execution.RecordItem(outcome, now);
        // Token budget (OQ-13): the run stops once what it used passes the budget pinned at creation; running jobs finish.
        if (manifest["budget"]?["tokens"]?.GetValue<long>() is { } budget && execution.InputTokens + execution.OutputTokens > budget
            && execution.RequestCancelBy("budget-exceeded", now))
            await audit.RecordAsync("execution.budget-exceeded", "execution", execution.Id.ToString(), execution.ProjectId,
                new { budget, used = execution.InputTokens + execution.OutputTokens }, actor: Actor(clientId), ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Raw artifact capture policy (DATABASE-DESIGN §9): failed and errored items and golden dataset runs keep the raw
    /// protocol messages; of the other passed items a pinned share (default 10 %, chosen by item id, so the same items
    /// every time) keeps them. The rest keeps everything else — evaluation, assertions, metrics, tool calls, model turns —
    /// and says why the raw messages are missing.
    /// </summary>
    internal static JsonObject ApplyCapturePolicy(JsonObject evidence, ItemOutcome outcome, long itemId, ExecutionKind kind, JsonNode manifest)
    {
        if (outcome != ItemOutcome.Passed || kind == ExecutionKind.Dataset) return evidence;
        var percent = manifest["capture"]?["rawPassedPercent"]?.GetValue<int>() ?? 100;   // runs created before the policy keep everything
        if (itemId % 100 < percent) return evidence;
        var copy = evidence.DeepClone().AsObject();
        if (copy["trace"] is JsonObject trace && trace["messages"] is JsonArray { Count: > 0 } messages)
        {
            trace["messages"] = new JsonArray();
            copy["capture"] = new JsonObject
            {
                ["rawMessages"] = false, ["droppedMessages"] = messages.Count,
                ["reason"] = $"Passed item of a non-dataset run: raw protocol messages are kept for {percent} % of these (project setting).",
            };
        }

        return copy;
    }

    private static int? Int(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    /// <summary>Ends the job. Items without a result are errored (harness failure, not the system under test).</summary>
    public Task CompleteAsync(string clientId, Guid jobId, CompleteJobRequest request, CancellationToken ct) =>
        ConcurrencyRetry.RunAsync(unitOfWork, () => CompleteOnceAsync(clientId, jobId, request, ct));

    private async Task CompleteOnceAsync(string clientId, Guid jobId, CompleteJobRequest request, CancellationToken ct)
    {
        var (job, _) = await RequireLeaseAsync(clientId, jobId, request.LeaseToken, ct);
        var now = Now();
        if (job.Type == JobType.ScenarioGeneration)
        {
            var generation = (await generations.GenerationOfJobAsync(job.Id, ct))!;
            generation.Fail(request.Error ?? "The worker finished without reporting a result.", now);   // no-op once completed
            job.Finish(request.LeaseToken, request.Error, now);
            await unitOfWork.SaveChangesAsync(ct);
            return;
        }

        if (job.Type == JobType.OAuthSignIn)
        {
            // Only a step that reported nothing fails the sign-in; a recorded step has moved it on already.
            var signIn = (await signIns.OAuthSignInOfJobAsync(job.Id, ct))!;
            if (signIn.Status is Domain.Registry.OAuthSignInStatus.Preparing or Domain.Registry.OAuthSignInStatus.Exchanging)
                signIn.Fail(request.Error ?? "The worker finished without reporting a result.", now);
            job.Finish(request.LeaseToken, request.Error, now);
            await unitOfWork.SaveChangesAsync(ct);
            return;
        }

        if (job.Type == JobType.Discovery)
        {
            var discovery = (await catalog.DiscoveryOfJobAsync(job.Id, ct))!;
            discovery.Fail(request.Error ?? "The worker finished without reporting a result.", now);   // no-op once completed
            job.Finish(request.LeaseToken, request.Error, now);
            await unitOfWork.SaveChangesAsync(ct);
            return;
        }

        var execution = await store.GetExecutionAsync(job.ExecutionId!.Value, ct);
        var unfinished = job.Items.Select(i => i.Item).Where(i => i.Status is ItemStatus.Pending or ItemStatus.Running).ToList();
        if (execution.CancelRequestedUtc is not null)
        {
            // Stopped because the execution was cancelled: the items are cancelled, not a harness failure.
            foreach (var item in unfinished) item.Cancel(now);
            execution.CountCancelled(unfinished.Count);
        }
        else
        {
            foreach (var item in unfinished) item.MarkErrored(request.Error is null ? "no-result" : "harness-error",
                    // The worker's error text is not masked (exception messages): it stays in the job and the worker's logs.
                    request.Error is null ? "The worker finished the job without a result for this item." : "The worker failed before this item had a result (harness error).", now);
            if (unfinished.Count > 0) execution.CountErrored(unfinished.Count);
        }
        foreach (var attempt in await store.RunningAttemptsAsync(job.Id, ct)) attempt.Abandon(request.Error ?? "no result reported", now);
        job.Finish(request.LeaseToken, request.Error, now);
        execution.CompleteIfDone(now);
        await unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>The execution as a sentinel.yaml-shaped project: the engine validates and runs it like a local project.</summary>
    private async Task<JobPackage> PackageAsync(Job job, Execution execution, JsonNode manifest, Domain.Registry.ServerEnvironment environment, Guid token,
        CancellationToken ct)
    {
        var targets = (await store.TargetsAsync(execution.Id, ct)).ToDictionary(t => t.Id);
        var scenarios = (await store.ScenariosAsync([.. job.Items.Select(i => i.Item.ScenarioId).Distinct()], ct)).ToDictionary(s => s.Id);
        var modelDocs = new JsonArray();
        var modelKeys = new Dictionary<Guid, string>();
        JsonObject? profileDoc = null;
        var secretNames = SecretNames(environment.AuthConfig).ToList();
        foreach (var target in targets.Values.Where(t => t.ModelConfigurationVersionId is not null))
        {
            var (doc, secret) = await ModelDocumentAsync(target.ModelConfigurationVersionId!.Value, ct);
            modelKeys[target.Id] = doc["key"]!.GetValue<string>();
            if (secret is not null) secretNames.Add(secret);
            modelDocs.Add(doc);
            if (target.AgentProfileVersionId is { } profileId && profileDoc is null)
            {
                var (profile, profileKey) = await store.GetAgentProfileVersionAsync(profileId, ct);
                profileDoc = JsonNode.Parse(profile.Content)!.AsObject();
                profileDoc.Remove("$v");
                profileDoc["key"] = $"{profileKey}.v{profile.VersionNumber}";
            }
        }

        var serverKey = manifest["server"]!["key"]!.GetValue<string>();
        var environmentKey = manifest["server"]!["environment"]!.GetValue<string>();
        var project = ProjectDocument(await store.ProjectKeyAsync(execution.ProjectId, ct), serverKey, environmentKey, environment);
        if (modelDocs.Count > 0) project["models"] = modelDocs;
        // The project's choice of telling the model the server's instructions, pinned in the manifest; a run made before
        // the setting existed has none and keeps what it did then (not told). A profile that says it itself is left as it is.
        if (modelDocs.Count > 0 && manifest["serverInstructions"]?.GetValue<string>() is { } instructions and not "ignore")
        {
            profileDoc ??= new JsonObject { ["key"] = "default" };
            if (!profileDoc.ContainsKey("serverInstructions")) profileDoc["serverInstructions"] = instructions;
        }

        if (profileDoc is not null)
        {
            project["agentProfiles"] = new JsonArray(profileDoc);
            project["defaults"] = new JsonObject { ["agentProfile"] = profileDoc["key"]!.GetValue<string>() };
        }

        var items = job.Items.Select(i => new JobPackageItem(i.Item.Id, JsonNode.Parse(scenarios[i.Item.ScenarioId].Content)!.AsObject(),
            modelKeys.GetValueOrDefault(i.Item.TargetId), i.Item.TrialIndex + 1)).ToList();
        var egress = await EgressAsync(job, ct);
        var toolPolicies = new JobToolPolicies(manifest["server"]!["defaultToolAction"]!.GetValue<string>(),
            [.. manifest["toolPolicies"]!.AsArray().Select(t => new JobToolPolicy(t!["tool"]!.GetValue<string>(), t["action"]!.GetValue<string>(),
                t["blockInvalidArguments"]!.GetValue<bool>()))]);
        return new JobPackage(job.Id, execution.Id, job.Attempt, token, job.LeaseExpiresUtc!.Value, environmentKey, project, items,
            [.. secretNames.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)], egress, toolPolicies);
    }

    /// <summary>A pinned model configuration version as a sentinel.yaml model (<c>key.vN</c>), its credential as a secret reference.</summary>
    private async Task<(JsonObject Document, string? SecretName)> ModelDocumentAsync(Guid versionId, CancellationToken ct)
    {
        var (version, key) = await store.GetModelConfigurationVersionAsync(versionId, ct);
        var model = (await models.GetAllowedModelAsync(version.AllowedModelId, ct))!;
        var provider = (await models.GetProviderAsync(model.ProviderId, ct))!;
        var parameters = JsonNode.Parse(version.Content)!.AsObject();
        parameters.Remove("$v");
        var doc = new JsonObject
        {
            ["key"] = $"{key}.v{version.VersionNumber}", ["provider"] = ApiEnum.Format(provider.Type), ["model"] = model.ModelId, ["parameters"] = parameters,
        };
        if (provider.BaseUrl is not null) doc["endpoint"] = provider.BaseUrl;
        if (provider.CredentialSecretName is not null) doc["apiKey"] = $"${{secret:{provider.CredentialSecretName}}}";
        return (doc, provider.CredentialSecretName);
    }

    private static JsonObject ProjectDocument(string projectKey, string serverKey, string environmentKey, Domain.Registry.ServerEnvironment environment) => new()
    {
        ["apiVersion"] = "sentinel/v1",
        ["kind"] = "Project",
        ["metadata"] = new JsonObject { ["project"] = projectKey },
        ["servers"] = new JsonArray(new JsonObject
        {
            ["key"] = serverKey, ["environments"] = new JsonObject { [environmentKey] = ServerRegistryService.Connection(environment) },
        }),
    };

    /// <summary>The pool's and the global network rules, current at claim (a removed rule applies to the next job).</summary>
    private Task<List<JobEgressRule>> EgressAsync(Job job, CancellationToken ct) => EgressAsync(job.PoolId, ct);

    private async Task<List<JobEgressRule>> EgressAsync(Guid poolId, CancellationToken ct) =>
        [.. (await executions.NetworkRulesAsync(poolId, ct)).Select(r => new JobEgressRule(ApiEnum.Format(r.Purpose), r.HostPattern, r.Cidr, r.Ports, r.AllowHttp))];

    private async Task<IReadOnlyList<(Guid ProviderId, string Name)>> ProviderCredentialsAsync(Job job, CancellationToken ct)
    {
        var result = new List<(Guid, string)>();
        if (job.Type == JobType.ScenarioGeneration)
        {
            if ((await generations.GenerationOfJobAsync(job.Id, ct))?.ModelConfigurationVersionId is { } generator)
            {
                var (version, _) = await store.GetModelConfigurationVersionAsync(generator, ct);
                var provider = (await models.GetProviderAsync((await models.GetAllowedModelAsync(version.AllowedModelId, ct))!.ProviderId, ct))!;
                if (provider.CredentialSecretName is { } name) result.Add((provider.Id, name));
            }

            return result;
        }

        if (job.ExecutionId is null) return result;
        var targets = (await store.TargetsAsync(job.ExecutionId!.Value, ct)).ToDictionary(t => t.Id);
        foreach (var targetId in job.Items.Select(i => i.Item.TargetId).Distinct())
        {
            if (targets[targetId].ModelConfigurationVersionId is not { } versionId) continue;
            var (version, _) = await store.GetModelConfigurationVersionAsync(versionId, ct);
            var provider = (await models.GetProviderAsync((await models.GetAllowedModelAsync(version.AllowedModelId, ct))!.ProviderId, ct))!;
            if (provider.CredentialSecretName is { } name) result.Add((provider.Id, name));
        }

        return result;
    }

    private async Task<(Job Job, Worker? Worker)> RequireLeaseAsync(string clientId, Guid jobId, Guid token, CancellationToken ct)
    {
        var job = await store.GetJobAsync(jobId, ct) ?? throw new NotFoundException("job-not-found", "No such job.");
        if (job.Status != JobStatus.Running || job.LeaseToken != token) throw new ConflictException("lease-lost", "This worker no longer holds the job.");
        var worker = await store.GetWorkerAsync(job.LeaseWorkerId!.Value, ct);
        if (worker?.ClientId != clientId) throw new AccessDeniedException("not-your-job", "The job is leased to another worker client.");
        return (job, worker);
    }

    private async Task<Worker> RequireWorkerAsync(string clientId, Guid workerId, CancellationToken ct)
    {
        var worker = await store.GetWorkerAsync(workerId, ct);
        if (worker is null || worker.ClientId != clientId) throw new NotFoundException("worker-not-found", "No such worker for this client.");
        return worker;
    }

    private void RequirePoolAllowed(string clientId, string poolKey, IReadOnlyCollection<string>? keyPools)
    {
        // A worker key carries its own pools; a key client name is never looked up among configured IdP clients.
        var pools = clientId.StartsWith(WorkerKeyService.ClientPrefix, StringComparison.Ordinal)
            ? keyPools
            : options.Clients.SingleOrDefault(c => c.ClientId == clientId)?.Pools;
        if (pools is null || !(pools.Contains("*") || pools.Contains(poolKey)))
            throw new AccessDeniedException("pool-not-allowed", $"Worker client '{clientId}' may not serve pool '{poolKey}'.");
    }

    public static string ConfigHash(Domain.Registry.ServerEnvironment e) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(e.EndpointConfig + e.AuthConfig)));

    /// <summary>
    /// The secrets a job may receive. A delegated OAuth credential (<c>auth.refreshToken</c>) is never released: the token
    /// broker hands out access tokens and grants single refreshes instead (ADR-022).
    /// </summary>
    private static IEnumerable<string> SecretNames(string authConfig)
    {
        var broker = OAuthSecretName(authConfig);
        return SecretReference().Matches(authConfig).Select(m => m.Groups[1].Value).Where(n => n != broker).Distinct(StringComparer.Ordinal);
    }

    /// <summary>The secret name of an <c>auth.type: oauth</c> connection's refresh credential, if any.</summary>
    internal static string? OAuthSecretName(string authConfig)
    {
        var auth = JsonNode.Parse(authConfig) as JsonObject;
        if (auth?["type"]?.GetValue<string>() != "oauth" || auth["refreshToken"]?.GetValue<string>() is not { } reference) return null;
        var match = SecretReference().Match(reference);
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex(@"\$\{secret:([A-Za-z0-9_]{1,128})\}")]
    private static partial Regex SecretReference();

    private static Audit.AuditActor Actor(string clientId) => new(ActorType.Worker, clientId, $"Worker ({clientId})");

    private DateTime Now() => clock.GetUtcNow().UtcDateTime;
}
