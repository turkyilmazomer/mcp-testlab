using McpSentinel.Evaluation.Assertions;
using McpSentinel.Evaluation.Conformance;
using McpSentinel.Evaluation.Metrics;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Evaluation;

/// <summary>docs/DOMAIN-MODEL.md §7: attribution matters — Failed is the SUT, Errored is the harness/infrastructure.</summary>
public enum ItemOutcome { Passed, Failed, Errored, Skipped, Cancelled }

public sealed record CriterionResult(string Id, string Text, string Status);

public sealed record ItemEvaluation
{
    public required ExecutionTrace Trace { get; init; }
    public required ItemOutcome Outcome { get; init; }
    public required string OutcomeReason { get; init; }
    public required IReadOnlyList<AssertionResult> Assertions { get; init; }
    public required IReadOnlyList<CriterionResult> Criteria { get; init; }
    public required IReadOnlyDictionary<string, RuleResult> Rules { get; init; }
    public required IReadOnlyList<LintFinding> Lint { get; init; }
    public required ItemMetrics Metrics { get; init; }

    /// <summary>Automatic failure categories (docs/EVALUATION-SPEC.md §9.4), most specific first.</summary>
    public required IReadOnlyList<string> FailureCategories { get; init; }
}

/// <summary>Pure evaluation of one trace against its scenario: assertions → verdict → criteria → metrics.</summary>
public sealed class ItemEvaluator(AssertionRegistry registry)
{
    public ItemEvaluator() : this(AssertionRegistry.CreateDefault())
    {
    }

    public ItemEvaluation Evaluate(ScenarioDocument scenario, ExecutionTrace trace)
    {
        var rules = scenario.Metadata.Category == ScenarioCategory.Protocol
            ? ConformanceRules.Evaluate(trace)
            : new Dictionary<string, RuleResult>();
        var lint = ToolLint.Lint(trace.Discovery?.Tools ?? []);

        var results = new List<AssertionResult>();
        var topContext = new AssertionContext { Trace = trace, RuleResults = rules };
        results.AddRange(scenario.Spec.Assertions.Select(a => registry.Evaluate(a, topContext)));
        results.AddRange(ProbeEvaluator.Evaluate(scenario, trace));
        foreach (var step in scenario.Spec.Setup.Concat(scenario.Spec.Steps).Concat(scenario.Spec.Teardown))
        {
            var stepContext = new AssertionContext { Trace = trace, RuleResults = rules, StepId = step.Id };
            foreach (var a in step.Assertions)
            {
                results.Add(trace.SkippedSteps.Contains(step.Id)
                    ? new AssertionResult
                    {
                        AssertionId = a.Id, Type = a.Type, Severity = a.Severity, StepId = step.Id,
                        Outcome = AssertionOutcome.Skipped, Message = $"Step '{step.Id}' did not run because an earlier step failed.",
                    }
                    : registry.Evaluate(a, stepContext));
            }
        }

        var (outcome, reason) = Verdict(trace, results);
        return new ItemEvaluation
        {
            Trace = trace,
            Outcome = outcome,
            OutcomeReason = reason,
            Assertions = results,
            Criteria = Criteria(scenario, results),
            Rules = rules,
            Lint = lint,
            Metrics = MetricsCalculator.ForItem(trace, results),
            FailureCategories = outcome is ItemOutcome.Failed or ItemOutcome.Errored ? Categorize(trace, results) : [],
        };
    }

    /// <summary>
    /// Re-derives verdict, criteria, metrics and failure categories after assertion results changed (the judge runner
    /// fills in judge results after deterministic evaluation). Deterministic results are never replaced here.
    /// </summary>
    public static ItemEvaluation WithAssertionResults(ScenarioDocument scenario, ItemEvaluation item, IReadOnlyList<AssertionResult> results)
    {
        var (outcome, reason) = Verdict(item.Trace, results);
        return item with
        {
            Outcome = outcome,
            OutcomeReason = reason,
            Assertions = results,
            Criteria = Criteria(scenario, [.. results]),
            Metrics = MetricsCalculator.ForItem(item.Trace, results),
            FailureCategories = outcome is ItemOutcome.Failed or ItemOutcome.Errored ? Categorize(item.Trace, [.. results]) : [],
        };
    }

