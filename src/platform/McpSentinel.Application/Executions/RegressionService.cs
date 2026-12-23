using System.Text.Json;
using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Domain.Common;
using McpSentinel.Domain.Execution;
using McpSentinel.Evaluation;
using McpSentinel.Evaluation.Regression;

namespace McpSentinel.Application.Executions;

/// <summary>
/// Central regression (EVALUATION-SPEC §11, DOMAIN-MODEL §7): baselines of golden datasets, the comparisons the finalizer
/// stored (<see cref="ExecutionAssessment"/>), and comparisons computed on request. The comparison itself is the engine's <see cref="RegressionComparer"/>: the platform and <c>sentinel compare</c>
/// give the same result for the same two runs.
/// </summary>
public sealed class RegressionService(IRegressionStore store, IResultStore resultStore, IExecutionStore executions, Datasets.IDatasetStore datasets, Scenarios.IScenarioStore users,
    ComparableRuns runs, ProjectService projects, IUnitOfWork unitOfWork, TimeProvider clock, Audit.AuditLog audit)
{
    public async Task<BaselineDto> PromoteAsync(Caller caller, ProjectRef project, string datasetKey, PromoteBaselineRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var dataset = await datasets.FindDatasetAsync(p.Id, datasetKey, ct) ?? throw new NotFoundException("dataset-not-found", $"No dataset '{datasetKey}'.");
        var tag = string.IsNullOrWhiteSpace(request.Tag) ? Baseline.DefaultTag : request.Tag;
        var execution = await executions.GetExecutionAsync(p.Id, request.Execution, ct)
                        ?? throw new NotFoundException("execution-not-found", "No such execution.");
        if (await store.DatasetOfExecutionAsync(execution.Id, ct) != dataset.Id)
            throw new ConflictException("not-a-dataset-run", $"The execution did not run a version of dataset '{dataset.Key}'.");
        if (execution.Status != ExecutionStatus.Completed)
            throw new ConflictException("execution-not-completed", "Only a completed execution becomes a baseline.");
        if (execution.Verdict == ExecutionVerdict.Errored)
            throw new ConflictException("execution-errored", "An errored run measures the infrastructure, not the server: it does not become a baseline.");

        var active = await store.ActiveBaselineAsync(dataset.Id, tag, ct);
        if (active?.ExecutionId == execution.Id)
            throw new ConflictException("already-baseline", $"The execution already is the '{tag}' baseline of '{dataset.Key}'.");
        var now = clock.GetUtcNow().UtcDateTime;
        active?.Replace(now);
        var baseline = Baseline.Promote(p.Id, dataset.Id, execution.Id, tag, caller.UserId, now);
        store.Add(baseline);
        await audit.RecordAsync("baseline.promoted", "dataset", dataset.Key, p.Id,
            new { tag, execution = execution.Id, replaced = active?.ExecutionId, verdict = execution.Verdict?.ToString() }, ct: ct);
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is DuplicateKeyException or ConcurrencyConflictException)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException("changed-concurrently", $"Another baseline of '{dataset.Key}' was promoted at the same time; reload and retry.");
        }

        return (await ToDtosAsync(dataset, [baseline], ct)).Single();
    }

    public async Task<IReadOnlyList<BaselineDto>> BaselinesAsync(ProjectRef project, string datasetKey, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var dataset = await datasets.FindDatasetAsync(p.Id, datasetKey, ct) ?? throw new NotFoundException("dataset-not-found", $"No dataset '{datasetKey}'.");
        return await ToDtosAsync(dataset, await store.BaselinesAsync(dataset.Id, ct), ct);
    }

    /// <summary>The comparisons stored for an execution (one per evaluation revision and baseline run), newest first.</summary>
    public async Task<IReadOnlyList<RegressionComparisonDto>> ComparisonsAsync(ProjectRef project, Guid executionId, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        _ = await executions.GetExecutionAsync(p.Id, executionId, ct) ?? throw new NotFoundException("execution-not-found", "No such execution.");
        return [.. (await store.ComparisonsAsync(executionId, ct)).Select(c => ToDto(c.Id, c.ExecutionId, c.BaselineExecutionId, c.EvaluationRevision,
            c.BaselineId, c.CreatedUtc, JsonSerializer.Deserialize<RegressionResult>(c.Result, EvaluationJson.Options)!))];
    }

    /// <summary>
    /// Compares two completed executions of the project now, without storing the result (any two runs: the comparability
    /// statement says what differs and whether the comparison is confounded).
    /// </summary>
    public async Task<RegressionComparisonDto> CompareAsync(ProjectRef project, Guid executionId, Guid baselineExecutionId, string? intendedDimension,
        CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        if (executionId == baselineExecutionId) throw new RequestValidationException("same-execution", "An execution is not compared with itself.");
        var current = await CompletedAsync(p.Id, executionId, ct);
        var baseline = await CompletedAsync(p.Id, baselineExecutionId, ct);
        var result = RegressionComparer.Compare(await runs.BuildAsync(baseline, ct), await runs.BuildAsync(current, ct),
            new RegressionOptions { IntendedDimension = Dimension(intendedDimension) });
        return ToDto(null, current.Id, baseline.Id, current.EvaluationRevision, null, null, result);
    }

    /// <summary>
    /// The dataset's completed runs, oldest first (at most <paramref name="limit"/>, the newest ones), optionally in one
    /// environment: the points of its quality trend, each with the execution-scope metrics of its latest evaluation.
    /// </summary>
    public async Task<DatasetTrendDto> TrendAsync(ProjectRef project, string datasetKey, string? environment, int? limit, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var dataset = await datasets.FindDatasetAsync(p.Id, datasetKey, ct) ?? throw new NotFoundException("dataset-not-found", $"No dataset '{datasetKey}'.");
        var versions = (await datasets.DatasetVersionsAsync(dataset.Id, ct)).ToDictionary(v => v.Id, v => v.VersionNumber);
        var points = new List<TrendPointDto>();
        foreach (var e in await store.CompletedDatasetExecutionsAsync(dataset.Id, Math.Clamp(limit ?? 50, 1, 200) * (environment is null ? 1 : 4), ct))
        {
            var manifest = System.Text.Json.Nodes.JsonNode.Parse(e.Manifest)!;
            var env = manifest["server"]!["environment"]!.GetValue<string>();
            if (environment is not null && env != environment) continue;
            var scenarios = await resultStore.ScenarioResultsAsync(e.Id, e.EvaluationRevision, ct);
            var metrics = (await resultStore.MetricValuesAsync(e.Id, e.EvaluationRevision, ct)).Where(m => m.ScopeType == MetricScope.Execution)
                .GroupBy(m => m.MetricKey, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
            points.Add(new TrendPointDto(e.Id, e.CompletedUtc ?? e.CreatedUtc, versions.GetValueOrDefault(e.DatasetVersionId!.Value), env, ComparableRuns.ServerVersion(e.CiContext),
                e.Verdict is { } v ? ApiEnum.Format(v) : null, e.GateVerdict is { } g ? ApiEnum.Format(g) : null, scenarios.Count,
                scenarios.Count(s => s.Verdict == Domain.Execution.ItemOutcome.Passed), metrics));
            if (points.Count >= Math.Clamp(limit ?? 50, 1, 200)) break;
        }

        return new DatasetTrendDto(dataset.Key, [.. points.OrderBy(x => x.CompletedUtc)]);
    }

    private async Task<Execution> CompletedAsync(Guid projectId, Guid executionId, CancellationToken ct)
    {
        var execution = await executions.GetExecutionAsync(projectId, executionId, ct) ?? throw new NotFoundException("execution-not-found", "No such execution.");
        return execution.Status == ExecutionStatus.Completed
            ? execution
            : throw new ConflictException("execution-not-completed", "Only completed executions are compared.");
    }

    private static string? Dimension(string? value) => value switch
    {
        null or "" => null,
        "server" or "model" or "environment" => value,
        _ => throw new RequestValidationException("invalid-dimension", "intended is one of server, model, environment."),
    };

    private async Task<IReadOnlyList<BaselineDto>> ToDtosAsync(Domain.Datasets.GoldenDataset dataset, IReadOnlyList<Baseline> baselines, CancellationToken ct)
    {
        var versions = (await datasets.DatasetVersionsAsync(dataset.Id, ct)).ToDictionary(v => v.Id, v => v.VersionNumber);
        var names = await users.UserNamesAsync([.. baselines.Select(b => b.PromotedByUserId).Distinct()], ct);
        var result = new List<BaselineDto>();
        foreach (var b in baselines)
        {
            var execution = await executions.GetExecutionAsync(b.ProjectId, b.ExecutionId, ct);
            int? number = execution?.DatasetVersionId is { } v && versions.TryGetValue(v, out var n) ? n : null;
            result.Add(new BaselineDto(b.Id, dataset.Key, b.Tag, b.ExecutionId, number, execution?.Verdict is { } verdict ? ApiEnum.Format(verdict) : null,
                new UserRefDto(b.PromotedByUserId, names.GetValueOrDefault(b.PromotedByUserId, "?")), b.PromotedUtc, b.Active, b.ReplacedUtc));
        }

        return result;
    }

    private static RegressionComparisonDto ToDto(Guid? id, Guid execution, Guid baselineExecution, int revision, Guid? baseline, DateTime? createdUtc,
        RegressionResult r) => new(id, execution, baselineExecution, revision, baseline, createdUtc,
        new ComparabilityDto([.. r.Comparability.Differences.Select(d => new DimensionDifferenceDto(d.Dimension, d.Primary, d.Baseline, d.Current))],
            r.Comparability.IntendedDimension, r.Comparability.Confounded, r.Comparability.Statement),
        new RegressionCountsDto(r.Counts.Matched, r.Counts.NewFailures, r.Counts.SignificantNewFailures, r.Counts.Resolved, r.Counts.PersistentFailures,
            r.Counts.Stable, r.Counts.Added, r.Counts.Removed, r.Counts.Inconclusive, r.Counts.TestChanged, r.Counts.BreakingCatalogChanges),
        [.. r.Scenarios.Select(s => new ScenarioComparisonDto(s.Key, s.Target, ApiEnum.Format(s.Classification), ApiEnum.Format(s.Confidence),
            s.BaselineVerdict is { } bv ? ApiEnum.Format(bv) : null, s.CurrentVerdict is { } cv ? ApiEnum.Format(cv) : null, s.BaselinePassRate,
            s.CurrentPassRate, s.BaselineTrials, s.CurrentTrials, s.PValue, s.FailureCategoriesChanged, s.Note))],
        [.. r.Findings.Select(f => new RegressionFindingDto(ApiEnum.Format(f.Kind), f.Subject, f.Description, f.Degradation))],
        [.. r.Catalog.Select(c => new RegressionCatalogDto(c.Server, [.. c.Changes.Select(x => new RegressionCatalogChangeDto(ApiEnum.Format(x.Kind), x.Tool, x.Description))],
            c.AffectedScenarios))]);
}
