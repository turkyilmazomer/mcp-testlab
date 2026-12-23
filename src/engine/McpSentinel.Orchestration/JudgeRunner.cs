using System.Text.Json.Nodes;
using McpSentinel.Evaluation;
using McpSentinel.Evaluation.Assertions;
using McpSentinel.Evaluation.Judging;
using McpSentinel.Evaluation.Masking;
using McpSentinel.Providers;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Orchestration;

/// <summary>The judge configuration a run used (part of the experiment's identity, EVALUATION-SPEC §1).</summary>
public sealed record JudgeSummary(string Model, ModelIdentity Identity, int Samples, IReadOnlyList<RubricRef> Rubrics);

public sealed record RubricRef(string Ref, string ContentHash, string Source);

/// <summary>
/// Runs <c>judge</c> assertions after deterministic evaluation (EVALUATION-SPEC §8, ADR-016): masked excerpt →
/// n samples from the judge model → validated JSON (one retry per invalid answer) → majority vote. Judge results are
/// advisory in engine v1, so they never change an item's verdict; the verdict is still re-derived for consistency.
/// </summary>
public sealed class JudgeRunner(ResolvedModel judge, IReadOnlyDictionary<string, LoadedRubric> rubrics, int samples, Func<MaskingPolicy> masking)
{
    private const int DefaultMaxTokens = 1000;

    public IReadOnlyDictionary<string, LoadedRubric> Rubrics => rubrics;

