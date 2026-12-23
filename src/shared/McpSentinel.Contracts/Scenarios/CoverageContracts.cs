namespace McpSentinel.Contracts.Scenarios;

/// <summary>
/// A scenario as coverage sees it: its current version and its latest approved one, and its acceptance criteria by how they
/// are checked — <paramref name="Automated"/> (verified by at least one confirmed expectation), <paramref name="Manual"/>
/// (checked by a person), <paramref name="UnconfirmedOnly"/> (verified only by expectations nobody confirmed yet).
/// </summary>
public sealed record CoverageScenarioDto(string Scenario, string Title, string Label, int CurrentVersion, int? ApprovedVersion, int Criteria, int Automated,
    int Manual, int UnconfirmedOnly);

/// <summary>One requirement reference (<c>metadata.requirements</c>) and the scenarios that name it.</summary>
public sealed record RequirementCoverageDto(string Requirement, IReadOnlyList<CoverageScenarioDto> Scenarios);

/// <summary>
/// A tool of the catalog by test type (positive, negative, boundary, error-handling, multi-step):
/// <paramref name="Covered"/> by any current version, <paramref name="Approved"/> by approved versions only.
/// <paramref name="UnexercisedProperties"/>: input properties no scenario gives a value.
/// </summary>
public sealed record ToolCoverageDto(string Tool, bool ReadOnly, IReadOnlyList<string> Covered, IReadOnlyList<string> Approved, IReadOnlyList<string> Missing,
    IReadOnlyList<string> Scenarios, IReadOnlyList<string> UnexercisedProperties);

/// <summary>
/// Requirements & Coverage for one server (USER-WORKFLOWS §3.1): requirement references → scenarios → criteria and how they
/// are checked; scenarios naming no requirement; tool coverage by test type against the latest discovered catalog
/// (<paramref name="CatalogHash"/> null and no tools when there is none). Active scenarios only.
/// </summary>
public sealed record CoverageDto(string Server, string? CatalogHash, DateTime? CatalogCapturedUtc, IReadOnlyList<RequirementCoverageDto> Requirements,
    IReadOnlyList<CoverageScenarioDto> Unlinked, IReadOnlyList<ToolCoverageDto> Tools, IReadOnlyList<string> UnknownTools);
