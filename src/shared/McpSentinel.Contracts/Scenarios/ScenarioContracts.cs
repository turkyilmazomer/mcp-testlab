using System.Text.Json.Nodes;

namespace McpSentinel.Contracts.Scenarios;

/// <summary>
/// A new scenario from a <c>kind: Scenario</c> document (YAML or JSON) whose <c>spec.server</c> is a server of the
/// project. It starts as version 1, a draft. <paramref name="Origin"/>: manual (default) | imported; a document with an
/// <c>x-generation</c> block is always <c>generated</c>. A <c>platform</c> block in the document is ignored.
/// </summary>
public sealed record CreateScenarioRequest(string Content, string? Origin);

/// <summary>Replaces the draft's content (send the draft version's ETag in If-Match).</summary>
public sealed record UpdateDraftRequest(string Content);

/// <summary><paramref name="Decision"/>: comment | changes-requested (the version in review is frozen; a new draft carries its content).</summary>
public sealed record AddReviewRequest(string Decision, string Comment);

/// <summary>
/// Approve or reject a version in review. <paramref name="ContentHash"/> is the hash of the content the reviewer read
/// (<c>sha256:…</c>): a decision binds to it. A rejection needs a <paramref name="Justification"/>.
/// </summary>
public sealed record DecideRequest(string ContentHash, string? Justification);

public sealed record DeprecateScenarioRequest(string Reason);

public sealed record UserRefDto(Guid Id, string DisplayName);

/// <summary>
/// <paramref name="Label"/> (DOMAIN-MODEL §5 status display): ai-generated-draft | draft | in-review | approved |
/// approved-newer-draft | rejected | deprecated. <paramref name="ApprovedVersion"/>: the latest approved version, if any.
/// </summary>
public sealed record ScenarioSummaryDto(string Key, string Title, string Server, string Category, string Type, string Priority, string Status, string Label,
    int CurrentVersion, string CurrentState, string CurrentOrigin, int? ApprovedVersion, IReadOnlyList<string> Tags)
{
    /// <summary>Who created the current version (for a generated draft: on whose behalf), and who last edited it — four-eyes excludes both.</summary>
    public UserRefDto? Author { get; init; }

    public UserRefDto? LastEditedBy { get; init; }

    /// <summary>The current version is a draft that carries a version on which a reviewer requested changes.</summary>
    public bool ChangesRequested { get; init; }

    public DateTime? CurrentCreatedUtc { get; init; }
}

public sealed record ScenarioVersionSummaryDto(int Number, string State, string Origin, string Title, string ContentHash, int? BasedOn, UserRefDto CreatedBy,
    DateTime CreatedUtc, DateTime? SubmittedUtc, DateTime? DecidedUtc);

public sealed record ScenarioDto(string Key, string Server, string Status, string Label, string? DeprecationReason, int? ApprovedVersion,
    IReadOnlyList<ScenarioVersionSummaryDto> Versions);

public sealed record ToolRefDto(string Tool, string Kind);

public sealed record ReviewDto(UserRefDto Reviewer, string Decision, string Comment, DateTime CreatedUtc);

public sealed record DecisionDto(string Decision, UserRefDto DecidedBy, DateTime DecidedUtc, string ApprovedContentHash, string? Justification);

/// <summary>
/// One version with its normalized content (JSON; the hashed form). <paramref name="EditedByHuman"/>: a person changed the
/// content after it was created (generated content stays recognizable until then). <paramref name="ETag"/>: send it in
/// If-Match to edit or submit the draft.
/// </summary>
public sealed record ScenarioVersionDto(string Scenario, int Number, string State, string Origin, string Category, string Type, string Priority, string Title,
    string ContentHash, JsonObject Content, int? BasedOn, UserRefDto CreatedBy, UserRefDto LastEditedBy, bool EditedByHuman, DateTime CreatedUtc,
    DateTime? SubmittedUtc, DateTime? DecidedUtc, IReadOnlyList<string> Tags, IReadOnlyList<ToolRefDto> ToolRefs, IReadOnlyList<ReviewDto> Reviews,
    DecisionDto? Decision, [property: System.Text.Json.Serialization.JsonPropertyName("etag")] string ETag);
