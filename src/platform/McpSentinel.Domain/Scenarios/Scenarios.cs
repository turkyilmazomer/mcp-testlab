using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Scenarios;

public enum ScenarioStatus { Active, Deprecated }

/// <summary>DOMAIN-MODEL §5. Only Draft is mutable; every other state is final for its content.</summary>
public enum ScenarioVersionState { Draft, InReview, Approved, Rejected, Superseded }

public enum ScenarioOrigin { Manual, Generated, Imported, Cloned }

public enum ReviewDecision { Comment, ChangesRequested }

public enum ApprovalDecision { Approved, Rejected }

/// <summary>A scenario's identity (DOMAIN-MODEL §4): key, server, status and pointers to its current and approved versions.</summary>
public sealed class Scenario : VersionedAggregate
{
    private Scenario() { }

    public Guid ProjectId { get; private set; }
    public string Key { get; private set; } = "";
    public Guid ServerId { get; private set; }
    public ScenarioStatus Status { get; private set; }
    public Guid? CurrentVersionId { get; private set; }
    public Guid? LatestApprovedVersionId { get; private set; }
    public int LatestVersionNumber { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public string? DeprecationReason { get; private set; }

    public static Scenario Create(Guid projectId, string key, Guid serverId, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, Key = Guard.Key(key, "Scenario key"), ServerId = serverId, Status = ScenarioStatus.Active,
        CreatedUtc = Guard.Utc(nowUtc),
    };

    /// <summary>The next version of this scenario: a Draft. At most one Draft exists (enforced here and by a filtered unique index).</summary>
    public ScenarioVersion NewVersion(ScenarioContent content, ScenarioOrigin origin, Guid? basedOnVersionId, Guid userId, DateTime nowUtc,
        Guid? generationRequestId = null)
    {
        RequireActive();
        // Generated content may also arrive without a request (a file from local `sentinel generate`); a request implies generated.
        if (generationRequestId.HasValue && origin != ScenarioOrigin.Generated)
            throw new DomainException("invalid-origin", "Only generated versions name a generation request.");
        var version = ScenarioVersion.Draft(Id, ++LatestVersionNumber, content, origin, basedOnVersionId, userId, nowUtc, generationRequestId);
        CurrentVersionId = version.Id;
        return version;
    }

    /// <summary>
    /// Changes were requested on <paramref name="reviewed"/>: a new Draft with the same content and authorship, so the
    /// reviewer who asked for changes does not become its author (four-eyes still applies to the next round).
    /// </summary>
    public ScenarioVersion CarryOver(ScenarioVersion reviewed, ScenarioContent content, DateTime nowUtc)
    {
        RequireActive();
        var version = ScenarioVersion.Draft(Id, ++LatestVersionNumber, content, reviewed.Origin, reviewed.Id, reviewed.CreatedByUserId, nowUtc,
            reviewed.GenerationRequestId);
        version.CopyAuthorship(reviewed);
        CurrentVersionId = version.Id;
        return version;
    }

    /// <summary>A new revision of a decided version (approved, rejected or superseded), started by <paramref name="userId"/>.</summary>
    public ScenarioVersion Revise(ScenarioVersion from, ScenarioContent content, Guid userId, DateTime nowUtc)
    {
        var version = NewVersion(content, from.Origin, from.Id, userId, nowUtc, from.GenerationRequestId);
        version.KeepHumanEdit(from);
        return version;
    }

    /// <summary>Records the approval of <paramref name="version"/>; returns the previously approved version id to supersede.</summary>
    public Guid? Approved(ScenarioVersion version)
    {
        var previous = LatestApprovedVersionId;
        LatestApprovedVersionId = version.Id;
        return previous;
    }

    public void Deprecate(string reason)
    {
        RequireActive();
        Status = ScenarioStatus.Deprecated;
        DeprecationReason = Guard.Text(reason, "Deprecation reason", 1000);
    }

    public void RequireActive()
    {
        if (Status == ScenarioStatus.Deprecated)
            throw new DomainException("scenario-deprecated", $"Scenario '{Key}' is deprecated: it gets no new versions and its draft cannot be submitted.");
    }
}

/// <summary>
/// What a version contains, already validated by the engine's loader: normalized JSON (the <c>platform</c> block removed),
/// its SHA-256 content hash, and the fields the platform queries.
/// </summary>
public sealed record ScenarioContent(string Key, string Server, string Title, string Category, string Type, string Priority, string Json, byte[] ContentHash,
    IReadOnlyList<string> Tags, IReadOnlyList<(string Tool, string Kind)> ToolRefs);

public sealed class ScenarioVersion : VersionedAggregate
{
    private ScenarioVersion() { }

