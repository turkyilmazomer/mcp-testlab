using McpSentinel.Domain.Datasets;

namespace McpSentinel.Application.Datasets;

public interface IDatasetStore
{
    void Add(GoldenDataset dataset);

    void Add(DatasetVersion version);

    /// <summary>Deletes the test set with its versions, baselines and the runs made from it (every result of theirs) when the unit of work is saved; the audit log stays.</summary>
    void RemoveDataset(GoldenDataset dataset);

    /// <summary>Runs of this test set that have not finished.</summary>
    Task<int> UnfinishedRunsOfDatasetAsync(Guid datasetId, CancellationToken ct);

    /// <summary>Runs made from this test set.</summary>
    Task<int> RunsOfDatasetAsync(Guid datasetId, CancellationToken ct);

    /// <summary>Tracked.</summary>
    Task<GoldenDataset?> FindDatasetAsync(Guid projectId, string key, CancellationToken ct);

    /// <summary>Ordered by key (not tracked).</summary>
    Task<IReadOnlyList<GoldenDataset>> ListDatasetsAsync(Guid projectId, CancellationToken ct);

    /// <summary>Every version with its entries, newest first (not tracked).</summary>
    Task<IReadOnlyList<DatasetVersion>> DatasetVersionsAsync(Guid datasetId, CancellationToken ct);

    /// <summary>Tracked, with entries.</summary>
    Task<DatasetVersion?> DatasetVersionAsync(Guid datasetId, int number, CancellationToken ct);
}
