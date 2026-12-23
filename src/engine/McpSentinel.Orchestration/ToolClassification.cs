using McpSentinel.Evaluation.Generation;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Providers;
using McpSentinel.Scenarios;

namespace McpSentinel.Orchestration;

public sealed record ClassifyToolsRequest
{
    public required LoadedProject Project { get; init; }
    public required string ModelKey { get; init; }
    public required IReadOnlyList<ToolDefinition> Catalog { get; init; }

    /// <summary>"tr" for Turkish reasons, otherwise English.</summary>
    public string? Language { get; init; }

    public EgressPolicy? Egress { get; init; }
}

public sealed record ToolClassificationResult(IReadOnlyList<ToolSuggestion> Suggestions, IReadOnlyList<string> Notes, string CatalogHash, ModelIdentity Generator,
    int ModelCalls, int RepairRounds);

/// <summary>
/// Has a model suggest what each tool of a catalog does (ToolClassifier), in batches, with one repair round per batch.
/// The server under test is not contacted; model calls go through the egress policy like every other model call.
/// </summary>
public sealed class ToolClassificationRunner(ISecretResolver secrets)
{
    public async Task<ToolClassificationResult> ClassifyAsync(ClassifyToolsRequest request, CancellationToken ct)
    {
        if (request.Catalog.Count == 0) throw new GenerationException("The server has no tools in its catalog.");
        var resolver = new ProjectResolver(request.Project, secrets, request.Egress is { } egress ? egress.CreateHandler : null);
        var model = resolver.ResolveModel(request.ModelKey);
        var identity = await model.Client.ResolveIdentityAsync(ct).ConfigureAwait(false);
        var parameters = new ModelParameters
        {
            Temperature = model.Config.Parameters.Temperature ?? 0, Seed = model.Config.Parameters.Seed,
            MaxTokens = model.Config.Parameters.MaxTokens ?? 4000, Reasoning = model.Config.Parameters.Reasoning,
        };

        var suggestions = new List<ToolSuggestion>();
        var notes = new List<string>();
        int calls = 0, repairs = 0;
        foreach (var batch in request.Catalog.OrderBy(t => t.Name, StringComparer.Ordinal).Chunk(ToolClassifier.BatchSize))
        {
            var (system, user) = ToolClassifier.Prompt(batch, request.Language);
            var history = new List<ChatMessage> { ChatMessage.System(system), ChatMessage.User(user) };
            var accepted = new List<ToolSuggestion>();
            for (var round = 0; round <= 1; round++)
            {
                var response = await model.Client.CompleteAsync(new ModelRequest { Messages = history, Parameters = parameters }, ct).ConfigureAwait(false);
                calls++;
                var (answer, error) = ModelJson.ParseObject(response.Text);
                var (read, problems) = answer is null ? ([], [error ?? "no answer"]) : ToolClassifier.Read(answer, batch);
                accepted.AddRange(read.Where(r => accepted.All(a => a.Tool != r.Tool)));
                var open = batch.Where(t => accepted.All(a => a.Tool != t.Name)).Select(t => t.Name).ToList();
                if (open.Count == 0) break;
                if (round == 1)
                {
                    notes.AddRange(open.Select(n => $"{n}: the model gave no usable classification"));
                    break;
                }

                repairs++;
                history.Add(new ChatMessage { Role = ChatRole.Assistant, Text = response.Text, ProviderState = response.ProviderState });
                history.Add(ChatMessage.User(ToolClassifier.RepairPrompt(answer is null ? [error ?? "the answer was not JSON", .. open.Select(n => $"{n}: no classification in the answer")] : problems)));
            }

            suggestions.AddRange(accepted);
        }

        if (suggestions.Count == 0) throw new GenerationException("The model gave no usable classification for any tool: " + string.Join("; ", notes.Take(5)));
        return new ToolClassificationResult(suggestions, notes, ToolDefinition.CatalogHash(request.Catalog.Select(t => t.Raw)), identity, calls, repairs);
    }
}
