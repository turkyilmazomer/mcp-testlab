using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Registry;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Domain.Common;
using McpSentinel.Domain.Scenarios;

namespace McpSentinel.Application.Scenarios;

/// <summary>
/// Test suites (DOMAIN-MODEL §4): mutable selections of one server's scenarios, floating or pinned. Shown with the
/// versions they resolve to now; an execution freezes its own resolution into its manifest.
/// </summary>
public sealed class SuiteService(ISuiteStore store, IScenarioStore scenarios, IRegistryStore registry, ProjectService projects, IUnitOfWork unitOfWork,
    TimeProvider clock, Audit.AuditLog audit)
{
    public async Task<IReadOnlyList<SuiteSummaryDto>> ListAsync(ProjectRef project, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var suites = await store.ListSuitesAsync(p.Id, ct);
        var servers = await ServerKeysAsync(suites.Select(s => s.ServerId), ct);
        return [.. suites.Select(s => new SuiteSummaryDto(s.Key, s.Name, servers[s.ServerId], s.Entries.Count, s.UpdatedUtc))];
    }

    public async Task<SuiteDto> GetAsync(ProjectRef project, string key, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        return await ToDtoAsync(await RequireAsync(p.Id, key, ct), ct);
    }

    public async Task<SuiteDto> CreateAsync(ProjectRef project, CreateSuiteRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var server = await registry.FindServerAsync(p.Id, request.Server, ct)
                     ?? throw new RequestValidationException("server-not-found", $"'{request.Server}' is not a server of this project.");
        if (server.Status != ConfigurationStatus.Active) throw new ConflictException("server-archived", $"Server '{server.Key}' is archived.");
        var suite = TestSuite.Create(p.Id, request.Key, request.Name, request.Description, server.Id, Now());
        store.Add(suite);
        await audit.RecordAsync("suite.created", "suite", suite.Key, p.Id, new { server = server.Key, suite.Name }, ct: ct);
        await SaveAsync(ct, $"A suite '{suite.Key}' already exists in this project.");
        return await ToDtoAsync(suite, ct);
    }

    public async Task<SuiteDto> UpdateAsync(ProjectRef project, string key, UpdateSuiteRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var suite = await RequireAsync(p.Id, key, ct);
        suite.Rename(request.Name, request.Description, Now());
        await audit.RecordAsync("suite.updated", "suite", suite.Key, p.Id, new { suite.Name }, ct: ct);
        await SaveAsync(ct);
        return await ToDtoAsync(suite, ct);
    }

    public async Task<SuiteDto> PutEntryAsync(ProjectRef project, string key, string scenarioKey, PutSuiteEntryRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var suite = await RequireAsync(p.Id, key, ct);
        var scenario = await scenarios.FindScenarioAsync(p.Id, scenarioKey, ct) ?? throw new NotFoundException("scenario-not-found", $"No scenario '{scenarioKey}'.");
        var pinned = request.PinnedVersion is { } n
            ? await scenarios.ScenarioVersionAsync(scenario.Id, n, ct) ?? throw new NotFoundException("version-not-found", $"Scenario '{scenarioKey}' has no version {n}.")
            : null;
        suite.Put(scenario, pinned, Now());
        await audit.RecordAsync("suite.entry-put", "suite", suite.Key, p.Id, new { scenario = scenario.Key, pinnedVersion = request.PinnedVersion }, ct: ct);
        await SaveAsync(ct);
        return await ToDtoAsync(suite, ct);
    }

    public async Task<SuiteDto> RemoveEntryAsync(ProjectRef project, string key, string scenarioKey, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var suite = await RequireAsync(p.Id, key, ct);
        var scenario = await scenarios.FindScenarioAsync(p.Id, scenarioKey, ct) ?? throw new NotFoundException("scenario-not-found", $"No scenario '{scenarioKey}'.");
        suite.Remove(scenario.Id, Now());
        await audit.RecordAsync("suite.entry-removed", "suite", suite.Key, p.Id, new { scenario = scenario.Key }, ct: ct);
        await SaveAsync(ct);
        return await ToDtoAsync(suite, ct);
    }

    /// <summary>Suites are working sets: deleting one changes no evidence (executions keep their own manifests).</summary>
    public async Task DeleteAsync(ProjectRef project, string key, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var suite = await RequireAsync(p.Id, key, ct);
        var count = suite.Entries.Count;
        foreach (var scenarioId in suite.Entries.Select(e => e.ScenarioId).ToList()) suite.Remove(scenarioId, Now());   // foreign keys never cascade
        store.Remove(suite);
        await audit.RecordAsync("suite.deleted", "suite", suite.Key, p.Id, new { entries = count }, ct: ct);
        await SaveAsync(ct);
    }

    private async Task<SuiteDto> ToDtoAsync(TestSuite suite, CancellationToken ct)
    {
        var members = (await scenarios.ScenariosByIdAsync([.. suite.Entries.Select(e => e.ScenarioId)], ct)).ToDictionary(s => s.Id);
        var versionIds = suite.Entries.Select(e => e.PinnedVersionId).OfType<Guid>().Concat(members.Values.Select(s => s.CurrentVersionId).OfType<Guid>()).ToList();
        var versions = (await scenarios.ScenarioVersionsByIdAsync(versionIds, ct)).ToDictionary(v => v.Id);
        var entries = suite.Entries.Select(e =>
            {
                var scenario = members[e.ScenarioId];
                var current = versions[scenario.CurrentVersionId!.Value];
                var resolved = e.PinnedVersionId is { } pin ? versions[pin] : current;
                return new SuiteEntryDto(scenario.Key, resolved.Title, e.PinnedVersionId is null ? null : resolved.VersionNumber, resolved.VersionNumber,
                    ApiEnum.Format(resolved.State), "sha256:" + Convert.ToHexStringLower(resolved.ContentHash), ScenarioService.Label(scenario, current));
            })
            .OrderBy(e => e.Scenario, StringComparer.Ordinal).ToList();
        var server = await registry.GetServerAsync(suite.ServerId, ct);
        return new SuiteDto(suite.Key, suite.Name, suite.Description, server?.Key ?? "", entries.Count > 0 && entries.All(e => e.ResolvedState == "approved"),
            suite.UpdatedUtc, entries);
    }

    private async Task<Dictionary<Guid, string>> ServerKeysAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var keys = new Dictionary<Guid, string>();
        foreach (var id in ids.Distinct()) keys[id] = (await registry.GetServerAsync(id, ct))?.Key ?? "";
        return keys;
    }

    private async Task<TestSuite> RequireAsync(Guid projectId, string key, CancellationToken ct) =>
        await store.FindSuiteAsync(projectId, key, ct) ?? throw new NotFoundException("suite-not-found", $"No suite '{key}'.");

    private DateTime Now() => clock.GetUtcNow().UtcDateTime;

    private async Task SaveAsync(CancellationToken ct, string? duplicate = null)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException) when (duplicate is not null)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException("suite-exists", duplicate);
        }
        catch (ConcurrencyConflictException)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException("changed-concurrently", "The suite changed at the same time by another request; reload it.");
        }
    }
}
