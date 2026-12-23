using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Domain.Scenarios;
using McpSentinel.Scenarios.Sync;

namespace McpSentinel.Application.Scenarios;

/// <summary>
/// YAML ↔ platform synchronization (USER-WORKFLOWS §5, ADR-010). The platform is authoritative; a file's platform block only
/// names the base version it was edited from. Push decisions come from <see cref="SyncClassifier"/> — the table
/// <c>sentinel sync status</c> uses too — and every claim of the block (hash, approval) is checked against the records.
/// </summary>
public sealed partial class ScenarioService
{
    /// <summary>Every scenario of the project with its current and latest approved version (no content).</summary>
    public async Task<IReadOnlyList<SyncScenarioDto>> SyncIndexAsync(ProjectRef project, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var rows = await store.ListScenariosAsync(p.Id, new ScenarioFilter(null, null, null, null), ct);
        var approvedIds = rows.Select(r => r.Scenario.LatestApprovedVersionId).OfType<Guid>().ToList();
        var approved = approvedIds.Count == 0 ? [] : (await store.ScenarioVersionsByIdAsync(approvedIds, ct)).ToDictionary(v => v.Id);
        return [.. rows.Select(r => new SyncScenarioDto(r.Scenario.Key, r.Scenario.Id, r.ServerKey, ApiEnum.Format(r.Scenario.Status), Ref(r.Current),
            r.Scenario.LatestApprovedVersionId is { } a ? Ref(approved[a]) : null))];
    }

    /// <summary>A version as a file: deterministic YAML with its platform block.</summary>
    public async Task<ScenarioFileDto> ExportAsync(ProjectRef project, string key, int number, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var scenario = await RequireAsync(p.Id, key, ct);
        var version = await RequireVersionAsync(scenario, number, ct);
        return (await files.FilesAsync([(scenario, version)], ct))[0];
    }

    /// <summary>
    /// One edited file: creates the scenario, links an identical file, updates the draft it was edited from, or starts a new
    /// draft from the decided version it was edited from. Anything else — the platform moved on, the version is in review,
    /// the block makes a claim the records do not support — is refused and changes nothing.
    /// </summary>
    public async Task<SyncPushResultDto> PushAsync(Caller caller, ProjectRef project, SyncPushRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var (loaded, content, generated) = Read(request.Content);
        var block = loaded.Platform;
        var scenario = await store.FindScenarioAsync(p.Id, content.Key, ct);
        var current = scenario is null ? null : await store.ScenarioVersionByIdAsync(scenario.CurrentVersionId!.Value, ct);
        var remote = scenario is null
            ? null
            : new RemoteScenario(scenario.Id, scenario.Status == ScenarioStatus.Deprecated,
                new RemoteVersion(current!.VersionNumber, ApiEnum.Format(current.State), Hash(current)));
        var decision = SyncClassifier.Decide(loaded.ContentHash, block, remote);

        ScenarioVersion? baseVersion = null;
        if (block is not null && scenario is not null && decision.State != SyncState.Mismatch) baseVersion = await VerifyClaimsAsync(scenario, block, ct);
        switch (decision.State)
        {
            case SyncState.Mismatch:
                throw new RequestValidationException("platform-block-mismatch", $"'{content.Key}': {decision.Reason}.");
            case SyncState.Conflict:
                throw new ConflictException("sync-conflict",
                    $"'{content.Key}': {decision.Reason}. Merge the platform's v{current!.VersionNumber} into your file, then `sentinel sync resolve` and push again.");
            case SyncState.InReview:
                throw new ConflictException("version-in-review", $"'{content.Key}': {decision.Reason}.");
            case SyncState.Deprecated:
                scenario!.RequireActive();
                break;
        }

        switch (decision.Push)
        {
            case SyncAction.Create:
            {
                var (created, version) = await CreateCoreAsync(caller, p.Id, content, generated ? ScenarioOrigin.Generated : ScenarioOrigin.Imported, "sync",
                    () => new ConflictException("sync-conflict", $"'{content.Key}' was created on the platform at the same time: pull it and merge."), ct);
                return await ResultAsync("created", created, version, ct);
            }

            case SyncAction.Link:
                return await ResultAsync("linked", scenario!, current!, ct);
            case SyncAction.None:
                // The file is its base's content: the block is refreshed (e.g. now approved) when the base still has that
                // content, and returned as it is when the base moved on (a pull brings the file up to date).
                return Hash(baseVersion!) == block!.ContentHash
                    ? await ResultAsync("unchanged", scenario!, baseVersion!, ct)
                    : new SyncPushResultDto("unchanged", scenario!.Key, ScenarioFileExport.ToDto(block));
            case SyncAction.UpdateDraft:
            {
                await RequireSameServerAsync(scenario!, content, ct);
                var before = Hash(current!);
                current!.Edit(content, scenario!.Key, caller.UserId);
                await audit.RecordAsync("scenario.draft-updated", "scenario", scenario.Key, p.Id,
                    new { version = current.VersionNumber, contentHash = new { before, after = Hash(current) }, via = "sync" }, ct: ct);
                await SaveSyncAsync(scenario.Key, ct);
                return await ResultAsync("updated", scenario, current, ct);
            }

            default:
            {
                // A decided version never changes: the edit becomes a new draft based on it (approval is not carried over).
                await RequireSameServerAsync(scenario!, content, ct);
                var revision = scenario!.Revise(current!, Copy(current!), caller.UserId, Now());
                revision.Edit(content, scenario.Key, caller.UserId);
                store.Add(revision);
                await audit.RecordAsync("scenario.revision-started", "scenario", scenario.Key, p.Id,
                    new { version = revision.VersionNumber, basedOn = current!.VersionNumber, contentHash = Hash(revision), via = "sync" }, ct: ct);
                await SaveSyncAsync(scenario.Key, ct);
                return await ResultAsync("revised", scenario, revision, ct);
            }
        }
    }

