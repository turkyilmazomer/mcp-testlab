using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Application.Dispatch;
using McpSentinel.Domain.Execution;
using McpSentinel.Evaluation.Metrics;
using McpSentinel.Scenarios;
using Microsoft.Extensions.Logging;
using EngineOutcome = McpSentinel.Evaluation.ItemOutcome;

namespace McpSentinel.Application.Executions;

/// <summary>
/// Finalizes executions whose items are all terminal (ARCHITECTURE §8.2): per scenario and target the trial verdict
/// (EVALUATION-SPEC §9.3), aggregated metrics per scenario, target and execution (§9.1–9.2), and the run verdict — all
/// computed by the engine's pure Evaluation library, exactly as the CLI computes them — stored as a new evaluation
/// revision in the same transaction that completes the execution — with its regression comparison and quality gate
/// (<see cref="ExecutionAssessment"/>).
/// </summary>
public sealed class ExecutionFinalizer(IResultStore store, ExecutionAssessment assessment, IUnitOfWork unitOfWork, TimeProvider clock, DispatchOptions options,
    ILogger<ExecutionFinalizer> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var finalized = 0;
        foreach (var id in await store.FinalizingExecutionsAsync(options.BatchSize, ct))
        {
            try
            {
                if (await ConcurrencyRetry.RunAsync(unitOfWork, () => FinalizeOnceAsync(id, ct))) finalized++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One broken execution must not stop the others; it stays Finalizing and is retried next round.
                unitOfWork.DiscardChanges();
                logger.LogError(ex, "Finalizing execution {Execution} failed; retrying next round", id);
            }
        }

        return finalized;
    }

    private async Task<bool> FinalizeOnceAsync(Guid executionId, CancellationToken ct)
    {
        var execution = await store.GetExecutionAsync(executionId, ct);
        if (execution.Status != ExecutionStatus.Finalizing) return false;   // another round or instance was first
        var manifest = JsonNode.Parse(execution.Manifest)!;
        var maxErrorRate = manifest["maxErrorRate"]?.GetValue<double>() ?? 0;
        var revision = execution.EvaluationRevision + 1;

        var scenarios = await store.ScenariosAsync(executionId, ct);
        var targets = await store.TargetsAsync(executionId, ct);
        var items = await store.ItemsAsync(executionId, ct);
        var metrics = await MetricsAsync(items, ct);

        var verdicts = new List<EngineOutcome>();
        foreach (var scenario in scenarios)
        {
            var evaluation = Evaluation(scenario);
            foreach (var target in targets)
            {
                var trials = items.Where(i => i.ScenarioId == scenario.Id && i.TargetId == target.Id).OrderBy(i => i.TrialIndex).ToList();
                if (trials.Count == 0) continue;   // agentic scenarios run on model targets only, the others on the model-less one
                var summary = TrialSummary.From([.. trials.Select(i => Engine(i.Outcome!.Value))], evaluation.PassPolicy, evaluation.MaxErroredRate);
                verdicts.Add(summary.Verdict);
                store.Add(ScenarioResult.Record(executionId, revision, scenario.Id, target.Id, Domain(summary.Verdict), summary.Trials, summary.Passed,
                    summary.Failed, summary.Errored, summary.Skipped, summary.PassRate, summary.WilsonLow, summary.WilsonHigh, summary.Flaky, summary.Policy));
                Record(executionId, revision, MetricScope.Scenario, target.Id, scenario.Id, Evaluated(trials, metrics));
            }
        }

        foreach (var target in targets)
            Record(executionId, revision, MetricScope.Target, target.Id, null, Evaluated(items.Where(i => i.TargetId == target.Id), metrics));
        Record(executionId, revision, MetricScope.Execution, null, null, Evaluated(items, metrics));

        var (verdict, reason) = RunVerdicts.Decide(verdicts, maxErrorRate);
        execution.Finalize(verdict switch
        {
            EngineOutcome.Passed => ExecutionVerdict.Passed,
            EngineOutcome.Failed => ExecutionVerdict.Failed,
            _ => ExecutionVerdict.Errored,
        }, reason, clock.GetUtcNow().UtcDateTime);
        await assessment.AssessAsync(execution, ct);   // regression with the pinned baseline, the pinned gate; never fails finalization
        await unitOfWork.SaveChangesAsync(ct);
        logger.LogInformation("Execution {Execution} finalized: {Verdict} ({Reason})", executionId, verdict, reason);
        return true;
    }

    /// <summary>Per-item metrics from the masked evidence the worker uploaded (numbers only; masking never touches them).</summary>
    private async Task<Dictionary<long, ItemMetrics>> MetricsAsync(IReadOnlyList<ExecutionItem> items, CancellationToken ct)
    {
        var result = new Dictionary<long, ItemMetrics>();
        foreach (var page in items.Where(i => i.Outcome is ItemOutcome.Passed or ItemOutcome.Failed).Select(i => i.Id).Chunk(200))
        {
            foreach (var (itemId, artifact) in await store.EvidenceAsync(page, ct))
            {
                var node = JsonNode.Parse(artifact.Decompress())?["metrics"];
                if (node?.Deserialize<ItemMetrics>(Json) is { } m) result[itemId] = m;
                else logger.LogWarning("Item {Item} has evidence without metrics; it is left out of the aggregates", itemId);
            }
        }

        return result;
    }

    /// <summary>Errored, skipped and cancelled items are excluded from accuracy metrics (ARCHITECTURE §8.3).</summary>
    private static List<ItemMetrics> Evaluated(IEnumerable<ExecutionItem> items, Dictionary<long, ItemMetrics> metrics) =>
        [.. items.Where(i => i.Outcome is ItemOutcome.Passed or ItemOutcome.Failed && metrics.ContainsKey(i.Id)).Select(i => metrics[i.Id])];

    private void Record(Guid executionId, int revision, MetricScope scope, Guid? targetId, Guid? scenarioId, List<ItemMetrics> evaluated)
    {
        if (evaluated.Count == 0) return;
        var a = MetricsCalculator.Aggregate(evaluated);
        void Add(string key, double value, int? numerator, int? denominator, int samples) =>
            store.Add(MetricValue.Record(executionId, revision, scope, targetId, scenarioId, key, value, numerator, denominator, samples));
        void Ratio(string key, Ratio r)
        {
            if (r.Value is { } v) Add(key, v, r.Numerator, r.Denominator, a.Items);
        }

        void Latency(string prefix, LatencySummary l)
        {
            if (l.MedianMs is { } median) Add(prefix + "-median-ms", median, null, null, l.Samples);
            if (l.P95Ms is { } p95) Add(prefix + "-p95-ms", p95, null, null, l.Samples);
            if (l.MaxMs is { } max) Add(prefix + "-max-ms", max, null, null, l.Samples);
        }

        Add("evaluated-items", a.Items, null, null, a.Items);
        Ratio("tool-selection", a.ToolSelection);
        Ratio("argument-accuracy", a.ArgumentAccuracy);
        Ratio("argument-schema-compliance", a.ArgumentSchemaCompliance);
        Ratio("execution-success", a.ExecutionSuccess);
        Ratio("output-correctness", a.OutputCorrectness);
        Ratio("multi-step", a.MultiStep);
        if (a.ExpectedFailures > 0) Add("expected-failures", a.ExpectedFailures, null, null, a.Items);
        Latency("tool-latency", a.ToolLatency);
        Latency("model-latency", a.ModelLatency);
        if (a.InputTokens is { } input) Add("input-tokens", input, null, null, a.Items);
        if (a.OutputTokens is { } output) Add("output-tokens", output, null, null, a.Items);
    }

    /// <summary>The scenario's own evaluation settings (pass policy, allowed errored share), from the evaluated snapshot.</summary>
    private static global::McpSentinel.Scenarios.Model.EvaluationConfig Evaluation(ExecutionScenario scenario)
    {
        var loaded = DocumentLoader.LoadScenario(scenario.Content, $"execution scenario {scenario.Key}");
        if (!loaded.Succeeded) throw new InvalidOperationException($"Scenario snapshot '{scenario.Key}' no longer loads: {string.Join("; ", loaded.Errors)}");
        return loaded.Value!.Document.Spec.Evaluation;
    }

    private static EngineOutcome Engine(ItemOutcome outcome) => Enum.Parse<EngineOutcome>(outcome.ToString());

    private static ItemOutcome Domain(EngineOutcome outcome) => Enum.Parse<ItemOutcome>(outcome.ToString());
}
