using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace McpSentinel.Contracts.Workspace;

// Enumerations travel as kebab-case strings: data classification public | internal | confidential | restricted;
// team membership member | maintainer; transport stdio | streamable-http | legacy-sse; tool action allow | stub | block;
// tool classification read-only | mutating | destructive | unknown.

public sealed record TeamDto(string Key, string Name, string? ExternalGroupId, int MemberCount);

/// <summary>Who may be given a role in a project: active people (name and e-mail only) and the teams, for members.manage.</summary>
public sealed record MemberCandidatesDto(IReadOnlyList<MemberCandidate> Users, IReadOnlyList<string> Teams);

public sealed record MemberCandidate(Guid Id, string DisplayName, string? Email);

public sealed record CreateTeamRequest(string Key, string Name, string? ExternalGroupId);

public sealed record UpdateTeamRequest(string Name, string? ExternalGroupId);

public sealed record TeamMemberDto(Guid UserId, string DisplayName, string? Email, string Role);

public sealed record SetTeamMemberRequest(string Role);

/// <summary><paramref name="UserName"/> is set for built-in local accounts (null for people from the identity provider).</summary>
public sealed record UserDto(Guid Id, string DisplayName, string? Email, string Status, DateTime? LastLoginUtc, string? UserName = null);

public sealed record RoleDto(string Key, string Name, string Scope, IReadOnlyList<string> Permissions);

/// <summary>Exactly one of <paramref name="UserId"/> and <paramref name="TeamKey"/>.</summary>
public sealed record GrantRoleRequest(string Role, Guid? UserId, string? TeamKey);

public sealed record RoleAssignmentDto(Guid Id, string Role, string? ProjectKey, Guid? UserId, string? UserName, string? TeamKey, DateTime GrantedUtc);

public sealed record EnvironmentRequest(string Key, bool IsProductionLike);

public sealed record EnvironmentDto(string Key, bool IsProductionLike);

/// <summary>A project is created for a team with a named first Project Owner.</summary>
public sealed record CreateProjectRequest(string Key, string Name, string TeamKey, string DataClassification, Guid OwnerUserId,
    IReadOnlyList<EnvironmentRequest>? Environments);

/// <param name="TeamKey">Null keeps the team; another key hands the project to that team (project roles stay).</param>
public sealed record UpdateProjectRequest(string Name, string DataClassification, string? TeamKey = null);

public sealed record ProjectDto(string Key, string Name, string TeamKey, string DataClassification, string Status,
    IReadOnlyList<EnvironmentDto> Environments, [property: JsonPropertyName("etag")] string ETag);

public sealed record RegisterServerRequest(string Key, string Name);

/// <param name="Key">Null keeps the key. A new key is accepted only while the server has no test history (scenarios and
/// results refer to it by key); then the answer is 409 server-in-use.</param>
public sealed record UpdateServerRequest(string Name, string? Key = null);

public sealed record ServerDto(string Key, string Name, string Status, IReadOnlyList<ServerEnvironmentDto> Environments,
    [property: JsonPropertyName("etag")] string ETag);

/// <summary>
/// <paramref name="Connection"/> has the shape of a server environment in <c>sentinel.yaml</c> (project.schema.json
/// <c>$defs/environment</c>): transport plus url/auth, or command/args/env; credentials only as <c>${secret:NAME}</c>.
/// </summary>
/// <remarks><paramref name="WorkerPool"/>: key of the worker pool that reaches this endpoint (required to run executions).</remarks>
public sealed record PutServerEnvironmentRequest(JsonObject Connection, string DataClassification, string? DefaultToolAction, int? MaxParallelItems,
    string? WorkerPool = null);

public sealed record ServerEnvironmentDto(string Environment, bool IsProductionLike, string Transport, JsonObject Connection, string DataClassification,
    string EffectiveClassification, string DefaultToolAction, int MaxParallelItems, string EndpointHost, [property: JsonPropertyName("etag")] string ETag,
    string? WorkerPool = null, ServerHealthDto? Health = null);

/// <summary>
/// Whether the address answers, as a worker of the pool saw it in the last minutes. <paramref name="Status"/>:
/// <c>up</c>, <c>down</c> (runs are refused) or <c>unknown</c> (not looked at yet, or no worker is looking).
/// <paramref name="SinceUtc"/>: since when it is so.
/// </summary>
public sealed record ServerHealthDto(string Status, DateTime? CheckedUtc = null, DateTime? SinceUtc = null, string? Error = null);

