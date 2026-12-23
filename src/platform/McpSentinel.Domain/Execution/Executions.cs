using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Execution;

/// <summary>A group of workers in one network zone; a server environment is reached by one pool (ARCHITECTURE §8).</summary>
public sealed class WorkerPool : Entity
{
    private WorkerPool() { }

    public string Key { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string NetworkZone { get; private set; } = "";
    public bool Enabled { get; private set; }

    public static WorkerPool Create(string key, string name, string networkZone) => new()
    {
        Key = Guard.Key(key, "Pool key"), Name = Guard.Text(name, "Pool name", 200), NetworkZone = Guard.Text(networkZone, "Network zone", 100), Enabled = true,
    };

    public void Disable() => Enabled = false;

    public void Enable() => Enabled = true;
}

/// <summary>ToolTry: one call a person made to look at a tool; never listed with the runs or counted in a rate, gate or release.</summary>
public enum ExecutionKind { AdHoc, Suite, Dataset, Regression, Discovery, Protocol, ToolTry }

public enum ExecutionOrigin { Central, LocalUpload }

public enum ExecutionTrigger { Ui, Cli, Ci, Schedule, Api }

/// <summary>DOMAIN-MODEL §7: Completed means every item is terminal and finalization ran — not that tests passed.</summary>
public enum ExecutionStatus { Pending, Running, Finalizing, Completed, Failed, Cancelled }

public enum ItemStatus { Pending, Running, Completed, Cancelled }

public enum ItemOutcome { Passed, Failed, Errored, Skipped, Cancelled }

/// <summary>The run verdict with CI semantics (ARCHITECTURE §12), set by the finalizer; quality gates are separate (M6).</summary>
public enum ExecutionVerdict { Passed, Failed, Errored }

/// <summary>
/// A requested run (DOMAIN-MODEL §7): one server environment × targets (model configuration and agent profile
/// versions) × scenarios × trials, fixed by an immutable, hashed manifest at creation.
/// </summary>
public sealed class Execution : VersionedAggregate
{
    private Execution() { }

    public Guid ProjectId { get; private set; }
    public Guid ServerEnvironmentId { get; private set; }
    public ExecutionKind Kind { get; private set; }
    public ExecutionOrigin Origin { get; private set; }
    public ExecutionTrigger Trigger { get; private set; }
    public ExecutionStatus Status { get; private set; }

    /// <summary>Immutable JSON: everything that determines the result (versions, hashes, policies, limits) — never secrets.</summary>
    public string Manifest { get; private set; } = """{"$v":1}""";

    public byte[] ManifestHash { get; private set; } = [];
    public Guid RequestedByUserId { get; private set; }
    public Guid? RequestedByTokenId { get; private set; }
    public string? IdempotencyKey { get; private set; }

    /// <summary>Hash of the request body: the same idempotency key with a different request is a client error.</summary>
    public byte[]? RequestHash { get; private set; }

