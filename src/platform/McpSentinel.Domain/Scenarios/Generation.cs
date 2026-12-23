using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Scenarios;

public enum GenerationStatus { Pending, Running, Completed, Failed }

/// <summary>
/// A central scenario generation (DOMAIN-MODEL §4–5, DATABASE-DESIGN §5.5): who asked, for which server and catalog snapshot,
/// with which model configuration version, template and inputs — the provenance of every draft it produced. A worker runs
/// it; the platform validates every draft it returns. Its drafts are ordinary drafts: generation never grants approval.
/// </summary>
public sealed class GenerationRequest : Entity
{
    private GenerationRequest() { }

    public Guid ProjectId { get; private set; }
    public Guid ServerId { get; private set; }
    public Guid ServerEnvironmentId { get; private set; }

    /// <summary>The catalog the drafts were generated from (the environment's latest discovery when requested).</summary>
    public Guid SnapshotId { get; private set; }

    public Guid JobId { get; private set; }
    public Guid RequestedByUserId { get; private set; }

    /// <summary>Null for deterministic-only generation (no model call).</summary>
    public Guid? ModelConfigurationVersionId { get; private set; }

    public string Template { get; private set; } = "";

    /// <summary>JSON: tools, types, count, deterministicOnly, model key.</summary>
    public string Parameters { get; private set; } = "{}";

    /// <summary>Business requirement text given to the model as data; inherits the project's classification (SECURITY §7).</summary>
    public string? Requirements { get; private set; }

    /// <summary>JSON: catalogHash, requirementsHash, existingHash (the scenarios given for de-duplication, recorded at start).</summary>
    public string InputHashes { get; private set; } = "{}";

    public GenerationStatus Status { get; private set; }
    public string? Error { get; private set; }
    public int DraftsCreated { get; private set; }
    public int DraftsDiscarded { get; private set; }

    /// <summary>JSON: generator identity, model calls, repair rounds, notes and the reasons drafts were discarded.</summary>
    public string? Result { get; private set; }

    public DateTime CreatedUtc { get; private set; }
    public DateTime? CompletedUtc { get; private set; }

    public static GenerationRequest Request(Guid projectId, Guid serverId, Guid serverEnvironmentId, Guid snapshotId, Guid jobId, Guid userId,
        Guid? modelConfigurationVersionId, string template, string parameters, string? requirements, string inputHashes, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, ServerId = serverId, ServerEnvironmentId = serverEnvironmentId, SnapshotId = snapshotId, JobId = jobId,
        RequestedByUserId = userId, ModelConfigurationVersionId = modelConfigurationVersionId, Template = Guard.Text(template, "Template", 100),
        Parameters = Guard.JsonDocument(parameters, "Parameters"),
        Requirements = requirements is null ? null : Guard.Text(requirements, "Requirements", MaxRequirements),
        InputHashes = Guard.JsonDocument(inputHashes, "Input hashes"), Status = GenerationStatus.Pending, CreatedUtc = Guard.Utc(nowUtc),
    };

    public const int MaxRequirements = 20000;

    public bool IsFinished => Status is GenerationStatus.Completed or GenerationStatus.Failed;

    /// <summary>A worker claimed it; the scenarios it was given for de-duplication are recorded with the inputs.</summary>
    public void Start(string inputHashes)
    {
        if (IsFinished) throw new DomainException("generation-finished", "The generation has already finished.");
        Status = GenerationStatus.Running;
        InputHashes = Guard.JsonDocument(inputHashes, "Input hashes");
    }

    public void Complete(int created, int discarded, string result, DateTime nowUtc)
    {
        if (IsFinished) throw new DomainException("generation-finished", "The generation has already finished.");
        if (created < 0 || discarded < 0) throw new DomainException("invalid-counts", "Draft counts are not negative.");
        Status = GenerationStatus.Completed;
        DraftsCreated = created;
        DraftsDiscarded = discarded;
        Result = Guard.JsonDocument(result, "Result");
        CompletedUtc = Guard.Utc(nowUtc);
    }

    /// <summary>No-op once finished (a late completion or the reaper after a result).</summary>
    public void Fail(string error, DateTime nowUtc)
    {
        if (IsFinished) return;
        Status = GenerationStatus.Failed;
        Error = error.Length <= 2000 ? error : error[..2000];
        CompletedUtc = Guard.Utc(nowUtc);
    }
}