    public Guid ScenarioId { get; private set; }
    public int VersionNumber { get; private set; }
    public ScenarioVersionState State { get; private set; }
    public ScenarioOrigin Origin { get; private set; }
    public string FormatVersion { get; private set; } = "sentinel/v1";
    public string Category { get; private set; } = "";
    public string Type { get; private set; } = "";
    public string Priority { get; private set; } = "";
    public string Title { get; private set; } = "";
    public string Content { get; private set; } = "{}";
    public byte[] ContentHash { get; private set; } = [];
    public Guid? BasedOnVersionId { get; private set; }

    /// <summary>The generation request whose draft this version is, or descends from (provenance, DOMAIN-MODEL §5 invariant 5).</summary>
    public Guid? GenerationRequestId { get; private set; }

    public Guid CreatedByUserId { get; private set; }
    public Guid LastEditedByUserId { get; private set; }

    /// <summary>A person changed the content after it was created (the "AI-generated draft" label ends here).</summary>
    public bool EditedByHuman { get; private set; }

    public DateTime CreatedUtc { get; private set; }
    public DateTime? SubmittedUtc { get; private set; }
    public DateTime? DecidedUtc { get; private set; }

    private readonly List<ScenarioVersionTag> _tags = [];
    private readonly List<ScenarioVersionToolRef> _toolRefs = [];

    public IReadOnlyList<ScenarioVersionTag> Tags => _tags;
    public IReadOnlyList<ScenarioVersionToolRef> ToolRefs => _toolRefs;

    internal static ScenarioVersion Draft(Guid scenarioId, int number, ScenarioContent content, ScenarioOrigin origin, Guid? basedOn, Guid userId, DateTime nowUtc,
        Guid? generationRequestId = null)
    {
        var version = new ScenarioVersion
        {
            Id = Guid.NewGuid(), ScenarioId = scenarioId, VersionNumber = number, State = ScenarioVersionState.Draft, Origin = origin,
            BasedOnVersionId = basedOn, GenerationRequestId = generationRequestId, CreatedByUserId = userId, LastEditedByUserId = userId, CreatedUtc = Guard.Utc(nowUtc),
        };
        version.SetContent(content);
        return version;
    }

    internal void KeepHumanEdit(ScenarioVersion from) => EditedByHuman = from.EditedByHuman;

    internal void CopyAuthorship(ScenarioVersion from)
    {
        LastEditedByUserId = from.LastEditedByUserId;
        EditedByHuman = from.EditedByHuman;
    }

    /// <summary>Only a Draft is edited (invariant 1); the key and the server are the scenario's identity and never change.</summary>
    public void Edit(ScenarioContent content, string scenarioKey, Guid userId)
    {
        RequireState(ScenarioVersionState.Draft, "Only a draft can be edited: start a new revision.");
        if (content.Key != scenarioKey) throw new DomainException("key-mismatch", $"The content's key '{content.Key}' is not this scenario's key '{scenarioKey}'.");
        SetContent(content);
        LastEditedByUserId = userId;
        EditedByHuman = true;
    }

    public void Submit(DateTime nowUtc)
    {
        RequireState(ScenarioVersionState.Draft, "Only a draft can be submitted for review.");
        State = ScenarioVersionState.InReview;
        SubmittedUtc = Guard.Utc(nowUtc);
    }

    /// <summary>
    /// The decision on a version in review (invariants 3 and 4): with four-eyes, nobody who created or last edited the
    /// version decides on it; an approval is bound to the content hash the approver saw.
    /// </summary>
    public void Decide(ApprovalDecision decision, Guid deciderId, byte[] reviewedContentHash, bool fourEyes, DateTime nowUtc)
    {
        RequireState(ScenarioVersionState.InReview, "Only a version in review can be approved or rejected.");
        if (fourEyes && (deciderId == CreatedByUserId || deciderId == LastEditedByUserId))
            throw new DomainException("four-eyes", "Four-eyes rule: the author or last editor of a version cannot approve or reject it.");
        if (!reviewedContentHash.AsSpan().SequenceEqual(ContentHash))
            throw new DomainException("content-changed", "The content hash does not match this version: reload it and review the current content.");
        State = decision == ApprovalDecision.Approved ? ScenarioVersionState.Approved : ScenarioVersionState.Rejected;
        DecidedUtc = Guard.Utc(nowUtc);
    }

    /// <summary>Changes were requested: this version is frozen as superseded (a new draft carries its content).</summary>
    public void SupersedeForChanges(DateTime nowUtc)
    {
        RequireState(ScenarioVersionState.InReview, "Changes can only be requested on a version in review.");
        State = ScenarioVersionState.Superseded;
        DecidedUtc = Guard.Utc(nowUtc);
    }

