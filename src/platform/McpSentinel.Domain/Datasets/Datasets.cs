using McpSentinel.Domain.Common;
using McpSentinel.Domain.Scenarios;

namespace McpSentinel.Domain.Datasets;

/// <summary>DOMAIN-MODEL §6. Only a Draft changes; Published is frozen forever; Retired only stops new executions.</summary>
public enum DatasetVersionState { Draft, Published, Retired }

/// <summary>A curated regression baseline of one server's approved scenarios (DOMAIN-MODEL §6).</summary>
public sealed class GoldenDataset : VersionedAggregate
{
    private GoldenDataset() { }

    public Guid ProjectId { get; private set; }
    public string Key { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string? Description { get; private set; }
    public Guid ServerId { get; private set; }
    public int LatestVersionNumber { get; private set; }
    public DateTime CreatedUtc { get; private set; }

    /// <summary>The quality gate policy every run of the dataset is gated by (EVALUATION-SPEC §13: overridable per dataset).</summary>
    public Guid? GatePolicyId { get; private set; }

    public void SetGatePolicy(Guid? policyId) => GatePolicyId = policyId;

    public static GoldenDataset Create(Guid projectId, string key, string name, string? description, Guid serverId, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, Key = Guard.Key(key, "Dataset key"), Name = Guard.Text(name, "Dataset name", 200),
        Description = string.IsNullOrWhiteSpace(description) ? null : Guard.Text(description, "Description", 2000), ServerId = serverId,
        CreatedUtc = Guard.Utc(nowUtc),
    };

    /// <summary>
    /// The next version, a Draft, starting from <paramref name="from"/>'s entries (the latest published version) or
    /// empty. At most one Draft per dataset (a filtered unique index enforces it under concurrent requests).
    /// </summary>
    public DatasetVersion NewVersion(DatasetVersion? from, Guid userId, DateTime nowUtc)
    {
        if (from is not null && from.DatasetId != Id) throw new DomainException("version-mismatch", "The version belongs to another dataset.");
        var version = DatasetVersion.Draft(Id, ++LatestVersionNumber, from, userId, nowUtc);
        return version;
    }
}

public sealed class DatasetVersion : VersionedAggregate
{
    private DatasetVersion() { }

    public Guid DatasetId { get; private set; }
    public int VersionNumber { get; private set; }
    public DatasetVersionState State { get; private set; }
    public string? Label { get; private set; }
    public Guid? BasedOnVersionId { get; private set; }

    /// <summary>Set when published: SHA-256 over the sorted (scenario key, content hash) pairs.</summary>
    public byte[]? ManifestHash { get; private set; }

    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedUtc { get; private set; }

    /// <summary>Every change of the draft's entries touches the version row, so publishing and editing at once conflict (rowversion).</summary>
    public DateTime UpdatedUtc { get; private set; }

    public Guid? PublishedByUserId { get; private set; }
    public DateTime? PublishedUtc { get; private set; }
    public Guid? RetiredByUserId { get; private set; }
    public DateTime? RetiredUtc { get; private set; }
    public string? RetirementReason { get; private set; }

    private readonly List<DatasetVersionEntry> _entries = [];

    public IReadOnlyList<DatasetVersionEntry> Entries => _entries;

    internal static DatasetVersion Draft(Guid datasetId, int number, DatasetVersion? from, Guid userId, DateTime nowUtc)
    {
        var version = new DatasetVersion
        {
            Id = Guid.NewGuid(), DatasetId = datasetId, VersionNumber = number, State = DatasetVersionState.Draft, BasedOnVersionId = from?.Id,
            CreatedByUserId = userId, CreatedUtc = Guard.Utc(nowUtc), UpdatedUtc = Guard.Utc(nowUtc),
        };
        if (from is not null) version._entries.AddRange(from._entries.Select(e => new DatasetVersionEntry(version.Id, e.ScenarioId, e.ScenarioVersionId, e.ContentHash)));
        return version;
    }

