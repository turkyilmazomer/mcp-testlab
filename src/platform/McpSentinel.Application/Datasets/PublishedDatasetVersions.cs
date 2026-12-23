using System.Globalization;
using McpSentinel.Application.Common;
using McpSentinel.Domain.Datasets;

namespace McpSentinel.Application.Datasets;

/// <summary>
/// Which dataset version a run or a pull uses (DOMAIN-MODEL §6): the latest published by default, else by number or
/// label. Drafts are not used (not yet final) and retired versions are not used by new work.
/// </summary>
public static class PublishedDatasetVersions
{
    public static async Task<(GoldenDataset Dataset, DatasetVersion Version)> ResolveAsync(IDatasetStore store, Guid projectId, string key, string? wanted,
        CancellationToken ct)
    {
        var dataset = await store.FindDatasetAsync(projectId, key, ct) ?? throw new NotFoundException("dataset-not-found", $"No dataset '{key}'.");
        var all = await store.DatasetVersionsAsync(dataset.Id, ct);   // newest first
        var version = wanted is null
            ? all.FirstOrDefault(v => v.State == DatasetVersionState.Published)
              ?? throw new ConflictException("no-published-version", $"Dataset '{dataset.Key}' has no published version.")
            : (int.TryParse(wanted, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                  ? all.FirstOrDefault(v => v.VersionNumber == number)
                  : all.FirstOrDefault(v => v.Label == wanted))
              ?? throw new NotFoundException("dataset-version-not-found", $"Dataset '{dataset.Key}' has no version '{wanted}'.");
        if (version.State == DatasetVersionState.Draft)
            throw new ConflictException("dataset-version-not-published", $"Version {version.VersionNumber} of '{dataset.Key}' is a draft: publish it first.");
        if (version.State == DatasetVersionState.Retired)
            throw new ConflictException("dataset-version-retired", $"Version {version.VersionNumber} of '{dataset.Key}' is retired.");
        return (dataset, version);
    }
}
