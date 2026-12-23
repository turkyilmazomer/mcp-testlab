using System.Text.Json;
using McpSentinel.Evaluation.Gates;
using McpSentinel.Evaluation.Regression;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Orchestration;

/// <summary>Regression and quality gates over run reports: the local (CLI) side of docs/EVALUATION-SPEC.md §11 and §13.</summary>
public static class RunComparison
{
    public static ComparableRun ToComparable(RunReport report) => new()
    {
        RunId = report.RunId,
        Environment = report.Environment,
        EngineVersion = report.EngineVersion,
        ServerVersion = report.ServerVersion,
        ProviderModelIds = report.ProviderModelIds,
        ModelIdentities = report.ModelIdentities.ToDictionary(i => i.Target, i => i.Identity.Fingerprint, StringComparer.Ordinal),
        JudgeConfiguration = report.Judge is { } j
            ? $"{j.Model} {j.Identity.Fingerprint} n={j.Samples} " + string.Join(",", j.Rubrics.Select(r => r.Ref + "=" + r.ContentHash[..Math.Min(19, r.ContentHash.Length)]))
            : null,
        CatalogOverride = report.CatalogOverride is { } o ? $"{o.Key} {o.ContentHash}" : null,
        ServerInstructions = report.Scenarios.SelectMany(s => s.Items).Select(i => i.Trace.ServerInstructions).OfType<Evaluation.Traces.ServerInstructionsRecord>()
            .Select(i => $"{i.Placement} {i.ContentHash}").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } used ? string.Join(", ", used) : null,
        Scenarios = [.. report.Scenarios.Select(s => new ComparableScenario
        {
            Key = s.Key, Title = s.Title, Target = s.Target, Server = s.Server, Environment = s.Environment, ContentHash = s.ContentHash,
            TargetConfigHash = s.TargetConfigHash, Tags = s.Tags, Summary = s.Summary, Items = s.Items,
        })],
    };

    /// <summary>Reads a run report written by <c>sentinel run --report json:…</c>.</summary>
    public static RunReport LoadReport(string path)
    {
        if (!File.Exists(path)) throw new ConfigurationException($"Report not found: {path}");
        try
        {
            var report = JsonSerializer.Deserialize<RunReport>(File.ReadAllText(path), ReportJson.Options)
                ?? throw new ConfigurationException($"{path} is empty.");
            if (report.SchemaVersion != "sentinel-run-report/v1")
                throw new ConfigurationException($"{path}: unsupported report schema '{report.SchemaVersion}'.");
            return report;
        }
        catch (JsonException ex)
        {
            throw new ConfigurationException($"{path} is not a Sentinel run report: {ex.Message}");
        }
    }

    public static QualityGatePolicyDocument LoadPolicy(string path)
    {
        if (!File.Exists(path)) throw new ConfigurationException($"Quality gate policy not found: {path}");
        var result = DocumentLoader.LoadQualityGatePolicyFile(path);
        if (!result.Succeeded)
            throw new ConfigurationException($"Invalid quality gate policy {path}:\n" + string.Join("\n", result.Errors.Select(e => "  " + e)));
        return result.Value!;
    }

    /// <summary>See <see cref="GatePolicies.Tighten"/>.</summary>
    public static QualityGatePolicyDocument Tighten(QualityGatePolicyDocument policy, double? maxErrorRate) => GatePolicies.Tighten(policy, maxErrorRate);

    /// <summary>See <see cref="GatePolicies.DefaultRegression"/>.</summary>
    public static QualityGatePolicyDocument DefaultRegressionPolicy => GatePolicies.DefaultRegression;

    /// <summary>Compares (when a baseline is given) and gates (when a policy is given); returns the report with both attached.</summary>
    public static RunReport Assess(RunReport current, RunReport? baseline, QualityGatePolicyDocument? policy, RegressionOptions? options = null)
    {
        var currentRun = ToComparable(current);
        var regression = baseline is null ? null : RegressionComparer.Compare(ToComparable(baseline), currentRun, options);
        var gate = policy is null ? null : QualityGateEvaluator.Evaluate(policy, currentRun, regression);
        return current with { Regression = regression, Gate = gate };
    }
}