    public string? CiContext { get; private set; }
    public int TotalItems { get; private set; }
    public int CompletedItems { get; private set; }
    public int PassedItems { get; private set; }
    public int FailedItems { get; private set; }
    public int ErroredItems { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? StartedUtc { get; private set; }
    public DateTime? CompletedUtc { get; private set; }
    public DateTime? CancelRequestedUtc { get; private set; }
    public ExecutionVerdict? Verdict { get; private set; }
    public string? VerdictReason { get; private set; }

    /// <summary>The golden dataset version run (kind Dataset): regression baselines compare executions of the same version.</summary>
    public Guid? DatasetVersionId { get; private set; }

    /// <summary>0 until finalized; each (re-)aggregation of the same item results is a new revision (DATABASE-DESIGN §5.8).</summary>
    public int EvaluationRevision { get; private set; }

    /// <summary>Tokens the model calls of the evaluated items used so far (the budget counts them as results arrive).</summary>
    public long InputTokens { get; private set; }

    public long OutputTokens { get; private set; }

    /// <summary>A manual legal hold (DATABASE-DESIGN §9): retention never purges the execution's evidence while it is set.</summary>
    public bool LegalHold { get; private set; }

    public string? LegalHoldReason { get; private set; }

    public void SetLegalHold(bool hold, string? reason)
    {
        LegalHold = hold;
        LegalHoldReason = hold ? Guard.Text(reason ?? "", "Legal hold reason", 500) : null;
    }

    /// <summary>Why the platform asked to cancel (e.g. budget-exceeded); null when a person cancelled.</summary>
    public string? CancelReason { get; private set; }

    /// <summary>The quality gate verdict of the latest evaluation revision; null when the execution is not gated (yet).</summary>
    public GateVerdict? GateVerdict { get; private set; }

    public static Execution Create(Guid projectId, Guid serverEnvironmentId, ExecutionKind kind, ExecutionTrigger trigger, string manifest, byte[] manifestHash,
        Guid requestedBy, Guid? requestedByToken, string? idempotencyKey, byte[]? requestHash, string? ciContext, int totalItems, DateTime nowUtc,
        Guid? datasetVersionId = null)
    {
        if ((kind == ExecutionKind.Dataset) != datasetVersionId.HasValue)
            throw new DomainException("invalid-source", "A dataset execution names its dataset version, and only a dataset execution does.");
        if (manifestHash.Length != 32) throw new DomainException("invalid-hash", "Manifest hashes are SHA-256.");
        if (totalItems < 1) throw new DomainException("empty-execution", "An execution has at least one item.");
        if (idempotencyKey is not null && (idempotencyKey.Length is < 1 or > 128 || idempotencyKey.Any(char.IsControl)))
            throw new DomainException("invalid-idempotency-key", "Idempotency keys are 1–128 printable characters.");
        return new Execution
        {
            ProjectId = projectId, ServerEnvironmentId = serverEnvironmentId, Kind = kind, Origin = ExecutionOrigin.Central, Trigger = trigger,
            Status = ExecutionStatus.Pending, Manifest = Guard.JsonDocument(manifest, "Manifest"), ManifestHash = manifestHash,
            RequestedByUserId = requestedBy, RequestedByTokenId = requestedByToken, IdempotencyKey = idempotencyKey, RequestHash = requestHash,
            CiContext = ciContext is null ? null : Guard.JsonDocument(ciContext, "CI context"), TotalItems = totalItems, CreatedUtc = Guard.Utc(nowUtc),
            DatasetVersionId = datasetVersionId,
        };
    }

    public bool IsTerminal => Status is ExecutionStatus.Completed or ExecutionStatus.Failed or ExecutionStatus.Cancelled;

    /// <summary>The first job left for a worker: the execution is under way.</summary>
    public void MarkRunning(DateTime nowUtc)
    {
        if (Status != ExecutionStatus.Pending) return;
        Status = ExecutionStatus.Running;
        StartedUtc = Guard.Utc(nowUtc);
    }

    /// <summary>Counts a finished item; when every item is terminal the execution waits for the finalizer.</summary>
    public void RecordItem(ItemOutcome outcome, DateTime nowUtc)
    {
        CompletedItems++;
        if (outcome == ItemOutcome.Passed) PassedItems++;
        else if (outcome == ItemOutcome.Failed) FailedItems++;
        else if (outcome == ItemOutcome.Errored) ErroredItems++;
        CompleteIfDone(nowUtc);
    }

    /// <summary>Every item terminal: a cancelled execution ends here; any other is aggregated by the finalizer next.</summary>
    public void CompleteIfDone(DateTime nowUtc)
    {
        if (IsTerminal || Status == ExecutionStatus.Finalizing || CompletedItems < TotalItems) return;
        if (CancelRequestedUtc is null)
        {
            Status = ExecutionStatus.Finalizing;
            return;
        }

        Status = ExecutionStatus.Cancelled;
        CompletedUtc = Guard.Utc(nowUtc);
    }

    /// <summary>The finalizer stored this revision's scenario results and metrics: the execution is complete.</summary>
    /// <summary>Recorded with the evaluation revision it belongs to (after <see cref="Finalize"/>).</summary>
    public void RecordGate(GateVerdict verdict)
    {
        if (Status != ExecutionStatus.Completed) throw new DomainException("not-completed", "Only a completed execution is gated.");
        GateVerdict = verdict;
    }

    public void Finalize(ExecutionVerdict verdict, string reason, DateTime nowUtc)
    {
        if (Status != ExecutionStatus.Finalizing) throw new DomainException("not-finalizing", $"Only finalizing executions are finalized (this one is {Status}).");
        Verdict = verdict;
        VerdictReason = Guard.Text(reason, "Verdict reason", 500);
        EvaluationRevision++;
        Status = ExecutionStatus.Completed;
        CompletedUtc = Guard.Utc(nowUtc);
    }

    /// <summary>Cancelled items are terminal too: they count towards completion (not towards any outcome metric).</summary>
    public void CountCancelled(int items) => CompletedItems += items;

    /// <summary>Items that will not run any more because their job died count as errored (harness, not the SUT).</summary>
    public void CountErrored(int items)
    {
        ErroredItems += items;
        CompletedItems += items;
    }

    /// <summary>Cancellation reaches running jobs through the next heartbeat (ARCHITECTURE §8.3).</summary>
    public void RequestCancel(DateTime nowUtc)
    {
        if (IsTerminal || Status == ExecutionStatus.Finalizing) throw new DomainException("execution-finished", "The execution has already finished.");
        CancelRequestedUtc ??= Guard.Utc(nowUtc);
    }

    /// <summary>The platform stops the run itself (e.g. its token budget is spent); a no-op once finished or already cancelling.</summary>
    public bool RequestCancelBy(string reason, DateTime nowUtc)
    {
        if (IsTerminal || Status == ExecutionStatus.Finalizing || CancelRequestedUtc is not null) return false;
        CancelRequestedUtc = Guard.Utc(nowUtc);
        CancelReason = Guard.Text(reason, "Cancel reason", 100);
        return true;
    }

    public void AddTokens(int? input, int? output)
    {
        InputTokens += Math.Max(0, input ?? 0);
        OutputTokens += Math.Max(0, output ?? 0);
    }

    /// <summary>Called once no job of the execution is running any more.</summary>
    public void MarkCancelled(DateTime nowUtc)
    {
        if (CancelRequestedUtc is null) throw new DomainException("not-cancelled", "Cancellation was not requested.");
        if (IsTerminal) return;
        Status = ExecutionStatus.Cancelled;
        CompletedUtc = Guard.Utc(nowUtc);
    }
}

/// <summary>One model configuration version (optional for protocol/functional scenarios) with an agent profile version.</summary>
public sealed class ExecutionTarget : Entity
{
    private ExecutionTarget() { }

