using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Evaluation.Gates;

/// <summary>
/// How a quality gate policy is applied (docs/EVALUATION-SPEC.md §13), shared by the CLI and the platform: limits given
/// with a run only tighten a policy, and a policy without a blocking reliability rule never lets errors pass silently.
/// </summary>
public static class GatePolicies
{
    /// <summary>
    /// The error-rate limit is added as a blocking reliability rule, and replaces the policy's own when stricter
    /// (ARCHITECTURE §13: flags only tighten a policy).
    /// </summary>
    public static QualityGatePolicyDocument Tighten(QualityGatePolicyDocument policy, double? maxErrorRate)
    {
        if (maxErrorRate is not { } limit) return policy;
        var existing = policy.Spec.Rules.Where(r => r.Metric == "erroredRate" && r.Severity != "advisory").ToList();
        if (existing.Any(r => r.Value <= limit)) return policy;
        var rule = new GateRuleSpec { Id = "cli-max-error-rate", Metric = "erroredRate", Op = "<=", Value = limit, Description = "--max-error-rate" };
        return policy with { Spec = policy.Spec with { Rules = [.. policy.Spec.Rules.Except(existing), rule] } };
    }

    /// <summary>
    /// An explicit limit tightens the policy; without one, a policy that has no blocking reliability rule gets the strict
    /// default (0), so errors never pass silently.
    /// </summary>
    public static QualityGatePolicyDocument WithErrorRate(QualityGatePolicyDocument policy, double? explicitLimit)
    {
        var hasReliabilityRule = policy.Spec.Rules.Any(r => r.Metric == "erroredRate" && r.Severity != "advisory");
        return Tighten(policy, explicitLimit ?? (hasReliabilityRule ? null : 0));
    }

    /// <summary>The policy `sentinel regress` applies when the project names none: no new failures, no breaking catalog changes.</summary>
    public static QualityGatePolicyDocument DefaultRegression { get; } = new()
    {
        ApiVersion = DocumentLoader.ApiVersion,
        Kind = "QualityGatePolicy",
        Metadata = new QualityGateMetadata { Key = "builtin-regression" },
        Spec = new QualityGateSpec
        {
            Rules =
            [
                new GateRuleSpec { Id = "no-new-failures", Metric = "newFailures", Op = "==", Value = 0 },
                new GateRuleSpec { Id = "no-breaking-catalog-changes", Metric = "breakingCatalogChanges", Op = "==", Value = 0 },
                new GateRuleSpec { Id = "reliability", Metric = "erroredRate", Op = "<=", Value = 0 },
            ],
        },
    };
}
