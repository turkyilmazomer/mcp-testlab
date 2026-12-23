using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Execution;

/// <summary>
/// The reference run of a golden dataset (DOMAIN-MODEL §7, DATABASE-DESIGN §5.8): later runs of the dataset are compared
/// with it. One active baseline per dataset and tag; promoting another replaces it, and the history stays.
/// </summary>
public sealed class Baseline : Entity
{
    private Baseline() { }

    public const string DefaultTag = "default";

    public Guid ProjectId { get; private set; }
    public Guid DatasetId { get; private set; }
    public Guid ExecutionId { get; private set; }
    public string Tag { get; private set; } = DefaultTag;
    public Guid PromotedByUserId { get; private set; }
    public DateTime PromotedUtc { get; private set; }
    public bool Active { get; private set; }
    public DateTime? ReplacedUtc { get; private set; }

    public static Baseline Promote(Guid projectId, Guid datasetId, Guid executionId, string tag, Guid userId, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, DatasetId = datasetId, ExecutionId = executionId, Tag = Guard.Key(tag, "Baseline tag"),
        PromotedByUserId = userId, PromotedUtc = Guard.Utc(nowUtc), Active = true,
    };

    public void Replace(DateTime nowUtc)
    {
        if (!Active) throw new DomainException("baseline-inactive", "Only the active baseline is replaced.");
        Active = false;
        ReplacedUtc = Guard.Utc(nowUtc);
    }
}

/// <summary>
/// A stored regression comparison of an execution's evaluation revision with a baseline execution (EVALUATION-SPEC §11),
/// as the engine's comparer computed it: the comparability statement, the counts and the whole result (masked evidence
/// only), with its findings as rows. Release evidence: it is never changed, a new revision gets a new comparison.
/// </summary>
public sealed class RegressionComparison : Entity
{
    private readonly List<RegressionFindingRecord> _findings = [];

    private RegressionComparison() { }

    public Guid ExecutionId { get; private set; }
    public Guid BaselineExecutionId { get; private set; }
    public int EvaluationRevision { get; private set; }

    /// <summary>The baseline record the comparison used (null for one asked for with an explicit execution).</summary>
    public Guid? BaselineId { get; private set; }

    public string? IntendedDimension { get; private set; }
    public bool Confounded { get; private set; }
    public string Statement { get; private set; } = "";
    public int NewFailures { get; private set; }
    public int SignificantNewFailures { get; private set; }
    public int Matched { get; private set; }

    /// <summary>JSON: the engine's whole regression result.</summary>
    public string Result { get; private set; } = "{}";

    public DateTime CreatedUtc { get; private set; }
    public IReadOnlyList<RegressionFindingRecord> Findings => _findings;

    public static RegressionComparison Record(Guid executionId, Guid baselineExecutionId, int revision, Guid? baselineId, string? intendedDimension,
        bool confounded, string statement, int matched, int newFailures, int significantNewFailures, string result,
        IEnumerable<(string Kind, string Subject, string Description, bool Degradation)> findings, DateTime nowUtc)
    {
        if (executionId == baselineExecutionId) throw new DomainException("same-execution", "An execution is not compared with itself.");
        var comparison = new RegressionComparison
        {
            Id = Guid.NewGuid(), ExecutionId = executionId, BaselineExecutionId = baselineExecutionId,
            EvaluationRevision = revision >= 1 ? revision : throw new DomainException("invalid-revision", "Revisions start at 1."),
            BaselineId = baselineId, IntendedDimension = intendedDimension, Confounded = confounded, Statement = Guard.Text(statement, "Statement", 1000),
            Matched = matched, NewFailures = newFailures, SignificantNewFailures = significantNewFailures, Result = Guard.JsonDocument(result, "Result"),
            CreatedUtc = Guard.Utc(nowUtc),
        };
        comparison._findings.AddRange(findings.Select(f => new RegressionFindingRecord(comparison.Id, f.Kind, f.Subject, f.Description, f.Degradation)));
        return comparison;
    }
}

/// <summary>One behaviour, argument, performance or metric change of a comparison (queryable; the details are in the result).</summary>
public sealed class RegressionFindingRecord
{
    private RegressionFindingRecord() { }

    internal RegressionFindingRecord(Guid comparisonId, string kind, string subject, string description, bool degradation)
    {
        ComparisonId = comparisonId;
        Kind = Guard.Text(kind, "Finding kind", 50);
        Subject = subject.Length <= 500 ? subject : subject[..500];
        Description = description.Length <= 2000 ? description : description[..2000];
        Degradation = degradation;
    }

    public long Id { get; private set; }
    public Guid ComparisonId { get; private set; }
    public string Kind { get; private set; } = "";
    public string Subject { get; private set; } = "";
    public string Description { get; private set; } = "";
    public bool Degradation { get; private set; }
}
