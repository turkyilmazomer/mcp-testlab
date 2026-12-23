using McpSentinel.Application.Scenarios;
using McpSentinel.Domain.Scenarios;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : IScenarioStore
{
    public void Add(Scenario scenario) => db.Scenarios.Add(scenario);

    public void Add(ScenarioVersion version) => db.ScenarioVersions.Add(version);

    public void Add(ScenarioReview review) => db.ScenarioReviews.Add(review);

    public void Add(ScenarioApproval approval) => db.ScenarioApprovals.Add(approval);

    private readonly List<Guid> scenariosToPurge = [];

    public void RemoveScenario(Scenario scenario)
    {
        db.Entry(scenario).State = EntityState.Detached;
        scenariosToPurge.Add(scenario.Id);
    }

    public async Task<IReadOnlyList<string>> PublishedDatasetsWithAsync(Guid scenarioId, CancellationToken ct) =>
        await db.GoldenDatasets.Where(d => db.DatasetVersions.Any(v => v.DatasetId == d.Id && v.State != Domain.Datasets.DatasetVersionState.Draft
            && v.Entries.Any(e => e.ScenarioId == scenarioId))).OrderBy(d => d.Key).Select(d => d.Key).ToListAsync(ct);

    public Task<Scenario?> FindScenarioAsync(Guid projectId, string key, CancellationToken ct) =>
        db.Scenarios.SingleOrDefaultAsync(s => s.ProjectId == projectId && s.Key == key, ct);

    public async Task<IReadOnlyList<(Scenario Scenario, ScenarioVersion Current, string ServerKey)>> ListScenariosAsync(Guid projectId, ScenarioFilter filter,
        CancellationToken ct)
    {
        var query = from s in db.Scenarios.AsNoTracking()
                    join v in db.ScenarioVersions.AsNoTracking().Include(v => v.Tags) on s.CurrentVersionId equals v.Id
                    join server in db.McpServers.AsNoTracking() on s.ServerId equals server.Id
                    where s.ProjectId == projectId && server.DeletedUtc == null   // a deleted server's scenarios leave the list
                    select new { s, v, server.Key };
        if (filter.Server is { } serverKey) query = query.Where(r => r.Key == serverKey);
        if (filter.State is { } state && Enum.TryParse<ScenarioVersionState>(state.Replace("-", ""), ignoreCase: true, out var st)) query = query.Where(r => r.v.State == st);
        if (filter.Tag is { } tag) query = query.Where(r => r.v.Tags.Any(t => t.Tag == tag));
        if (filter.Tool is { } tool) query = query.Where(r => db.Set<ScenarioVersionToolRef>().Any(t => t.ScenarioVersionId == r.v.Id && t.ToolName == tool));
        return [.. (await query.OrderBy(r => r.s.Key).ToListAsync(ct)).Select(r => (r.s, r.v, r.Key))];
    }

    public Task<ScenarioVersion?> ScenarioVersionAsync(Guid scenarioId, int number, CancellationToken ct) =>
        db.ScenarioVersions.Include(v => v.Tags).Include(v => v.ToolRefs).SingleOrDefaultAsync(v => v.ScenarioId == scenarioId && v.VersionNumber == number, ct);

    public Task<ScenarioVersion?> ScenarioVersionByIdAsync(Guid versionId, CancellationToken ct) =>
        db.ScenarioVersions.Include(v => v.Tags).Include(v => v.ToolRefs).SingleOrDefaultAsync(v => v.Id == versionId, ct);

    public async Task<IReadOnlyList<ScenarioVersion>> ScenarioVersionsAsync(Guid scenarioId, CancellationToken ct) =>
        await db.ScenarioVersions.AsNoTracking().Where(v => v.ScenarioId == scenarioId).OrderByDescending(v => v.VersionNumber).ToListAsync(ct);

    public async Task<IReadOnlyList<ScenarioReview>> ReviewsAsync(Guid versionId, CancellationToken ct) =>
        await db.ScenarioReviews.AsNoTracking().Where(r => r.ScenarioVersionId == versionId).OrderBy(r => r.CreatedUtc).ToListAsync(ct);

    public Task<ScenarioApproval?> DecisionAsync(Guid versionId, CancellationToken ct) =>
        db.ScenarioApprovals.AsNoTracking().SingleOrDefaultAsync(a => a.ScenarioVersionId == versionId, ct);

    public async Task<IReadOnlyDictionary<Guid, string>> UserNamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var ids = userIds.Distinct().ToList();
        return await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
    }
}
