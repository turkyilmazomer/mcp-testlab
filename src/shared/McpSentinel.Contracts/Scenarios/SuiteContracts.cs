namespace McpSentinel.Contracts.Scenarios;

/// <summary>A test suite selects scenarios of one server (<paramref name="Server"/>: its key), the unit an execution runs against.</summary>
public sealed record CreateSuiteRequest(string Key, string Name, string Server, string? Description);

public sealed record UpdateSuiteRequest(string Name, string? Description);

/// <summary>Adds a scenario to the suite or changes its pin. <paramref name="PinnedVersion"/>: null floats (the current version at run time).</summary>
public sealed record PutSuiteEntryRequest(int? PinnedVersion);

public sealed record SuiteSummaryDto(string Key, string Name, string Server, int Entries, DateTime UpdatedUtc);

/// <summary>
/// An entry and the version it resolves to now: the pinned version, or the scenario's current version (which may be a
/// draft). <paramref name="Label"/> is the scenario's status label (DOMAIN-MODEL §5).
/// </summary>
public sealed record SuiteEntryDto(string Scenario, string Title, int? PinnedVersion, int ResolvedVersion, string ResolvedState, string ResolvedContentHash,
    string Label);

/// <summary>
/// <paramref name="AllApproved"/>: every entry resolves to an approved version now — a precondition (with a central run)
/// for its executions to count as release evidence (DOMAIN-MODEL §4).
/// </summary>
public sealed record SuiteDto(string Key, string Name, string? Description, string Server, bool AllApproved, DateTime UpdatedUtc, IReadOnlyList<SuiteEntryDto> Entries);
