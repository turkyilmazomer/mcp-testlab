using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Domain.Execution;
using McpSentinel.Evaluation;
using McpSentinel.Evaluation.Gates;
using McpSentinel.Evaluation.Regression;
using Microsoft.Extensions.Logging;
using DomainGateVerdict = McpSentinel.Domain.Execution.GateVerdict;

namespace McpSentinel.Application.Executions;

/// <summary>
/// What the finalizer adds to a finalized execution inside its transaction (ARCHITECTURE §8.2 "finalize"): the regression
/// comparison with the baseline pinned at creation (EVALUATION-SPEC §11) and the quality gate of the pinned policy version
/// (§13), both computed by the engine — <see cref="RegressionComparer"/> and <see cref="QualityGateEvaluator"/> — on the
/// run as <see cref="ComparableRuns"/> reads it, exactly as <c>sentinel run --baseline --gate</c> does on a report.
/// </summary>
public sealed class ExecutionAssessment(IRegressionStore regressions, IGateStore gates, IExecutionStore executions, ComparableRuns runs, TimeProvider clock,
    ILogger<ExecutionAssessment> logger, Registry.ICatalogStore catalog, Registry.IRegistryStore registry)
{
    /// <summary>
    /// A comparison that fails is logged and left out (a gate rule that needs it then has no data and makes the gate
    /// inconclusive). A gate that cannot be evaluated is inconclusive — never passed. Neither fails finalization.
    /// </summary>
    public async Task AssessAsync(Execution execution, CancellationToken ct)
    {
        await TrackServerVersionAsync(execution, ct);

        var manifest = JsonNode.Parse(execution.Manifest)!;
        var baselineNode = manifest["baseline"] as JsonObject;
        var gateNode = manifest["gate"] as JsonObject;
        if (baselineNode is null && gateNode is null) return;
        var now = clock.GetUtcNow().UtcDateTime;

        ComparableRun? current = null;
        RegressionResult? regression = null;
        RegressionComparison? comparison = null;
        try
        {
            current = await runs.BuildAsync(execution, ct);
            if (baselineNode is not null)
            {
                var baselineId = baselineNode["execution"]!.GetValue<Guid>();
                var baseline = await executions.GetExecutionAsync(execution.ProjectId, baselineId, ct)
                               ?? throw new InvalidOperationException($"Baseline execution {baselineId} does not exist.");
                regression = RegressionComparer.Compare(await runs.BuildAsync(baseline, ct), current);
                comparison = RegressionComparison.Record(execution.Id, baseline.Id, execution.EvaluationRevision, baselineNode["id"]?.GetValue<Guid>(),
                    regression.Comparability.IntendedDimension, regression.Comparability.Confounded, Truncate(regression.Comparability.Statement, 1000),
                    regression.Counts.Matched, regression.Counts.NewFailures, regression.Counts.SignificantNewFailures,
                    JsonSerializer.Serialize(regression, EvaluationJson.Options),
                    regression.Findings.Select(f => (ApiEnum.Format(f.Kind), f.Subject, f.Description, f.Degradation)), now);
                regressions.Add(comparison);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            regression = null;
            comparison = null;
            logger.LogWarning(ex, "Comparing execution {Execution} with its baseline failed; it is finalized without a stored comparison", execution.Id);
        }

        if (gateNode is null) return;
        QualityGatePolicyVersion? version = null;
        try
        {
            var key = gateNode["policy"]!.GetValue<string>();
            var policy = await gates.FindPolicyAsync(execution.ProjectId, key, ct) ?? throw new InvalidOperationException($"Gate policy '{key}' does not exist.");
            version = await gates.PolicyVersionAsync(policy.Id, gateNode["version"]!.GetValue<int>(), ct)
                      ?? throw new InvalidOperationException($"Gate policy '{key}' has no version {gateNode["version"]}.");
            // Recomputed from the content: what is evaluated must be exactly what the execution pinned.
            var contentHash = "sha256:" + Convert.ToHexStringLower(QualityGatePolicyVersion.HashOf(version.Content));
            if (contentHash != gateNode["contentHash"]!.GetValue<string>())
                throw new InvalidOperationException($"Gate policy '{key}' v{version.VersionNumber} is not the content the execution pinned.");
            if (current is null) throw new InvalidOperationException("The run could not be read for the gate.");
            var document = GatePolicies.WithErrorRate(GateService.Document(policy, version), gateNode["maxErrorRate"]?.GetValue<double>());
            var result = QualityGateEvaluator.Evaluate(document, current, regression);
            var verdict = Enum.Parse<DomainGateVerdict>(result.Verdict.ToString());
            gates.Add(GateEvaluation.Record(execution.Id, execution.EvaluationRevision, version.Id, comparison?.Id, verdict, result.Reason,
                result.Rules.Select((r, i) => new GateRuleResultRecord(i, r.Id, r.Metric, r.Condition, r.Scope, r.Blocking, ApiEnum.Format(r.Status), r.Actual, r.Detail)),
                now));
            execution.RecordGate(verdict);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The quality gate of execution {Execution} could not be evaluated; it is inconclusive", execution.Id);
            if (version is not null)
                gates.Add(GateEvaluation.Record(execution.Id, execution.EvaluationRevision, version.Id, comparison?.Id, DomainGateVerdict.Inconclusive,
                    "The gate could not be evaluated (see the platform log): it is inconclusive, not passed.", [], now));
            execution.RecordGate(DomainGateVerdict.Inconclusive);
        }
    }

    /// <summary>
    /// Version tracking (ARCHITECTURE §13): the CI context's <c>serverVersion</c> label is linked to the tool catalog the
    /// run observed — when all its completed items saw one catalog and that catalog was discovered (a snapshot exists) —
    /// as a server version from CI; a label seen before with another catalog is marked as drifted. Never fails finalization.
    /// </summary>
    private async Task TrackServerVersionAsync(Execution execution, CancellationToken ct)
    {
        try
        {
            if (ComparableRuns.ServerVersion(execution.CiContext) is not { } label) return;
            var hashes = await regressions.ObservedCatalogHashesAsync(execution.Id, ct);
            if (hashes.Count != 1 || !hashes[0].StartsWith("sha256:", StringComparison.Ordinal))
            {
                if (hashes.Count > 1) logger.LogInformation("Execution {Execution} observed {Count} tool catalogs; version '{Label}' is not linked", execution.Id, hashes.Count, label);
                return;
            }

            var environment = await registry.GetServerEnvironmentAsync(execution.ServerEnvironmentId, ct);
            if (environment is null) return;
            var snapshot = await catalog.FindSnapshotAsync(environment.ServerId, Convert.FromHexString(hashes[0]["sha256:".Length..]), ct);
            if (snapshot is null) return;   // the catalog was never discovered: nothing to link the label to
            var versions = await catalog.VersionsAsync(environment.ServerId, ct);
            if (versions.Any(v => v.Label == label && v.SnapshotId == snapshot.Id)) return;
            catalog.Add(Domain.Registry.ServerVersion.Observe(environment.ServerId, label, Domain.Registry.ServerVersionSource.Ci, snapshot.Id,
                labelDrift: versions.Any(v => v.Label == label && v.SnapshotId != snapshot.Id), clock.GetUtcNow().UtcDateTime));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Linking the server version of execution {Execution} failed", execution.Id);
        }
    }

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..(length - 1)] + "…";
}