/// <summary>
/// <paramref name="SuggestedClassification"/>: from the server's annotations or from an AI model (both untrusted); null
/// when there is none. <paramref name="SuggestionSource"/>: <c>annotations</c> or <c>model: provider model</c>;
/// <paramref name="SuggestionReason"/>: the model's one sentence why (null for annotations).
/// </summary>
public sealed record ToolPolicyDto(string ToolName, string Classification, string Action, bool BlockInvalidArguments, Guid? ConfirmedByUserId, DateTime? ConfirmedUtc,
    string? SuggestedClassification = null, string? SuggestionReason = null, string? SuggestionSource = null);

public sealed record PutToolPolicyRequest(string Classification, string Action, bool BlockInvalidArguments);

public sealed record SecretBindingDto(string SecretName, string BoundHost, Guid BoundByUserId, DateTime BoundUtc, DateTime? InvalidatedUtc);

/// <summary>A tool catalog observed at discovery. <paramref name="ContentHash"/>: sha256 of the canonical raw definitions ordered by name.</summary>
public sealed record CatalogSnapshotSummaryDto(Guid Id, string ContentHash, int ToolCount, string ProtocolEra, string? ProtocolVersion, string? ServerName,
    string? ServerVersion, DateTime CapturedUtc);

/// <summary><paramref name="Kind"/>: breaking | behavioural-risk | non-breaking (EVALUATION-SPEC §11.4).</summary>
public sealed record CatalogChangeDto(string Kind, string Tool, string Description);

/// <summary>The snapshot's raw tool definitions and, when there was an earlier snapshot of the server, what changed from it.</summary>
public sealed record CatalogSnapshotDto(CatalogSnapshotSummaryDto Summary, IReadOnlyList<JsonObject> Tools, Guid? ChangedFromSnapshotId,
    IReadOnlyList<CatalogChangeDto> Changes);

/// <summary><paramref name="Status"/>: pending | running | completed | failed. A failed discovery says why in <paramref name="Error"/>.</summary>
public sealed record DiscoveryDto(Guid Id, string Server, string Environment, string Status, DateTime CreatedUtc, DateTime? CompletedUtc, string? Error,
    CatalogSnapshotSummaryDto? Snapshot, string? ServerVersion, bool LabelDrift, bool CatalogChanged, JsonObject? Findings);

/// <summary><paramref name="Source"/>: ci | discovered | manual. <paramref name="LabelDrift"/>: the label was seen before with another catalog.</summary>
public sealed record ServerVersionDto(string Label, string Source, Guid SnapshotId, string ContentHash, int ToolCount, DateTime FirstSeenUtc, bool LabelDrift);

/// <summary>
/// Project execution policies (DATABASE-DESIGN §9, SECURITY §8.3, OQ-13):
/// <paramref name="RawCapturePercent"/> — the share (0–100) of passed items of non-dataset runs whose raw protocol
/// messages are kept (failed and errored items and golden dataset runs always keep them; default 10);
/// <paramref name="TokenBudgetPerExecution"/> — model tokens (input + output) one execution may use: refused when the
/// estimate is over it, stopped when the actual use passes it; <paramref name="CostBudgetPerExecution"/> — the estimated
/// cost limit in <paramref name="Currency"/> (needs a price for every model the run uses). Null budgets: no limit.
/// </summary>
/// <param name="ServerInstructions">ignore | prepend | append: whether the AI model is told the MCP server's instructions (default prepend).</param>
public sealed record ProjectSettingsDto(int RawCapturePercent, long? TokenBudgetPerExecution, decimal? CostBudgetPerExecution, string Currency,
    string? ServerInstructions = null);

/// <summary>
/// A dashboard OAuth sign-in to an MCP server (ADR-022). <paramref name="Status"/>: preparing | awaiting-user |
/// code-received | exchanging | completed | failed. <paramref name="AuthorizationUrl"/> is where the browser goes once it
/// is awaiting the person; <paramref name="SecretName"/> receives the credential and is bound to the environment.
/// </summary>
public sealed record OAuthSignInDto(Guid Id, string Server, string Environment, string Status, string? AuthorizationUrl, string SecretName, string? Error,
    DateTime CreatedUtc, DateTime? CompletedUtc);
