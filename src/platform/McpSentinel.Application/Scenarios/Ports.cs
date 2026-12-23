using McpSentinel.Domain.Scenarios;

namespace McpSentinel.Application.Scenarios;

/// <summary>Filters of the scenario list; every one is optional and they combine (AND) on the current version.</summary>
public sealed record ScenarioFilter(string? State, string? Tag, string? Tool, string? Server);

public interface IScenarioStore
{
    void Add(Scenario scenario);

    void Add(ScenarioVersion version);

    void Add(ScenarioReview review);

    void Add(ScenarioApproval approval);

    /// <summary>Deletes the scenario with every version, review and approval, and takes it out of suites and draft datasets, when the unit of work is saved.</summary>
    void RemoveScenario(Scenario scenario);

    /// <summary>Keys of the datasets with a published or retired version that holds this scenario.</summary>
    Task<IReadOnlyList<string>> PublishedDatasetsWithAsync(Guid scenarioId, CancellationToken ct);

    /// <summary>Tracked.</summary>
    Task<Scenario?> FindScenarioAsync(Guid projectId, string key, CancellationToken ct);

    /// <summary>Scenarios with their current version, ordered by key (not tracked).</summary>
    Task<IReadOnlyList<(Scenario Scenario, ScenarioVersion Current, string ServerKey)>> ListScenariosAsync(Guid projectId, ScenarioFilter filter, CancellationToken ct);

    /// <summary>Tracked, with tags and tool references.</summary>
    Task<ScenarioVersion?> ScenarioVersionAsync(Guid scenarioId, int number, CancellationToken ct);

    /// <summary>Tracked, with tags and tool references.</summary>
    Task<ScenarioVersion?> ScenarioVersionByIdAsync(Guid versionId, CancellationToken ct);

    /// <summary>Every version of a scenario, newest first (not tracked).</summary>
    Task<IReadOnlyList<ScenarioVersion>> ScenarioVersionsAsync(Guid scenarioId, CancellationToken ct);

    Task<IReadOnlyList<ScenarioReview>> ReviewsAsync(Guid versionId, CancellationToken ct);

    Task<ScenarioApproval?> DecisionAsync(Guid versionId, CancellationToken ct);

    Task<IReadOnlyDictionary<Guid, string>> UserNamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct);

    /// <summary>Not tracked.</summary>
    Task<IReadOnlyList<Scenario>> ScenariosByIdAsync(IReadOnlyCollection<Guid> scenarioIds, CancellationToken ct);

    /// <summary>Not tracked; without projections.</summary>
    Task<IReadOnlyList<ScenarioVersion>> ScenarioVersionsByIdAsync(IReadOnlyCollection<Guid> versionIds, CancellationToken ct);

    /// <summary>The approval records (decision Approved) of these versions.</summary>
    Task<IReadOnlyList<ScenarioApproval>> ApprovalsAsync(IReadOnlyCollection<Guid> versionIds, CancellationToken ct);
}

public interface ISuiteStore
{
    void Add(TestSuite suite);

    void Remove(TestSuite suite);

    /// <summary>Tracked, with entries.</summary>
    Task<TestSuite?> FindSuiteAsync(Guid projectId, string key, CancellationToken ct);

    /// <summary>With entries, ordered by key (not tracked).</summary>
    Task<IReadOnlyList<TestSuite>> ListSuitesAsync(Guid projectId, CancellationToken ct);
}

public interface IGenerationStore
{
    void Add(GenerationRequest request);

    /// <summary>Not tracked.</summary>
    Task<GenerationRequest?> GetGenerationAsync(Guid projectId, Guid id, CancellationToken ct);

    /// <summary>Tracked.</summary>
    Task<GenerationRequest?> GenerationOfJobAsync(Guid jobId, CancellationToken ct);

    /// <summary>Not tracked.</summary>
    Task<IReadOnlyList<GenerationRequest>> GenerationsByIdAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct);

    /// <summary>Newest first (not tracked).</summary>
    Task<IReadOnlyList<GenerationRequest>> ListGenerationsAsync(Guid projectId, int limit, CancellationToken ct);

    /// <summary>The scenarios (and their current versions) a generation request produced, by key (not tracked).</summary>
    Task<IReadOnlyList<(string Key, int Version, string State, string Category)>> GeneratedScenariosAsync(Guid generationRequestId, CancellationToken ct);
}
