using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Execution;

/// <summary>USER-WORKFLOWS §7 step 4.</summary>
public enum ReleaseDecision { Approved, Rejected, ApprovedWithWaiver }

/// <summary>
/// A person's sign-off of a server version (DOMAIN-MODEL §8, USER-WORKFLOWS §7): the decision, its justification, the
/// waived blocking issues and the evidence it was made on — the readiness snapshot the decider reviewed, with its hash.
/// Append-only (a trigger and the role grants refuse UPDATE and DELETE): a later decision is a new row.
/// </summary>
public sealed class ReleaseAssessment : Entity
{
    private ReleaseAssessment() { }

    public Guid ProjectId { get; private set; }
    public Guid ServerId { get; private set; }

    /// <summary>The version label the evidence runs carry (CI context <c>serverVersion</c>).</summary>
    public string VersionLabel { get; private set; } = "";

    public ReleaseDecision Decision { get; private set; }
    public string Justification { get; private set; } = "";

    /// <summary>JSON: the waived blocking issues, each with its reason.</summary>
    public string Waivers { get; private set; } = "{}";

    /// <summary>JSON: the readiness snapshot the decision was made on.</summary>
    public string Evidence { get; private set; } = "{}";

    public byte[] EvidenceHash { get; private set; } = [];
    public Guid DecidedByUserId { get; private set; }
    public DateTime DecidedUtc { get; private set; }

    public static ReleaseAssessment Record(Guid projectId, Guid serverId, string versionLabel, ReleaseDecision decision, string justification, string waivers,
        string evidence, byte[] evidenceHash, Guid userId, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, ServerId = serverId, VersionLabel = Guard.Text(versionLabel, "Version", 100), Decision = decision,
        Justification = Guard.Text(justification, "Justification", 4000), Waivers = Guard.JsonDocument(waivers, "Waivers"),
        Evidence = Guard.JsonDocument(evidence, "Evidence"),
        EvidenceHash = evidenceHash.Length == 32 ? evidenceHash : throw new DomainException("invalid-hash", "A SHA-256 hash has 32 bytes."),
        DecidedByUserId = userId, DecidedUtc = Guard.Utc(nowUtc),
    };
}
