using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Registry;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Domain.Datasets;
using McpSentinel.Domain.Registry;
using McpSentinel.Domain.Scenarios;
using McpSentinel.Evaluation.Generation;
using McpSentinel.Evaluation.Regression;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios;

namespace McpSentinel.Application.Scenarios;

/// <summary>
/// Catalog diff and impact analysis (USER-WORKFLOWS §7, EVALUATION-SPEC §11.4): the engine's catalog diff between two
/// discovered snapshots of a server, and for each changed tool the active scenarios that exercise it — by the same rule
/// as coverage (<see cref="CoverageAnalyzer.ToolsOf"/>) — with the golden datasets that contain them.
/// </summary>
public sealed class CatalogImpactService(IScenarioStore store, IRegistryStore registry, ICatalogStore catalog, Datasets.IDatasetStore datasets,
    ProjectService projects)
{
    public async Task<CatalogImpactDto> GetAsync(ProjectRef project, string serverKey, Guid? from, Guid? to, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var server = await registry.FindServerAsync(p.Id, serverKey, ct) ?? throw new NotFoundException("server-not-found", $"No server '{serverKey}'.");
        var target = to is { } t ? await SnapshotAsync(server, t, ct) : await LatestAsync(server, ct);
        if (target is null) return new CatalogImpactDto(server.Key, null, null, [], 0, 0);
        var source = from is { } f
            ? await SnapshotAsync(server, f, ct)
            : (await catalog.DiffIntoAsync(target.Id, ct)) is { } diff ? await catalog.GetSnapshotAsync(diff.FromSnapshotId, ct) : null;
        if (source is null) return new CatalogImpactDto(server.Key, null, DiscoveryService.Summary(target), [], 0, 0);
        if (source.Id == target.Id) throw new RequestValidationException("same-snapshot", "Compare two different snapshots.");

        var changes = CatalogDiff.Compare(await DefinitionsAsync(source, ct), await DefinitionsAsync(target, ct));

        // Active scenarios of the server: the tools their current and latest approved versions exercise.
        var rows = (await store.ListScenariosAsync(p.Id, new ScenarioFilter(null, null, null, server.Key), ct)).Where(r => r.Scenario.Status == ScenarioStatus.Active).ToList();
        var approvedIds = rows.Select(r => r.Scenario.LatestApprovedVersionId).OfType<Guid>().ToList();
        var approved = approvedIds.Count == 0 ? [] : (await store.ScenarioVersionsByIdAsync(approvedIds, ct)).ToDictionary(v => v.Id);
        var uses = rows.Select(r => (r.Scenario, r.Current, CurrentTools: Tools(r.Current),
                Approved: r.Scenario.LatestApprovedVersionId is { } a ? approved[a] : null,
                ApprovedTools: r.Scenario.LatestApprovedVersionId is { } b ? Tools(approved[b]) : []))
            .ToList();
        var inDatasets = await DatasetsByScenarioAsync(p.Id, server.Id, ct);

        var impacts = changes.Select(c => new ToolImpactDto(ApiEnum.Format(c.Kind), c.Tool, c.Description,
            [.. uses.Where(u => u.CurrentTools.Contains(c.Tool) || u.ApprovedTools.Contains(c.Tool)).OrderBy(u => u.Scenario.Key, StringComparer.Ordinal)
                .Select(u => new ImpactedScenarioDto(u.Scenario.Key, u.Current.Title, u.Current.VersionNumber, u.Approved?.VersionNumber, u.ApprovedTools.Contains(c.Tool),
                    inDatasets.GetValueOrDefault(u.Scenario.Id) ?? []))])).ToList();
        var affected = impacts.SelectMany(i => i.Scenarios).Select(s => s.Scenario).Distinct().Count();
        var datasetCount = impacts.SelectMany(i => i.Scenarios).SelectMany(s => s.Datasets).Distinct().Count();
        return new CatalogImpactDto(server.Key, DiscoveryService.Summary(source), DiscoveryService.Summary(target), impacts, affected, datasetCount);
    }

    private static HashSet<string> Tools(ScenarioVersion version) =>
        DocumentLoader.LoadScenario(version.Content, "impact").Value?.Document is { } document ? CoverageAnalyzer.ToolsOf(document) : [];

    private async Task<ToolCatalogSnapshot> SnapshotAsync(McpServer server, Guid id, CancellationToken ct) =>
        await catalog.GetSnapshotAsync(id, ct) is { } s && s.ServerId == server.Id ? s : throw new NotFoundException("snapshot-not-found", "No such catalog snapshot of this server.");

    private async Task<ToolCatalogSnapshot?> LatestAsync(McpServer server, CancellationToken ct) =>
        (await catalog.ListDiscoveriesAsync(server.Id, 20, ct)).FirstOrDefault(d => d.SnapshotId is not null) is { SnapshotId: { } id }
            ? await catalog.GetSnapshotAsync(id, ct)
            : null;

    private async Task<List<ToolDefinition>> DefinitionsAsync(ToolCatalogSnapshot snapshot, CancellationToken ct) =>
        [.. (await catalog.DefinitionsAsync([.. snapshot.Tools.Select(t => t.DefinitionHash)], ct)).Select(d => ToolDefinition.FromRaw(JsonNode.Parse(d.Definition)!.AsObject()))];

    /// <summary>Scenario id → the keys of the server's golden datasets whose latest published version contains it.</summary>
    private async Task<Dictionary<Guid, List<string>>> DatasetsByScenarioAsync(Guid projectId, Guid serverId, CancellationToken ct)
    {
        var result = new Dictionary<Guid, List<string>>();
        foreach (var dataset in (await datasets.ListDatasetsAsync(projectId, ct)).Where(d => d.ServerId == serverId).OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            var published = (await datasets.DatasetVersionsAsync(dataset.Id, ct)).Where(v => v.State == DatasetVersionState.Published)
                .MaxBy(v => v.VersionNumber);
            foreach (var entry in published?.Entries ?? [])
            {
                if (!result.TryGetValue(entry.ScenarioId, out var keys)) result[entry.ScenarioId] = keys = [];
                keys.Add(dataset.Key);
            }
        }

        return result;
    }
}
