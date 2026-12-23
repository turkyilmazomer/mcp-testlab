using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Registry;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Domain.Scenarios;
using McpSentinel.Evaluation.Generation;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Application.Scenarios;

/// <summary>
/// Requirements & Coverage (USER-WORKFLOWS §3.1), computed from the stored versions when asked — the engine's coverage
/// analysis (the CLI's <c>sentinel coverage</c>) against the server's latest discovered catalog, once over the current
/// versions and once over the approved ones, so a tester sees what approved tests really cover and what only drafts do.
/// </summary>
public sealed class CoverageService(IScenarioStore store, IRegistryStore registry, ICatalogStore catalog, ProjectService projects)
{
    public async Task<CoverageDto> GetAsync(ProjectRef project, string serverKey, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var server = await registry.FindServerAsync(p.Id, serverKey, ct) ?? throw new NotFoundException("server-not-found", $"No server '{serverKey}'.");
        var rows = (await store.ListScenariosAsync(p.Id, new ScenarioFilter(null, null, null, server.Key), ct)).Where(r => r.Scenario.Status == ScenarioStatus.Active).ToList();
        var approvedIds = rows.Select(r => r.Scenario.LatestApprovedVersionId).OfType<Guid>().ToList();
        var approved = approvedIds.Count == 0 ? [] : (await store.ScenarioVersionsByIdAsync(approvedIds, ct)).ToDictionary(v => v.Id);

        var current = new List<(Scenario Scenario, ScenarioVersion Version, ScenarioDocument Document)>();
        var approvedDocuments = new List<ScenarioDocument>();
        foreach (var (scenario, version, _) in rows)
        {
            if (Load(version) is { } document) current.Add((scenario, version, document));
            if (scenario.LatestApprovedVersionId is { } a && Load(approved[a]) is { } approvedDocument) approvedDocuments.Add(approvedDocument);
        }

        var scenarios = current.ToDictionary(c => c.Scenario.Key, c => Summary(c.Scenario, c.Version, c.Document, approved));
        var requirements = current.SelectMany(c => c.Document.Metadata.Requirements.Select(r => (Requirement: r, c.Scenario.Key)))
            .GroupBy(x => x.Requirement, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new RequirementCoverageDto(g.Key, [.. g.Select(x => scenarios[x.Key]).DistinctBy(s => s.Scenario).OrderBy(s => s.Scenario, StringComparer.Ordinal)]))
            .ToList();
        var unlinked = current.Where(c => c.Document.Metadata.Requirements.Count == 0).Select(c => scenarios[c.Scenario.Key]).OrderBy(s => s.Scenario, StringComparer.Ordinal).ToList();

        // The catalog: the server's latest completed discovery in any environment.
        var latest = (await catalog.ListDiscoveriesAsync(server.Id, 20, ct)).FirstOrDefault(d => d.SnapshotId is not null);
        if (latest is null) return new CoverageDto(server.Key, null, null, requirements, unlinked, [], []);
        var snapshot = (await catalog.GetSnapshotAsync(latest.SnapshotId!.Value, ct))!;
        var definitions = (await catalog.DefinitionsAsync([.. snapshot.Tools.Select(t => t.DefinitionHash)], ct))
            .Select(d => ToolDefinition.FromRaw(JsonNode.Parse(d.Definition)!.AsObject())).ToList();
        var all = CoverageAnalyzer.Analyze(definitions, current.Select(c => c.Document));
        var byApproved = CoverageAnalyzer.Analyze(definitions, approvedDocuments).Tools.ToDictionary(t => t.Tool);
        return new CoverageDto(server.Key, "sha256:" + Convert.ToHexStringLower(snapshot.ContentHash), snapshot.CapturedUtc, requirements, unlinked,
            [.. all.Tools.Select(t => new ToolCoverageDto(t.Tool, t.ReadOnly, t.Covered, byApproved[t.Tool].Covered, t.Missing, t.Scenarios, t.UnexercisedProperties))],
            all.UnknownTools);
    }

    /// <summary>A stored version as the engine reads it; one that no longer loads is left out (it is not a test).</summary>
    private static ScenarioDocument? Load(ScenarioVersion version) => DocumentLoader.LoadScenario(version.Content, "coverage").Value?.Document;

    private static CoverageScenarioDto Summary(Scenario scenario, ScenarioVersion version, ScenarioDocument document, IReadOnlyDictionary<Guid, ScenarioVersion> approved)
    {
        var assertions = document.Spec.Assertions.Concat(document.Spec.Setup.Concat(document.Spec.Steps).Concat(document.Spec.Teardown).SelectMany(s => s.Assertions))
            .GroupBy(a => a.Id).ToDictionary(g => g.Key, g => g.First());
        var criteria = document.Spec.AcceptanceCriteria;
        var manual = criteria.Count(c => c.IsManual);
        var unconfirmedOnly = criteria.Count(c => !c.IsManual && c.VerifiedBy.All(id => assertions.GetValueOrDefault(id)?.Confirmed == false));
        return new CoverageScenarioDto(scenario.Key, version.Title, ScenarioService.Label(scenario, version), version.VersionNumber,
            scenario.LatestApprovedVersionId is { } a ? approved[a].VersionNumber : null, criteria.Count, criteria.Count - manual - unconfirmedOnly, manual, unconfirmedOnly);
    }
}