    /// <summary>
    /// SCENARIO-FORMAT §13: the block is used only to find the base; an approval it claims that the records do not hold is
    /// refused (a file can never assert approval). Its content hash is not a claim but the base's content when the file was
    /// pulled: a draft changes in place, so a different stored hash means the base moved on (a conflict, decided by
    /// <see cref="SyncClassifier"/>) — a push applies only when the platform's current hash is the block's.
    /// </summary>
    private async Task<ScenarioVersion> VerifyClaimsAsync(Scenario scenario, PlatformBlock block, CancellationToken ct)
    {
        var version = await store.ScenarioVersionAsync(scenario.Id, block.Version, ct)
                      ?? throw new RequestValidationException("platform-block-mismatch", $"'{scenario.Key}' has no version {block.Version}.");
        var approval = (await store.ApprovalsAsync([version.Id], ct)).SingleOrDefault();
        var claimed = block.Approval;
        if ((claimed is not null || block.State == "approved") && approval is null)
            throw new RequestValidationException("platform-block-mismatch", $"'{scenario.Key}': the file claims an approval of v{block.Version} that the platform has no record of.");
        if (claimed is not null && (claimed.ApprovedBy.UserId != approval!.DecidedByUserId
                                    || claimed.ApprovedContentHash != "sha256:" + Convert.ToHexStringLower(approval.ApprovedContentHash)))
            throw new RequestValidationException("platform-block-mismatch", $"'{scenario.Key}': the approval in the file does not match the platform's record of v{block.Version}.");
        return version;
    }

    private async Task<SyncPushResultDto> ResultAsync(string outcome, Scenario scenario, ScenarioVersion version, CancellationToken ct) =>
        new(outcome, scenario.Key, ScenarioFileExport.ToDto((await files.BlocksAsync([(scenario, version)], ct))[0]));

    /// <summary>Another writer between the read and the save (a draft edit, a second draft) is a sync conflict, never a lost update.</summary>
    private async Task SaveSyncAsync(string key, CancellationToken ct)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is DuplicateKeyException or ConcurrencyConflictException)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException("sync-conflict", $"'{key}' changed on the platform at the same time: pull it and merge.");
        }
    }

    private static SyncVersionRefDto Ref(ScenarioVersion v) => new(v.VersionNumber, ApiEnum.Format(v.State), Hash(v));
}
