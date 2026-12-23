using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Registry;
using McpSentinel.Application.Scenarios;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Datasets;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Domain.Common;
using McpSentinel.Domain.Datasets;
using McpSentinel.Domain.Scenarios;
using McpSentinel.Scenarios.Datasets;
using McpSentinel.Scenarios.Json;

namespace McpSentinel.Application.Datasets;

/// <summary>
/// Golden datasets (DOMAIN-MODEL §6): a draft version of approved scenario versions, published as an immutable version
/// whose manifest hash binds the exact entries; retired versions stay readable. Versions are addressed by number.
/// </summary>
public sealed class DatasetService(IDatasetStore store, IScenarioStore scenarios, IRegistryStore registry, ProjectService projects, IUnitOfWork unitOfWork,
    TimeProvider clock, Audit.AuditLog audit, ScenarioFileExport files, Executions.IGateStore gates)
{
    /// <summary>
    /// A published version as files for <c>sentinel sync pull --dataset</c> (SCENARIO-FORMAT §12): the manifest and the exact
    /// scenario versions it lists. Every file must still load to the hash that was published.
    /// </summary>
    public async Task<DatasetExportDto> ExportAsync(ProjectRef project, string key, string? version, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var (dataset, v) = await PublishedDatasetVersions.ResolveAsync(store, p.Id, key, version, ct);
        var members = (await scenarios.ScenariosByIdAsync([.. v.Entries.Select(e => e.ScenarioId)], ct)).ToDictionary(s => s.Id);
        var versions = (await scenarios.ScenarioVersionsByIdAsync([.. v.Entries.Select(e => e.ScenarioVersionId)], ct)).ToDictionary(x => x.Id);
        var entries = v.Entries.OrderBy(e => members[e.ScenarioId].Key, StringComparer.Ordinal).ToList();
        foreach (var e in entries.Where(e => !e.ContentHash.AsSpan().SequenceEqual(versions[e.ScenarioVersionId].ContentHash)))
            throw new ConflictException("content-hash-mismatch", $"'{members[e.ScenarioId].Key}' v{versions[e.ScenarioVersionId].VersionNumber} is not the content that was published.");
        var manifestHash = Hex(v.ManifestHash!);
        if (Hex(ManifestHash(v, members)) != manifestHash)
            throw new ConflictException("content-hash-mismatch", $"Version {v.VersionNumber} of '{dataset.Key}' no longer matches its manifest hash.");

        var exported = await files.FilesAsync([.. entries.Select(e => (members[e.ScenarioId], versions[e.ScenarioVersionId]))], ct);
        var publisher = v.PublishedByUserId!.Value;
        var names = await scenarios.UserNamesAsync([publisher], ct);
        var manifest = DatasetManifests.Write(new DatasetManifestDocument
        {
            ApiVersion = McpSentinel.Scenarios.DocumentLoader.ApiVersion,
            Kind = "DatasetManifest",
            Metadata = new DatasetManifestMetadata
            {
                Dataset = dataset.Key, Version = v.VersionNumber, Label = v.Label, ManifestHash = manifestHash, PublishedAt = v.PublishedUtc!.Value,
                PublishedBy = new DatasetManifestUser { UserId = publisher, DisplayName = names.GetValueOrDefault(publisher) },
            },
            Entries = [.. exported.Select(f => new DatasetManifestEntry(f.Scenario, f.Version, f.ContentHash, DatasetManifests.EntryFile(f.Scenario, f.Version)))],
        });
        return new DatasetExportDto(dataset.Key, v.VersionNumber, v.Label, manifestHash, manifest,
            [.. exported.Select(f => new DatasetFileDto(DatasetManifests.EntryFile(f.Scenario, f.Version), f))]);
    }

    public async Task<IReadOnlyList<DatasetSummaryDto>> ListAsync(ProjectRef project, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var result = new List<DatasetSummaryDto>();
        foreach (var d in await store.ListDatasetsAsync(p.Id, ct))
        {
            var versions = await store.DatasetVersionsAsync(d.Id, ct);
            var published = versions.FirstOrDefault(v => v.State == DatasetVersionState.Published);
            result.Add(new DatasetSummaryDto(d.Key, d.Name, await ServerKeyAsync(d.ServerId, ct), published?.VersionNumber, published?.Label,
                versions.FirstOrDefault(v => v.State == DatasetVersionState.Draft)?.VersionNumber));
        }

        return result;
    }

    public async Task<DatasetDto> GetAsync(ProjectRef project, string key, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        return await ToDtoAsync(await RequireAsync(p.Id, key, ct), ct);
    }

    /// <summary>A dataset of one server, with version 1: an empty draft.</summary>
    public async Task<DatasetDto> CreateAsync(Caller caller, ProjectRef project, CreateDatasetRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var server = await registry.FindServerAsync(p.Id, request.Server, ct)
                     ?? throw new RequestValidationException("server-not-found", $"'{request.Server}' is not a server of this project.");
        if (server.Status != ConfigurationStatus.Active) throw new ConflictException("server-archived", $"Server '{server.Key}' is archived.");
        var dataset = GoldenDataset.Create(p.Id, request.Key, request.Name, request.Description, server.Id, Now());
        store.Add(dataset);
        store.Add(dataset.NewVersion(null, caller.UserId, Now()));
        await audit.RecordAsync("dataset.created", "dataset", dataset.Key, p.Id, new { server = server.Key, dataset.Name }, ct: ct);
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException("dataset-exists", $"A dataset '{dataset.Key}' already exists in this project.");
        }

        return await ToDtoAsync(dataset, ct);
    }

    /// <summary>
    /// Deletes a test set with its versions (published ones too), its baselines and the runs made from it, with every
    /// result of theirs (everything added can be deleted, and what is deleted leaves no trace
    /// but the audit log). The tests themselves stay. Refused while one of its runs has not finished.
    /// </summary>
    public async Task DeleteAsync(ProjectRef project, string key, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var dataset = await RequireAsync(p.Id, key, ct);
        if (await store.UnfinishedRunsOfDatasetAsync(dataset.Id, ct) is > 0 and var running)
            throw new ConflictException("executions-running", $"{running} run(s) of test set '{dataset.Key}' have not finished; cancel them or wait, then delete it.");
        var runs = await store.RunsOfDatasetAsync(dataset.Id, ct);
        store.RemoveDataset(dataset);
        await audit.RecordAsync("dataset.deleted", "dataset", dataset.Key, p.Id, new { dataset.Name, deletedRuns = runs }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    public async Task<DatasetVersionDto> GetVersionAsync(ProjectRef project, string key, int number, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var dataset = await RequireAsync(p.Id, key, ct);
        return await ToDtoAsync(dataset, await RequireVersionAsync(dataset, number, ct), ct);
    }

    /// <summary>The next draft: a copy of the latest published (or retired) version's entries. One draft at a time.</summary>
    public async Task<DatasetVersionDto> NewVersionAsync(Caller caller, ProjectRef project, string key, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var dataset = await RequireAsync(p.Id, key, ct);
        var latest = await store.DatasetVersionAsync(dataset.Id, dataset.LatestVersionNumber, ct);
        if (latest is { State: DatasetVersionState.Draft })
            throw new ConflictException("draft-exists", $"Version {latest.VersionNumber} is a draft: edit or publish it first.");
        var draft = dataset.NewVersion(latest, caller.UserId, Now());
        store.Add(draft);
        await audit.RecordAsync("dataset.version-started", "dataset", dataset.Key, p.Id, new { version = draft.VersionNumber, basedOn = latest?.VersionNumber }, ct: ct);
        await SaveAsync(ct, duplicate: ("draft-exists", "Another draft of this dataset was created at the same time: reload it."));
        return await ToDtoAsync(dataset, draft, ct);
    }

    /// <summary>Adds an approved scenario version to the draft, or moves the scenario's entry to it.</summary>
    public async Task<DatasetVersionDto> PutEntryAsync(ProjectRef project, string key, string scenarioKey, PutDatasetEntryRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var dataset = await RequireAsync(p.Id, key, ct);
        var draft = await RequireDraftAsync(dataset, ct);
        var scenario = await scenarios.FindScenarioAsync(p.Id, scenarioKey, ct) ?? throw new NotFoundException("scenario-not-found", $"No scenario '{scenarioKey}'.");
        var version = await scenarios.ScenarioVersionAsync(scenario.Id, request.Version, ct)
                      ?? throw new NotFoundException("version-not-found", $"Scenario '{scenarioKey}' has no version {request.Version}.");
        draft.Put(dataset, scenario, version, Now());
        await audit.RecordAsync("dataset.entry-put", "dataset", dataset.Key, p.Id, new { version = draft.VersionNumber, scenario = scenario.Key, scenarioVersion = request.Version }, ct: ct);
        await SaveAsync(ct);
        return await ToDtoAsync(dataset, draft, ct);
    }

    public async Task<DatasetVersionDto> RemoveEntryAsync(ProjectRef project, string key, string scenarioKey, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var dataset = await RequireAsync(p.Id, key, ct);
        var draft = await RequireDraftAsync(dataset, ct);
        var scenario = await scenarios.FindScenarioAsync(p.Id, scenarioKey, ct) ?? throw new NotFoundException("scenario-not-found", $"No scenario '{scenarioKey}'.");
        draft.Remove(scenario.Id, Now());
        await audit.RecordAsync("dataset.entry-removed", "dataset", dataset.Key, p.Id, new { version = draft.VersionNumber, scenario = scenario.Key }, ct: ct);
        await SaveAsync(ct);
        return await ToDtoAsync(dataset, draft, ct);
    }

    /// <summary>"Update to latest approved versions" (DOMAIN-MODEL §6): every entry of an active scenario moves to its latest approved version.</summary>
    public async Task<DatasetVersionDto> UpdateToLatestAsync(ProjectRef project, string key, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var dataset = await RequireAsync(p.Id, key, ct);
        var draft = await RequireDraftAsync(dataset, ct);
        var members = await scenarios.ScenariosByIdAsync([.. draft.Entries.Select(e => e.ScenarioId)], ct);
        var latest = (await scenarios.ScenarioVersionsByIdAsync([.. members.Select(s => s.LatestApprovedVersionId).OfType<Guid>()], ct)).ToDictionary(v => v.Id);
        var moved = new List<object>();
        foreach (var scenario in members.Where(s => s.Status == ScenarioStatus.Active && s.LatestApprovedVersionId is not null))
        {
            var entry = draft.Entries.Single(e => e.ScenarioId == scenario.Id);
            if (entry.ScenarioVersionId == scenario.LatestApprovedVersionId) continue;
            var to = latest[scenario.LatestApprovedVersionId!.Value];
            draft.Put(dataset, scenario, to, Now());
            moved.Add(new { scenario = scenario.Key, to = to.VersionNumber });
        }

        if (moved.Count > 0)
        {
            await audit.RecordAsync("dataset.entries-updated", "dataset", dataset.Key, p.Id, new { version = draft.VersionNumber, moved }, ct: ct);
            await SaveAsync(ct);
        }

        return await ToDtoAsync(dataset, draft, ct);
    }

    /// <summary>
    /// Publishes the draft (DOMAIN-MODEL §6): a person signed in (never an API token), every entry's approval re-verified
    /// against its content hash, no deprecated scenario, bound to the manifest hash the publisher reviewed.
    /// </summary>
    public async Task<DatasetVersionDto> PublishAsync(Caller caller, ProjectRef project, string key, PublishDatasetVersionRequest request, CancellationToken ct)
    {
        AccessEvaluator.RequireInteractive(caller);
        var p = await projects.RequireActiveAsync(project, ct);
        var dataset = await RequireAsync(p.Id, key, ct);
        var draft = await RequireDraftAsync(dataset, ct);
        var reviewed = ParseHash(request.ManifestHash);

        var members = (await scenarios.ScenariosByIdAsync([.. draft.Entries.Select(e => e.ScenarioId)], ct)).ToDictionary(s => s.Id);
        var versions = (await scenarios.ScenarioVersionsByIdAsync([.. draft.Entries.Select(e => e.ScenarioVersionId)], ct)).ToDictionary(v => v.Id);
        var approvals = (await scenarios.ApprovalsAsync([.. versions.Keys], ct)).ToLookup(a => a.ScenarioVersionId);
        var problems = new List<string>();
        foreach (var entry in draft.Entries)
        {
            var scenario = members[entry.ScenarioId];
            var version = versions[entry.ScenarioVersionId];
            if (scenario.Status == ScenarioStatus.Deprecated)
                problems.Add($"Scenario '{scenario.Key}' is deprecated: remove it from the draft.");
            if (!version.ContentHash.AsSpan().SequenceEqual(entry.ContentHash)
                || !approvals[version.Id].Any(a => a.ApprovedContentHash.AsSpan().SequenceEqual(entry.ContentHash)))
                problems.Add($"'{scenario.Key}' v{version.VersionNumber} has no approval of this content.");
        }

        if (problems.Count > 0) throw new RequestValidationException("not-publishable", string.Join("\n", problems));
        var manifestHash = ManifestHash(draft, members);
        draft.Publish(manifestHash, reviewed, request.Label, caller.UserId, Now());
        await audit.RecordAsync("dataset.published", "dataset", dataset.Key, p.Id,
            new { version = draft.VersionNumber, draft.Label, manifestHash = Hex(manifestHash), entries = draft.Entries.Count }, ct: ct);
        await SaveAsync(ct, duplicate: ("label-exists", $"Another version of '{dataset.Key}' already has the label '{draft.Label}'."));
        return await ToDtoAsync(dataset, draft, ct);
    }

    public async Task<DatasetVersionDto> RetireAsync(Caller caller, ProjectRef project, string key, int number, RetireDatasetVersionRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var dataset = await RequireAsync(p.Id, key, ct);
        var version = await RequireVersionAsync(dataset, number, ct);
        version.Retire(request.Reason, caller.UserId, Now());
        await audit.RecordAsync("dataset.retired", "dataset", dataset.Key, p.Id, new { version = number, request.Reason }, ct: ct);
        await SaveAsync(ct);
        return await ToDtoAsync(dataset, version, ct);
    }

    /// <summary>Added, removed and moved scenarios between two versions (any state; content diffs come from the scenario versions).</summary>
    public async Task<DatasetDiffDto> DiffAsync(ProjectRef project, string key, int from, int to, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var dataset = await RequireAsync(p.Id, key, ct);
        var a = await RequireVersionAsync(dataset, from, ct);
        var b = await RequireVersionAsync(dataset, to, ct);
        var all = a.Entries.Concat(b.Entries).ToList();
        var members = (await scenarios.ScenariosByIdAsync([.. all.Select(e => e.ScenarioId)], ct)).ToDictionary(s => s.Id);
        var versions = (await scenarios.ScenarioVersionsByIdAsync([.. all.Select(e => e.ScenarioVersionId)], ct)).ToDictionary(v => v.Id);
        DatasetEntryRefDto Ref(DatasetVersionEntry e) => new(members[e.ScenarioId].Key, versions[e.ScenarioVersionId].VersionNumber, Hex(e.ContentHash));

        var left = a.Entries.ToDictionary(e => e.ScenarioId);
        var right = b.Entries.ToDictionary(e => e.ScenarioId);
        var updated = right.Values.Where(e => left.TryGetValue(e.ScenarioId, out var l) && l.ScenarioVersionId != e.ScenarioVersionId)
            .Select(e => (Old: left[e.ScenarioId], New: e))
            .Select(x => new DatasetEntryChangeDto(members[x.New.ScenarioId].Key, versions[x.Old.ScenarioVersionId].VersionNumber, versions[x.New.ScenarioVersionId].VersionNumber,
                Hex(x.Old.ContentHash), Hex(x.New.ContentHash)))
            .OrderBy(x => x.Scenario, StringComparer.Ordinal).ToList();
        return new DatasetDiffDto(from, to,
            [.. right.Values.Where(e => !left.ContainsKey(e.ScenarioId)).Select(Ref).OrderBy(x => x.Scenario, StringComparer.Ordinal)],
            [.. left.Values.Where(e => !right.ContainsKey(e.ScenarioId)).Select(Ref).OrderBy(x => x.Scenario, StringComparer.Ordinal)],
            updated,
            right.Values.Count(e => left.TryGetValue(e.ScenarioId, out var l) && l.ScenarioVersionId == e.ScenarioVersionId));
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// DOMAIN-MODEL §6, defined once in the engine (<see cref="DatasetManifests.Hash"/>) so the CLI verifies a pulled
    /// dataset with exactly the hash the platform published.
    /// </summary>
    public static byte[] ManifestHash(IEnumerable<(string Key, byte[] ContentHash)> entries) =>
        Convert.FromHexString(DatasetManifests.Hash(entries.Select(e => (e.Key, Hex(e.ContentHash))))["sha256:".Length..]);

    private static byte[] ManifestHash(DatasetVersion version, IReadOnlyDictionary<Guid, Scenario> members) =>
        ManifestHash(version.Entries.Select(e => (members[e.ScenarioId].Key, e.ContentHash)));

    private async Task<DatasetDto> ToDtoAsync(GoldenDataset d, CancellationToken ct)
    {
        var versions = await store.DatasetVersionsAsync(d.Id, ct);
        return new DatasetDto(d.Key, d.Name, d.Description, await ServerKeyAsync(d.ServerId, ct),
            [.. versions.Select(v => new DatasetVersionSummaryDto(v.VersionNumber, ApiEnum.Format(v.State), v.Label, v.Entries.Count,
                v.ManifestHash is null ? null : Hex(v.ManifestHash), v.CreatedUtc, v.PublishedUtc, v.RetiredUtc))])
        {
            Gate = d.GatePolicyId is { } g ? (await gates.GetPolicyAsync(g, ct))?.Key : null,
        };
    }

    private async Task<DatasetVersionDto> ToDtoAsync(GoldenDataset d, DatasetVersion v, CancellationToken ct)
    {
        var members = (await scenarios.ScenariosByIdAsync([.. v.Entries.Select(e => e.ScenarioId)], ct)).ToDictionary(s => s.Id);
        var versions = (await scenarios.ScenarioVersionsByIdAsync(
            [.. v.Entries.Select(e => e.ScenarioVersionId), .. members.Values.Select(s => s.LatestApprovedVersionId).OfType<Guid>()], ct)).ToDictionary(x => x.Id);
        var entries = v.Entries.Select(e =>
            {
                var scenario = members[e.ScenarioId];
                var version = versions[e.ScenarioVersionId];
                var latest = scenario.LatestApprovedVersionId is { } l ? versions[l] : null;
                var issues = new List<string>();
                if (scenario.Status == ScenarioStatus.Deprecated) issues.Add("deprecated");
                if (latest is not null && latest.Id != version.Id && latest.VersionNumber > version.VersionNumber) issues.Add("update-available");
                return new DatasetEntryDto(scenario.Key, version.VersionNumber, version.Title, Hex(e.ContentHash), latest?.VersionNumber, issues);
            })
            .OrderBy(e => e.Scenario, StringComparer.Ordinal).ToList();
        var names = await scenarios.UserNamesAsync([v.CreatedByUserId, .. new[] { v.PublishedByUserId, v.RetiredByUserId }.OfType<Guid>()], ct);
        var basedOn = v.BasedOnVersionId is { } b ? (await store.DatasetVersionsAsync(d.Id, ct)).FirstOrDefault(x => x.Id == b)?.VersionNumber : null;
        var manifest = v.ManifestHash ?? ManifestHash(v, members);
        return new DatasetVersionDto(d.Key, v.VersionNumber, ApiEnum.Format(v.State), v.Label, basedOn, Hex(manifest), User(names, v.CreatedByUserId), v.CreatedUtc,
            v.PublishedByUserId is { } pb ? User(names, pb) : null, v.PublishedUtc, v.RetiredByUserId is { } rb ? User(names, rb) : null, v.RetiredUtc,
            v.RetirementReason, entries);
    }

    private static UserRefDto User(IReadOnlyDictionary<Guid, string> names, Guid id) => new(id, names.GetValueOrDefault(id, "?"));

    private async Task<string> ServerKeyAsync(Guid serverId, CancellationToken ct) => (await registry.GetServerAsync(serverId, ct))?.Key ?? "";

    private async Task<GoldenDataset> RequireAsync(Guid projectId, string key, CancellationToken ct) =>
        await store.FindDatasetAsync(projectId, key, ct) ?? throw new NotFoundException("dataset-not-found", $"No dataset '{key}'.");

    private async Task<DatasetVersion> RequireVersionAsync(GoldenDataset dataset, int number, CancellationToken ct) =>
        await store.DatasetVersionAsync(dataset.Id, number, ct) ?? throw new NotFoundException("version-not-found", $"Dataset '{dataset.Key}' has no version {number}.");

    /// <summary>A draft is always the latest version (a new version starts only when there is no draft).</summary>
    private async Task<DatasetVersion> RequireDraftAsync(GoldenDataset dataset, CancellationToken ct) =>
        await store.DatasetVersionAsync(dataset.Id, dataset.LatestVersionNumber, ct) is { State: DatasetVersionState.Draft } draft
            ? draft
            : throw new ConflictException("no-draft", $"Dataset '{dataset.Key}' has no draft: start a new version.");

    private static byte[] ParseHash(string? value)
    {
        if (value is null || !value.StartsWith("sha256:", StringComparison.Ordinal) || value.Length != 7 + 64)
            throw new RequestValidationException("invalid-manifest-hash", "manifestHash is the reviewed draft's sha256:… manifest hash.");
        try
        {
            return Convert.FromHexString(value[7..]);
        }
        catch (FormatException)
        {
            throw new RequestValidationException("invalid-manifest-hash", "manifestHash is the reviewed draft's sha256:… manifest hash.");
        }
    }

    private static string Hex(byte[] hash) => "sha256:" + Convert.ToHexStringLower(hash);

    private DateTime Now() => clock.GetUtcNow().UtcDateTime;

    /// <summary>Editing and publishing a draft at once: one of them fails (the version row's rowversion), never a published version that changed.</summary>
    private async Task SaveAsync(CancellationToken ct, (string Code, string Message)? duplicate = null)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException) when (duplicate is { } d)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException(d.Code, d.Message);
        }
        catch (ConcurrencyConflictException)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException("changed-concurrently", "The dataset version changed at the same time by another request; reload it.");
        }
    }
}
