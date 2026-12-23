using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Execution;

/// <summary>Root-cause labels a person adds on top of the automatic failure categories (EVALUATION-SPEC §9.4, DOMAIN-MODEL §8).</summary>
public enum TriageLabel { ServerDefect, TestDefect, ModelLimitation, EnvironmentIssue, KnownIssue, Flaky }

/// <summary>
/// A person's root-cause label for a failing scenario (USER-WORKFLOWS §8): it persists for the scenario — on one model
/// configuration, or on every target when <see cref="TargetKey"/> is null — and shows on later runs until resolved, so a
/// known issue is not triaged again every run. One active triage per scenario and target (a filtered unique index);
/// relabelling resolves the previous one, so the history stays.
/// </summary>
public sealed class FailureTriage : Entity
{
    private FailureTriage() { }

    public Guid ProjectId { get; private set; }

    /// <summary>The scenario key (ad-hoc runs' scenarios need not exist on the platform).</summary>
    public string ScenarioKey { get; private set; } = "";

    /// <summary>The model configuration key it applies to; null = every target (and the model-less one).</summary>
    public string? TargetKey { get; private set; }

    public TriageLabel Label { get; private set; }
    public string? DefectRef { get; private set; }
    public string? Note { get; private set; }

    /// <summary>The failed or errored item it was triaged from (the evidence).</summary>
    public long ExecutionItemId { get; private set; }

    public Guid ExecutionId { get; private set; }
    public Guid TriagedByUserId { get; private set; }
    public DateTime TriagedUtc { get; private set; }
    public bool Active { get; private set; }
    public Guid? ResolvedByUserId { get; private set; }
    public DateTime? ResolvedUtc { get; private set; }
    public string? Resolution { get; private set; }

    public static FailureTriage Record(Guid projectId, string scenarioKey, string? targetKey, TriageLabel label, string? defectRef, string? note,
        Guid executionId, long executionItemId, Guid userId, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, ScenarioKey = Guard.Text(scenarioKey, "Scenario key", 200),
        TargetKey = targetKey is null ? null : Guard.Text(targetKey, "Target", 100), Label = label, DefectRef = DefectReference(defectRef),
        Note = string.IsNullOrWhiteSpace(note) ? null : Guard.Text(note, "Note", 2000), ExecutionId = executionId, ExecutionItemId = executionItemId,
        TriagedByUserId = userId, TriagedUtc = Guard.Utc(nowUtc), Active = true,
    };

    /// <summary>The issue is fixed, or the label is replaced by a new one (<paramref name="resolution"/> says which).</summary>
    public void Resolve(string resolution, Guid userId, DateTime nowUtc)
    {
        if (!Active) throw new DomainException("triage-resolved", "This triage is already resolved.");
        Active = false;
        Resolution = Guard.Text(resolution, "Resolution", 500);
        ResolvedByUserId = userId;
        ResolvedUtc = Guard.Utc(nowUtc);
    }

    /// <summary>An issue key (JIRA-123) or an http(s) link; never script or other schemes, since it is shown as a link.</summary>
    private static string? DefectReference(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = Guard.Text(value, "Defect reference", 300);
        if (text.Any(char.IsWhiteSpace)) throw new DomainException("invalid-defect-ref", "A defect reference is an issue key or a link, without spaces.");
        // Anything with a scheme separator is a link and must be http(s): issue keys (JIRA-123, ADO#42) have no colon.
        if (text.Contains(':', StringComparison.Ordinal)
            && (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")))
            throw new DomainException("invalid-defect-ref", "A defect link must be an http(s) URL.");
        return text;
    }
}
