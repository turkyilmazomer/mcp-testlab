namespace McpSentinel.Scenarios.Sync;

/// <summary>A scenario version as the platform holds it: number, state (draft, in-review, …) and content hash.</summary>
public sealed record RemoteVersion(int Number, string State, string ContentHash);

/// <summary>The platform's side of one scenario key: its identity, whether it is deprecated, and its current (latest) version.</summary>
public sealed record RemoteScenario(Guid ScenarioId, bool Deprecated, RemoteVersion Current);

public enum SyncState
{
    /// <summary>Not on the platform: push creates it (version 1, a draft).</summary>
    New,

    /// <summary>On the platform with exactly this content, but the file has no platform block: push links it.</summary>
    Unlinked,

    UpToDate,

    /// <summary>Unchanged locally; the platform has a newer version or changed draft: pull updates the file.</summary>
    Behind,

    /// <summary>Changed locally from the platform's current version: push updates the draft or starts a new revision.</summary>
    Modified,

    /// <summary>Changed locally, and the platform changed too (or the key exists without a shared base): merge, then resolve.</summary>
    Conflict,

    /// <summary>Changed locally while the platform's current version is in review: wait for the decision.</summary>
    InReview,

    /// <summary>Changed locally, but the scenario is deprecated: it gets no new versions.</summary>
    Deprecated,

    /// <summary>The platform block does not describe this platform's scenario (another scenario id, an unknown version).</summary>
    Mismatch,
}

/// <summary>What a push does for a state.</summary>
public enum SyncAction { None, Create, Link, UpdateDraft, Revise }

public sealed record SyncDecision(SyncState State, SyncAction Push, string Reason);

/// <summary>
/// The sync rules of USER-WORKFLOWS §5 / ADR-010 as one decision table, used by <c>sentinel sync status</c> to predict and by
/// the platform to decide a push, so both always agree. The platform is authoritative: a file only names the base it was
/// edited from (<see cref="PlatformBlock.Version"/>, <see cref="PlatformBlock.ContentHash"/>); a push applies only when the
/// platform's current version is still that base (optimistic concurrency on version and content hash).
/// </summary>
public static class SyncClassifier
{
    public static SyncDecision Decide(string localHash, PlatformBlock? block, RemoteScenario? remote)
    {
        if (block is null)
        {
            if (remote is null) return new(SyncState.New, SyncAction.Create, "not on the platform yet");
            return remote.Current.ContentHash == localHash
                ? new(SyncState.Unlinked, SyncAction.Link, $"same content as v{remote.Current.Number} on the platform; push links the file")
                : new(SyncState.Conflict, SyncAction.None, $"exists on the platform (v{remote.Current.Number}, {remote.Current.State}) with other content and this file has no platform block");
        }

        if (remote is null) return new(SyncState.Mismatch, SyncAction.None, "the platform block names a scenario this platform project does not have");
        if (block.ScenarioId != remote.ScenarioId) return new(SyncState.Mismatch, SyncAction.None, "the platform block names another scenario with the same key");
        if (block.Version > remote.Current.Number) return new(SyncState.Mismatch, SyncAction.None, $"the platform block names v{block.Version}; the platform's latest is v{remote.Current.Number}");

        var baseIsCurrent = block.Version == remote.Current.Number && block.ContentHash == remote.Current.ContentHash;
        if (localHash == block.ContentHash)
        {
            if (!baseIsCurrent) return new(SyncState.Behind, SyncAction.None, $"v{block.Version} → v{remote.Current.Number} ({remote.Current.State}) on the platform; pull updates the file");
            return block.State == remote.Current.State
                ? new(SyncState.UpToDate, SyncAction.None, "up to date")
                : new(SyncState.Behind, SyncAction.None, $"v{block.Version} is now {remote.Current.State}; pull updates the platform block");
        }

        if (remote.Deprecated) return new(SyncState.Deprecated, SyncAction.None, "the scenario is deprecated on the platform: it gets no new versions");
        if (!baseIsCurrent)
        {
            return block.Version == remote.Current.Number
                ? new(SyncState.Conflict, SyncAction.None, $"the draft v{block.Version} was changed on the platform since this file was pulled")
                : new(SyncState.Conflict, SyncAction.None, $"edited from v{block.Version}; the platform is at v{remote.Current.Number} ({remote.Current.State})");
        }

        return remote.Current.State switch
        {
            "draft" => new(SyncState.Modified, SyncAction.UpdateDraft, $"push updates the draft v{remote.Current.Number}"),
            "in-review" => new(SyncState.InReview, SyncAction.None, $"v{remote.Current.Number} is in review: wait for the decision, then push again"),
            _ => new(SyncState.Modified, SyncAction.Revise, $"push starts v{remote.Current.Number + 1}, a draft based on v{remote.Current.Number} ({remote.Current.State}; approval is not carried over)"),
        };
    }
}