    public Guid ExecutionId { get; private set; }
    public int Ordinal { get; private set; }
    public Guid? ModelConfigurationVersionId { get; private set; }
    public Guid? AgentProfileVersionId { get; private set; }

    public static ExecutionTarget Create(Guid executionId, int ordinal, Guid? modelConfigurationVersionId, Guid? agentProfileVersionId) => new()
    {
        ExecutionId = executionId, Ordinal = ordinal, ModelConfigurationVersionId = modelConfigurationVersionId, AgentProfileVersionId = agentProfileVersionId,
    };
}

/// <summary>
/// The exact scenario content an execution runs (content-addressed snapshot). Ad-hoc executions carry their scenarios;
/// managed scenario versions (M5) are linked here, so results always point at the content that was evaluated.
/// </summary>
public sealed class ExecutionScenario : Entity
{
    private ExecutionScenario() { }

    public Guid ExecutionId { get; private set; }
    public string Key { get; private set; } = "";
    public string Title { get; private set; } = "";
    public string Category { get; private set; } = "";

    /// <summary>The normalized scenario document (JSON), exactly as evaluated.</summary>
    public string Content { get; private set; } = "";

    public byte[] ContentHash { get; private set; } = [];

    public static ExecutionScenario Snapshot(Guid executionId, string key, string title, string category, string content, byte[] contentHash) => new()
    {
        ExecutionId = executionId, Key = Guard.Key(key, "Scenario key"), Title = Guard.Text(title, "Scenario title", 300), Category = category,
        Content = content, ContentHash = contentHash.Length == 32 ? contentHash : throw new DomainException("invalid-hash", "Content hashes are SHA-256."),
    };
}

/// <summary>One scenario × target × trial: the unit of evaluation and of result ingestion.</summary>
public sealed class ExecutionItem
{
    private ExecutionItem() { }

    public long Id { get; private set; }
    public Guid ExecutionId { get; private set; }
    public Guid TargetId { get; private set; }
    public Guid ScenarioId { get; private set; }
    public int TrialIndex { get; private set; }
    public ItemStatus Status { get; private set; }
    public ItemOutcome? Outcome { get; private set; }
    public string? FailureCategory { get; private set; }

    /// <summary>Why the item ended as it did, in one line (masked by the worker): shown where the trace is not readable.</summary>
    public string? OutcomeReason { get; private set; }

    public int? DurationMs { get; private set; }
    public DateTime? CompletedUtc { get; private set; }

    public const int MaxReasonLength = 1000;

