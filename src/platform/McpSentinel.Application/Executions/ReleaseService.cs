using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Domain.Execution;
using McpSentinel.Scenarios.Json;

namespace McpSentinel.Application.Executions;

/// <summary>
/// Release Readiness and sign-off (USER-WORKFLOWS §7, DOMAIN-MODEL §8): what the evidence runs of a server version show,
/// which issues block an approval, and the person's append-only decision on exactly the readiness they reviewed.
/// </summary>
public sealed class ReleaseService(IReleaseStore store, Registry.IRegistryStore registry, ExecutionService executions, GateService gates,
    RegressionService regressions, TriageService triage, Scenarios.CoverageService coverage, Scenarios.IScenarioStore users, ProjectService projects,
    IUnitOfWork unitOfWork, TimeProvider clock, Audit.AuditLog audit)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The version labels the server's completed runs carry, newest first, with the latest decision on each.</summary>
    public async Task<IReadOnlyList<ReleaseVersionDto>> VersionsAsync(ProjectRef project, string serverKey, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var server = await RequireServerAsync(p.Id, serverKey, ct);
        var environments = (await registry.ServerEnvironmentsAsync(server.Id, ct)).Select(e => e.Id).ToList();
        var decisions = (await store.AssessmentsAsync(p.Id, server.Id, null, ct)).GroupBy(a => a.VersionLabel).ToDictionary(g => g.Key, g => g.First());
        return [.. (await store.VersionLabelsAsync(p.Id, environments, ct)).Select(v => new ReleaseVersionDto(v.Version, v.Runs, v.LatestUtc,
            decisions.TryGetValue(v.Version, out var d) ? ApiEnum.Format(d.Decision) : null, decisions.GetValueOrDefault(v.Version)?.DecidedUtc))];
    }

    /// <summary>The readiness of a version now, with the hash a decision must name.</summary>
    public async Task<ReleaseReadinessDto> ReadinessAsync(ProjectRef project, string serverKey, string version, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var server = await RequireServerAsync(p.Id, serverKey, ct);
        return await ComputeAsync(project, p.Id, server, Label(version), ct);
    }

    public async Task<ReleaseAssessmentDto> DecideAsync(Caller caller, ProjectRef project, string serverKey, ReleaseDecisionRequest request, CancellationToken ct)
    {
        AccessEvaluator.RequireInteractive(caller);   // a person signs off, never an API token
        var p = await projects.RequireActiveAsync(project, ct);
        var server = await RequireServerAsync(p.Id, serverKey, ct);
        var version = Label(request.Version);
        var decision = ApiEnum.Parse<ReleaseDecision>(request.Decision, "Decision");
        if (string.IsNullOrWhiteSpace(request.Justification)) throw new RequestValidationException("justification-required", "A decision needs a justification.");

        var readiness = await ComputeAsync(project, p.Id, server, version, ct);
        if (request.ReadinessHash != readiness.ReadinessHash)
            throw new ConflictException("readiness-changed", "The evidence changed since it was reviewed: reload the readiness and decide again.");

        var waivers = (request.Waivers ?? []).ToList();
        switch (decision)
        {
            case ReleaseDecision.Approved when readiness.Recommendation == "no-evidence":
            case ReleaseDecision.ApprovedWithWaiver when readiness.Recommendation == "no-evidence":
                throw new ConflictException("no-evidence", $"No completed run carries version '{version}': there is nothing to approve.");
            case ReleaseDecision.Approved when readiness.BlockingIssues.Count > 0:
                throw new ConflictException("not-ready", "Blocking issues remain: approve with a waiver for each, or reject.");
            case ReleaseDecision.Approved or ReleaseDecision.Rejected when waivers.Count > 0:
                throw new RequestValidationException("waivers-not-allowed", "Only an approval with waiver names waivers.");
            case ReleaseDecision.ApprovedWithWaiver when readiness.BlockingIssues.Count == 0:
                throw new RequestValidationException("nothing-to-waive", "Nothing blocks this version: approve it without a waiver.");
            case ReleaseDecision.ApprovedWithWaiver:
                var blocking = readiness.BlockingIssues.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
                if (waivers.FirstOrDefault(w => !blocking.Contains(w.Issue)) is { } unknown)
                    throw new RequestValidationException("unknown-issue", $"'{unknown.Issue}' is not a blocking issue of this version.");
                if (waivers.Any(w => string.IsNullOrWhiteSpace(w.Reason) || w.Reason.Length > 2000))
                    throw new RequestValidationException("waiver-reason-required", "Every waiver needs a reason (at most 2000 characters).");
                var missing = blocking.Except(waivers.Select(w => w.Issue), StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                if (missing.Count > 0) throw new RequestValidationException("waiver-missing", $"Waive every blocking issue: {string.Join(", ", missing)}.");
                break;
        }

        var evidence = JsonSerializer.SerializeToNode(readiness, Json)!.AsObject();
        var assessment = ReleaseAssessment.Record(p.Id, server.Id, version, decision, request.Justification,
            new JsonObject { ["waivers"] = JsonSerializer.SerializeToNode(waivers.Select(w => new ReleaseWaiverDto(w.Issue, w.Reason.Trim())), Json) }.ToJsonString(),
            evidence.ToJsonString(), Convert.FromHexString(readiness.ReadinessHash["sha256:".Length..]), caller.UserId, clock.GetUtcNow().UtcDateTime);
        store.Add(assessment);
        await audit.RecordAsync("release.assessed", "server", server.Key, p.Id, new
        {
            version, decision = ApiEnum.Format(decision), readiness = readiness.ReadinessHash, readiness.Recommendation,
            waived = waivers.Select(w => w.Issue), runs = readiness.Runs.Select(r => r.Execution),
        }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return (await ToDtosAsync(server.Key, [assessment], withEvidence: true, ct)).Single();
    }

    public async Task<IReadOnlyList<ReleaseAssessmentDto>> AssessmentsAsync(ProjectRef project, string serverKey, string? version, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var server = await RequireServerAsync(p.Id, serverKey, ct);
        return await ToDtosAsync(server.Key, await store.AssessmentsAsync(p.Id, server.Id, version is null ? null : Label(version), ct), withEvidence: false, ct);
    }

    public async Task<ReleaseAssessmentDto> AssessmentAsync(ProjectRef project, string serverKey, Guid assessmentId, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var server = await RequireServerAsync(p.Id, serverKey, ct);
        var assessment = (await store.AssessmentsAsync(p.Id, server.Id, null, ct)).FirstOrDefault(a => a.Id == assessmentId)
                         ?? throw new NotFoundException("assessment-not-found", "No such release assessment.");
        return (await ToDtosAsync(server.Key, [assessment], withEvidence: true, ct)).Single();
    }

    /// <summary>
    /// The latest completed run per source and environment is the evidence (a rerun replaces an earlier run). Blocking:
    /// a failed or inconclusive gate, an ungated run that did not pass, breaking catalog changes, a suite run that is not
    /// all approved, and no gated run at all.
    /// </summary>
    private async Task<ReleaseReadinessDto> ComputeAsync(ProjectRef project, Guid projectId, Domain.Registry.McpServer server, string version, CancellationToken ct)
    {
        var environments = (await registry.ServerEnvironmentsAsync(server.Id, ct)).Select(e => e.Id).ToList();
        var all = await store.ExecutionsOfVersionAsync(projectId, environments, version, ct);
        var runs = new List<ReleaseRunDto>();
        var superseded = new List<Guid>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var issues = new List<ReleaseIssueDto>();
        var scenarios = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in all)
        {
            var dto = await executions.GetAsync(project, e.Id, ct);
            var source = dto.Source switch
            {
                { Kind: "dataset" } s => $"dataset {s.Key} v{s.Version}{(s.Label is null ? "" : $" ({s.Label})")}",
                { Kind: "suite" } s => $"suite {s.Key}",
                _ => "ad-hoc",
            };
            var identity = $"{dto.Source?.Kind ?? "ad-hoc"}:{dto.Source?.Key}:{dto.Environment}";
            if (!seen.Add(identity))
            {
                superseded.Add(e.Id);
                continue;
            }

            var results = await executions.ResultsAsync(project, e.Id, ct);
            foreach (var s in results.Scenarios) scenarios.Add(s.Scenario);
            var targets = results.Scenarios.GroupBy(s => s.ModelConfiguration ?? "no model", StringComparer.Ordinal)
                .Select(g => new ReleaseTargetDto(g.Key, g.Count(), g.Count(s => s.Verdict == "passed"), g.Count(s => s.Verdict == "failed"), g.Count(s => s.Verdict == "errored")))
                .ToList();
            var gate = (await gates.EvaluationsAsync(project, e.Id, ct)).FirstOrDefault();
            var comparison = (await regressions.ComparisonsAsync(project, e.Id, ct)).FirstOrDefault();
            var breaking = comparison?.Catalog.SelectMany(c => c.Changes.Where(x => x.Kind == "breaking").Select(x => $"{c.Server}: {x.Tool} — {x.Description}")).ToList() ?? [];
            var allApproved = dto.Source?.AllApproved ?? false;
            runs.Add(new ReleaseRunDto(e.Id, source, dto.Environment, dto.Verdict, dto.GateVerdict, gate is null ? null : $"{gate.Policy} v{gate.PolicyVersion}",
                allApproved || dto.Source?.Kind == "dataset", e.CompletedUtc, targets,
                gate is null ? [] : [.. gate.Rules.Where(r => r.Blocking && r.Status != "passed")],
                comparison is null ? null : new ReleaseRegressionDto(comparison.BaselineExecution, comparison.Comparability.Statement, comparison.Comparability.Confounded,
                    comparison.Counts.NewFailures, comparison.Counts.SignificantNewFailures, comparison.Counts.Resolved, comparison.Counts.BreakingCatalogChanges,
                    [.. comparison.Scenarios.Where(s => s.Classification == "new-failure").Select(s => s.Target is null ? s.Scenario : $"{s.Scenario} [{s.Target}]")],
                    breaking)));

            if (dto.GateVerdict is "failed" or "inconclusive")
                issues.Add(new($"gate:{e.Id}", "gate", gate is null
                    ? $"{source} on {dto.Environment}: quality gate {dto.GateVerdict} (no evaluation was stored)."
                    : $"{source} on {dto.Environment}: quality gate {gate.Policy} v{gate.PolicyVersion} {dto.GateVerdict} — {gate.Reason}"));
            else if (dto.GateVerdict is null && dto.Verdict != "passed")
                issues.Add(new($"run:{e.Id}", "run", $"{source} on {dto.Environment}: the run {dto.Verdict} and is not gated."));
            if (breaking.Count > 0)
                issues.Add(new($"catalog:{e.Id}", "catalog", $"{source} on {dto.Environment}: {breaking.Count} breaking tool catalog change(s): {string.Join("; ", breaking.Take(5))}"));
            if (dto.Source?.Kind == "suite" && !allApproved)
                issues.Add(new($"unapproved:{e.Id}", "unapproved", $"{source} on {dto.Environment}: runs scenario versions that are not all approved."));
        }

        if (runs.Count > 0 && runs.All(r => r.GateVerdict is null))
            issues.Insert(0, new("gate:none", "gate", "No evidence run is gated by a quality gate policy."));
        var open = (await triage.ListAsync(project, null, includeResolved: false, ct)).Where(t => scenarios.Contains(t.Scenario)).ToList();
        ReleaseCoverageDto? summary = null;
        var c = await coverage.GetAsync(project, server.Key, ct);
        summary = new ReleaseCoverageDto(c.CatalogHash, c.Tools.Count, c.Tools.Count(t => t.Approved.Count > 0), c.Requirements.Count, c.Unlinked.Count);

        var readiness = new ReleaseReadinessDto(server.Key, version, runs.Count == 0 ? "no-evidence" : issues.Count == 0 ? "ready" : "not-ready", issues, runs,
            superseded, open, summary);
        return readiness with { ReadinessHash = JsonCanonicalizer.Hash(JsonSerializer.SerializeToNode(readiness with { ReadinessHash = "" }, Json)) };
    }

    private async Task<List<ReleaseAssessmentDto>> ToDtosAsync(string serverKey, IReadOnlyList<ReleaseAssessment> assessments, bool withEvidence, CancellationToken ct)
    {
        var names = await users.UserNamesAsync([.. assessments.Select(a => a.DecidedByUserId).Distinct()], ct);
        return [.. assessments.Select(a => new ReleaseAssessmentDto(a.Id, serverKey, a.VersionLabel, ApiEnum.Format(a.Decision), a.Justification,
            JsonNode.Parse(a.Waivers)!["waivers"]?.Deserialize<List<ReleaseWaiverDto>>(Json) ?? [], "sha256:" + Convert.ToHexStringLower(a.EvidenceHash),
            new UserRefDto(a.DecidedByUserId, names.GetValueOrDefault(a.DecidedByUserId, "?")), a.DecidedUtc)
        {
            Evidence = withEvidence ? JsonSerializer.Deserialize<ReleaseReadinessDto>(a.Evidence, Json) : null,
        })];
    }

    private async Task<Domain.Registry.McpServer> RequireServerAsync(Guid projectId, string key, CancellationToken ct) =>
        await registry.FindServerAsync(projectId, key, ct) ?? throw new NotFoundException("server-not-found", $"No server '{key}'.");

    private static string Label(string? version) =>
        string.IsNullOrWhiteSpace(version) || version.Length > 100
            ? throw new RequestValidationException("version-required", "Name the server version (1–100 characters).")
            : version.Trim();
}
