using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Scenarios;

/// <summary>
/// A mutable, named selection of one server's scenarios for day-to-day work (DOMAIN-MODEL §4). An entry floats (it
/// resolves to the scenario's current version when an execution is created) or is pinned to a version; drafts are
/// allowed. The resolved versions are frozen into the execution's manifest, not here.
/// </summary>
public sealed class TestSuite : VersionedAggregate
{
    private TestSuite() { }

    public Guid ProjectId { get; private set; }
    public string Key { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string? Description { get; private set; }

    /// <summary>An execution runs against one server (environment), so a suite selects scenarios of one server.</summary>
    public Guid ServerId { get; private set; }

    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }

    private readonly List<TestSuiteEntry> _entries = [];

    public IReadOnlyList<TestSuiteEntry> Entries => _entries;

    public static TestSuite Create(Guid projectId, string key, string name, string? description, Guid serverId, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, Key = Guard.Key(key, "Suite key"), Name = Guard.Text(name, "Suite name", 200),
        Description = Optional(description), ServerId = serverId, CreatedUtc = Guard.Utc(nowUtc), UpdatedUtc = Guard.Utc(nowUtc),
    };

    public void Rename(string name, string? description, DateTime nowUtc)
    {
        Name = Guard.Text(name, "Suite name", 200);
        Description = Optional(description);
        UpdatedUtc = Guard.Utc(nowUtc);
    }

    /// <summary>Adds the scenario, or changes its pin. <paramref name="pinned"/> must be a version of that scenario.</summary>
    public void Put(Scenario scenario, ScenarioVersion? pinned, DateTime nowUtc)
    {
        if (scenario.ProjectId != ProjectId || scenario.ServerId != ServerId)
            throw new DomainException("server-mismatch", $"Scenario '{scenario.Key}' does not target this suite's server.");
        if (pinned is not null && pinned.ScenarioId != scenario.Id) throw new DomainException("version-mismatch", "The pinned version is not a version of this scenario.");
        if (_entries.FirstOrDefault(e => e.ScenarioId == scenario.Id) is { } existing) existing.Pin(pinned?.Id);
        else _entries.Add(new TestSuiteEntry(Id, scenario.Id, pinned?.Id));
        UpdatedUtc = Guard.Utc(nowUtc);
    }

    public void Remove(Guid scenarioId, DateTime nowUtc)
    {
        if (_entries.RemoveAll(e => e.ScenarioId == scenarioId) == 0) throw new DomainException("not-in-suite", "The scenario is not in this suite.");
        UpdatedUtc = Guard.Utc(nowUtc);
    }

    private static string? Optional(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : Guard.Text(description, "Description", 2000);
}

public sealed class TestSuiteEntry
{
    private TestSuiteEntry() { }

    internal TestSuiteEntry(Guid suiteId, Guid scenarioId, Guid? pinnedVersionId)
    {
        SuiteId = suiteId;
        ScenarioId = scenarioId;
        PinnedVersionId = pinnedVersionId;
    }

    public Guid SuiteId { get; private set; }
    public Guid ScenarioId { get; private set; }

    /// <summary>Null: floating (the scenario's current version).</summary>
    public Guid? PinnedVersionId { get; private set; }

    internal void Pin(Guid? versionId) => PinnedVersionId = versionId;
}
