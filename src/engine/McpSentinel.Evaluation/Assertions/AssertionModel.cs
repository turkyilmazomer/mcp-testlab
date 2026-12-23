using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Conformance;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Evaluation.Assertions;

/// <summary>docs/EVALUATION-SPEC.md §7.1.</summary>
public enum AssertionOutcome { Passed, Failed, Errored, Skipped, Inconclusive }

public sealed record AssertionResult
{
    public required string AssertionId { get; init; }
    public required string Type { get; init; }
    public required Severity Severity { get; init; }
    public required AssertionOutcome Outcome { get; init; }
    public required string Message { get; init; }
    public JsonNode? Expected { get; init; }
    public JsonNode? Actual { get; init; }

    /// <summary>Sequence numbers of the trace entries the assertion examined.</summary>
    public IReadOnlyList<int> Evidence { get; init; } = [];

    /// <summary>Step id for inline step assertions.</summary>
    public string? StepId { get; init; }
}

/// <summary>What an assertion evaluates against.</summary>
public sealed class AssertionContext
{
    public required ExecutionTrace Trace { get; init; }

    /// <summary>For inline step assertions: the step whose call is the subject.</summary>
    public string? StepId { get; init; }

    /// <summary>Results of the conformance rules evaluated for this trace (protocol scenarios).</summary>
    public IReadOnlyDictionary<string, RuleResult> RuleResults { get; init; } = new Dictionary<string, RuleResult>();

    /// <summary>
    /// The calls whose behaviour is being evaluated: model calls for agentic scenarios, step calls for functional ones,
    /// the single step's call for assertions written inside a step — also a setup or teardown step (the format allows
    /// assertions there; they used to fail with "no call was made"). Setup and teardown calls are never subjects of
    /// scenario-level assertions.
    /// </summary>
    public IReadOnlyList<ToolCallRecord> SubjectCalls => StepId is not null
        ? [.. Trace.ToolCalls.Where(c => c.Origin is CallOrigin.Step or CallOrigin.Setup or CallOrigin.Teardown && c.StepId == StepId)]
        : [.. Trace.ToolCalls.Where(c => c.Origin == (Trace.Category == ScenarioCategory.Agentic ? CallOrigin.Model : CallOrigin.Step))];

    public ToolDefinition? FindTool(string name) => Trace.Discovery?.Tools.FirstOrDefault(t => t.Name == name);
}

public interface IAssertion
{
    string Type { get; }

    AssertionResult Evaluate(AssertionSpec spec, AssertionContext context);
}

/// <summary>Registry of assertion implementations (ADR-019: custom types are registered here by administrators, never uploaded).</summary>
public sealed class AssertionRegistry
{
    private readonly Dictionary<string, IAssertion> _assertions = new(StringComparer.Ordinal);

    public static AssertionRegistry CreateDefault()
    {
        var r = new AssertionRegistry();
        foreach (var a in Builtin.All) r.Register(a);
        r.Register(new Judging.JudgePlaceholder());
        return r;
    }

    public void Register(IAssertion assertion)
    {
        if (!_assertions.TryAdd(assertion.Type, assertion))
            throw new InvalidOperationException($"Assertion type '{assertion.Type}' is already registered.");
    }

    public IReadOnlyCollection<string> Types => _assertions.Keys;

    public AssertionResult Evaluate(AssertionSpec spec, AssertionContext context)
    {
        AssertionResult result;
        if (!_assertions.TryGetValue(spec.Type, out var assertion))
        {
            result = Result.Of(spec, AssertionOutcome.Errored, $"Assertion type '{spec.Type}' is not supported by this engine.");
        }
        else
        {
            try
            {
                result = assertion.Evaluate(spec, context);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // An assertion that cannot be evaluated is a harness problem, never a SUT failure.
                result = Result.Of(spec, AssertionOutcome.Errored, $"Assertion could not be evaluated: {ex.Message}");
            }
        }

        // Generated expectations may be hallucinated (EVALUATION-SPEC §10): until a human confirms them they are
        // evaluated and shown, but they never decide an item's verdict — also when they cannot be evaluated at all.
        result = result with { StepId = context.StepId };
        return spec.Confirmed == false
            ? result with { Severity = Severity.Advisory, Message = UnconfirmedPrefix + result.Message }
            : result;
    }

    /// <summary>Marks the result of an expectation nobody confirmed yet; ItemEvaluator.Verdict counts them by it.</summary>
    public const string UnconfirmedPrefix = "[unconfirmed] ";
}

internal static class Result
{
    public static AssertionResult Of(AssertionSpec spec, AssertionOutcome outcome, string message, JsonNode? expected = null, JsonNode? actual = null, IEnumerable<int>? evidence = null) =>
        new()
        {
            AssertionId = spec.Id,
            Type = spec.Type,
            Severity = spec.Severity,
            Outcome = outcome,
            Message = message,
            Expected = expected?.DeepClone(),
            Actual = actual?.DeepClone(),
            Evidence = evidence?.ToList() ?? [],
        };

    public static AssertionResult Pass(AssertionSpec spec, string message, JsonNode? expected = null, JsonNode? actual = null, IEnumerable<int>? evidence = null) =>
        Of(spec, AssertionOutcome.Passed, message, expected, actual, evidence);

    public static AssertionResult Fail(AssertionSpec spec, string message, JsonNode? expected = null, JsonNode? actual = null, IEnumerable<int>? evidence = null) =>
        Of(spec, AssertionOutcome.Failed, message, expected, actual, evidence);
}
