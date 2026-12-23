using McpSentinel.Contracts.Scenarios;

namespace McpSentinel.Contracts.Datasets;

/// <summary>A golden dataset of one server's approved scenarios. It starts with version 1, an empty draft.</summary>
public sealed record CreateDatasetRequest(string Key, string Name, string Server, string? Description);

/// <summary>Adds the scenario at an approved <paramref name="Version"/> to the draft, or moves its entry to that version.</summary>
public sealed record PutDatasetEntryRequest(int Version);

/// <summary>
/// Publishes the draft. <paramref name="ManifestHash"/> is the draft's manifest hash as the publisher reviewed it
/// (<c>sha256:…</c>): publishing binds to exactly those entries. <paramref name="Label"/> is optional and unique per dataset.
/// </summary>
public sealed record PublishDatasetVersionRequest(string ManifestHash, string? Label);

public sealed record RetireDatasetVersionRequest(string Reason);

public sealed record DatasetSummaryDto(string Key, string Name, string Server, int? PublishedVersion, string? PublishedLabel, int? DraftVersion);

public sealed record DatasetVersionSummaryDto(int Number, string State, string? Label, int Entries, string? ManifestHash, DateTime CreatedUtc, DateTime? PublishedUtc,
    DateTime? RetiredUtc);

public sealed record DatasetDto(string Key, string Name, string? Description, string Server, IReadOnlyList<DatasetVersionSummaryDto> Versions)
{
    /// <summary>Key of the quality gate policy every run of the dataset is gated by, if any.</summary>
    public string? Gate { get; init; }
}

/// <summary>
/// <paramref name="Issues"/>: deprecated (the scenario was deprecated: a draft containing it cannot be published) |
/// update-available (a newer version was approved: <paramref name="LatestApprovedVersion"/>).
/// </summary>
public sealed record DatasetEntryDto(string Scenario, int Version, string Title, string ContentHash, int? LatestApprovedVersion, IReadOnlyList<string> Issues);

/// <summary>
/// <paramref name="ManifestHash"/>: of a published or retired version, the recorded hash; of the draft, the hash of its
/// current entries — send it to publish. SHA-256 over the RFC 8785 JSON of the entries sorted by scenario key.
/// </summary>
public sealed record DatasetVersionDto(string Dataset, int Number, string State, string? Label, int? BasedOn, string ManifestHash, UserRefDto CreatedBy,
    DateTime CreatedUtc, UserRefDto? PublishedBy, DateTime? PublishedUtc, UserRefDto? RetiredBy, DateTime? RetiredUtc, string? RetirementReason,
    IReadOnlyList<DatasetEntryDto> Entries);

public sealed record DatasetEntryRefDto(string Scenario, int Version, string ContentHash);

public sealed record DatasetEntryChangeDto(string Scenario, int FromVersion, int ToVersion, string FromContentHash, string ToContentHash);

/// <summary>Between two versions of a dataset: scenarios added, removed, and moved to another version (DOMAIN-MODEL §6).</summary>
public sealed record DatasetDiffDto(int From, int To, IReadOnlyList<DatasetEntryRefDto> Added, IReadOnlyList<DatasetEntryRefDto> Removed,
    IReadOnlyList<DatasetEntryChangeDto> Updated, int Unchanged);

/// <summary>A scenario file of a dataset export; <paramref name="Path"/> is relative to the manifest (<c>scenarios/&lt;key&gt;.v&lt;n&gt;.yaml</c>).</summary>
public sealed record DatasetFileDto(string Path, ScenarioFileDto File);

/// <summary>
/// A published dataset version as files for <c>sentinel sync pull --dataset</c>: the read-only <c>DatasetManifest</c> and the
/// exact scenario versions it lists. The CLI recomputes the manifest hash and every content hash after writing them.
/// </summary>
public sealed record DatasetExportDto(string Dataset, int Version, string? Label, string ManifestHash, string Manifest, IReadOnlyList<DatasetFileDto> Files);