    /// <summary>
    /// Adds the scenario at <paramref name="version"/>, or moves its entry to that version (one version per scenario).
    /// Only an approved version of an active scenario of the dataset's server is added (DOMAIN-MODEL §6).
    /// </summary>
    public void Put(GoldenDataset dataset, Scenario scenario, ScenarioVersion version, DateTime nowUtc)
    {
        RequireDraft();
        if (dataset.Id != DatasetId) throw new DomainException("version-mismatch", "The version belongs to another dataset.");
        if (scenario.ProjectId != dataset.ProjectId || scenario.ServerId != dataset.ServerId)
            throw new DomainException("server-mismatch", $"Scenario '{scenario.Key}' does not target this dataset's server.");
        if (version.ScenarioId != scenario.Id) throw new DomainException("version-mismatch", "The version is not a version of this scenario.");
        scenario.RequireActive();
        if (version.State != ScenarioVersionState.Approved)
            throw new DomainException("not-approved", $"Only approved scenario versions join a golden dataset ('{scenario.Key}' v{version.VersionNumber} is {version.State}).");
        if (_entries.FirstOrDefault(e => e.ScenarioId == scenario.Id) is { } existing) existing.MoveTo(version);
        else _entries.Add(new DatasetVersionEntry(Id, scenario.Id, version.Id, version.ContentHash));
        UpdatedUtc = Guard.Utc(nowUtc);
    }

    public void Remove(Guid scenarioId, DateTime nowUtc)
    {
        RequireDraft();
        if (_entries.RemoveAll(e => e.ScenarioId == scenarioId) == 0) throw new DomainException("not-in-dataset", "The scenario is not in this dataset version.");
        UpdatedUtc = Guard.Utc(nowUtc);
    }

    /// <summary>
    /// Freezes the draft (DOMAIN-MODEL §6). <paramref name="manifestHash"/> is computed from the entries by the caller,
    /// which has re-verified every entry's approval; <paramref name="reviewedManifestHash"/> is the hash the publisher
    /// saw, so a publication is bound to the exact entries that were reviewed.
    /// </summary>
    public void Publish(byte[] manifestHash, byte[] reviewedManifestHash, string? label, Guid userId, DateTime nowUtc)
    {
        RequireDraft();
        if (_entries.Count == 0) throw new DomainException("empty-dataset", "An empty dataset version cannot be published.");
        if (manifestHash.Length != 32) throw new DomainException("invalid-hash", "Manifest hashes are SHA-256.");
        if (!manifestHash.AsSpan().SequenceEqual(reviewedManifestHash))
            throw new DomainException("manifest-changed", "The entries changed since you reviewed them: reload the draft and review its manifest again.");
        Label = string.IsNullOrWhiteSpace(label) ? null : Guard.Text(label, "Label", 100);
        ManifestHash = manifestHash;
        State = DatasetVersionState.Published;
        PublishedByUserId = userId;
        PublishedUtc = Guard.Utc(nowUtc);
        UpdatedUtc = PublishedUtc.Value;
    }

    /// <summary>A retired version stays readable (history, baselines) but is not used by new executions.</summary>
    public void Retire(string reason, Guid userId, DateTime nowUtc)
    {
        if (State != DatasetVersionState.Published)
            throw new DomainException("invalid-state", $"Only a published version can be retired (version {VersionNumber} is {State}).");
        RetirementReason = Guard.Text(reason, "Retirement reason", 1000);
        State = DatasetVersionState.Retired;
        RetiredByUserId = userId;
        RetiredUtc = Guard.Utc(nowUtc);
        UpdatedUtc = RetiredUtc.Value;
    }

    private void RequireDraft()
    {
        if (State != DatasetVersionState.Draft)
            throw new DomainException("invalid-state", $"Only a draft dataset version changes: start a new version (version {VersionNumber} is {State}).");
    }
}

/// <summary>One scenario version in a dataset version; its content hash is copied so the manifest never depends on a join.</summary>
public sealed class DatasetVersionEntry
{
    private DatasetVersionEntry() { }

    internal DatasetVersionEntry(Guid datasetVersionId, Guid scenarioId, Guid scenarioVersionId, byte[] contentHash)
    {
        DatasetVersionId = datasetVersionId;
        ScenarioId = scenarioId;
        ScenarioVersionId = scenarioVersionId;
        ContentHash = contentHash;
    }

    public Guid DatasetVersionId { get; private set; }
    public Guid ScenarioId { get; private set; }
    public Guid ScenarioVersionId { get; private set; }
    public byte[] ContentHash { get; private set; } = [];

    internal void MoveTo(ScenarioVersion version)
    {
        ScenarioVersionId = version.Id;
        ContentHash = version.ContentHash;
    }
}
