namespace McpSentinel.Contracts.Scenarios;

/// <summary>
/// Central scenario generation (USER-WORKFLOWS §2 step 4, EVALUATION-SPEC §10) from the latest catalog snapshot of
/// <paramref name="Server"/>/<paramref name="Environment"/> (run a discovery first). <paramref name="Types"/>: tool-selection,
/// negative, multi-step, error-handling, boundary (default: tool-selection, negative, boundary, error-handling).
/// <paramref name="Count"/>: at most this many model-written drafts (default 5, 1–20). <paramref name="Model"/>: a model
/// configuration key of the project; null or <paramref name="DeterministicOnly"/>: only drafts computed from the schemas.
/// <paramref name="Requirements"/>: business requirement text, given to the model as data. Every draft is unconfirmed.
/// <paramref name="Language"/>: "tr" or "en" — the language the drafts' titles, user requests and criteria are written
/// in; null keeps the earlier rule (the language of the requirements, otherwise English).
/// <paramref name="AssistantOnly"/>: only the tests the model writes; no tool tests computed from the input schemas.
/// </summary>
public sealed record CreateGenerationRequest(string Server, string Environment, IReadOnlyList<string>? Tools, IReadOnlyList<string>? Types, int? Count,
    string? Model, string? Requirements, bool DeterministicOnly, string? Language = null, bool AssistantOnly = false);

/// <summary>
/// Asks the model configuration <paramref name="Model"/> of the project to suggest, for every tool of the environment's
/// latest catalog, what it does (read-only, mutating, destructive) and why. <paramref name="Language"/>: "tr" or "en" for
/// the reasons. The result is a generation request (template <c>tool-classification@1</c>): poll it like any other.
/// Suggestions fill the tool policies' suggestion fields; classification, action and confirmation stay a person's.
/// </summary>
public sealed record CreateToolClassificationRequest(string Model, string? Language);

public sealed record GenerationParametersDto(IReadOnlyList<string>? Tools, IReadOnlyList<string> Types, int Count, bool DeterministicOnly, bool AssistantOnly = false);

/// <summary>
/// <paramref name="Generator"/>: the model's provider and resolved identity (absent for deterministic-only).
/// <paramref name="Discarded"/>: why drafts were not kept (by the generator, or by the platform's own checks).
/// </summary>
public sealed record GenerationResultDto(int DraftsCreated, int DraftsDiscarded, string? Generator, int ModelCalls, int RepairRounds, IReadOnlyList<string> Notes,
    IReadOnlyList<string> Discarded);

/// <summary>
/// A scenario this request created, with its current version now (it may have been edited, reviewed or approved since).
/// <paramref name="Category"/>: as generated: <c>agentic</c> (written by the model; runs against a model) or <c>functional</c>
/// (computed from a tool's input schema; calls the tool directly, no model).
/// </summary>
public sealed record GeneratedScenarioDto(string Scenario, int CurrentVersion, string State, string Category);

/// <summary>
/// A generation request and its provenance (DOMAIN-MODEL §5 invariant 5). <paramref name="Status"/>: pending | running |
/// completed | failed. <paramref name="Model"/>: the model configuration version used (<c>key.vN</c>). Hashes are
/// <c>sha256:…</c>: the catalog snapshot, the requirement text, and the scenarios given for de-duplication.
/// </summary>
public sealed record GenerationRequestDto(Guid Id, string Server, string Environment, string Status, UserRefDto RequestedBy, DateTime CreatedUtc,
    DateTime? CompletedUtc, string? Error, string Template, string? Model, GenerationParametersDto Parameters, Guid SnapshotId, string CatalogHash,
    string? RequirementsHash, string? ExistingHash, string? Requirements, GenerationResultDto? Result, IReadOnlyList<GeneratedScenarioDto> Scenarios);