    public static ExecutionItem Create(Guid executionId, Guid targetId, Guid scenarioId, int trialIndex) => new()
    {
        ExecutionId = executionId, TargetId = targetId, ScenarioId = scenarioId,
        TrialIndex = trialIndex >= 0 ? trialIndex : throw new DomainException("invalid-trial", "Trial indexes start at 0."), Status = ItemStatus.Pending,
    };

    public void Start()
    {
        if (Status == ItemStatus.Pending) Status = ItemStatus.Running;
    }

    /// <summary>The worker's evaluated result. Returns false when the item was already terminal (an idempotent repeat).</summary>
    public bool Complete(ItemOutcome outcome, int durationMs, string? failureCategory, string? reason, DateTime nowUtc)
    {
        if (Status is ItemStatus.Completed or ItemStatus.Cancelled) return false;
        Status = outcome == ItemOutcome.Cancelled ? ItemStatus.Cancelled : ItemStatus.Completed;
        Outcome = outcome;
        DurationMs = Math.Max(0, durationMs);
        FailureCategory = failureCategory is null ? null : Guard.Text(failureCategory, "Failure category", 50);
        OutcomeReason = Reason(reason);
        CompletedUtc = Guard.Utc(nowUtc);
        return true;
    }

    /// <summary>The harness could not evaluate the item (DOMAIN-MODEL §7: Errored, excluded from accuracy metrics).</summary>
    /// <summary>False when the item already had its result (nothing changes, and it must not be counted a second time).</summary>
    public bool MarkErrored(string failureCategory, string reason, DateTime nowUtc)
    {
        if (Status is ItemStatus.Completed or ItemStatus.Cancelled) return false;
        Status = ItemStatus.Completed;
        Outcome = ItemOutcome.Errored;
        FailureCategory = failureCategory;
        OutcomeReason = Reason(reason);
        CompletedUtc = Guard.Utc(nowUtc);
        return true;
    }

    /// <summary>A reason is display text: long ones are cut (with an ellipsis), never refused — a result must not be lost over it.</summary>
    private static string? Reason(string? reason) =>
        string.IsNullOrWhiteSpace(reason) ? null : reason.Length <= MaxReasonLength ? reason : reason[..(MaxReasonLength - 1)] + "…";

    /// <summary>False when the item was already finished (nothing changes, and it must not be counted a second time).</summary>
    public bool Cancel(DateTime nowUtc)
    {
        if (Status is ItemStatus.Completed or ItemStatus.Cancelled) return false;
        Status = ItemStatus.Cancelled;
        Outcome = ItemOutcome.Cancelled;
        CompletedUtc = Guard.Utc(nowUtc);
        return true;
    }
}

public enum JobType { ExecutionBatch, Discovery, ScenarioGeneration, Rescore, JudgeBatch, Finalize, OAuthSignIn }

/// <summary>Pending → Queued (scheduler) → Running (claimed, leased) → Completed | Failed | Dead; Cancelled before or while running.</summary>
public enum JobStatus { Pending, Queued, Running, Completed, Failed, Cancelled, Dead }

/// <summary>The unit of dispatch and leasing (ARCHITECTURE §8.1). The payload holds ids only, never content or secrets.</summary>
public sealed class Job : VersionedAggregate
{
    private readonly List<JobItem> _items = [];

    private Job() { }

