using McpSentinel.Application.Scenarios;
using McpSentinel.Domain.Scenarios;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : IGenerationStore
{
    public void Add(GenerationRequest request) => db.GenerationRequests.Add(request);

    public Task<GenerationRequest?> GetGenerationAsync(Guid projectId, Guid id, CancellationToken ct) =>
        db.GenerationRequests.AsNoTracking().SingleOrDefaultAsync(g => g.ProjectId == projectId && g.Id == id, ct);

    public Task<GenerationRequest?> GenerationOfJobAsync(Guid jobId, CancellationToken ct) => db.GenerationRequests.SingleOrDefaultAsync(g => g.JobId == jobId, ct);

    public async Task<IReadOnlyList<GenerationRequest>> GenerationsByIdAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        ids.Count == 0 ? [] : await db.GenerationRequests.AsNoTracking().Where(g => ids.Contains(g.Id)).ToListAsync(ct);

    public async Task<IReadOnlyList<GenerationRequest>> ListGenerationsAsync(Guid projectId, int limit, CancellationToken ct) =>
        await db.GenerationRequests.AsNoTracking().Where(g => g.ProjectId == projectId).OrderByDescending(g => g.CreatedUtc).Take(limit).ToListAsync(ct);

    public async Task<IReadOnlyList<(string Key, int Version, string State, string Category)>> GeneratedScenariosAsync(Guid generationRequestId, CancellationToken ct)
    {
        // The first version of each scenario the request created (its draft v1), with the scenario's current version now.
        var rows = await (from v in db.ScenarioVersions.AsNoTracking()
                          where v.GenerationRequestId == generationRequestId && v.BasedOnVersionId == null
                          join s in db.Scenarios.AsNoTracking() on v.ScenarioId equals s.Id
                          join c in db.ScenarioVersions.AsNoTracking() on s.CurrentVersionId equals c.Id
                          orderby s.Key
                          select new { s.Key, c.VersionNumber, c.State, v.Category }).ToListAsync(ct);
        return [.. rows.Select(r => (r.Key, r.VersionNumber, Application.Common.ApiEnum.Format(r.State), r.Category))];
    }
}
