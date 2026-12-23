namespace McpSentinel.Contracts.Scenarios;

/// <summary>A scenario version as sync sees it: number, state and content hash (<c>sha256:…</c>).</summary>
public sealed record SyncVersionRefDto(int Number, string State, string ContentHash);

/// <summary>
/// One scenario of the project for <c>sentinel sync status|pull</c>. <paramref name="Current"/> is the latest version
/// (what a pull writes, and the base a push must have edited); <paramref name="Approved"/> the latest approved one.
/// </summary>
public sealed record SyncScenarioDto(string Key, Guid ScenarioId, string Server, string Status, SyncVersionRefDto Current, SyncVersionRefDto? Approved);

public sealed record PlatformUserDto(Guid UserId, string DisplayName);

public sealed record PlatformApprovalDto(PlatformUserDto ApprovedBy, DateTime ApprovedAt, string ApprovedContentHash);

/// <summary>
/// The <c>platform</c> block of a scenario file (SCENARIO-FORMAT §13). <paramref name="Origin"/>: generated | manual |
/// imported | cloned. <paramref name="Approval"/>: present when this version was approved (also once superseded).
/// </summary>
public sealed record PlatformBlockDto(Guid ScenarioId, int Version, string State, int? BasedOnVersion, string ContentHash, string Origin, PlatformApprovalDto? Approval)
{
    /// <summary>For generated versions: the generation request that produced it (<c>GET …/generation-requests/{id}</c>).</summary>
    public Guid? GenerationRequestId { get; init; }

    public PlatformGeneratorDto? Generator { get; init; }
}

/// <summary><paramref name="Provider"/> and <paramref name="Model"/> are absent for deterministic drafts (computed from the schemas).</summary>
public sealed record PlatformGeneratorDto(string? Provider, string? Model, string Template);

/// <summary>A scenario version as a file: deterministic YAML of the stored content with its platform block.</summary>
public sealed record ScenarioFileDto(string Scenario, int Version, string State, string ContentHash, string Yaml, PlatformBlockDto Platform);

/// <summary>A <c>kind: Scenario</c> document as the user edited it; its platform block (if any) names the base version.</summary>
public sealed record SyncPushRequest(string Content);

/// <summary>
/// <paramref name="Outcome"/>: created (new scenario, v1 draft) | updated (the draft) | revised (a new draft based on the
/// base, a decided version) | linked (the platform already has this content; the file had no platform block) | unchanged
/// (the content is the base's). <paramref name="Platform"/> is the block to write into the file.
/// </summary>
public sealed record SyncPushResultDto(string Outcome, string Scenario, PlatformBlockDto Platform);