    /// <summary>A newer version was approved.</summary>
    public void Supersede()
    {
        if (State == ScenarioVersionState.Approved) State = ScenarioVersionState.Superseded;
    }

    private void SetContent(ScenarioContent content)
    {
        Category = content.Category;
        Type = Guard.Text(content.Type, "Scenario type", 50);
        Priority = Guard.Text(content.Priority, "Scenario priority", 20);
        Title = Guard.Text(content.Title, "Scenario title", 300);
        Content = content.Json;
        ContentHash = content.ContentHash.Length == 32 ? content.ContentHash : throw new DomainException("invalid-hash", "Content hashes are SHA-256.");
        // Projections follow the content; only the differences change (an unchanged row keeps its identity).
        var tags = content.Tags.Select(t => Guard.Text(t, "Tag", 100)).ToHashSet(StringComparer.Ordinal);
        _tags.RemoveAll(t => !tags.Contains(t.Tag));
        _tags.AddRange(tags.Where(t => _tags.All(x => x.Tag != t)).Select(t => new ScenarioVersionTag(Id, t)));
        var refs = content.ToolRefs.Select(r => (Tool: Guard.Text(r.Tool, "Tool name", 128), r.Kind)).ToHashSet();
        _toolRefs.RemoveAll(r => !refs.Contains((r.ToolName, r.RefKind)));
        _toolRefs.AddRange(refs.Where(r => !_toolRefs.Any(x => x.ToolName == r.Tool && x.RefKind == r.Kind)).Select(r => new ScenarioVersionToolRef(Id, r.Tool, r.Kind)));
    }

    private void RequireState(ScenarioVersionState state, string message)
    {
        if (State != state) throw new DomainException("invalid-state", $"{message} (version {VersionNumber} is {State}).");
    }
}

public sealed class ScenarioVersionTag
{
    private ScenarioVersionTag() { }

    internal ScenarioVersionTag(Guid versionId, string tag)
    {
        ScenarioVersionId = versionId;
        Tag = tag;
    }

    public Guid ScenarioVersionId { get; private set; }
    public string Tag { get; private set; } = "";
}

/// <summary><see cref="Kind"/>: expected | forbidden | allowed | stubbed | step | exposed (the engine's ToolRefKind).</summary>
public sealed class ScenarioVersionToolRef
{
    private ScenarioVersionToolRef() { }

    internal ScenarioVersionToolRef(Guid versionId, string tool, string kind)
    {
        ScenarioVersionId = versionId;
        ToolName = tool;
        RefKind = kind;
    }

    public Guid ScenarioVersionId { get; private set; }
    public string ToolName { get; private set; } = "";
    public string RefKind { get; private set; } = "";
}

/// <summary>A reviewer's comment, or a request for changes, on a version.</summary>
public sealed class ScenarioReview : Entity
{
    private ScenarioReview() { }

    public Guid ScenarioVersionId { get; private set; }
    public Guid ReviewerId { get; private set; }
    public ReviewDecision Decision { get; private set; }
    public string Comment { get; private set; } = "";
    public DateTime CreatedUtc { get; private set; }

    public static ScenarioReview Record(Guid versionId, Guid reviewerId, ReviewDecision decision, string comment, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(), ScenarioVersionId = versionId, ReviewerId = reviewerId, Decision = decision,
        Comment = Guard.Text(comment, "Review comment", 4000), CreatedUtc = Guard.Utc(nowUtc),
    };
}

/// <summary>The approval or rejection of a version (append-only: the application role cannot update or delete it).</summary>
public sealed class ScenarioApproval : Entity
{
    private ScenarioApproval() { }

    public Guid ScenarioVersionId { get; private set; }
    public ApprovalDecision Decision { get; private set; }
    public Guid DecidedByUserId { get; private set; }
    public DateTime DecidedUtc { get; private set; }
    public byte[] ApprovedContentHash { get; private set; } = [];
    public string? Justification { get; private set; }

    public static ScenarioApproval Record(ScenarioVersion version, ApprovalDecision decision, Guid deciderId, string? justification, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(), ScenarioVersionId = version.Id, Decision = decision, DecidedByUserId = deciderId, DecidedUtc = Guard.Utc(nowUtc),
        ApprovedContentHash = version.ContentHash,
        Justification = decision == ApprovalDecision.Rejected
            ? Guard.Text(justification ?? "", "Justification of a rejection", 2000)
            : string.IsNullOrWhiteSpace(justification) ? null : Guard.Text(justification, "Justification", 2000),
    };
}
