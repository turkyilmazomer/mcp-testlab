using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Domain.Execution;
using McpSentinel.Evaluation;
using McpSentinel.Evaluation.Metrics;
using McpSentinel.Evaluation.Regression;
using McpSentinel.Scenarios;
using EngineOutcome = McpSentinel.Evaluation.ItemOutcome;

namespace McpSentinel.Application.Executions;

/// <summary>
/// A finished execution as the engine's regression comparer and quality gates read a run (EVALUATION-SPEC §11, §13): the
/// same <see cref="ComparableRun"/> the CLI builds from a run report, built here from what the platform stored — the
/// manifest (environment, content hashes, pinned model configurations), the CI context (server version), the workers'
/// versions (engine), each scenario × target's trial summary and the items' masked evaluations.
/// </summary>
public sealed class ComparableRuns(IResultStore results, IRegressionStore regression)
{
    public async Task<ComparableRun> BuildAsync(Execution execution, CancellationToken ct)
    {
        var manifest = JsonNode.Parse(execution.Manifest)!;
        var serverKey = manifest["server"]!["key"]!.GetValue<string>();
        // Target ordinal → model configuration key, its configuration (+ agent profile) hash and the pinned provider/model.
        var targetInfo = manifest["targets"]!.AsArray().ToDictionary(t => t!["ordinal"]!.GetValue<int>(), t =>
        {
            var model = t!["modelConfiguration"]!;
            var profile = t["agentProfile"]?["contentHash"]?.GetValue<string>();
            return (Key: model["key"]!.GetValue<string>(), ConfigHash: model["contentHash"]!.GetValue<string>() + (profile is null ? "" : "+" + profile),
                Identity: $"{model["provider"]!.GetValue<string>()}/{model["model"]!.GetValue<string>()} v{model["version"]!.GetValue<int>()}");
        });
        var targets = (await results.TargetsAsync(execution.Id, ct)).ToDictionary(t => t.Id, t => t.Ordinal);
        var items = await results.ItemsAsync(execution.Id, ct);
        var evaluations = await EvaluationsAsync(items, ct);

        var scenarios = new List<ComparableScenario>();
        foreach (var snapshot in (await results.ScenariosAsync(execution.Id, ct)).OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            var loaded = DocumentLoader.LoadScenario(snapshot.Content, $"execution scenario {snapshot.Key}").Value
                         ?? throw new InvalidOperationException($"Scenario snapshot '{snapshot.Key}' no longer loads.");
            var document = loaded.Document;
            foreach (var (targetId, ordinal) in targets.OrderBy(t => t.Value))
            {
                var trials = items.Where(i => i.ScenarioId == snapshot.Id && i.TargetId == targetId).OrderBy(i => i.TrialIndex).ToList();
                if (trials.Count == 0) continue;
                (string Key, string ConfigHash, string Identity)? target = ordinal == 0 ? null : targetInfo[ordinal];
                scenarios.Add(new ComparableScenario
                {
                    Key = snapshot.Key, Title = snapshot.Title, Target = target?.Key, Server = serverKey,
                    ContentHash = loaded.ContentHash, TargetConfigHash = target?.ConfigHash,
                    Tags = document.Metadata.Tags,
                    Summary = TrialSummary.From([.. trials.Select(i => Enum.Parse<EngineOutcome>(i.Outcome!.Value.ToString()))], document.Spec.Evaluation.PassPolicy,
                        document.Spec.Evaluation.MaxErroredRate),
                    Items = [.. trials.Where(i => evaluations.ContainsKey(i.Id)).Select(i => evaluations[i.Id])],
                });
            }
        }

        var versions = await regression.WorkerVersionsAsync(execution.Id, ct);
        return new ComparableRun
        {
            RunId = execution.Id.ToString(),
            Environment = manifest["server"]!["environment"]!.GetValue<string>(),
            EngineVersion = versions.Count == 0 ? "unknown" : string.Join("+", versions),
            ServerVersion = ServerVersion(execution.CiContext),
            ProviderModelIds = [.. evaluations.Values.SelectMany(e => e.Trace.ModelCalls).Select(m => m.ProviderModelId).OfType<string>().Distinct().Order(StringComparer.Ordinal)],
            ModelIdentities = targetInfo.Values.ToDictionary(t => t.Key, t => t.Identity, StringComparer.Ordinal),
            Scenarios = scenarios,
        };
    }

    /// <summary>The server version the CI context declares (free-form JSON: a <c>serverVersion</c> string, or none).</summary>
    public static string? ServerVersion(string? ciContext) =>
        ciContext is not null && JsonNode.Parse(ciContext) is JsonObject ci && ci["serverVersion"] is JsonValue v && v.TryGetValue<string>(out var version)
        && !string.IsNullOrWhiteSpace(version) ? version : null;

    /// <summary>The masked item evaluations the workers uploaded, for items that were evaluated (passed or failed).</summary>
    private async Task<Dictionary<long, ItemEvaluation>> EvaluationsAsync(IReadOnlyList<ExecutionItem> items, CancellationToken ct)
    {
        var result = new Dictionary<long, ItemEvaluation>();
        foreach (var page in items.Where(i => i.Outcome is Domain.Execution.ItemOutcome.Passed or Domain.Execution.ItemOutcome.Failed).Select(i => i.Id).Chunk(200))
            foreach (var (itemId, artifact) in await results.EvidenceAsync(page, ct))
                if (JsonSerializer.Deserialize<ItemEvaluation>(artifact.Decompress(), EvaluationJson.Options) is { } evaluation)
                    result[itemId] = evaluation;
        return result;
    }
}