    public JobType Type { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid? ExecutionId { get; private set; }
    public Guid PoolId { get; private set; }
    public JobStatus Status { get; private set; }
    public int Priority { get; private set; }
    public string Payload { get; private set; } = """{"$v":1}""";
    public int Attempt { get; private set; }
    public int MaxAttempts { get; private set; }
    public Guid? LeaseWorkerId { get; private set; }
    public Guid? LeaseToken { get; private set; }
    public DateTime? LeaseExpiresUtc { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? QueuedUtc { get; private set; }
    public DateTime? StartedUtc { get; private set; }
    public DateTime? CompletedUtc { get; private set; }
    public string? LastError { get; private set; }
    public IReadOnlyList<JobItem> Items => _items;

    public static Job ForItems(Guid projectId, Guid executionId, Guid poolId, IEnumerable<ExecutionItem> items, int priority, int maxAttempts, DateTime nowUtc)
    {
        if (maxAttempts is < 1 or > 10) throw new DomainException("invalid-attempts", "Max attempts must be 1–10.");
        var job = new Job
        {
            Type = JobType.ExecutionBatch, ProjectId = projectId, ExecutionId = executionId, PoolId = poolId, Status = JobStatus.Pending, Priority = priority,
            MaxAttempts = maxAttempts, CreatedUtc = Guard.Utc(nowUtc),
        };
        job._items.AddRange(items.Select(i => new JobItem(job, i)));
        if (job._items.Count == 0) throw new DomainException("empty-job", "A batch job has at least one item.");
        return job;
    }

    /// <summary>A discovery of one server environment (no execution, no items): the result is a catalog snapshot.</summary>
    public static Job ForDiscovery(Guid projectId, Guid poolId, int maxAttempts, DateTime nowUtc)
    {
        if (maxAttempts is < 1 or > 10) throw new DomainException("invalid-attempts", "Max attempts must be 1–10.");
        return new Job
        {
            Id = Guid.NewGuid(), Type = JobType.Discovery, ProjectId = projectId, PoolId = poolId, Status = JobStatus.Pending, Priority = 10,
            MaxAttempts = maxAttempts, CreatedUtc = Guard.Utc(nowUtc),
        };
    }

    /// <summary>
    /// One step of a dashboard OAuth sign-in (find the authorization server, or exchange the code): on the environment's
    /// pool, through its egress rules, because the Api never contacts the authorization server (ADR-004).
    /// </summary>
    public static Job ForOAuthSignIn(Guid projectId, Guid poolId, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(), Type = JobType.OAuthSignIn, ProjectId = projectId, PoolId = poolId, Status = JobStatus.Pending, Priority = 20,
        MaxAttempts = 1, CreatedUtc = Guard.Utc(nowUtc),   // a code is single-use: never exchanged twice
    };

    /// <summary>
    /// A scenario generation (no execution, no items). It never contacts the server under test — the catalog comes from a
    /// stored snapshot — but runs on the environment's pool, whose egress rules reach the permitted model.
    /// </summary>
    public static Job ForGeneration(Guid projectId, Guid poolId, int maxAttempts, DateTime nowUtc)
    {
        if (maxAttempts is < 1 or > 10) throw new DomainException("invalid-attempts", "Max attempts must be 1–10.");
        return new Job
        {
            Id = Guid.NewGuid(), Type = JobType.ScenarioGeneration, ProjectId = projectId, PoolId = poolId, Status = JobStatus.Pending, Priority = 5,
            MaxAttempts = maxAttempts, CreatedUtc = Guard.Utc(nowUtc),
        };
    }

    /// <summary>Scheduler: chosen within the concurrency windows; a message for it goes out through the outbox.</summary>
    public void Queue(DateTime nowUtc)
    {
        if (Status != JobStatus.Pending) throw new DomainException("job-not-pending", $"Only pending jobs are queued (this one is {Status}).");
        Status = JobStatus.Queued;
        QueuedUtc = Guard.Utc(nowUtc);
    }

    /// <summary>
    /// Reaper: the worker stopped renewing its lease (crash, partition). The attempt is over; the job is queued again, or
    /// is dead once its attempts are used up (ARCHITECTURE §8.3). Returns true when it was queued again.
    /// </summary>
    public bool ReturnAfterExpiredLease(DateTime nowUtc)
    {
        if (Status != JobStatus.Running || LeaseExpiresUtc is not { } expires || expires > nowUtc)
            throw new DomainException("lease-not-expired", "Only running jobs with an expired lease are returned.");
        LeaseWorkerId = null;
        LeaseToken = null;
        LeaseExpiresUtc = null;
        LastError = $"Lease expired during attempt {Attempt}.";
        if (Attempt >= MaxAttempts)
        {
            Status = JobStatus.Dead;
            CompletedUtc = Guard.Utc(nowUtc);
            return false;
        }

        Status = JobStatus.Queued;
        QueuedUtc = Guard.Utc(nowUtc);
        return true;
    }

    /// <summary>Reaper: the lease expired while the execution was being cancelled — the job ends instead of running again.</summary>
    public void CancelAfterExpiredLease(DateTime nowUtc)
    {
        if (Status != JobStatus.Running || LeaseExpiresUtc is not { } expires || expires > nowUtc)
            throw new DomainException("lease-not-expired", "Only running jobs with an expired lease are returned.");
        LeaseWorkerId = null;
        LeaseToken = null;
        LeaseExpiresUtc = null;
        LastError = $"Lease expired during attempt {Attempt}; the execution was cancelled.";
        Status = JobStatus.Cancelled;
        CompletedUtc = Guard.Utc(nowUtc);
    }

    /// <summary>Reaper: a queued job whose message was lost (or dead-lettered) gets a new message.</summary>
    public void Requeue(DateTime nowUtc)
    {
        if (Status != JobStatus.Queued) throw new DomainException("job-not-queued", "Only queued jobs are re-published.");
        QueuedUtc = Guard.Utc(nowUtc);
    }

    /// <summary>Test and recovery hook used by the claim (M4.3): a worker holds the job until the lease expires.</summary>
    public void Lease(Guid workerId, Guid token, DateTime expiresUtc, DateTime nowUtc)
    {
        if (Status != JobStatus.Queued) throw new DomainException("job-not-queued", "Only queued jobs are claimed.");
        if (Attempt >= MaxAttempts) throw new DomainException("attempts-exhausted", "No attempts left.");
        Status = JobStatus.Running;
        Attempt++;
        LeaseWorkerId = workerId;
        LeaseToken = token;
        LeaseExpiresUtc = Guard.Utc(expiresUtc);
        StartedUtc ??= Guard.Utc(nowUtc);
    }

    /// <summary>Only the current lease holder may act on a running job (a reaped or re-claimed job rejects the old worker).</summary>
    public void RequireLease(Guid token)
    {
        if (Status != JobStatus.Running || LeaseToken != token) throw new DomainException("lease-lost", "This worker no longer holds the job.");
    }

    public void ExtendLease(Guid token, DateTime expiresUtc)
    {
        RequireLease(token);
        LeaseExpiresUtc = Guard.Utc(expiresUtc);
    }

    /// <summary>The worker finished: Completed, or Failed with the harness error it reports.</summary>
    public void Finish(Guid token, string? error, DateTime nowUtc)
    {
        RequireLease(token);
        Status = error is null ? JobStatus.Completed : JobStatus.Failed;
        LastError = error is null ? null : error.Length <= 2000 ? error : error[..2000];
        CompletedUtc = Guard.Utc(nowUtc);
        LeaseToken = null;
        LeaseExpiresUtc = null;
    }

    /// <summary>Refused at claim (e.g. the environment changed since the execution was created): no attempt is used.</summary>
    public void FailBeforeStart(string error, DateTime nowUtc)
    {
        if (Status != JobStatus.Queued) throw new DomainException("job-not-queued", "Only queued jobs are refused at claim.");
        Status = JobStatus.Failed;
        LastError = error;
        CompletedUtc = Guard.Utc(nowUtc);
    }

    /// <summary>A job that no worker holds is cancelled at once; a running one learns it at its next heartbeat.</summary>
    public bool CancelIfNotRunning(DateTime nowUtc)
    {
        if (Status is not (JobStatus.Pending or JobStatus.Queued)) return false;
        Status = JobStatus.Cancelled;
        CompletedUtc = Guard.Utc(nowUtc);
        return true;
    }
}

public sealed class JobItem
{
    private JobItem() { }

    internal JobItem(Job job, ExecutionItem item)
    {
        Job = job;
        Item = item;
    }

    public Guid JobId { get; private set; }
    public long ExecutionItemId { get; private set; }
    public Job Job { get; private set; } = null!;
    public ExecutionItem Item { get; private set; } = null!;
}

/// <summary>
/// Transactional outbox (ARCHITECTURE §8.2): written with the job state change, published to RabbitMQ afterwards. The
/// payload is the job id only; SQL stays the source of truth (spike S5).
/// </summary>
public sealed class OutboxMessage
{
    private OutboxMessage() { }

    public long Id { get; private set; }
    public string Type { get; private set; } = "";

    /// <summary>The job the message is about (the reaper re-publishes only jobs without an unsent message).</summary>
    public Guid? JobId { get; private set; }

    /// <summary>Routing key: the worker pool.</summary>
    public string Destination { get; private set; } = "";

    public string Payload { get; private set; } = "";
    public DateTime CreatedUtc { get; private set; }
    public DateTime? SentUtc { get; private set; }
    public int PublishAttempts { get; private set; }
    public string? LastError { get; private set; }

    public static OutboxMessage JobDispatch(Job job, string poolKey, DateTime nowUtc) => new()
    {
        Type = "job.dispatch", JobId = job.Id, Destination = poolKey,
        Payload = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object> { ["$v"] = 1, ["jobId"] = job.Id }),
        CreatedUtc = Guard.Utc(nowUtc),
    };

    public void MarkSent(DateTime nowUtc)
    {
        PublishAttempts++;
        SentUtc = Guard.Utc(nowUtc);
        LastError = null;
    }

    public void MarkFailed(string error)
    {
        PublishAttempts++;
        LastError = error.Length <= 1000 ? error : error[..1000];
    }
}
