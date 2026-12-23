using McpSentinel.Contracts.Workspace;

namespace McpSentinel.Contracts.Scenarios;

/// <summary>
/// An active scenario that exercises a changed tool: its current version, and whether its latest approved version
/// (<paramref name="ApprovedVersion"/>) uses the tool too; <paramref name="Datasets"/> the golden datasets whose latest
/// published version contains it.
/// </summary>
public sealed record ImpactedScenarioDto(string Scenario, string Title, int CurrentVersion, int? ApprovedVersion, bool ApprovedUsesTool,
    IReadOnlyList<string> Datasets);

/// <summary>A tool catalog change (EVALUATION-SPEC §11.4: breaking | behavioural-risk | non-breaking) and the scenarios it affects.</summary>
public sealed record ToolImpactDto(string Kind, string Tool, string Description, IReadOnlyList<ImpactedScenarioDto> Scenarios);

/// <summary>
/// Catalog diff and impact analysis (USER-WORKFLOWS §7 step 2) between two discovered snapshots of a server — by default
/// the latest and the one before it. <paramref name="From"/> is null when the server was discovered only once.
/// </summary>
public sealed record CatalogImpactDto(string Server, CatalogSnapshotSummaryDto? From, CatalogSnapshotSummaryDto? To, IReadOnlyList<ToolImpactDto> Changes,
    int AffectedScenarios, int AffectedDatasets);