    /// <summary>Loads every rubric file under the configured paths; duplicate key@version is a configuration error.</summary>
    public static Dictionary<string, LoadedRubric> LoadRubrics(LoadedProject project, JudgeConfig config)
    {
        var map = new Dictionary<string, LoadedRubric>(StringComparer.Ordinal);
        foreach (var relative in config.Rubrics)
        {
            var path = Path.GetFullPath(relative, project.BaseDirectory);
            var files = Directory.Exists(path)
                ? Directory.EnumerateFiles(path, "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
                : File.Exists(path) ? [path] : throw new ConfigurationException($"Judge rubric path not found: {path}");
            foreach (var file in files.Order(StringComparer.Ordinal))
            {
                var text = File.ReadAllText(file);
                if (DocumentLoader.DetectKind(text) != "JudgeRubric") continue;
                var result = DocumentLoader.LoadJudgeRubric(text, file);
                if (!result.Succeeded)
                    throw new ConfigurationException($"Invalid judge rubric {file}:\n" + string.Join("\n", result.Errors.Select(e => "  " + e)));
                var rubric = result.Value!;
                if (!map.TryAdd(rubric.Document.Ref, rubric))
                    throw new ConfigurationException($"Judge rubric {rubric.Document.Ref} is defined twice: {map[rubric.Document.Ref].Source} and {file}.");
            }
        }

        return map;
    }

    public async Task<ItemEvaluation> ApplyAsync(ScenarioDocument scenario, ItemEvaluation item, CancellationToken cancellationToken)
    {
        if (!item.Assertions.Any(a => a.Type == "judge")) return item;
        var results = new List<AssertionResult>();
        foreach (var result in item.Assertions)
        {
            if (result.Type != "judge") { results.Add(result); continue; }
            var spec = scenario.Spec.Assertions.First(a => a.Id == result.AssertionId);
            results.Add(await JudgeAsync(scenario, item, spec, cancellationToken).ConfigureAwait(false));
        }

        return ItemEvaluator.WithAssertionResults(scenario, item, results);
    }

    private async Task<AssertionResult> JudgeAsync(ScenarioDocument scenario, ItemEvaluation item, AssertionSpec spec, CancellationToken ct)
    {
        var rubricRef = spec.Config["rubric"]!.GetValue<string>();
        var rubric = rubrics[rubricRef].Document;   // presence checked before the run
        var criterionId = spec.Config["criterion"]?.GetValue<string>();
        var criterionText = criterionId is null ? spec.Description : scenario.Spec.AcceptanceCriteria.First(c => c.Id == criterionId).Text;
        var expected = new JsonObject
        {
            ["rubric"] = rubricRef, ["scale"] = rubric.Spec.Scale, ["criterion"] = criterionText,
            ["passThreshold"] = rubric.Spec.Scale == "score-1-5" ? rubric.Spec.PassThreshold : null,
        };
        AssertionResult Result(AssertionOutcome outcome, string message, JsonNode? actual = null) => new()
        {
            AssertionId = spec.Id, Type = "judge", Severity = spec.Severity, Outcome = outcome,
            Message = message, Expected = expected, Actual = actual,
        };

        // A judge has nothing meaningful to assess when the item itself was not evaluated.
        if (item.Outcome is ItemOutcome.Skipped or ItemOutcome.Cancelled || item.Trace.HarnessError is not null)
            return Result(AssertionOutcome.Skipped, $"Judge not run: the item was not evaluated ({item.Outcome}).");

        // ADR-020 / EVALUATION-SPEC §14: judge input is always masked.
        var excerpt = JudgeExcerpt.Build(scenario, item.Trace, rubric.Spec, criterionText);
        var masker = new Masker(masking());
        masker.Learn(excerpt);
        var masked = (JsonObject)masker.Mask(excerpt)!;
        var (system, user) = JudgePrompt.Build(rubric, masked);

        var n = spec.Config["samples"]?.GetValue<int>() ?? samples;
        var outcomes = new List<(JudgeSample? Sample, string? Error)>();
        var log = new JsonArray();
        int inputTokens = 0, outputTokens = 0;
        for (var i = 0; i < n; i++)
        {
            (JudgeSample? Sample, string? Error) outcome = (null, "not run");
            for (var attempt = 0; attempt < 2; attempt++)   // invalid output → retry once (§8)
            {
                try
                {
                    var response = await judge.Client.CompleteAsync(new ModelRequest
                    {
                        Messages = [ChatMessage.System(system), ChatMessage.User(user)],
                        ToolChoice = new ToolChoice("none"),
                        Parameters = Parameters(),
                    }, ct).ConfigureAwait(false);
                    inputTokens += response.InputTokens ?? 0;
                    outputTokens += response.OutputTokens ?? 0;
                    outcome = JudgeOutput.Parse(response.Text, rubric.Spec);
                    log.Add(new JsonObject
                    {
                        ["sample"] = i + 1, ["attempt"] = attempt + 1,
                        ["verdict"] = outcome.Sample?.Decision.ToString().ToLowerInvariant(), ["score"] = outcome.Sample?.Score,
                        ["rationale"] = outcome.Sample?.Rationale, ["confidence"] = outcome.Sample?.Confidence, ["error"] = outcome.Error,
                        ["raw"] = outcome.Error is null ? null : Clip(response.Text),   // invalid output kept for diagnosis (masked with the report)
                    });
                    if (outcome.Sample is not null) break;
                }
                catch (ModelProviderException ex)
                {
                    outcome = (null, $"judge provider error: {ex.Message}");
                    log.Add(new JsonObject { ["sample"] = i + 1, ["attempt"] = attempt + 1, ["error"] = outcome.Error });
                    if (ex.Transient) break;   // the provider already retried
                }
            }

            outcomes.Add(outcome);
        }

        var (verdict, message) = JudgeVote.Aggregate(outcomes);
        return Result(verdict, $"[judged, advisory · {rubricRef}] {message}", new JsonObject
        {
            // Not "inputTokens": "actual" is a masked content region, and key names containing "token" are masked there.
            ["judgeModel"] = judge.Key, ["samples"] = log, ["usage"] = new JsonObject { ["in"] = inputTokens, ["out"] = outputTokens },
        });
    }

    private static string? Clip(string? s) => s is null || s.Length <= 500 ? s : s[..500] + "…";

    /// <summary>Pinned judge settings: the model configuration's parameters, temperature 0 unless configured otherwise.</summary>
    private Providers.ModelParameters Parameters()
    {
        var p = judge.Config.Parameters;
        return new Providers.ModelParameters
        {
            Temperature = p.Temperature ?? 0, Seed = p.Seed, MaxTokens = p.MaxTokens ?? DefaultMaxTokens, Reasoning = p.Reasoning,
        };
    }
}
