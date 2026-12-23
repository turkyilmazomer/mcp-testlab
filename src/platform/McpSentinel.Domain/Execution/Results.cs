using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Execution;

/// <summary>
/// The verdict of one scenario for one target across its trials (EVALUATION-SPEC §9.3), per evaluation revision. Not in
/// the original table catalogue (DATABASE-DESIGN §5.8 lists metric values only): the trial verdict is not a metric.
/// </summary>
public sealed class ScenarioResult
{
    private ScenarioResult() { }

    public long Id { get; private set; }
    public Guid ExecutionId { get; private set; }
    public int EvaluationRevision { get; private set; }
    public Guid ScenarioId { get; private set; }
    public Guid TargetId { get; private set; }
    public ItemOutcome Verdict { get; private set; }
    public int Trials { get; private set; }
    public int Passed { get; private set; }
    public int Failed { get; private set; }
    public int Errored { get; private set; }
    public int Skipped { get; private set; }
    public double? PassRate { get; private set; }
    public double? WilsonLow { get; private set; }
    public double? WilsonHigh { get; private set; }
    public bool Flaky { get; private set; }

    /// <summary>The pass policy as applied ("all", "majority", "minPassRate 0.8").</summary>
    public string Policy { get; private set; } = "";

    public static ScenarioResult Record(Guid executionId, int revision, Guid scenarioId, Guid targetId, ItemOutcome verdict, int trials, int passed, int failed,
        int errored, int skipped, double? passRate, double? wilsonLow, double? wilsonHigh, bool flaky, string policy)
    {
        if (verdict == ItemOutcome.Cancelled) throw new DomainException("invalid-verdict", "A scenario verdict is passed, failed, errored or skipped.");
        if (passed + failed + errored + skipped != trials) throw new DomainException("invalid-trials", "Trial counts do not add up.");
        return new ScenarioResult
        {
            ExecutionId = executionId, EvaluationRevision = revision >= 1 ? revision : throw new DomainException("invalid-revision", "Revisions start at 1."),
            ScenarioId = scenarioId, TargetId = targetId, Verdict = verdict, Trials = trials, Passed = passed, Failed = failed, Errored = errored, Skipped = skipped,
            PassRate = passRate, WilsonLow = wilsonLow, WilsonHigh = wilsonHigh, Flaky = flaky, Policy = Guard.Text(policy, "Policy", 50),
        };
    }
}

public enum MetricScope { Execution, Target, Scenario }

/// <summary>
/// One aggregated metric (DATABASE-DESIGN §5.8): for the execution, a target, or a scenario on a target. Ratios keep their
/// numerator and denominator; a metric that does not apply (denominator 0, no samples) is not stored at all.
/// </summary>
public sealed class MetricValue
{
    private MetricValue() { }

    public long Id { get; private set; }
    public Guid ExecutionId { get; private set; }
    public int EvaluationRevision { get; private set; }
    public MetricScope ScopeType { get; private set; }
    public Guid? TargetId { get; private set; }
    public Guid? ScenarioId { get; private set; }
    public string MetricKey { get; private set; } = "";
    public double Value { get; private set; }
    public int? Numerator { get; private set; }
    public int? Denominator { get; private set; }

    /// <summary>Evaluated items the value is computed from.</summary>
    public int SampleCount { get; private set; }

    public static MetricValue Record(Guid executionId, int revision, MetricScope scope, Guid? targetId, Guid? scenarioId, string key, double value,
        int? numerator, int? denominator, int samples)
    {
        var shape = scope switch
        {
            MetricScope.Execution => targetId is null && scenarioId is null,
            MetricScope.Target => targetId is not null && scenarioId is null,
            _ => targetId is not null && scenarioId is not null,
        };
        if (!shape) throw new DomainException("invalid-metric-scope", $"A {scope} metric names {(scope == MetricScope.Scenario ? "a target and a scenario" : scope == MetricScope.Target ? "a target only" : "neither target nor scenario")}.");
        if (double.IsNaN(value) || double.IsInfinity(value)) throw new DomainException("invalid-metric-value", "Metric values are finite.");
        return new MetricValue
        {
            ExecutionId = executionId, EvaluationRevision = revision, ScopeType = scope, TargetId = targetId, ScenarioId = scenarioId,
            MetricKey = Guard.Key(key, "Metric key"), Value = value, Numerator = numerator, Denominator = denominator, SampleCount = samples,
        };
    }
}