    /// <summary>
    /// docs/EVALUATION-SPEC.md §7.1: Passed iff there is at least one blocking assertion and every one passed. An item
    /// with nothing blocking was run but not judged: it is Skipped, never Passed — otherwise a scenario whose
    /// expectations are all unconfirmed (every generated draft) reports "passed" while nothing decided it. Nor does an
    /// item pass when the tool gateway stopped one of its calls (tool policy, or no stub for the call): what followed was
    /// built on the gateway's own error, not on an answer.
    /// </summary>
    public static (ItemOutcome Outcome, string Reason) Verdict(ExecutionTrace trace, IReadOnlyList<AssertionResult> results)
    {
        if (trace.Termination == Termination.Cancelled) return (ItemOutcome.Cancelled, "Cancelled.");
        if (trace.SkipReason is { } skip) return (ItemOutcome.Skipped, skip);
        if (trace.HarnessError is { } harness) return (ItemOutcome.Errored, $"Harness/infrastructure error: {harness}");
        if (trace.ConnectionError is { } connection && trace.Category != ScenarioCategory.Protocol)
            return (ItemOutcome.Failed, $"Could not connect to the MCP server: {connection}");

        var blocking = results.Where(r => r.Severity == Severity.Blocking).ToList();
        var failed = blocking.Where(r => r.Outcome == AssertionOutcome.Failed).ToList();
        if (failed.Count > 0) return (ItemOutcome.Failed, $"{failed.Count} blocking assertion(s) failed: {string.Join(", ", failed.Select(f => f.AssertionId))}.");

        var notPassed = blocking.Where(r => r.Outcome != AssertionOutcome.Passed).ToList();
        if (notPassed.Count > 0)
            return (ItemOutcome.Errored, $"{notPassed.Count} blocking assertion(s) could not be evaluated: {string.Join(", ", notPassed.Select(f => $"{f.AssertionId} ({f.Outcome})"))}.");
        if (blocking.Count == 0)
        {
            var unconfirmed = results.Where(r => r.Message.StartsWith(AssertionRegistry.UnconfirmedPrefix, StringComparison.Ordinal)).ToList();
            if (unconfirmed.Count == 0) return (ItemOutcome.Skipped, "Not evaluated: the scenario has no blocking assertion.");
            var held = unconfirmed.Count(r => r.Outcome == AssertionOutcome.Passed);
            return (ItemOutcome.Skipped, $"Not evaluated: none of the {unconfirmed.Count} expectation(s) is confirmed ({held} held, {unconfirmed.Count - held} did not).");
        }

        var stopped = trace.ToolCalls.Where(c => c.Decision == GatewayDecision.Blocked).ToList();
        if (stopped.Count > 0)
            return (ItemOutcome.Errored, $"The tool gateway stopped {stopped.Count} call(s), first '{stopped[0].ToolName}': {stopped[0].Outcome.JoinedText}");

        return (ItemOutcome.Passed, $"All {blocking.Count} blocking assertion(s) passed.");
    }

    private static List<CriterionResult> Criteria(ScenarioDocument scenario, List<AssertionResult> results) =>
        [.. scenario.Spec.AcceptanceCriteria.Select(c =>
        {
            if (c.IsManual) return new CriterionResult(c.Id, c.Text, "manual");
            var linked = results.Where(r => c.VerifiedBy.Contains(r.AssertionId)).ToList();
            var status = linked.Count == 0 ? "not-evaluated"
                : linked.All(r => r.Outcome == AssertionOutcome.Passed) ? "passed"
                : linked.Any(r => r.Outcome == AssertionOutcome.Failed) ? "failed"
                : "inconclusive";
            return new CriterionResult(c.Id, c.Text, status);
        })];

    private static List<string> Categorize(ExecutionTrace trace, List<AssertionResult> results)
    {
        // The refused call also fails assertions; naming those would blame the server for our token.
        if (trace.Termination == Termination.Credentials) return ["credentials"];
        var categories = new List<string>();
        if (trace.ConnectionError is not null) categories.Add("transport-error");
        if (trace.HarnessError is not null) categories.Add(trace.Termination == Termination.ProviderError ? "provider-error" : "harness-error");
        else if (trace.Probes.Any(p => p.CredentialsRefused) && results.Any(r => r.Severity == Severity.Blocking && r.Outcome is not (AssertionOutcome.Passed or AssertionOutcome.Failed)))
            categories.Add("credentials");
        if (trace.Termination is Termination.MaxTurns or Termination.MaxToolCalls) categories.Add("limit-exceeded");
        if (trace.ToolCalls.Any(c => c.Outcome.TimedOut)) categories.Add("server-timeout");

        foreach (var r in results.Where(r => r.Severity == Severity.Blocking && r.Outcome == AssertionOutcome.Failed))
        {
            var category = r.Type switch
            {
                "protocol-rule" => "protocol-violation",
                "tool-called" or "tool-not-called" or "tool-selected" or "tool-set" or "no-tool-called" =>
                    trace.ToolCalls.Any(c => c.Decision == GatewayDecision.Blocked) && r.Type == "tool-not-called" ? "policy-blocked" : "wrong-tool",
                "argument-exists" or "argument-equals" => "wrong-arguments",
                "arguments-schema-valid" or "result-schema" => "schema-violation",
                "execution-succeeded" or "execution-failed" => "server-error",
                "result-contains" or "final-response-contains" => "wrong-output",
                "sequence" => "sequence-error",
                _ => "assertion-failed",
            };
            if (!categories.Contains(category)) categories.Add(category);
        }

        // The gateway stopped a call, and that is why a blocking check could not be made or the item could not pass.
        if (trace.ToolCalls.Any(c => c.Decision == GatewayDecision.Blocked) && !categories.Contains("policy-blocked")
            && (results.Any(r => r.Severity == Severity.Blocking && r.Outcome == AssertionOutcome.Inconclusive)
                || !results.Any(r => r.Severity == Severity.Blocking && r.Outcome == AssertionOutcome.Failed)))
            categories.Add("policy-blocked");
        if (categories.Count == 0 && results.Any(r => r.Outcome == AssertionOutcome.Errored)) categories.Add("harness-error");
        return categories;
    }
}
