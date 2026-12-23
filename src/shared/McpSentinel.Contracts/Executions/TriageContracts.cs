using McpSentinel.Contracts.Scenarios;

namespace McpSentinel.Contracts.Executions;

/// <summary>
/// Triage a failed or errored item's scenario (USER-WORKFLOWS §8): <paramref name="Label"/> server-defect | test-defect |
/// model-limitation | environment-issue | known-issue | flaky; <paramref name="DefectRef"/> an issue key or an http(s)
/// link. It applies to the item's model configuration, or with <paramref name="AllTargets"/> to every target. An
/// active triage of the same scenario and target is resolved as relabelled.
/// </summary>
public sealed record TriageRequest(string Label, string? DefectRef, string? Note, bool AllTargets = false);

public sealed record ResolveTriageRequest(string? Note);

/// <summary>The item a triage was recorded from: <paramref name="Target"/> 0 = no model, trials from 1.</summary>
public sealed record TriageItemRefDto(Guid Execution, string Scenario, int Target, int Trial);

/// <summary>
/// A failure triage. <paramref name="Target"/>: the model configuration it applies to, null = every target.
/// <paramref name="Warnings"/>: e.g. a flaky label the run's trial statistics do not support (not stored).
/// </summary>
public sealed record TriageDto(Guid Id, string Scenario, string? Target, string Label, string? DefectRef, string? Note, TriageItemRefDto? Item,
    UserRefDto TriagedBy, DateTime TriagedUtc, bool Active, UserRefDto? ResolvedBy, DateTime? ResolvedUtc, string? Resolution)
{
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// A scenario on a target that did not pass in the execution, with the active triage that covers it (its own target's,
/// else the every-target one) — null when nobody triaged it yet.
/// </summary>
/// <remarks><paramref name="FirstFailingTrial"/>: the first failed or errored trial (from 1), the item a new triage is recorded from.</remarks>
public sealed record ExecutionFailureDto(string Scenario, int TargetOrdinal, string? ModelConfiguration, string Verdict, int Trials, int Passed, int Failed,
    int Errored, bool Flaky, int FirstFailingTrial, TriageDto? Triage);
