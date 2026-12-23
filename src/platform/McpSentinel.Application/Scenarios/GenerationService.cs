using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Application.Executions;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Models;
using McpSentinel.Application.Registry;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Contracts.Workers;
using McpSentinel.Domain.Execution;
using McpSentinel.Domain.Models;
using McpSentinel.Domain.Registry;
using McpSentinel.Domain.Scenarios;
using McpSentinel.Evaluation.Generation;

namespace McpSentinel.Application.Scenarios;

/// <summary>
/// Central scenario generation (DOMAIN-MODEL §5 invariant 5): a person asks; a worker of the
/// environment's pool runs the engine's generator on the environment's latest catalog snapshot — the server under test is
/// not contacted — calling the permitted model through the pool's egress rules; the platform validates every draft it
/// returns and keeps the valid ones as v1 drafts with provenance. Nothing generated is ever confirmed or approved.
/// </summary>
public sealed class GenerationService(
    IGenerationStore generations, IScenarioStore scenarios, ICatalogStore catalog, IRegistryStore registry, IExecutionStore executions, IModelStore models,
    ServerRegistryService servers, ProjectService projects, ScenarioService scenarioService, ExecutionLimits limits, IUnitOfWork unitOfWork, TimeProvider clock,
    Audit.AuditLog audit)
{
    public const int MaxCount = 20;

    public async Task<GenerationRequestDto> RequestAsync(Caller caller, ProjectRef project, CreateGenerationRequest request, CancellationToken ct)
    {
        var (p, server, environment) = await servers.RequireServerEnvironmentAsync(project, request.Server, request.Environment, active: true, ct);
        var pool = await servers.PoolOfAsync(environment, $"the generation for '{server.Key}/{request.Environment}'", ct);

        // The catalog: the environment's latest discovery. Generation never connects to the server itself.
        var now = clock.GetUtcNow().UtcDateTime;
        var snapshotId = await catalog.PreviousSnapshotAsync(environment.Id, now.AddSeconds(1), ct)
                         ?? throw new ConflictException("no-catalog", $"'{server.Key}/{request.Environment}' has no completed discovery: discover its tools first.");
        var snapshot = (await catalog.GetSnapshotAsync(snapshotId, ct))!;
        var toolNames = snapshot.Tools.Select(t => t.ToolName).ToHashSet(StringComparer.Ordinal);
        var tools = request.Tools is { Count: > 0 } wanted ? wanted.Distinct(StringComparer.Ordinal).ToList() : null;
        if (tools?.FirstOrDefault(t => !toolNames.Contains(t)) is { } unknown)
            throw new RequestValidationException("unknown-tool", $"Tool '{unknown}' is not in the server's latest catalog.");
        var types = request.Types is { Count: > 0 } t ? t.Distinct(StringComparer.Ordinal).ToList() : ["tool-selection", "negative", "boundary", "error-handling"];
        if (types.FirstOrDefault(x => !LlmDrafts.Types.Contains(x)) is { } badType)
            throw new RequestValidationException("invalid-type", $"Unknown type '{badType}' (use {string.Join(", ", LlmDrafts.Types)}).");
        var count = request.Count ?? 5;
        if (count is < 1 or > MaxCount) throw new RequestValidationException("invalid-count", $"Count is 1–{MaxCount}.");
        if (request.Language is not (null or "tr" or "en"))
            throw new RequestValidationException("invalid-language", "Language is \"tr\" or \"en\".");
        if (request.Requirements is { Length: > GenerationRequest.MaxRequirements })
            throw new RequestValidationException("requirements-too-long", $"Requirements are at most {GenerationRequest.MaxRequirements} characters.");

        // The model: permitted for this project's data at the environment's effective classification (SECURITY §7).
        ModelConfigurationVersion? modelVersion = null;
        string? modelKey = null;
        var deterministicOnly = request.DeterministicOnly || request.Model is null;
        if (request.AssistantOnly && deterministicOnly)
            throw new RequestValidationException("model-required", "Assistant tests are written by a model: name one, or ask for tool tests.");
        if (!deterministicOnly)
        {
            var configuration = await models.FindModelConfigurationAsync(p.Id, request.Model!, ct)
                                ?? throw new NotFoundException("model-configuration-not-found", $"No model configuration '{request.Model}'.");
            modelVersion = (await models.ModelConfigurationVersionsAsync([configuration.Id], ct)).Single(v => v.Id == configuration.CurrentVersionId);
            var model = await models.GetAllowedModelAsync(modelVersion.AllowedModelId, ct);
            if (model is not { Enabled: true }) throw new RequestValidationException("model-not-allowed", $"The model of '{request.Model}' is no longer allowed.");
            var provider = (await models.GetProviderAsync(model.ProviderId, ct))!;
            DataClassificationPolicy.RequireProviderMayReceive(provider, DataClassificationPolicy.Effective(p.DataClassification, environment.DataClassification));
            modelKey = $"{configuration.Key}.v{modelVersion.VersionNumber}";
        }

        var parameters = new JsonObject
        {
            ["$v"] = 1,
            ["tools"] = tools is null ? null : new JsonArray([.. tools.Select(x => (JsonNode)x)]),
            ["types"] = new JsonArray([.. types.Select(x => (JsonNode)x)]),
            ["count"] = count,
            ["deterministicOnly"] = deterministicOnly,
            ["assistantOnly"] = request.AssistantOnly,
            ["model"] = modelKey,
            ["language"] = request.Language,
        };
        var inputs = new JsonObject
        {
            ["catalogHash"] = Hex(snapshot.ContentHash),
            ["requirementsHash"] = request.Requirements is null ? null : "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(request.Requirements))),
        };
        var job = Job.ForGeneration(p.Id, pool.Id, limits.MaxAttempts, now);
        executions.Add(job);
        var generation = GenerationRequest.Request(p.Id, server.Id, environment.Id, snapshot.Id, job.Id, caller.UserId, modelVersion?.Id, LlmDrafts.Template,
            parameters.ToJsonString(), request.Requirements, inputs.ToJsonString(), now);
        generations.Add(generation);
        await audit.RecordAsync("generation.requested", "generation-request", generation.Id.ToString(), p.Id, new
        {
            server = server.Key, environment = request.Environment, model = modelKey, types, count, tools, catalogHash = Hex(snapshot.ContentHash),
            requirementsHash = inputs["requirementsHash"]?.GetValue<string>(),
        }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return await ToDtoAsync(p, generation, ct);
    }

    /// <summary>
    /// "Suggest with AI" for an environment's tools: a model reads the latest catalog (names, descriptions, parameter names)
    /// and proposes what each tool does. Runs as a generation job on the environment's worker pool (the Api never contacts
    /// a model provider, ADR-004); the tool descriptions go to the model, so the model must be cleared for the data class.
    /// </summary>
    public async Task<GenerationRequestDto> RequestToolClassificationAsync(Caller caller, ProjectRef project, string serverKey, string environmentKey,
        CreateToolClassificationRequest request, CancellationToken ct)
    {
        var (p, server, environment) = await servers.RequireServerEnvironmentAsync(project, serverKey, environmentKey, active: true, ct);
        var pool = await servers.PoolOfAsync(environment, $"the suggestions for '{server.Key}/{environmentKey}'", ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var snapshotId = await catalog.PreviousSnapshotAsync(environment.Id, now.AddSeconds(1), ct)
                         ?? throw new ConflictException("no-catalog", $"'{server.Key}/{environmentKey}' has no completed discovery: discover its tools first.");
        var snapshot = (await catalog.GetSnapshotAsync(snapshotId, ct))!;

        var configuration = await models.FindModelConfigurationAsync(p.Id, request.Model ?? "", ct)
                            ?? throw new NotFoundException("model-configuration-not-found", $"No model configuration '{request.Model}'.");
        var modelVersion = (await models.ModelConfigurationVersionsAsync([configuration.Id], ct)).Single(v => v.Id == configuration.CurrentVersionId);
        var model = await models.GetAllowedModelAsync(modelVersion.AllowedModelId, ct);
        if (model is not { Enabled: true }) throw new RequestValidationException("model-not-allowed", $"The model of '{request.Model}' is no longer allowed.");
        var provider = (await models.GetProviderAsync(model.ProviderId, ct))!;
        DataClassificationPolicy.RequireProviderMayReceive(provider, DataClassificationPolicy.Effective(p.DataClassification, environment.DataClassification));
        var modelKey = $"{configuration.Key}.v{modelVersion.VersionNumber}";

        var parameters = new JsonObject
        {
            ["$v"] = 1, ["tools"] = null, ["types"] = new JsonArray(), ["count"] = 0, ["deterministicOnly"] = false, ["model"] = modelKey,
            ["language"] = request.Language == "tr" ? "tr" : "en",
        };
        var inputs = new JsonObject { ["catalogHash"] = Hex(snapshot.ContentHash), ["requirementsHash"] = null };
        var job = Job.ForGeneration(p.Id, pool.Id, limits.MaxAttempts, now);
        executions.Add(job);
        var generation = GenerationRequest.Request(p.Id, server.Id, environment.Id, snapshot.Id, job.Id, caller.UserId, modelVersion.Id, ToolClassifier.Template,
            parameters.ToJsonString(), null, inputs.ToJsonString(), now);
        generations.Add(generation);
        await audit.RecordAsync("tool-classification.requested", "generation-request", generation.Id.ToString(), p.Id,
            new { server = server.Key, environment = environmentKey, model = modelKey, catalogHash = Hex(snapshot.ContentHash), tools = snapshot.Tools.Count }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return await ToDtoAsync(p, generation, ct);
    }

    public async Task<GenerationRequestDto> GetAsync(ProjectRef project, Guid id, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var generation = await generations.GetGenerationAsync(p.Id, id, ct) ?? throw new NotFoundException("generation-not-found", "No such generation request.");
        return await ToDtoAsync(p, generation, ct);
    }

    public async Task<IReadOnlyList<GenerationRequestDto>> ListAsync(ProjectRef project, int? limit, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var result = new List<GenerationRequestDto>();
        foreach (var g in await generations.ListGenerationsAsync(p.Id, Math.Clamp(limit ?? 20, 1, 100), ct)) result.Add(await ToDtoAsync(p, g, ct));
        return result;
    }

    /// <summary>
    /// The job's input at claim (not saved here): the snapshot's raw definitions, and the server's scenarios as they are now
    /// (recorded by hash as an input). The worker gets the model, never the server's credentials.
    /// </summary>
    internal async Task<JobGeneration> InputAsync(GenerationRequest request, string? modelKey, CancellationToken ct)
    {
        var snapshot = (await catalog.GetSnapshotAsync(request.SnapshotId, ct))!;
        var definitions = (await catalog.DefinitionsAsync([.. snapshot.Tools.Select(t => t.DefinitionHash)], ct)).ToDictionary(d => Hex(d.DefinitionHash));
        var raw = snapshot.Tools.OrderBy(t => t.ToolName, StringComparer.Ordinal).Select(t => JsonNode.Parse(definitions[Hex(t.DefinitionHash)].Definition)!.AsObject()).ToList();

        if (request.Template == ToolClassifier.Template)
        {
            // Only the catalog and the model: no scenario of the project goes to a worker for this.
            request.Start(request.InputHashes);
            var asked = JsonNode.Parse(request.Parameters)!;
            return new JobGeneration(request.Id, null, [], 0, modelKey, null, raw, []) { Template = request.Template, Language = asked["language"]?.GetValue<string>() };
        }

        var server = (await registry.GetServerAsync(request.ServerId, ct))!;
        var rows = await scenarios.ListScenariosAsync(request.ProjectId, new ScenarioFilter(null, null, null, server.Key), ct);
        var existing = rows.Where(r => r.Scenario.Status == ScenarioStatus.Active).OrderBy(r => r.Scenario.Key, StringComparer.Ordinal).ToList();
        var inputs = JsonNode.Parse(request.InputHashes)!.AsObject();
        inputs["existingHash"] = McpSentinel.Scenarios.Json.JsonCanonicalizer.Hash(new JsonArray([.. existing.Select(r => (JsonNode)new JsonObject
        {
            ["key"] = r.Scenario.Key, ["contentHash"] = Hex(r.Current.ContentHash),
        })]));
        inputs["existing"] = existing.Count;
        request.Start(inputs.ToJsonString());

        // Keys are unique in the project and never freed: a deprecated scenario's key must not be proposed again.
        var all = await scenarios.ListScenariosAsync(request.ProjectId, new ScenarioFilter(null, null, null, null), ct);
        var given = existing.Select(r => r.Scenario.Key).ToHashSet(StringComparer.Ordinal);
        var policies = await registry.ToolPoliciesAsync(request.ServerEnvironmentId, ct);

        var parameters = JsonNode.Parse(request.Parameters)!;
        return new JobGeneration(request.Id, parameters["tools"]?.AsArray().Select(x => x!.GetValue<string>()).ToList(),
            [.. parameters["types"]!.AsArray().Select(x => x!.GetValue<string>())], parameters["count"]!.GetValue<int>(), modelKey, request.Requirements, raw,
            [.. existing.Select(r => JsonNode.Parse(r.Current.Content)!.AsObject())])
        {
            ReadOnlyTools = [.. policies.Where(p => p.Classification == Domain.Registry.ToolClassification.ReadOnly).Select(p => p.ToolName).Order(StringComparer.Ordinal)],
            ReservedKeys = [.. all.Select(r => r.Scenario.Key).Where(k => !given.Contains(k)).Order(StringComparer.Ordinal)],
            Language = parameters["language"]?.GetValue<string>(),
            AssistantOnly = parameters["assistantOnly"]?.GetValue<bool>() ?? false,
        };
    }

    /// <summary>
    /// The worker's result (lease checked by the caller; not saved here). Each draft is validated by the platform; the
    /// request completes with what was kept and why the rest was not. A repeat after the request finished changes nothing.
    /// </summary>
    internal async Task RecordAsync(GenerationRequest request, GenerationResultRequest result, Audit.AuditActor actor, CancellationToken ct)
    {
        if (request.IsFinished) return;
        var now = clock.GetUtcNow().UtcDateTime;
        var catalogHash = JsonNode.Parse(request.InputHashes)!["catalogHash"]!.GetValue<string>();
        if (result.Error is not null || result.CatalogHash != catalogHash)
        {
            request.Fail(result.Error ?? "The worker generated from another tool catalog than the request's.", now);
            await audit.RecordAsync("generation.failed", "generation-request", request.Id.ToString(), request.ProjectId, new { error = request.Error }, actor: actor, ct: ct);
            return;
        }

        if (request.Template == ToolClassifier.Template)
        {
            await RecordSuggestionsAsync(request, result, actor, now, ct);
            return;
        }

        var server = (await registry.GetServerAsync(request.ServerId, ct))!;
        var created = new List<string>();
        var refused = new List<string>();
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (var draft in result.Drafts)
        {
            var problem = await scenarioService.StageGeneratedDraftAsync(request, server.Key, catalogHash, draft.Yaml, taken, actor, ct);
            if (problem is null) created.Add(draft.Key);
            else refused.Add($"{draft.Key}: refused by the platform: {problem}");
        }

        var discarded = result.Discarded.Concat(refused).ToList();
        var summary = new JsonObject
        {
            ["$v"] = 1,
            ["generator"] = result.Generator is { } g ? $"{g.Provider} {g.Resolved ?? g.Requested}{(g.Digest is null ? "" : " " + g.Digest)}" : null,
            ["provider"] = result.Generator?.Provider,
            ["model"] = result.Generator is { } m ? m.Resolved ?? m.Requested : null,
            ["modelCalls"] = result.ModelCalls,
            ["repairRounds"] = result.RepairRounds,
            ["notes"] = new JsonArray([.. result.Notes.Take(200).Select(n => (JsonNode)Cut(n))]),
            ["discarded"] = new JsonArray([.. discarded.Take(200).Select(d => (JsonNode)Cut(d))]),
        };
        request.Complete(created.Count, discarded.Count, summary.ToJsonString(), now);
        await audit.RecordAsync("generation.completed", "generation-request", request.Id.ToString(), request.ProjectId, new
        {
            created, discarded = discarded.Count, generator = summary["generator"]?.GetValue<string>(), result.ModelCalls,
        }, actor: actor, ct: ct);
    }

    /// <summary>
    /// The model's suggestions become the tool policies' suggestions. Nothing a run uses changes: a tool stays
    /// unclassified, blocked and unconfirmed until a person decides (the dashboard offers "use the suggestion").
    /// A suggestion for a tool that is not in the environment's policies, or with an unknown class, is left out.
    /// </summary>
    private async Task RecordSuggestionsAsync(GenerationRequest request, GenerationResultRequest result, Audit.AuditActor actor, DateTime now, CancellationToken ct)
    {
        var generator = result.Generator is { } g ? $"{g.Provider} {g.Resolved ?? g.Requested}" : "unknown model";
        var applied = new List<string>();
        var left = new List<string>();
        foreach (var suggestion in result.Suggestions ?? [])
        {
            var classification = suggestion.Classification switch
            {
                "read-only" => Domain.Registry.ToolClassification.ReadOnly,
                "mutating" => Domain.Registry.ToolClassification.Mutating,
                "destructive" => Domain.Registry.ToolClassification.Destructive,
                "external" => Domain.Registry.ToolClassification.External,
                _ => (Domain.Registry.ToolClassification?)null,
            };
            var policy = classification is null ? null : await registry.FindToolPolicyAsync(request.ServerEnvironmentId, suggestion.Tool, ct);
            if (policy is null)
            {
                left.Add($"{Cut(suggestion.Tool)}: not a tool of this environment, or an unknown class");
                continue;
            }

            policy.Suggest(classification!.Value, suggestion.Reason, "model: " + generator);
            applied.Add(suggestion.Tool);
        }

        var summary = new JsonObject
        {
            ["$v"] = 1, ["generator"] = generator, ["provider"] = result.Generator?.Provider,
            ["model"] = result.Generator is { } m ? m.Resolved ?? m.Requested : null,
            ["modelCalls"] = result.ModelCalls, ["repairRounds"] = result.RepairRounds,
            ["notes"] = new JsonArray([.. result.Notes.Take(200).Select(n => (JsonNode)Cut(n))]),
            ["discarded"] = new JsonArray([.. left.Take(200).Select(d => (JsonNode)Cut(d))]),
        };
        request.Complete(applied.Count, left.Count, summary.ToJsonString(), now);
        await audit.RecordAsync("tool-classification.suggested", "generation-request", request.Id.ToString(), request.ProjectId,
            new { suggested = applied.Count, leftOut = left.Count, generator, result.ModelCalls }, actor: actor, ct: ct);
    }

    private async Task<GenerationRequestDto> ToDtoAsync(Domain.Workspace.Project p, GenerationRequest g, CancellationToken ct)
    {
        var environment = (await registry.GetServerEnvironmentAsync(g.ServerEnvironmentId, ct))!;
        var server = (await registry.GetServerAsync(g.ServerId, ct))!;
        var names = await scenarios.UserNamesAsync([g.RequestedByUserId], ct);
        var parameters = JsonNode.Parse(g.Parameters)!;
        var inputs = JsonNode.Parse(g.InputHashes)!;
        var result = g.Result is null ? null : JsonNode.Parse(g.Result)!;
        return new GenerationRequestDto(g.Id, server.Key, p.Environments.Single(e => e.Id == environment.ProjectEnvironmentId).Key, ApiEnum.Format(g.Status),
            new UserRefDto(g.RequestedByUserId, names.GetValueOrDefault(g.RequestedByUserId, "?")), g.CreatedUtc, g.CompletedUtc, g.Error, g.Template,
            parameters["model"]?.GetValue<string>(),
            new GenerationParametersDto(parameters["tools"]?.AsArray().Select(x => x!.GetValue<string>()).ToList(),
                [.. parameters["types"]!.AsArray().Select(x => x!.GetValue<string>())], parameters["count"]!.GetValue<int>(), parameters["deterministicOnly"]!.GetValue<bool>(),
                parameters["assistantOnly"]?.GetValue<bool>() ?? false),
            g.SnapshotId, inputs["catalogHash"]!.GetValue<string>(), inputs["requirementsHash"]?.GetValue<string>(), inputs["existingHash"]?.GetValue<string>(),
            g.Requirements,
            result is null
                ? null
                : new GenerationResultDto(g.DraftsCreated, g.DraftsDiscarded, result["generator"]?.GetValue<string>(), result["modelCalls"]!.GetValue<int>(),
                    result["repairRounds"]!.GetValue<int>(), [.. result["notes"]!.AsArray().Select(x => x!.GetValue<string>())],
                    [.. result["discarded"]!.AsArray().Select(x => x!.GetValue<string>())]),
            [.. (await generations.GeneratedScenariosAsync(g.Id, ct)).Select(s => new GeneratedScenarioDto(s.Key, s.Version, s.State, s.Category))]);
    }

    private static string Cut(string s) => s.Length <= 1000 ? s : s[..1000] + "…";

    private static string Hex(byte[] hash) => "sha256:" + Convert.ToHexStringLower(hash);
}
