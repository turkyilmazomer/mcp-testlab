using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Registry;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Domain.Common;
using McpSentinel.Domain.Scenarios;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Diagnostics;

namespace McpSentinel.Application.Scenarios;

/// <summary>Section <c>Sentinel:Scenarios</c>.</summary>
public sealed class ScenarioOptions
{
    /// <summary>DOMAIN-MODEL §5 invariant 3: the author or last editor of a version cannot decide on it. Default on.</summary>
    public bool FourEyes { get; set; } = true;
}

/// <summary>
/// The scenario lifecycle (DOMAIN-MODEL §4–5, ADR-010): drafts validated by the engine's loader, review, four-eyes
/// approval bound to the content hash, immutable decided versions, deprecation. The platform is the source of truth.
/// </summary>
public sealed partial class ScenarioService(IScenarioStore store, IRegistryStore registry, ProjectService projects, IUnitOfWork unitOfWork, TimeProvider clock,
    Audit.AuditLog audit, ScenarioOptions options, ScenarioFileExport files)
{
    public async Task<IReadOnlyList<ScenarioSummaryDto>> ListAsync(ProjectRef project, ScenarioFilter filter, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var rows = await store.ListScenariosAsync(p.Id, filter, ct);
        var approvedIds = rows.Select(r => r.Scenario.LatestApprovedVersionId).OfType<Guid>().ToList();
        // "Changes requested": the draft carries a version that was superseded in review (not by a newer approval).
        var carried = rows.Where(r => r.Current.State == ScenarioVersionState.Draft).Select(r => r.Current.BasedOnVersionId).OfType<Guid>().ToList();
        var related = (await store.ScenarioVersionsByIdAsync([.. approvedIds, .. carried], ct)).ToDictionary(v => v.Id);
        var everApproved = (await store.ApprovalsAsync(carried, ct)).Select(a => a.ScenarioVersionId).ToHashSet();
        var names = await store.UserNamesAsync([.. rows.SelectMany(r => new[] { r.Current.CreatedByUserId, r.Current.LastEditedByUserId }).Distinct()], ct);
        return [.. rows.Select(r => new ScenarioSummaryDto(r.Scenario.Key, r.Current.Title, r.ServerKey, r.Current.Category, r.Current.Type, r.Current.Priority,
            ApiEnum.Format(r.Scenario.Status), Label(r.Scenario, r.Current), r.Current.VersionNumber, ApiEnum.Format(r.Current.State), ApiEnum.Format(r.Current.Origin),
            r.Scenario.LatestApprovedVersionId is { } a ? related[a].VersionNumber : null, [.. r.Current.Tags.Select(t => t.Tag).Order(StringComparer.Ordinal)])
        {
            Author = User(names, r.Current.CreatedByUserId),
            LastEditedBy = User(names, r.Current.LastEditedByUserId),
            ChangesRequested = r.Current.State == ScenarioVersionState.Draft && r.Current.BasedOnVersionId is { } b
                               && related.TryGetValue(b, out var basedOn) && basedOn.State == ScenarioVersionState.Superseded && !everApproved.Contains(b),
            CurrentCreatedUtc = r.Current.CreatedUtc,
        })];
    }

    public async Task<ScenarioDto> GetAsync(ProjectRef project, string key, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var scenario = await RequireAsync(p.Id, key, ct);
        return await ToDtoAsync(scenario, ct);
    }

    public async Task<ScenarioVersionDto> GetVersionAsync(ProjectRef project, string key, int number, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var scenario = await RequireAsync(p.Id, key, ct);
        return await ToDtoAsync(scenario, await RequireVersionAsync(scenario, number, ct), ct);
    }

    /// <summary>Version 1, a draft. The content is validated exactly as the CLI validates it; its server must be registered.</summary>
    public async Task<ScenarioVersionDto> CreateAsync(Caller caller, ProjectRef project, CreateScenarioRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var (content, generated) = Load(request.Content);
        var origin = generated ? ScenarioOrigin.Generated : request.Origin switch
        {
            null or "manual" => ScenarioOrigin.Manual,
            "imported" => ScenarioOrigin.Imported,
            _ => throw new RequestValidationException("invalid-origin", "origin is manual or imported (generated content is recognized by its x-generation block)."),
        };

        var (scenario, version) = await CreateCoreAsync(caller, p.Id, content, origin, via: null,
            () => new ConflictException("scenario-exists", $"Scenario '{content.Key}' already exists in this project: edit its draft or start a new revision."), ct);
        return await ToDtoAsync(scenario, version, ct);
    }

    /// <summary>A new scenario with its v1 draft; <paramref name="duplicate"/> is thrown when the key was taken first.</summary>
    private async Task<(Scenario Scenario, ScenarioVersion Version)> CreateCoreAsync(Caller caller, Guid projectId, ScenarioContent content, ScenarioOrigin origin,
        string? via, Func<Exception> duplicate, CancellationToken ct)
    {
        var server = await registry.FindServerAsync(projectId, content.Server, ct)
                     ?? throw new RequestValidationException("server-not-found", $"spec.server '{content.Server}' is not a server of this project.");
        if (server.Status != ConfigurationStatus.Active) throw new ConflictException("server-archived", $"Server '{server.Key}' is archived.");
        var now = Now();
        var scenario = Scenario.Create(projectId, content.Key, server.Id, now);
        var version = scenario.NewVersion(content, origin, null, caller.UserId, now);
        store.Add(scenario);
        store.Add(version);
        object details = via is null
            ? new { version = 1, origin = ApiEnum.Format(origin), contentHash = Hash(version) }
            : new { version = 1, origin = ApiEnum.Format(origin), contentHash = Hash(version), via };
        await audit.RecordAsync("scenario.created", "scenario", scenario.Key, projectId, details, ct: ct);
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException)
        {
            unitOfWork.DiscardChanges();
            throw duplicate();
        }

        return (scenario, version);
    }

    /// <summary>Replaces the draft's content (If-Match: the draft version's ETag).</summary>
    public async Task<ScenarioVersionDto> UpdateDraftAsync(Caller caller, ProjectRef project, string key, UpdateDraftRequest request, byte[]? expectedVersion,
        CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var scenario = await RequireAsync(p.Id, key, ct);
        scenario.RequireActive();
        var draft = await RequireDraftAsync(scenario, ct);
        unitOfWork.ExpectVersion(draft, Versions.Required(expectedVersion));
        var (content, _) = Load(request.Content);
        await RequireSameServerAsync(scenario, content, ct);
        var before = Hash(draft);
        draft.Edit(content, scenario.Key, caller.UserId);
        await audit.RecordAsync("scenario.draft-updated", "scenario", scenario.Key, p.Id,
            new { version = draft.VersionNumber, contentHash = new { before, after = Hash(draft) } }, ct: ct);
        await SaveVersionedAsync(ct, expectedVersionGiven: true);
        return await ToDtoAsync(scenario, draft, ct);
    }

    /// <summary>A new draft from the latest version, when no draft exists (decided versions are never edited).</summary>
    public async Task<ScenarioVersionDto> NewRevisionAsync(Caller caller, ProjectRef project, string key, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var scenario = await RequireAsync(p.Id, key, ct);
        var latest = (await store.ScenarioVersionsAsync(scenario.Id, ct))[0];
        if (latest.State is ScenarioVersionState.Draft or ScenarioVersionState.InReview)
            throw new ConflictException("revision-in-progress", $"Version {latest.VersionNumber} is {ApiEnum.Format(latest.State)}: edit or decide it first.");
        var revision = scenario.Revise(latest, Copy(latest), caller.UserId, Now());
        store.Add(revision);
        await audit.RecordAsync("scenario.revision-started", "scenario", scenario.Key, p.Id, new { version = revision.VersionNumber, basedOn = latest.VersionNumber }, ct: ct);
        await SaveVersionedAsync(ct);
        return await ToDtoAsync(scenario, revision, ct);
    }

    /// <summary>
    /// Draft → in review (DOMAIN-MODEL §5 invariant 2): the content still loads, no blocking assertion is unconfirmed
    /// (generated expectations must be confirmed by a person) and the server is still active. That every acceptance
    /// criterion is verified by an assertion or explicitly manual is already a schema rule, so a loaded draft meets it.
    /// </summary>
    public async Task<ScenarioVersionDto> SubmitAsync(ProjectRef project, string key, byte[]? expectedVersion, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var scenario = await RequireAsync(p.Id, key, ct);
        scenario.RequireActive();
        var draft = await RequireDraftAsync(scenario, ct);
        unitOfWork.ExpectVersion(draft, Versions.Required(expectedVersion));
        var loaded = DocumentLoader.LoadScenario(draft.Content, $"{scenario.Key} v{draft.VersionNumber}");
        var problems = loaded.Errors.Select(e => $"{e.Code}: {e.Message}").ToList();
        if (loaded.Value is { } l)
        {
            var spec = l.Document.Spec;
            problems.AddRange(spec.Assertions.Concat(spec.Setup.Concat(spec.Steps).Concat(spec.Teardown).SelectMany(s => s.Assertions))
                .Where(a => a.Severity == global::McpSentinel.Scenarios.Model.Severity.Blocking && a.Confirmed == false)
                .Select(a => $"Assertion '{a.Id}' is blocking but not confirmed: review its expectation and set confirmed: true (or make it advisory)."));
        }

        if (await registry.GetServerAsync(scenario.ServerId, ct) is not { Status: ConfigurationStatus.Active })
            problems.Add("The scenario's server is archived.");
        if (problems.Count > 0) throw new RequestValidationException("not-submittable", string.Join("\n", problems));

        draft.Submit(Now());
        await audit.RecordAsync("scenario.submitted", "scenario", scenario.Key, p.Id, new { version = draft.VersionNumber, contentHash = Hash(draft) }, ct: ct);
        await SaveVersionedAsync(ct, expectedVersionGiven: true);
        return await ToDtoAsync(scenario, draft, ct);
    }

    /// <summary>A comment, or a request for changes: the version in review is frozen (superseded) and a new draft carries its content.</summary>
    public async Task<ScenarioVersionDto> ReviewAsync(Caller caller, ProjectRef project, string key, int number, AddReviewRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var scenario = await RequireAsync(p.Id, key, ct);
        var version = await RequireVersionAsync(scenario, number, ct);
        var decision = ApiEnum.Parse<ReviewDecision>(request.Decision, "Decision");
        var now = Now();
        store.Add(ScenarioReview.Record(version.Id, caller.UserId, decision, request.Comment, now));
        ScenarioVersion shown = version;
        if (decision == ReviewDecision.ChangesRequested)
        {
            version.SupersedeForChanges(now);
            shown = scenario.CarryOver(version, Copy(version), now);
            store.Add(shown);
        }

        await audit.RecordAsync(decision == ReviewDecision.ChangesRequested ? "scenario.changes-requested" : "scenario.review-added", "scenario", scenario.Key, p.Id,
            new { version = number, draft = decision == ReviewDecision.ChangesRequested ? shown.VersionNumber : (int?)null }, ct: ct);
        await SaveVersionedAsync(ct);
        return await ToDtoAsync(scenario, shown, ct);
    }

    /// <summary>
    /// Approve or reject (DOMAIN-MODEL §5 invariants 3–4): a person signed in (never an API token), four-eyes, bound to the
    /// content hash the reviewer read; an approval supersedes the previously approved version. Append-only record.
    /// </summary>
    public async Task<ScenarioVersionDto> DecideAsync(Caller caller, ProjectRef project, string key, int number, ApprovalDecision decision, DecideRequest request,
        CancellationToken ct)
    {
        AccessEvaluator.RequireInteractive(caller);
        var p = await projects.RequireActiveAsync(project, ct);
        var scenario = await RequireAsync(p.Id, key, ct);
        if (decision == ApprovalDecision.Approved) scenario.RequireActive();
        var version = await RequireVersionAsync(scenario, number, ct);
        var reviewed = ParseHash(request.ContentHash);
        var now = Now();
        version.Decide(decision, caller.UserId, reviewed, options.FourEyes, now);
        store.Add(ScenarioApproval.Record(version, decision, caller.UserId, request.Justification, now));
        if (decision == ApprovalDecision.Approved && scenario.Approved(version) is { } previous && await store.ScenarioVersionByIdAsync(previous, ct) is { } old)
            old.Supersede();
        await audit.RecordAsync(decision == ApprovalDecision.Approved ? "scenario.approved" : "scenario.rejected", "scenario", scenario.Key, p.Id,
            new { version = number, contentHash = Hash(version), fourEyes = options.FourEyes, request.Justification }, ct: ct);
        await SaveVersionedAsync(ct);
        return await ToDtoAsync(scenario, version, ct);
    }

    public async Task<ScenarioDto> DeprecateAsync(ProjectRef project, string key, DeprecateScenarioRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var scenario = await RequireAsync(p.Id, key, ct);
        scenario.Deprecate(request.Reason);
        await audit.RecordAsync("scenario.deprecated", "scenario", scenario.Key, p.Id, new { request.Reason }, ct: ct);
        await SaveVersionedAsync(ct);
        return await ToDtoAsync(scenario, ct);
    }

    /// <summary>
    /// Deletes a scenario with every version, review and approval (everything added can be
    /// deleted). It leaves the suites and the draft datasets that hold it; the audit log keeps what was deleted and who
    /// did it. Runs keep their results: a run stores its own copy of what it ran. Refused while a published dataset
    /// version holds it, because that version is what release decisions were made on.
    /// </summary>
    public async Task DeleteAsync(ProjectRef project, string key, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var scenario = await RequireAsync(p.Id, key, ct);
        if (await store.PublishedDatasetsWithAsync(scenario.Id, ct) is { Count: > 0 } sets)
            throw new ConflictException("scenario-in-dataset", $"Scenario '{scenario.Key}' is in a published version of test set {string.Join(", ", sets.Select(s => $"'{s}'"))}; delete the test set first.");
        var versions = await store.ScenarioVersionsAsync(scenario.Id, ct);
        store.RemoveScenario(scenario);
        await audit.RecordAsync("scenario.deleted", "scenario", scenario.Key, p.Id, new
        {
            versions[0].Title,
            versions = versions.Count,
            approvedContentHash = versions.FirstOrDefault(v => v.Id == scenario.LatestApprovedVersionId) is { } a ? $"sha256:{Convert.ToHexStringLower(a.ContentHash)}" : null,
        }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>DOMAIN-MODEL §5 "status display".</summary>
    public static string Label(Scenario s, ScenarioVersion current) =>
        s.Status == ScenarioStatus.Deprecated ? "deprecated" : current.State switch
        {
            ScenarioVersionState.Draft when s.LatestApprovedVersionId is not null => "approved-newer-draft",
            ScenarioVersionState.Draft when current.Origin == ScenarioOrigin.Generated && !current.EditedByHuman => "ai-generated-draft",
            ScenarioVersionState.Draft => "draft",
            ScenarioVersionState.InReview => "in-review",
            ScenarioVersionState.Approved => "approved",
            ScenarioVersionState.Rejected => "rejected",
            _ => "superseded",
        };

    /// <summary>Loads a document with the engine's loader: the same validation, normalization and content hash as the CLI.</summary>
    private static (ScenarioContent Content, bool Generated) Load(string text)
    {
        var (_, content, generated) = Read(text);
        return (content, generated);
    }

    /// <summary><see cref="Load"/> with the loaded document (its platform block and content hash), for sync.</summary>
    private static (LoadedScenario Loaded, ScenarioContent Content, bool Generated) Read(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new RequestValidationException("invalid-scenario", "content is required.");
        if (DocumentLoader.DetectKind(text) is not "Scenario")
            throw new RequestValidationException("invalid-scenario", "content must be a kind: Scenario document.");
        var result = DocumentLoader.LoadScenario(text, "content");
        if (!result.Succeeded)
            throw new RequestValidationException("invalid-scenario", string.Join("\n", result.Errors.Take(20).Select(e =>
                $"{(e.Line is { } line ? $"line {line}: " : "")}{e.Code}: {e.Message}{(e.Path.Length > 0 ? $" [{e.Path}]" : "")}")));
        var loaded = result.Value!;
        var doc = loaded.Document;
        var content = new ScenarioContent(doc.Metadata.Key, doc.Spec.Server, doc.Metadata.Title, JsonNamingPolicy.KebabCaseLower.ConvertName(doc.Metadata.Category.ToString()),
            doc.Metadata.Type, doc.Metadata.Priority, loaded.Normalized.ToJsonString(), Convert.FromHexString(loaded.ContentHash["sha256:".Length..]),
            doc.Metadata.Tags, [.. ToolReferences.Of(doc).Select(r => (r.Tool, JsonNamingPolicy.KebabCaseLower.ConvertName(r.Kind.ToString())))]);
        return (loaded, content, loaded.Normalized.ContainsKey("x-generation"));
    }

    /// <summary>The content of an existing version, for a new draft that starts from it.</summary>
    private static ScenarioContent Copy(ScenarioVersion version) => Load(version.Content).Content;

    private async Task RequireSameServerAsync(Scenario scenario, ScenarioContent content, CancellationToken ct)
    {
        var server = await registry.GetServerAsync(scenario.ServerId, ct);
        if (server?.Key != content.Server)
            throw new RequestValidationException("server-changed", $"This scenario targets server '{server?.Key}'; a scenario's server does not change (create a new scenario).");
    }

    private async Task<Scenario> RequireAsync(Guid projectId, string key, CancellationToken ct) =>
        await store.FindScenarioAsync(projectId, key, ct) ?? throw new NotFoundException("scenario-not-found", $"No scenario '{key}'.");

    private async Task<ScenarioVersion> RequireVersionAsync(Scenario scenario, int number, CancellationToken ct) =>
        await store.ScenarioVersionAsync(scenario.Id, number, ct) ?? throw new NotFoundException("version-not-found", $"Scenario '{scenario.Key}' has no version {number}.");

    private async Task<ScenarioVersion> RequireDraftAsync(Scenario scenario, CancellationToken ct)
    {
        var current = scenario.CurrentVersionId is { } id ? await store.ScenarioVersionByIdAsync(id, ct) : null;
        return current is { State: ScenarioVersionState.Draft }
            ? current
            : throw new ConflictException("no-draft", $"Scenario '{scenario.Key}' has no draft: start a new revision.");
    }

    private static byte[] ParseHash(string? value)
    {
        if (value is null || !value.StartsWith("sha256:", StringComparison.Ordinal) || value.Length != 7 + 64)
            throw new RequestValidationException("invalid-content-hash", "contentHash is the reviewed version's sha256:… hash.");
        try
        {
            return Convert.FromHexString(value[7..]);
        }
        catch (FormatException)
        {
            throw new RequestValidationException("invalid-content-hash", "contentHash is the reviewed version's sha256:… hash.");
        }
    }

    private static string Hash(ScenarioVersion v) => "sha256:" + Convert.ToHexStringLower(v.ContentHash);

    private DateTime Now() => clock.GetUtcNow().UtcDateTime;

    /// <summary>Concurrent writers (two editors, a second draft) surface as 412 or 409, never as a lost update or a 500.</summary>
    private async Task SaveVersionedAsync(CancellationToken ct, bool expectedVersionGiven = false)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException("revision-in-progress", "Another draft of this scenario was created at the same time: reload it.");
        }
        catch (ConcurrencyConflictException)
        {
            unitOfWork.DiscardChanges();
            // With If-Match the client's copy is stale (412); without it, another request decided or changed it first (409).
            throw expectedVersionGiven
                ? new PreconditionFailedException("The draft changed since you read it; reload and retry.")
                : new ConflictException("changed-concurrently", "The scenario changed at the same time by another request; reload it.");
        }
    }

    private async Task<ScenarioDto> ToDtoAsync(Scenario s, CancellationToken ct)
    {
        var versions = await store.ScenarioVersionsAsync(s.Id, ct);
        var names = await store.UserNamesAsync([.. versions.Select(v => v.CreatedByUserId)], ct);
        var server = await registry.GetServerAsync(s.ServerId, ct);
        var current = versions.First(v => v.Id == s.CurrentVersionId);
        return new ScenarioDto(s.Key, server?.Key ?? "", ApiEnum.Format(s.Status), Label(s, current), s.DeprecationReason,
            versions.FirstOrDefault(v => v.Id == s.LatestApprovedVersionId)?.VersionNumber,
            [.. versions.Select(v => new ScenarioVersionSummaryDto(v.VersionNumber, ApiEnum.Format(v.State), ApiEnum.Format(v.Origin), v.Title, Hash(v),
                versions.FirstOrDefault(b => b.Id == v.BasedOnVersionId)?.VersionNumber, User(names, v.CreatedByUserId), v.CreatedUtc, v.SubmittedUtc, v.DecidedUtc))]);
    }

    private async Task<ScenarioVersionDto> ToDtoAsync(Scenario s, ScenarioVersion v, CancellationToken ct)
    {
        var reviews = await store.ReviewsAsync(v.Id, ct);
        var decision = await store.DecisionAsync(v.Id, ct);
        var basedOn = v.BasedOnVersionId is { } b ? await store.ScenarioVersionByIdAsync(b, ct) : null;
        var names = await store.UserNamesAsync([v.CreatedByUserId, v.LastEditedByUserId, .. reviews.Select(r => r.ReviewerId), .. decision is null ? [] : new[] { decision.DecidedByUserId }], ct);
        return new ScenarioVersionDto(s.Key, v.VersionNumber, ApiEnum.Format(v.State), ApiEnum.Format(v.Origin), v.Category, v.Type, v.Priority, v.Title, Hash(v),
            JsonNode.Parse(v.Content)!.AsObject(), basedOn?.VersionNumber, User(names, v.CreatedByUserId), User(names, v.LastEditedByUserId), v.EditedByHuman,
            v.CreatedUtc, v.SubmittedUtc, v.DecidedUtc, [.. v.Tags.Select(t => t.Tag).Order(StringComparer.Ordinal)],
            [.. v.ToolRefs.OrderBy(r => r.ToolName, StringComparer.Ordinal).ThenBy(r => r.RefKind, StringComparer.Ordinal).Select(r => new ToolRefDto(r.ToolName, r.RefKind))],
            [.. reviews.Select(r => new ReviewDto(User(names, r.ReviewerId), ApiEnum.Format(r.Decision), r.Comment, r.CreatedUtc))],
            decision is null ? null : new DecisionDto(ApiEnum.Format(decision.Decision), User(names, decision.DecidedByUserId), decision.DecidedUtc,
                "sha256:" + Convert.ToHexStringLower(decision.ApprovedContentHash), decision.Justification),
            Versions.ETag(v.RowVersion));
    }

    private static UserRefDto User(IReadOnlyDictionary<Guid, string> names, Guid id) => new(id, names.GetValueOrDefault(id, "?"));
}
