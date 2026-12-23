using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Execution;

/// <summary>Retired: a registration that is gone (the process stopped or was replaced); hidden from the list, never claims again.</summary>
public enum WorkerStatus { Active, Draining, Disabled, Retired }

/// <summary>A registered worker process (ARCHITECTURE §8.5): it claims jobs of its pool only.</summary>
public sealed class Worker : Entity
{
    private Worker() { }

    public Guid PoolId { get; private set; }

    /// <summary>The IdP client (azp) the worker authenticates as.</summary>
    public string ClientId { get; private set; } = "";

    public string InstanceName { get; private set; } = "";
    public string Version { get; private set; } = "";
    public string Capabilities { get; private set; } = """{"$v":1}""";
    public WorkerStatus Status { get; private set; }
    public DateTime RegisteredUtc { get; private set; }
    public DateTime LastHeartbeatUtc { get; private set; }
    public int CurrentLoad { get; private set; }

    public static Worker Register(Guid poolId, string clientId, string instanceName, string version, string capabilities, DateTime nowUtc) => new()
    {
        PoolId = poolId, ClientId = Guard.Text(clientId, "Client id", 200), InstanceName = Guard.Text(instanceName, "Instance name", 200),
        Version = Guard.Text(version, "Version", 50), Capabilities = Guard.JsonDocument(capabilities, "Capabilities"), Status = WorkerStatus.Active,
        RegisteredUtc = Guard.Utc(nowUtc), LastHeartbeatUtc = Guard.Utc(nowUtc),
    };

    public void Heartbeat(int load, DateTime nowUtc)
    {
        CurrentLoad = Math.Max(0, load);
        LastHeartbeatUtc = Guard.Utc(nowUtc);
    }

    public void Drain() => Status = WorkerStatus.Draining;

    public void Disable() => Status = WorkerStatus.Disabled;

    public void Activate()
    {
        if (Status == WorkerStatus.Retired) throw new DomainException("worker-retired", "A removed worker registration cannot come back; a restarted worker registers anew.");
        Status = WorkerStatus.Active;
    }

    public void Retire() => Status = WorkerStatus.Retired;
}

public enum AttemptStatus { Running, Completed, Abandoned }

/// <summary>One try of one item by one worker (ARCHITECTURE §8.1). A retried item keeps its earlier attempts, abandoned.</summary>
public sealed class Attempt
{
    private Attempt() { }

    public long Id { get; private set; }
    public long ExecutionItemId { get; private set; }
    public Guid JobId { get; private set; }
    public int AttemptNumber { get; private set; }
    public Guid WorkerId { get; private set; }
    public AttemptStatus Status { get; private set; }
    public string? TerminationReason { get; private set; }
    public string? ObservedCatalogHash { get; private set; }
    public DateTime StartedUtc { get; private set; }
    public DateTime? EndedUtc { get; private set; }

    public static Attempt Start(long itemId, Guid jobId, int number, Guid workerId, DateTime nowUtc) => new()
    {
        ExecutionItemId = itemId, JobId = jobId, AttemptNumber = number, WorkerId = workerId, Status = AttemptStatus.Running, StartedUtc = Guard.Utc(nowUtc),
    };

    public void Complete(string? catalogHash, DateTime nowUtc)
    {
        if (Status != AttemptStatus.Running) return;
        Status = AttemptStatus.Completed;
        ObservedCatalogHash = catalogHash;
        EndedUtc = Guard.Utc(nowUtc);
    }

    public void Abandon(string reason, DateTime nowUtc)
    {
        if (Status != AttemptStatus.Running) return;
        Status = AttemptStatus.Abandoned;
        TerminationReason = reason.Length <= 200 ? reason : reason[..200];
        EndedUtc = Guard.Utc(nowUtc);
    }
}

/// <summary>One assertion's outcome for one attempt (DATABASE-DESIGN §5.8), keyed by the assertion id in the scenario.</summary>
public sealed class AssertionResult
{
    private AssertionResult() { }

    public long Id { get; private set; }
    public long AttemptId { get; private set; }
    public long ExecutionItemId { get; private set; }
    public string AssertionKey { get; private set; } = "";
    public string Type { get; private set; } = "";
    public bool Blocking { get; private set; }
    public string Outcome { get; private set; } = "";
    public string? Message { get; private set; }

    public static AssertionResult Record(long attemptId, long itemId, string key, string type, bool blocking, string outcome, string? message) => new()
    {
        AttemptId = attemptId, ExecutionItemId = itemId, AssertionKey = Guard.Text(key, "Assertion key", 128), Type = Guard.Text(type, "Assertion type", 50),
        Blocking = blocking, Outcome = Guard.Text(outcome, "Outcome", 30), Message = message is null ? null : message.Length <= 2000 ? message : message[..2000],
    };
}

/// <summary>Compressed evidence of an attempt (DATABASE-DESIGN §8): the masked item trace for the viewer.</summary>
public sealed class ExecutionArtifact
{
    private ExecutionArtifact() { }

    public long Id { get; private set; }
    public long AttemptId { get; private set; }
    public string Kind { get; private set; } = "";
    public string Encoding { get; private set; } = "";
    public byte[] Content { get; private set; } = [];
    public int SizeBytes { get; private set; }
    public byte[] Sha256 { get; private set; } = [];

    /// <summary>When retention removed the raw protocol messages from this evidence (DATABASE-DESIGN §9); the trace stays.</summary>
    public DateTime? RawRemovedUtc { get; private set; }

    /// <summary>Retention's first stage: the evidence without its raw messages, or unchanged when it had none.</summary>
    public void RemoveRaw(byte[]? contentWithoutRaw, DateTime nowUtc)
    {
        if (contentWithoutRaw is not null)
        {
            var replaced = Gzip(AttemptId, Kind, contentWithoutRaw);
            (Content, SizeBytes, Sha256) = (replaced.Content, replaced.SizeBytes, replaced.Sha256);
        }

        RawRemovedUtc = Guard.Utc(nowUtc);
    }

    public static ExecutionArtifact Gzip(long attemptId, string kind, byte[] content)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(buffer, System.IO.Compression.CompressionLevel.Optimal)) gzip.Write(content);
        return new ExecutionArtifact
        {
            AttemptId = attemptId, Kind = kind, Encoding = "gzip", Content = buffer.ToArray(), SizeBytes = content.Length,
            Sha256 = System.Security.Cryptography.SHA256.HashData(content),
        };
    }

    public byte[] Decompress()
    {
        using var gzip = new System.IO.Compression.GZipStream(new MemoryStream(Content), System.IO.Compression.CompressionMode.Decompress);
        using var output = new MemoryStream();
        gzip.CopyTo(output);
        return output.ToArray();
    }
}
