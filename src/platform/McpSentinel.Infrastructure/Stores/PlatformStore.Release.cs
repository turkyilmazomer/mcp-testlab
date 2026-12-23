using McpSentinel.Application.Executions;
using McpSentinel.Domain.Execution;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : IReleaseStore
{
    public void Add(ReleaseAssessment assessment) => db.ReleaseAssessments.Add(assessment);

    public async Task<IReadOnlyList<ReleaseAssessment>> AssessmentsAsync(Guid projectId, Guid serverId, string? versionLabel, CancellationToken ct) =>
        await db.ReleaseAssessments.AsNoTracking()
            .Where(a => a.ProjectId == projectId && a.ServerId == serverId && (versionLabel == null || a.VersionLabel == versionLabel))
            .OrderByDescending(a => a.DecidedUtc).Take(200).ToListAsync(ct);

    // The version label lives in the CI context JSON: JSON_VALUE reads it in SQL Server (parameters only, no string building).
    public async Task<IReadOnlyList<Execution>> ExecutionsOfVersionAsync(Guid projectId, IReadOnlyCollection<Guid> serverEnvironmentIds, string versionLabel,
        CancellationToken ct)
    {
        if (serverEnvironmentIds.Count == 0) return [];
        var rows = await db.Executions.FromSqlInterpolated($"""
                SELECT * FROM execution.Executions
                WHERE ProjectId = {projectId} AND Status = 'Completed' AND CiContext IS NOT NULL
                  AND JSON_VALUE(CiContext, '$.serverVersion') = {versionLabel}
                """)
            .AsNoTracking().ToListAsync(ct);
        return [.. rows.Where(e => serverEnvironmentIds.Contains(e.ServerEnvironmentId)).OrderByDescending(e => e.CompletedUtc)];
    }

    public async Task<IReadOnlyList<(string Version, int Runs, DateTime LatestUtc)>> VersionLabelsAsync(Guid projectId, IReadOnlyCollection<Guid> serverEnvironmentIds,
        CancellationToken ct)
    {
        if (serverEnvironmentIds.Count == 0) return [];
        var rows = await db.Executions.AsNoTracking()
            .Where(e => e.ProjectId == projectId && e.Status == ExecutionStatus.Completed && e.CiContext != null && serverEnvironmentIds.Contains(e.ServerEnvironmentId))
            .OrderByDescending(e => e.CreatedUtc).Take(2000)
            .Select(e => new { e.CiContext, Completed = e.CompletedUtc ?? e.CreatedUtc }).ToListAsync(ct);
        return [.. rows
            .Select(r => (Version: Application.Executions.ComparableRuns.ServerVersion(r.CiContext), r.Completed))
            .Where(r => r.Version is not null)
            .GroupBy(r => r.Version!, StringComparer.Ordinal)
            .Select(g => (g.Key, g.Count(), g.Max(x => x.Completed)))
            .OrderByDescending(x => x.Item3)];
    }
}
