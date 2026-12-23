using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Datasets;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Domain.Common;
using McpSentinel.Domain.Execution;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Application.Executions;

/// <summary>
/// Quality gate policies (EVALUATION-SPEC §13, SCENARIO-FORMAT §12.1): versioned per project, one project default,
/// overridable per dataset. Documents are validated with the engine's loader — the same rules as <c>sentinel run --gate</c>.
/// </summary>
public sealed class GateService(IGateStore store, IExecutionStore executions, IRegressionStore regressions, Datasets.IDatasetStore datasets, Datasets.DatasetService datasetService,
    Scenarios.IScenarioStore users, ProjectService projects, IUnitOfWork unitOfWork, TimeProvider clock, Audit.AuditLog audit)
{
    public async Task<IReadOnlyList<GatePolicySummaryDto>> ListAsync(ProjectRef project, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        return [.. (await store.ListPoliciesAsync(p.Id, ct)).Select(x => new GatePolicySummaryDto(x.Key, x.Title, x.LatestVersionNumber, x.IsProjectDefault))];
    }

    public async Task<GatePolicyDto> GetAsync(ProjectRef project, string key, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        return await ToDtoAsync(p.Id, await RequireAsync(p.Id, key, ct), ct);
    }

    public async Task<GatePolicyVersionDto> GetVersionAsync(ProjectRef project, string key, int number, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var policy = await RequireAsync(p.Id, key, ct);
        var version = await store.PolicyVersionAsync(policy.Id, number, ct)
                      ?? throw new NotFoundException("version-not-found", $"Policy '{key}' has no version {number}.");
        return await ToDtoAsync(policy, version, ct);
    }

    public async Task<GatePolicyDto> CreateAsync(Caller caller, ProjectRef project, GatePolicyContentRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var document = Load(request.Content);
        if (await store.FindPolicyAsync(p.Id, document.Metadata.Key, ct) is not null)
            throw new ConflictException("policy-exists", $"Policy '{document.Metadata.Key}' exists: add a version to it.");
        var now = clock.GetUtcNow().UtcDateTime;
        var policy = QualityGatePolicy.Create(p.Id, document.Metadata.Key, Title(document), now);
        var version = policy.NewVersion(Title(document), request.Content, caller.UserId, now);
        store.Add(policy);
        store.Add(version);
        await audit.RecordAsync("gate-policy.created", "gate-policy", policy.Key, p.Id, new { version = 1, contentHash = Hex(version.ContentHash) }, ct: ct);
        await SaveAsync(ct, ("policy-exists", $"Policy '{policy.Key}' exists: add a version to it."));
        return await ToDtoAsync(p.Id, policy, ct);
    }

    public async Task<GatePolicyDto> NewVersionAsync(Caller caller, ProjectRef project, string key, GatePolicyContentRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var policy = await RequireAsync(p.Id, key, ct);
        var document = Load(request.Content);
        if (document.Metadata.Key != policy.Key)
            throw new RequestValidationException("key-mismatch", $"The document's metadata.key is '{document.Metadata.Key}', not '{policy.Key}'.");
        var hash = QualityGatePolicyVersion.HashOf(request.Content);
        var latest = await store.PolicyVersionAsync(policy.Id, policy.LatestVersionNumber, ct);
        if (latest is not null && latest.ContentHash.AsSpan().SequenceEqual(hash))
            throw new ConflictException("no-change", $"Version {latest.VersionNumber} of '{policy.Key}' already has this content.");
        var version = policy.NewVersion(Title(document), request.Content, caller.UserId, clock.GetUtcNow().UtcDateTime);
        store.Add(version);
        await audit.RecordAsync("gate-policy.versioned", "gate-policy", policy.Key, p.Id, new { version = version.VersionNumber, contentHash = Hex(hash) }, ct: ct);
        await SaveAsync(ct);
        return await ToDtoAsync(p.Id, policy, ct);
    }

    public async Task<GatePolicyDto> SetProjectDefaultAsync(ProjectRef project, string key, SetProjectDefaultGateRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var policy = await RequireAsync(p.Id, key, ct);
        if (request.Default)
        {
            if (await store.ProjectDefaultPolicyAsync(p.Id, ct) is { } current && current.Id != policy.Id) current.MakeProjectDefault(false);
            policy.MakeProjectDefault(true);
        }
        else
        {
            policy.MakeProjectDefault(false);
        }

        await audit.RecordAsync("gate-policy.project-default", "gate-policy", policy.Key, p.Id, new { request.Default }, ct: ct);
        await SaveAsync(ct);
        return await ToDtoAsync(p.Id, policy, ct);
    }

    public async Task<DatasetDto> SetDatasetGateAsync(ProjectRef project, string datasetKey, SetDatasetGateRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var dataset = await datasets.FindDatasetAsync(p.Id, datasetKey, ct) ?? throw new NotFoundException("dataset-not-found", $"No dataset '{datasetKey}'.");
        var policy = request.Policy is { } key ? await RequireAsync(p.Id, key, ct) : null;
        dataset.SetGatePolicy(policy?.Id);
        await audit.RecordAsync("dataset.gate-set", "dataset", dataset.Key, p.Id, new { policy = policy?.Key }, ct: ct);
        await SaveAsync(ct);
        return await datasetService.GetAsync(project, datasetKey, ct);
    }

    /// <summary>The gate evaluations of an execution, newest revision first.</summary>
    public async Task<IReadOnlyList<GateEvaluationDto>> EvaluationsAsync(ProjectRef project, Guid executionId, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        _ = await executions.GetExecutionAsync(p.Id, executionId, ct) ?? throw new NotFoundException("execution-not-found", "No such execution.");
        var baselines = (await regressions.ComparisonsAsync(executionId, ct)).ToDictionary(c => c.Id, c => c.BaselineExecutionId);
        var result = new List<GateEvaluationDto>();
        foreach (var g in await store.GateEvaluationsAsync(executionId, ct))
        {
            var (policy, version) = await PolicyOfVersionAsync(g.PolicyVersionId, ct);
            Guid? baseline = g.ComparisonId is { } c && baselines.TryGetValue(c, out var b) ? b : null;
            result.Add(new GateEvaluationDto(g.EvaluationRevision, policy.Key, version.VersionNumber, ApiEnum.Format(g.Verdict), g.Reason, baseline, g.CreatedUtc,
                [.. g.Rules.OrderBy(r => r.Ordinal).Select(r => new GateRuleResultDto(r.RuleId, r.Metric, r.Condition, r.Scope, r.Blocking, r.Status, r.Actual, r.Detail))]));
        }

        return result;
    }

    /// <summary>A stored version as the engine evaluates it: named <c>key@version</c> by the platform's number.</summary>
    public static QualityGatePolicyDocument Document(QualityGatePolicy policy, QualityGatePolicyVersion version)
    {
        var document = Load(version.Content);
        return document with { Metadata = document.Metadata with { Key = policy.Key, Version = version.VersionNumber } };
    }

    internal async Task<(QualityGatePolicy Policy, QualityGatePolicyVersion Version)> PolicyOfVersionAsync(Guid versionId, CancellationToken ct)
    {
        var version = await store.GetPolicyVersionAsync(versionId, ct) ?? throw new InvalidOperationException("The gate policy version does not exist.");
        var policy = await store.GetPolicyAsync(version.PolicyId, ct) ?? throw new InvalidOperationException("The gate policy does not exist.");
        return (policy, version);
    }

    private static QualityGatePolicyDocument Load(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) throw new RequestValidationException("invalid-policy", "Send the policy document as content.");
        var loaded = DocumentLoader.LoadQualityGatePolicy(content, "policy");
        return loaded.Succeeded
            ? loaded.Value!
            : throw new RequestValidationException("invalid-policy", string.Join("\n", loaded.Errors.Take(20)));
    }

    private static string Title(QualityGatePolicyDocument document) => string.IsNullOrWhiteSpace(document.Metadata.Title) ? document.Metadata.Key : document.Metadata.Title;

    private static string Hex(byte[] hash) => "sha256:" + Convert.ToHexStringLower(hash);

    private async Task<QualityGatePolicy> RequireAsync(Guid projectId, string key, CancellationToken ct) =>
        await store.FindPolicyAsync(projectId, key, ct) ?? throw new NotFoundException("gate-policy-not-found", $"No quality gate policy '{key}'.");

    private async Task<GatePolicyDto> ToDtoAsync(Guid projectId, QualityGatePolicy policy, CancellationToken ct)
    {
        var versions = await store.PolicyVersionsAsync(policy.Id, ct);
        var gated = (await datasets.ListDatasetsAsync(projectId, ct)).Where(d => d.GatePolicyId == policy.Id).Select(d => d.Key).Order(StringComparer.Ordinal);
        return new GatePolicyDto(policy.Key, policy.Title, policy.IsProjectDefault, [.. gated], await ToDtoAsync(policy, versions[0], ct),
            [.. versions.Select(v => v.VersionNumber)]);
    }

    private async Task<GatePolicyVersionDto> ToDtoAsync(QualityGatePolicy policy, QualityGatePolicyVersion version, CancellationToken ct)
    {
        var names = await users.UserNamesAsync([version.CreatedByUserId], ct);
        return new GatePolicyVersionDto(policy.Key, version.VersionNumber, Title(Load(version.Content)), version.Content, Hex(version.ContentHash),
            new UserRefDto(version.CreatedByUserId, names.GetValueOrDefault(version.CreatedByUserId, "?")), version.CreatedUtc);
    }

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
        catch (Exception ex) when (ex is DuplicateKeyException or ConcurrencyConflictException)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException("changed-concurrently", "The policy changed at the same time by another request; reload it.");
        }
    }
}
