using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Execution;

/// <summary>EVALUATION-SPEC §13: a failed reliability rule or missing data is inconclusive, never passed.</summary>
public enum GateVerdict { Passed, Failed, Inconclusive }

/// <summary>
/// A project's quality gate policy (EVALUATION-SPEC §13, SCENARIO-FORMAT §12.1): immutable versions of a
/// <c>kind: QualityGatePolicy</c> document. Executions pin the version they are gated by. At most one policy is the
/// project default (a filtered unique index enforces it).
/// </summary>
public sealed class QualityGatePolicy : VersionedAggregate
{
    private QualityGatePolicy() { }

    public Guid ProjectId { get; private set; }
    public string Key { get; private set; } = "";
    public string Title { get; private set; } = "";
    public int LatestVersionNumber { get; private set; }
    public bool IsProjectDefault { get; private set; }
    public DateTime CreatedUtc { get; private set; }

    public static QualityGatePolicy Create(Guid projectId, string key, string title, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, Key = Guard.Key(key, "Policy key"), Title = Guard.Text(title, "Policy title", 200),
        CreatedUtc = Guard.Utc(nowUtc),
    };

    /// <summary>The next version; the document was validated by the engine's loader and its key is the policy's.</summary>
    public QualityGatePolicyVersion NewVersion(string title, string content, Guid userId, DateTime nowUtc)
    {
        Title = Guard.Text(title, "Policy title", 200);
        return new QualityGatePolicyVersion(Id, ++LatestVersionNumber, content, userId, nowUtc);
    }

    public void MakeProjectDefault(bool isDefault) => IsProjectDefault = isDefault;
}

/// <summary>Never changed or deleted once written (a database trigger enforces it): executions are gated by it.</summary>
public sealed class QualityGatePolicyVersion
{
    private QualityGatePolicyVersion() { }

    internal QualityGatePolicyVersion(Guid policyId, int number, string content, Guid userId, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        PolicyId = policyId;
        VersionNumber = number;
        Content = Guard.Text(content, "Policy content", 100_000);
        ContentHash = HashOf(Content);   // of the content as stored, so the two can never disagree
        CreatedByUserId = userId;
        CreatedUtc = Guard.Utc(nowUtc);
    }

    public Guid Id { get; private set; }
    public Guid PolicyId { get; private set; }
    public int VersionNumber { get; private set; }

    /// <summary>The YAML document as submitted (validated by the engine's loader).</summary>
    public string Content { get; private set; } = "";

    /// <summary>SHA-256 of the UTF-8 content as stored (trimmed).</summary>
    public byte[] ContentHash { get; private set; } = [];

    /// <summary>The hash a version of <paramref name="content"/> has (content is stored trimmed).</summary>
    public static byte[] HashOf(string content) => System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content.Trim()));

    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedUtc { get; private set; }
}

/// <summary>
/// The gate result of an execution's evaluation revision (EVALUATION-SPEC §13), as the engine's evaluator computed it:
/// the verdict, its reason and every rule's result. Release evidence: never changed; a new revision gets a new one.
/// </summary>
public sealed class GateEvaluation : Entity
{
    private readonly List<GateRuleResultRecord> _rules = [];

    private GateEvaluation() { }

    public Guid ExecutionId { get; private set; }
    public int EvaluationRevision { get; private set; }
    public Guid PolicyVersionId { get; private set; }

    /// <summary>The regression comparison the gate read (null: no baseline, or the comparison failed).</summary>
    public Guid? ComparisonId { get; private set; }

    public GateVerdict Verdict { get; private set; }
    public string Reason { get; private set; } = "";
    public DateTime CreatedUtc { get; private set; }
    public IReadOnlyList<GateRuleResultRecord> Rules => _rules;

    public static GateEvaluation Record(Guid executionId, int revision, Guid policyVersionId, Guid? comparisonId, GateVerdict verdict, string reason,
        IEnumerable<GateRuleResultRecord> rules, DateTime nowUtc)
    {
        var evaluation = new GateEvaluation
        {
            Id = Guid.NewGuid(), ExecutionId = executionId,
            EvaluationRevision = revision >= 1 ? revision : throw new DomainException("invalid-revision", "Revisions start at 1."),
            PolicyVersionId = policyVersionId, ComparisonId = comparisonId, Verdict = verdict,
            Reason = reason.Length <= 1000 ? reason : reason[..999] + "…", CreatedUtc = Guard.Utc(nowUtc),
        };
        foreach (var rule in rules)
        {
            rule.EvaluationId = evaluation.Id;
            evaluation._rules.Add(rule);
        }

        return evaluation;
    }
}

/// <summary>One rule of a gate evaluation: its condition, scope, severity, status and the value it was decided on.</summary>
public sealed class GateRuleResultRecord
{
    private GateRuleResultRecord() { }

    public GateRuleResultRecord(int ordinal, string ruleId, string metric, string condition, string scope, bool blocking, string status, double? actual, string detail)
    {
        Ordinal = ordinal;
        RuleId = Guard.Text(ruleId, "Rule id", 100);
        Metric = Guard.Text(metric, "Metric", 100);
        Condition = Guard.Text(condition, "Condition", 300);
        Scope = Guard.Text(scope, "Scope", 50);
        Blocking = blocking;
        Status = Guard.Text(status, "Status", 20);
        Actual = actual is { } a && (double.IsNaN(a) || double.IsInfinity(a)) ? null : actual;
        Detail = detail.Length <= 2000 ? detail : detail[..1999] + "…";
    }

    public long Id { get; private set; }
    public Guid EvaluationId { get; internal set; }
    public int Ordinal { get; private set; }
    public string RuleId { get; private set; } = "";
    public string Metric { get; private set; } = "";
    public string Condition { get; private set; } = "";
    public string Scope { get; private set; } = "";
    public bool Blocking { get; private set; }
    public string Status { get; private set; } = "";
    public double? Actual { get; private set; }
    public string Detail { get; private set; } = "";
}
