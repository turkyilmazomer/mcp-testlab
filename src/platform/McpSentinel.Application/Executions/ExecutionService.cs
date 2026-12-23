using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Models;
using McpSentinel.Application.Registry;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Executions;
using McpSentinel.Domain.Datasets;
using McpSentinel.Domain.Execution;
using McpSentinel.Domain.Models;
using McpSentinel.Domain.Registry;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Json;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Application.Executions;

/// <summary>Admin maxima for one execution (ARCHITECTURE §16 "feature limits").</summary>
public sealed class ExecutionLimits
{
    public int MaxScenarios { get; set; } = 200;
    public int MaxTrials { get; set; } = 100;
    public int MaxItems { get; set; } = 2000;
    public int MaxAttempts { get; set; } = 3;
}

/// <summary>
/// Creates executions (ARCHITECTURE §8.2 step 1–4): validate, authorize, pin every version in an immutable manifest, and
/// write execution, items and pending jobs in one transaction. Scheduling and running happen elsewhere (M4.2+).
/// </summary>
public sealed class ExecutionService(
    IExecutionStore store, IResultStore results, IRegistryStore registry, IModelStore models, Scenarios.IScenarioStore scenarioStore, Scenarios.ISuiteStore suites,
    Datasets.IDatasetStore datasets, ProjectService projects, AccessEvaluator access, IUnitOfWork unitOfWork, TimeProvider clock, ExecutionLimits limits,
    Audit.AuditLog audit, IGateStore gates, IRegressionStore regressions)
{
    public const string LiveMutatingPermission = "executions.run-live-mutating";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<(ExecutionDto Execution, bool Created)> CreateAsync(Caller caller, ProjectRef project, CreateExecutionRequest request, string? idempotencyKey,
        CancellationToken ct)
    {
        var (execution, created, _) = await CreateCoreAsync(caller, project, request, idempotencyKey, estimateOnly: false, ct);
        return (execution!, created);
    }

    /// <summary>
    /// What the run would use — items, model tokens and cost — without creating it; the same checks as creation run first,
    /// so a request that would be refused is refused here too (budgets excepted: the estimate is how to see them).
    /// </summary>
    public async Task<ExecutionEstimateDto> EstimateAsync(Caller caller, ProjectRef project, CreateExecutionRequest request, CancellationToken ct) =>
        (await CreateCoreAsync(caller, project, request, null, estimateOnly: true, ct)).Estimate!;

    /// <summary>The scenario key of a tool try: its one item is read at <c>items/tool-try/0/1</c>.</summary>
    public const string ToolTryKey = "tool-try";

    /// <summary>
    /// One call of one tool with the values a person typed ("Dene"). It is a run like any other for the worker, the tool
    /// policy, the audit log and retention, but of its own kind: the list of runs leaves it out, no gate judges it, and it
    /// has no version label, so it reaches neither a pass rate nor a release decision.
    /// </summary>
    public async Task<ExecutionDto> TryToolAsync(Caller caller, ProjectRef project, ToolTryRequest request, CancellationToken ct)
    {
        var document = new JsonObject
        {
            ["apiVersion"] = "sentinel/v1", ["kind"] = "Scenario",
            ["metadata"] = new JsonObject { ["key"] = ToolTryKey, ["title"] = request.Tool, ["category"] = "functional", ["type"] = "functional" },
            ["spec"] = new JsonObject
            {
                ["server"] = request.Server,
                ["steps"] = new JsonArray(new JsonObject
                {
                    ["id"] = "try", ["call"] = request.Tool, ["arguments"] = request.Arguments?.DeepClone() ?? new JsonObject(),
                    ["assertions"] = new JsonArray(new JsonObject { ["id"] = "succeeds", ["type"] = "execution-succeeded" }),
                }),
            },
        };
        var run = new CreateExecutionRequest(request.Server, request.Environment, [document.ToJsonString()], null, null, 1, caller.IsInteractive ? "ui" : "api", null);
        return (await CreateCoreAsync(caller, project, run, null, estimateOnly: false, ct, request)).Execution!;
    }

    /// <summary>
    /// A tool the policy does not let through is refused before anything is created, and one not known to only read is
    /// called only after a person confirmed it. True when the tool may change something (the live-mutating permission).
    /// </summary>
    private static bool RequireTryable(ToolTryRequest attempt, IReadOnlyList<ToolPolicy> policies)
    {
        var policy = policies.SingleOrDefault(t => t.ToolName == attempt.Tool)
                     ?? throw new NotFoundException("tool-not-found", $"No tool '{attempt.Tool}' is known for this environment: fetch the server's tools first.");
        if (policy.Action != ToolAction.Allow)
            throw new ConflictException("tool-not-allowed", $"The tool policy of this environment does not let '{attempt.Tool}' be called ({ApiEnum.Format(policy.Action)}).");
        if (policy.Classification != ToolClassification.ReadOnly && !attempt.Confirmed)
            throw new ConflictException("confirmation-required", $"'{attempt.Tool}' is not marked as read-only: confirm the call (confirmed: true).");
        return policy.Classification is ToolClassification.Mutating or ToolClassification.Destructive or ToolClassification.External;
    }

    private async Task<(ExecutionDto? Execution, bool Created, ExecutionEstimateDto? Estimate)> CreateCoreAsync(Caller caller, ProjectRef project,
        CreateExecutionRequest request, string? idempotencyKey, bool estimateOnly, CancellationToken ct, ToolTryRequest? attempt = null)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var requestHash = Hash(JsonSerializer.SerializeToNode(request));
        if (!estimateOnly && idempotencyKey is not null && await store.FindByIdempotencyKeyAsync(p.Id, idempotencyKey, ct) is { } earlier)
            return (await SameRequestOrConflictAsync(earlier, requestHash, project, ct), false, null);

        // What runs (ad-hoc documents, a suite, or a dataset version) and so which server.
        var source = await ResolveSourceAsync(p.Id, request, ct);
        if (attempt is not null) source = source with { Kind = ExecutionKind.ToolTry, Manifest = new JsonObject { ["kind"] = "tool-try", ["key"] = attempt.Tool } };
        var server = source.Server;
        if (server.Status != Domain.Common.ConfigurationStatus.Active) throw new ConflictException("server-archived", $"Server '{server.Key}' is archived.");

        // Where it runs.
        var environment = p.Environments.SingleOrDefault(e => e.Key == request.Environment)
                          ?? throw new NotFoundException("environment-not-found", $"No environment '{request.Environment}'.");
        var serverEnvironment = await registry.FindServerEnvironmentAsync(server.Id, environment.Id, ct)
                                ?? throw new NotFoundException("server-environment-not-found", $"Server '{server.Key}' has no '{environment.Key}' environment.");
        // ADR-009: central workers never start processes; stdio servers run with the CLI on the developer's machine.
        if (serverEnvironment.Transport == Transport.Stdio)
            throw new RequestValidationException("stdio-not-central", $"'{server.Key}/{environment.Key}' uses stdio, which only runs locally with the CLI (ADR-009).");
        var pool = await Registry.ServerRegistryService.PoolOfAsync(store, serverEnvironment, $"tests of '{server.Key}/{environment.Key}'", ct);
        // A server that does not answer makes every test fail for a reason that is not the test's: refused before anything is created. Not known (no recent check) does not refuse.
        if (!estimateOnly && (await registry.ServerChecksAsync([serverEnvironment.Id], ct)).GetValueOrDefault(serverEnvironment.Id) is { } check
            && check.State(serverEnvironment.Url, clock.GetUtcNow().UtcDateTime) == false)
            throw new ConflictException("server-unreachable", $"Server '{server.Key}/{environment.Key}' does not answer, so its tests cannot run: {check.Error}");
        var classification = DataClassificationPolicy.Effective(p.DataClassification, serverEnvironment.DataClassification);

        var scenarios = source.Scenarios.Select(s => s.Loaded).ToList();
        var problems = scenarios.Where(s => s.Document.Spec.Environment is { } env && env != request.Environment)
            .Select(s => $"'{s.Document.Metadata.Key}' requires environment '{s.Document.Spec.Environment}', not '{request.Environment}'.").ToList();
        if (problems.Count > 0) throw new RequestValidationException("invalid-scenario", string.Join("\n", problems.Take(20)));
        var trials = scenarios.ToDictionary(s => s.Document.Metadata.Key, s => request.Trials ?? s.Document.Spec.Evaluation.Trials);
        if (trials.Values.Any(t => t < 1 || t > limits.MaxTrials))
            throw new RequestValidationException("invalid-trials", $"Trials must be 1–{limits.MaxTrials}.");

        // With what: model configuration and agent profile versions, pinned now.
        var agentic = scenarios.Any(s => s.Document.Metadata.Category == ScenarioCategory.Agentic);
        // A suite or dataset is chosen by name, often with project default models: without agentic scenarios they are not used.
        if (!agentic && source.Kind != ExecutionKind.AdHoc) request = request with { Models = null, AgentProfile = null };
        if (!agentic && request.Models is { Count: > 0 })
            throw new RequestValidationException("models-not-used", "No scenario is agentic; models are not used by this execution.");
        // An estimate of an incomplete choice says what is missing instead of refusing (the Run page asks while the form is filled).
        var missingModels = agentic && request.Models is not { Count: > 0 };
        if (missingModels && !estimateOnly)
            throw new RequestValidationException("models-required", "Agentic scenarios need at least one model configuration.");
        var modelTargets = new List<(ModelConfiguration Configuration, ModelConfigurationVersion Version, AllowedModel Model, ModelProvider Provider)>();
        foreach (var key in (request.Models ?? []).Distinct(StringComparer.Ordinal))
        {
            var configuration = await models.FindModelConfigurationAsync(p.Id, key, ct)
                                ?? throw new NotFoundException("model-configuration-not-found", $"No model configuration '{key}'.");
            var version = (await models.ModelConfigurationVersionsAsync([configuration.Id], ct)).Single(v => v.Id == configuration.CurrentVersionId);
            var model = await models.GetAllowedModelAsync(version.AllowedModelId, ct);
            if (model is not { Enabled: true }) throw new RequestValidationException("model-not-allowed", $"The model of '{key}' is no longer allowed.");
            var provider = (await models.GetProviderAsync(model.ProviderId, ct))!;
            DataClassificationPolicy.RequireProviderMayReceive(provider, classification);   // SECURITY §7, at the effective level
            modelTargets.Add((configuration, version, model, provider));
        }

        AgentProfileVersion? profile = null;
        string? profileKey = null;
        if (request.AgentProfile is { } pk)
        {
            if (!agentic) throw new RequestValidationException("agent-profile-not-used", "No scenario is agentic; an agent profile is not used.");
            var header = await models.FindAgentProfileAsync(p.Id, pk, ct) ?? throw new NotFoundException("agent-profile-not-found", $"No agent profile '{pk}'.");
            profile = (await models.AgentProfileVersionsAsync([header.Id], ct)).Single(v => v.Id == header.CurrentVersionId);
            profileKey = header.Key;
        }

        // Live calls against tools a person classified as mutating need the explicit permission (SECURITY §4.2). "Live":
        // the scenario runs live, or it has setup/teardown steps (these always run live, also in stub and replay mode), or
        // it falls back to live calls for what its stubs or recordings do not cover. An unclassified tool cannot be allowed
        // in a production-like environment at all (PutToolPolicy); in other environments "allow by default" is the
        // owner's explicit choice for tools nobody classified.
        var policies = await registry.ToolPoliciesAsync(serverEnvironment.Id, ct);
        var liveMutating = attempt is not null
            ? RequireTryable(attempt, policies)
            : policies.Any(t => t.Classification is ToolClassification.Mutating or ToolClassification.Destructive or ToolClassification.External && t.Action == ToolAction.Allow)
              && scenarios.Any(s => MayCallLive(s.Document.Spec));
        if (liveMutating && !(await access.PermissionsOfAsync(caller, ct)).Has(LiveMutatingPermission, p.Id))
            throw new AccessDeniedException("live-mutating-requires-permission",
                $"This environment allows live calls to mutating tools; running live scenarios against it needs '{LiveMutatingPermission}'.");

        // An agentic scenario may name the models it is for (evaluation.models.include): it runs on those of the chosen
        // models only. Items used to be created for every model, and the excluded ones ended as harness errors.
        bool RunsOn(LoadedScenario s, int target) =>
            s.Document.Spec.Evaluation.Models?.Include is not { Count: > 0 } include || ModelInclusion.Includes(include, modelTargets[target].Configuration.Key);
        foreach (var s in scenarios.Where(s => s.Document.Metadata.Category == ScenarioCategory.Agentic && modelTargets.Count > 0))
            if (!Enumerable.Range(0, modelTargets.Count).Any(t => RunsOn(s, t)))
                throw new RequestValidationException("model-not-included",
                    $"Scenario '{s.Document.Metadata.Key}' only runs on {string.Join(", ", s.Document.Spec.Evaluation.Models!.Include!)} (its evaluation.models.include); none of them is among the chosen models.");
        var itemCount = scenarios.Sum(s => trials[s.Document.Metadata.Key]
            * (s.Document.Metadata.Category == ScenarioCategory.Agentic ? Enumerable.Range(0, modelTargets.Count).Count(t => RunsOn(s, t)) : 1));
        if (itemCount > limits.MaxItems) throw new RequestValidationException("too-many-items", $"{itemCount} items exceed the limit of {limits.MaxItems}.");

        if (request.MaxErrorRate is < 0 or > 1) throw new RequestValidationException("invalid-max-error-rate", "MaxErrorRate is a share from 0 to 1.");
        // A job re-run after a lost worker repeats its tool calls: never where live calls may change data (ARCHITECTURE §8.3).
        // A tool try is one call: a person sees that it was lost and presses again.
        var maxAttempts = liveMutating || attempt is not null ? 1 : limits.MaxAttempts;

        // Cost estimate and budgets (OQ-13): refused before anything is created when the estimate is over a budget.
        var settings = Workspace.ProjectSettings.Parse(p.Settings);
        var estimate = await EstimateAsync(scenarios, trials, modelTargets, itemCount, settings, ct);
        if (missingModels)
            estimate = estimate with { Notes = [.. estimate.Notes, "Agentic scenarios need at least one model configuration: choose the models to run them on."] };
        if (estimateOnly) return (null, false, estimate);
        if (settings.TokenBudgetPerExecution is { } tokenBudget && estimate.InputTokens + estimate.OutputTokens > tokenBudget)
            throw new ConflictException("over-token-budget",
                $"The run is estimated at {estimate.InputTokens + estimate.OutputTokens} model tokens, over the project's budget of {tokenBudget} per execution.");
        if (settings.CostBudgetPerExecution is { } costBudget && estimate.AgenticItems > 0)
        {
            if (estimate.Cost is null)
                throw new ConflictException("cost-unknown",
                    $"The project limits the cost per execution, but a model of this run has no price in {settings.Currency}: an administrator sets it on the allowed model.");
            if (estimate.Cost > costBudget)
                throw new ConflictException("over-cost-budget", $"The run is estimated at {estimate.Cost:0.####} {settings.Currency}, over the project's budget of {costBudget} per execution.");
        }

        var manifest = Manifest(p, server, environment.Key, serverEnvironment, classification, pool, source, trials, modelTargets, profileKey, profile, policies);
        manifest["maxErrorRate"] = request.MaxErrorRate ?? 0;
        manifest["maxAttempts"] = maxAttempts;
        // Pinned now, so the result is reproducible: the gate's policy version and the run regression rules compare with.
        manifest["gate"] = attempt is null ? await GateAsync(p.Id, source, request, ct) : null;   // a try is looked at, not judged
        manifest["baseline"] = await BaselineAsync(p.Id, source, request, ct);
        manifest["estimate"] = JsonSerializer.SerializeToNode(estimate, Json);
        manifest["budget"] = new JsonObject { ["tokens"] = settings.TokenBudgetPerExecution };
        manifest["capture"] = new JsonObject { ["rawPassedPercent"] = settings.RawCapturePercent };
        manifest["serverInstructions"] = settings.ServerInstructions;   // what the model is told, pinned with the run
        var now = clock.GetUtcNow().UtcDateTime;
        var execution = Execution.Create(p.Id, serverEnvironment.Id, source.Kind, ApiEnum.Parse<ExecutionTrigger>(request.Trigger ?? "api", "Trigger"),
            manifest.ToJsonString(), Hash(manifest), caller.UserId, caller.TokenId, idempotencyKey, requestHash, request.CiContext?.ToJsonString(), itemCount, now,
            source.DatasetVersionId);
        store.Add(execution);

        var modelless = scenarios.Any(s => s.Document.Metadata.Category != ScenarioCategory.Agentic) ? ExecutionTarget.Create(execution.Id, 0, null, null) : null;
        if (modelless is not null) store.Add(modelless);
        var targets = modelTargets.Select((t, i) => ExecutionTarget.Create(execution.Id, i + 1, t.Version.Id, profile?.Id)).ToList();
        targets.ForEach(store.Add);

        foreach (var s in scenarios)
        {
            var snapshot = ExecutionScenario.Snapshot(execution.Id, s.Document.Metadata.Key, s.Document.Metadata.Title, ApiEnum.Format(s.Document.Metadata.Category),
                s.Normalized.ToJsonString(), HashBytes(s.ContentHash));
            store.Add(snapshot);
            foreach (var target in s.Document.Metadata.Category == ScenarioCategory.Agentic ? targets.Where((_, t) => RunsOn(s, t)) : [modelless!])
                for (var trial = 0; trial < trials[s.Document.Metadata.Key]; trial++)
                {
                    var item = ExecutionItem.Create(execution.Id, target.Id, snapshot.Id, trial);
                    store.Add(item);
                    store.Add(Job.ForItems(p.Id, execution.Id, pool.Id, [item], priority: attempt is null ? 0 : 100, maxAttempts, now));   // one item per job (default batch size)
                }
        }

        await audit.RecordAsync("execution.created", "execution", execution.Id.ToString(), p.Id, new
        {
            kind = ApiEnum.Format(source.Kind), source = source.Manifest["key"]?.GetValue<string>(), server = server.Key, environment = environment.Key, items = itemCount, manifestHash = Convert.ToHexStringLower(execution.ManifestHash),
        }, ct: ct);
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException) when (idempotencyKey is not null)
        {
            // A parallel request with the same key won: answer as the retry would.
            unitOfWork.DiscardChanges();
            var winner = await store.FindByIdempotencyKeyAsync(p.Id, idempotencyKey, ct) ?? throw new InvalidOperationException("Idempotency race without a winner.");
            return (await SameRequestOrConflictAsync(winner, requestHash, project, ct), false, null);
        }

        return (await ToDtoAsync(execution, ct), true, estimate);
    }

    /// <summary>Model tokens per agentic item: the mean of earlier runs of the configuration, else an assumption (stated).</summary>
    private const long AssumedInputTokens = 3000, AssumedOutputTokens = 400;

    private async Task<ExecutionEstimateDto> EstimateAsync(List<LoadedScenario> scenarios, Dictionary<string, int> trials,
        List<(ModelConfiguration Configuration, ModelConfigurationVersion Version, AllowedModel Model, ModelProvider Provider)> modelTargets, int itemCount,
        Workspace.ProjectSettings settings, CancellationToken ct)
    {
        var perTarget = scenarios.Where(s => s.Document.Metadata.Category == ScenarioCategory.Agentic).Sum(s => trials[s.Document.Metadata.Key]);
        var targets = new List<TargetEstimateDto>();
        var notes = new List<string>();
        foreach (var (configuration, _, model, _) in modelTargets)
        {
            var (input, output, items) = await store.TokenHistoryAsync(configuration.Id, 10, ct);
            var history = items > 0;
            var inPerItem = history ? input / items : AssumedInputTokens;
            var outPerItem = history ? output / items : AssumedOutputTokens;
            if (!history) notes.Add($"No earlier run of '{configuration.Key}' reported tokens: {AssumedInputTokens} input and {AssumedOutputTokens} output tokens per item are assumed.");
            decimal? cost = null;
            var price = JsonNode.Parse(model.Pricing) as JsonObject;
            if (price?["inputPerMillionTokens"] is JsonValue pin && price["outputPerMillionTokens"] is JsonValue pout
                && (price["currency"]?.GetValue<string>() ?? "USD") == settings.Currency)
                cost = Math.Round((perTarget * inPerItem * pin.GetValue<decimal>() + perTarget * outPerItem * pout.GetValue<decimal>()) / 1_000_000m, 4);
            else if (perTarget > 0)
                notes.Add($"'{configuration.Key}' ({model.ModelId}) has no price in {settings.Currency}: its cost is not estimated.");
            targets.Add(new TargetEstimateDto(configuration.Key, perTarget, inPerItem, outPerItem, history ? "history" : "assumed", history ? items : null, cost));
        }

        var agentic = targets.Sum(t => t.Items);
        var total = agentic == 0 ? 0m : targets.All(t => t.Cost is not null || t.Items == 0) ? targets.Sum(t => t.Cost ?? 0) : (decimal?)null;
        return new ExecutionEstimateDto(itemCount, agentic, targets.Sum(t => t.Items * t.InputTokensPerItem), targets.Sum(t => t.Items * t.OutputTokensPerItem),
            total, settings.Currency, targets, notes);
    }

    /// <summary>A manual legal hold (DATABASE-DESIGN §9): while set, retention keeps all of the execution's evidence.</summary>
    public async Task<ExecutionDto> SetLegalHoldAsync(ProjectRef project, Guid executionId, LegalHoldRequest request, CancellationToken ct)
    {
        var e = await RequireAsync(project, executionId, ct);
        if (request.Hold && string.IsNullOrWhiteSpace(request.Reason)) throw new RequestValidationException("reason-required", "A legal hold needs a reason.");
        e.SetLegalHold(request.Hold, request.Reason);
        await audit.RecordAsync(request.Hold ? "execution.legal-hold-set" : "execution.legal-hold-released", "execution", e.Id.ToString(), e.ProjectId,
            new { request.Reason }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return await ToDtoAsync(e, ct);
    }

    public async Task<ExecutionDto> GetAsync(ProjectRef project, Guid executionId, CancellationToken ct) =>
        await ToDtoAsync(await RequireAsync(project, executionId, ct), ct);

    /// <summary>Null when <paramref name="ifNoneMatch"/> names the current version (live progress polls cheaply: 304).</summary>
    public async Task<(ExecutionDto? Execution, string ETag)> GetIfChangedAsync(ProjectRef project, Guid executionId, string? ifNoneMatch, CancellationToken ct)
    {
        var e = await RequireAsync(project, executionId, ct);
        var etag = Versions.ETag(e.RowVersion);
        return (Versions.NoneMatchHits(ifNoneMatch, etag) ? null : await ToDtoAsync(e, ct), etag);
    }

    /// <summary>Every item with its outcome and reason, ordered by scenario, target and trial (at most <see cref="ExecutionLimits.MaxItems"/>).</summary>
    public async Task<IReadOnlyList<ExecutionItemDto>> ItemsAsync(ProjectRef project, Guid executionId, CancellationToken ct)
    {
        var e = await RequireAsync(project, executionId, ct);
        var (targets, scenarios, configurations) = await LabelsAsync(e, ct);
        var attempts = await results.AttemptCountsAsync(e.Id, ct);
        return [.. (await results.ItemsAsync(e.Id, ct))
            .Select(i => ItemDto(i, targets, scenarios, configurations, attempts.GetValueOrDefault(i.Id)))
            .OrderBy(i => i.Scenario, StringComparer.Ordinal).ThenBy(i => i.TargetOrdinal).ThenBy(i => i.Trial)];
    }

    /// <summary>One item with its attempts and the assertion results of its completed attempt.</summary>
    public async Task<ExecutionItemDetailDto> ItemAsync(ProjectRef project, Guid executionId, string scenario, int target, int trial, CancellationToken ct)
    {
        var e = await RequireAsync(project, executionId, ct);
        var item = await RequireItemAsync(e, scenario, target, trial, ct);
        var (targets, scenarios, configurations) = await LabelsAsync(e, ct);
        var attempts = await results.AttemptsAsync(item.Id, ct);
        var completed = attempts.Where(a => a.Attempt.Status == AttemptStatus.Completed).Select(a => a.Attempt).LastOrDefault();
        var assertions = completed is null ? [] : await results.AssertionResultsAsync(completed.Id, ct);
        var hasTrace = completed is not null && (await results.EvidenceAsync([item.Id], ct)).ContainsKey(item.Id);
        // An abandoned attempt's termination reason is not shown: a worker's error text is unmasked exception text.
        return new ExecutionItemDetailDto(
            ItemDto(item, targets, scenarios, configurations, attempts.Count),
            [.. attempts.Select(a => new ItemAttemptDto(a.Attempt.AttemptNumber, ApiEnum.Format(a.Attempt.Status), a.Worker, a.Attempt.StartedUtc, a.Attempt.EndedUtc,
                a.Attempt.ObservedCatalogHash))],
            [.. assertions.Select(a => new AssertionResultDto(a.AssertionKey, a.Type, a.Blocking, a.Outcome, a.Message))],
            hasTrace)
        {
            Title = scenarios[item.ScenarioId].Title,
            UserInput = UserInputOf(scenarios[item.ScenarioId].Content),
        };
    }

    /// <summary>
    /// What the user says in a scenario's content: <c>spec.input.prompt</c>, or the user messages of
    /// <c>spec.input.messages</c> one per line. Null when the scenario has no input (it calls tools directly) or the
    /// content cannot be read.
    /// </summary>
    public static string? UserInputOf(string content)
    {
        try
        {
            var input = JsonNode.Parse(content)?["spec"]?["input"];
            if (input?["prompt"] is JsonValue prompt && prompt.TryGetValue<string>(out var text)) return string.IsNullOrWhiteSpace(text) ? null : text;
            var said = (input?["messages"] as JsonArray ?? [])
                .Where(m => (m?["role"]?.GetValue<string>() ?? "user") == "user")
                .Select(m => m?["content"] is JsonValue c && c.TryGetValue<string>(out var line) ? line : null)
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .ToList();
            return said.Count == 0 ? null : string.Join("\n", said);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// The masked item evaluation of the completed attempt — trace, tool calls and results, model turns — as the worker
    /// stored it (the trace viewer; SECURITY §4: raw payloads need <c>results.read-raw</c>).
    /// </summary>
    public async Task<JsonObject> TraceAsync(ProjectRef project, Guid executionId, string scenario, int target, int trial, CancellationToken ct)
    {
        var e = await RequireAsync(project, executionId, ct);
        var item = await RequireItemAsync(e, scenario, target, trial, ct);
        var evidence = await results.EvidenceAsync([item.Id], ct);
        if (!evidence.TryGetValue(item.Id, out var artifact)) throw new NotFoundException("trace-not-found", "This item has no stored trace (it has not completed, or ended without a result).");
        return JsonNode.Parse(artifact.Decompress())!.AsObject();
    }

    /// <summary>Items are addressed by what they are (DATABASE-DESIGN §2: <c>bigint</c> ids are never external identifiers).</summary>
    private async Task<ExecutionItem> RequireItemAsync(Execution e, string scenario, int target, int trial, CancellationToken ct) =>
        (trial >= 1 && target >= 0 ? await results.ItemAsync(e.Id, scenario, target, trial - 1, ct) : null)
        ?? throw new NotFoundException("item-not-found", $"No item {scenario}/{target}/{trial} in this execution.");

    private async Task<(Dictionary<Guid, int> Targets, Dictionary<Guid, ExecutionScenario> Scenarios, Dictionary<int, string> Configurations)> LabelsAsync(
        Execution e, CancellationToken ct)
    {
        var m = JsonNode.Parse(e.Manifest)!;
        var configurations = m["targets"]!.AsArray().ToDictionary(t => t!["ordinal"]!.GetValue<int>(), t => t!["modelConfiguration"]!["key"]!.GetValue<string>());
        var targets = (await results.TargetsAsync(e.Id, ct)).ToDictionary(t => t.Id, t => t.Ordinal);
        var scenarios = (await results.ScenariosAsync(e.Id, ct)).ToDictionary(s => s.Id);
        return (targets, scenarios, configurations);
    }

    private static ExecutionItemDto ItemDto(ExecutionItem i, Dictionary<Guid, int> targets, Dictionary<Guid, ExecutionScenario> scenarios,
        Dictionary<int, string> configurations, int attempts) =>
        new(scenarios[i.ScenarioId].Key, targets[i.TargetId], configurations.GetValueOrDefault(targets[i.TargetId]), i.TrialIndex + 1,
            ApiEnum.Format(i.Status), i.Outcome is { } o ? ApiEnum.Format(o) : null, i.FailureCategory, i.OutcomeReason, i.DurationMs, i.CompletedUtc, attempts);

    /// <summary>The latest evaluation revision's scenario verdicts and metrics (empty until the finalizer ran).</summary>
    public async Task<ExecutionResultsDto> ResultsAsync(ProjectRef project, Guid executionId, CancellationToken ct)
    {
        var e = await RequireAsync(project, executionId, ct);
        var verdict = e.Verdict is { } v ? ApiEnum.Format(v) : null;
        if (e.EvaluationRevision == 0) return new ExecutionResultsDto(e.Id, 0, verdict, e.VerdictReason, [], []);
        var (targets, scenarios, configurations) = await LabelsAsync(e, ct);
        var scenarioResults = (await results.ScenarioResultsAsync(e.Id, e.EvaluationRevision, ct))
            .Select(r => new ScenarioResultDto(scenarios[r.ScenarioId].Key, scenarios[r.ScenarioId].Title, targets[r.TargetId],
                configurations.GetValueOrDefault(targets[r.TargetId]), ApiEnum.Format(r.Verdict), r.Trials, r.Passed, r.Failed, r.Errored, r.Skipped, r.PassRate,
                r.WilsonLow, r.WilsonHigh, r.Flaky, r.Policy))
            .OrderBy(r => r.Scenario, StringComparer.Ordinal).ThenBy(r => r.TargetOrdinal).ToList();
        var metrics = (await results.MetricValuesAsync(e.Id, e.EvaluationRevision, ct))
            .Select(x => new MetricValueDto(ApiEnum.Format(x.ScopeType), x.TargetId is { } t ? targets[t] : null, x.ScenarioId is { } s ? scenarios[s].Key : null,
                x.MetricKey, x.Value, x.Numerator, x.Denominator, x.SampleCount))
            .OrderBy(x => x.Scope, StringComparer.Ordinal).ThenBy(x => x.TargetOrdinal).ThenBy(x => x.Scenario, StringComparer.Ordinal)
            .ThenBy(x => x.Key, StringComparer.Ordinal).ToList();
        return new ExecutionResultsDto(e.Id, e.EvaluationRevision, verdict, e.VerdictReason, scenarioResults, metrics);
    }

    /// <summary>
    /// Acceptance criteria against what happened (USER-WORKFLOWS §3.5): each criterion of each executed scenario version, per
    /// target, with its verifying assertions' result in every evaluated trial. Errored, skipped and cancelled items are not
    /// evaluations of the criteria and are left out, as in the metrics (EVALUATION-SPEC §9).
    /// </summary>
    public async Task<ExecutionCriteriaDto> CriteriaAsync(ProjectRef project, Guid executionId, CancellationToken ct)
    {
        var e = await RequireAsync(project, executionId, ct);
        var (targets, scenarios, configurations) = await LabelsAsync(e, ct);
        var planned = await results.ItemsAsync(e.Id, ct);
        var items = planned.Where(i => i.Outcome is ItemOutcome.Passed or ItemOutcome.Failed).ToList();
        var byItem = (await results.CompletedAssertionResultsAsync(e.Id, ct)).GroupBy(r => r.ExecutionItemId).ToDictionary(g => g.Key, g => g.ToList());
        var list = new List<ScenarioCriteriaDto>();
        foreach (var (targetId, ordinal) in targets.OrderBy(t => t.Value))
        {
            foreach (var scenario in scenarios.Values.OrderBy(s => s.Key, StringComparer.Ordinal))
            {
                var trials = items.Where(i => i.TargetId == targetId && i.ScenarioId == scenario.Id).OrderBy(i => i.TrialIndex).ToList();
                if (!planned.Any(i => i.TargetId == targetId && i.ScenarioId == scenario.Id)) continue;   // e.g. a functional scenario on a model target
                var criteria = (JsonNode.Parse(scenario.Content)?["spec"]?["acceptanceCriteria"] as JsonArray ?? []).Select(c =>
                {
                    var id = c!["id"]!.GetValue<string>();
                    var text = c["text"]!.GetValue<string>();
                    if (c["verification"]?.GetValue<string>() == "manual") return new CriterionResultDto(id, text, true, "manual", 0, 0, []);
                    var verifiedBy = c["verifiedBy"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
                    var checks = verifiedBy.Select(a =>
                    {
                        var found = trials.Select(i => (Trial: i.TrialIndex + 1, Result: byItem.GetValueOrDefault(i.Id)?.FirstOrDefault(r => r.AssertionKey == a))).ToList();
                        var first = found.Select(f => f.Result).FirstOrDefault(r => r is not null);
                        return new CriterionCheckDto(a, first?.Type ?? "", first?.Blocking ?? false,
                            [.. found.Select(f => new TrialCheckDto(f.Trial, f.Result?.Outcome ?? "not-run", f.Result?.Message))]);
                    }).ToList();
                    var met = trials.Count(i => verifiedBy.All(a => byItem.GetValueOrDefault(i.Id)?.FirstOrDefault(r => r.AssertionKey == a)?.Outcome == "passed"));
                    var outcome = trials.Count == 0 ? "not-evaluated" : met == trials.Count ? "passed" : met == 0 ? "failed" : "partial";
                    return new CriterionResultDto(id, text, false, outcome, met, trials.Count, checks);
                }).ToList();
                list.Add(new ScenarioCriteriaDto(scenario.Key, scenario.Title, ordinal, configurations.GetValueOrDefault(ordinal), criteria));
            }
        }

        return new ExecutionCriteriaDto(e.Id, list);
    }

    public async Task<ExecutionPage> ListAsync(ProjectRef project, DateTime? before, int? limit, CancellationToken ct)
    {
        var size = Math.Clamp(limit ?? 50, 1, 200);
        var page = await store.ListExecutionsAsync(project.Id, before, size + 1, ct);
        var items = page.Take(size).Select(e =>
        {
            var m = JsonNode.Parse(e.Manifest)!;
            return new ExecutionSummaryDto(e.Id, ApiEnum.Format(e.Kind), ApiEnum.Format(e.Status), m["server"]!["key"]!.GetValue<string>(),
                m["server"]!["environment"]!.GetValue<string>(), Counters(e), e.CreatedUtc, e.Verdict is { } v ? ApiEnum.Format(v) : null)
            {
                GateVerdict = e.GateVerdict is { } g ? ApiEnum.Format(g) : null,
            };
        }).ToList();
        return new ExecutionPage(items, page.Count > size ? items[^1].CreatedUtc : null);
    }

    public const string CancelPermission = "executions.cancel";

    /// <summary>
    /// Unclaimed jobs are cancelled at once; running ones see the request at their next heartbeat (M4.3). Needs
    /// <c>executions.cancel</c> — or the execution is the caller's own and the caller may still run executions: a CI
    /// pipeline stops the run it started when it is itself cancelled, without the right to stop anyone else's.
    /// </summary>
    public async Task<ExecutionDto> CancelAsync(Caller caller, ProjectRef project, Guid executionId, CancellationToken ct)
    {
        var permissions = await access.PermissionsOfAsync(caller, ct);
        if (!permissions.Has(CancelPermission, project.Id))
        {
            var execution = await RequireAsync(project, executionId, ct);
            if (!IsOwn(caller, execution) || !permissions.Has("executions.run", project.Id))
                throw new AccessDeniedException("permission-required", $"This needs the '{CancelPermission}' permission in this project, or the execution must be your own.");
        }

        return await ConcurrencyRetry.RunAsync(unitOfWork, () => CancelOnceAsync(project, executionId, ct));
    }

    /// <summary>Requested with a token: that same token. Otherwise: the same person, signed in.</summary>
    private static bool IsOwn(Caller caller, Execution e) =>
        e.RequestedByTokenId is { } token ? caller.TokenId == token : caller.IsInteractive && caller.UserId == e.RequestedByUserId;

    private async Task<ExecutionDto> CancelOnceAsync(ProjectRef project, Guid executionId, CancellationToken ct)
    {
        var execution = await RequireAsync(project, executionId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        execution.RequestCancel(now);
        var cancelledJobs = 0;
        foreach (var job in await store.UnclaimedJobsAsync(execution.Id, ct))
        {
            if (!job.CancelIfNotRunning(now)) continue;
            cancelledJobs++;
            execution.CountCancelled(job.Items.Count(item => item.Item.Cancel(now)));   // terminal: running jobs finishing later can complete the execution
        }

        if (await store.RunningJobCountAsync(execution.Id, ct) == 0) execution.MarkCancelled(now);
        await audit.RecordAsync("execution.cancel-requested", "execution", execution.Id.ToString(), project.Id, new { cancelledJobs }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return await ToDtoAsync(execution, ct);
    }

    private async Task<ExecutionDto> SameRequestOrConflictAsync(Execution earlier, byte[] requestHash, ProjectRef project, CancellationToken ct)
    {
        if (earlier.RequestHash is null || !earlier.RequestHash.AsSpan().SequenceEqual(requestHash))
            throw new ConflictException("idempotency-key-reused", "This Idempotency-Key was used for a different request.");
        return await GetAsync(project, earlier.Id, ct);
    }

    private static List<LoadedScenario> LoadScenarios(IReadOnlyList<string> documents, string serverKey, ExecutionLimits limits)
    {
        if (documents.Count > limits.MaxScenarios)
            throw new RequestValidationException("invalid-scenarios", $"Send 1–{limits.MaxScenarios} scenario documents.");
        var loaded = new List<LoadedScenario>();
        var problems = new List<string>();
        for (var i = 0; i < documents.Count; i++)
        {
            var result = DocumentLoader.LoadScenario(documents[i], $"scenarios[{i}]");
            if (!result.Succeeded)
            {
                problems.AddRange(result.Errors.Take(5).Select(e => $"scenarios[{i}]: {e}"));
                continue;
            }

            var spec = result.Value!.Document.Spec;
            if (spec.Server != serverKey) problems.Add($"scenarios[{i}]: targets server '{spec.Server}', not '{serverKey}'.");
            loaded.Add(result.Value);
        }

        foreach (var duplicate in loaded.GroupBy(s => s.Document.Metadata.Key).Where(g => g.Count() > 1))
            problems.Add($"Scenario key '{duplicate.Key}' appears more than once.");
        if (problems.Count > 0) throw new RequestValidationException("invalid-scenario", string.Join("\n", problems.Take(20)));
        return loaded;
    }

    /// <summary>A scenario to run and, for a suite or dataset, the platform version it comes from.</summary>
    private sealed record SourceScenario(LoadedScenario Loaded, int? Version, bool Approved);

    /// <summary>What an execution runs, resolved and frozen now (DOMAIN-MODEL §4, §6–7). <see cref="Manifest"/> is its manifest section.</summary>
    private sealed record ResolvedSource(ExecutionKind Kind, McpServer Server, List<SourceScenario> Scenarios, JsonObject Manifest, Guid? DatasetVersionId,
        Guid? DatasetId = null, Guid? DatasetGatePolicyId = null);

    private async Task<ResolvedSource> ResolveSourceAsync(Guid projectId, CreateExecutionRequest request, CancellationToken ct)
    {
        var sources = (request.Scenarios is { Count: > 0 } ? 1 : 0) + (request.Suite is null ? 0 : 1) + (request.Dataset is null ? 0 : 1);
        if (sources != 1) throw new RequestValidationException("invalid-source", "Send exactly one source: scenarios (documents), suite or dataset.");
        if (request.DatasetVersion is not null && request.Dataset is null)
            throw new RequestValidationException("invalid-source", "datasetVersion selects a version of a dataset: send dataset too.");

        if (request.Scenarios is { Count: > 0 } documents)
        {
            // Ad-hoc documents, validated with the engine's loader (same rules as the CLI).
            if (string.IsNullOrWhiteSpace(request.Server)) throw new RequestValidationException("server-required", "Ad-hoc scenarios name their server: send server.");
            var server = await registry.FindServerAsync(projectId, request.Server, ct) ?? throw new NotFoundException("server-not-found", $"No server '{request.Server}'.");
            var loaded = LoadScenarios(documents, server.Key, limits);
            return new ResolvedSource(ExecutionKind.AdHoc, server, [.. loaded.Select(l => new SourceScenario(l, null, false))], new JsonObject { ["kind"] = "ad-hoc" }, null);
        }

        if (request.Suite is { } suiteKey)
        {
            var suite = await suites.FindSuiteAsync(projectId, suiteKey, ct) ?? throw new NotFoundException("suite-not-found", $"No suite '{suiteKey}'.");
            if (suite.Entries.Count == 0) throw new RequestValidationException("empty-suite", $"Suite '{suite.Key}' has no scenarios.");
            var server = await SourceServerAsync(suite.ServerId, request.Server, ct);
            var members = (await scenarioStore.ScenariosByIdAsync([.. suite.Entries.Select(e => e.ScenarioId)], ct)).ToDictionary(x => x.Id);
            // Floating entries resolve to the scenario's current version now (drafts included); pinned entries to their version.
            var picked = suite.Entries.Select(e => (Scenario: members[e.ScenarioId], VersionId: e.PinnedVersionId ?? members[e.ScenarioId].CurrentVersionId!.Value,
                Pinned: e.PinnedVersionId is not null)).OrderBy(x => x.Scenario.Key, StringComparer.Ordinal).ToList();
            var versions = (await scenarioStore.ScenarioVersionsByIdAsync([.. picked.Select(x => x.VersionId)], ct)).ToDictionary(v => v.Id);
            var resolved = picked.Select(x => Platform(x.Scenario.Key, versions[x.VersionId], null)).ToList();
            var allApproved = resolved.All(r => r.Approved);
            return new ResolvedSource(ExecutionKind.Suite, server, resolved, new JsonObject
            {
                ["kind"] = "suite", ["key"] = suite.Key, ["allApproved"] = allApproved,
                ["entries"] = new JsonArray([.. picked.Select(x => (JsonNode)new JsonObject
                {
                    ["key"] = x.Scenario.Key, ["version"] = versions[x.VersionId].VersionNumber, ["state"] = ApiEnum.Format(versions[x.VersionId].State), ["pinned"] = x.Pinned,
                })]),
            }, null);
        }

        // DOMAIN-MODEL §6: the latest published version by default; drafts and retired versions are not run.
        var (dataset, version) = await Datasets.PublishedDatasetVersions.ResolveAsync(datasets, projectId, request.Dataset!, request.DatasetVersion, ct);
        var datasetServer = await SourceServerAsync(dataset.ServerId, request.Server, ct);
        var keys = (await scenarioStore.ScenariosByIdAsync([.. version.Entries.Select(e => e.ScenarioId)], ct)).ToDictionary(x => x.Id, x => x.Key);
        var pinned = (await scenarioStore.ScenarioVersionsByIdAsync([.. version.Entries.Select(e => e.ScenarioVersionId)], ct)).ToDictionary(v => v.Id);
        var entries = version.Entries.OrderBy(e => keys[e.ScenarioId], StringComparer.Ordinal)
            .Select(e => Platform(keys[e.ScenarioId], pinned[e.ScenarioVersionId], e.ContentHash)).ToList();
        var manifestHash = "sha256:" + Convert.ToHexStringLower(version.ManifestHash!);
        return new ResolvedSource(ExecutionKind.Dataset, datasetServer, entries, new JsonObject
        {
            ["kind"] = "dataset", ["key"] = dataset.Key, ["version"] = version.VersionNumber, ["label"] = version.Label, ["manifestHash"] = manifestHash,
            ["allApproved"] = true,
        }, version.Id, dataset.Id, dataset.GatePolicyId);
    }

    /// <summary>
    /// EVALUATION-SPEC §13: the dataset's gate binds its runs (a request may not choose another); otherwise the requested
    /// policy, otherwise the project default. The latest version is pinned with its content hash.
    /// </summary>
    private async Task<JsonObject?> GateAsync(Guid projectId, ResolvedSource source, CreateExecutionRequest request, CancellationToken ct)
    {
        QualityGatePolicy? policy;
        string origin;
        if (source.DatasetGatePolicyId is { } bound)
        {
            policy = await gates.GetPolicyAsync(bound, ct) ?? throw new InvalidOperationException("The dataset's gate policy does not exist.");
            if (request.Gate is { } asked && asked != policy.Key)
                throw new ConflictException("gate-set-by-dataset", $"Runs of this dataset are gated by '{policy.Key}'; another gate cannot be chosen.");
            origin = "dataset";
        }
        else if (request.Gate is { } key)
        {
            policy = await gates.FindPolicyAsync(projectId, key, ct) ?? throw new NotFoundException("gate-policy-not-found", $"No quality gate policy '{key}'.");
            origin = "request";
        }
        else
        {
            policy = await gates.ProjectDefaultPolicyAsync(projectId, ct);
            origin = "project";
        }

        if (policy is null) return null;
        var version = await gates.PolicyVersionAsync(policy.Id, policy.LatestVersionNumber, ct)
                      ?? throw new InvalidOperationException($"Policy '{policy.Key}' has no version {policy.LatestVersionNumber}.");
        return new JsonObject
        {
            ["policy"] = policy.Key, ["version"] = version.VersionNumber, ["contentHash"] = "sha256:" + Convert.ToHexStringLower(version.ContentHash),
            ["source"] = origin, ["maxErrorRate"] = request.MaxErrorRate,
        };
    }

    /// <summary>
    /// The run regression rules compare with: an explicit completed execution of the project, or a dataset's baseline of
    /// a tag; by default a dataset's active <c>default</c> baseline.
    /// </summary>
    private async Task<JsonObject?> BaselineAsync(Guid projectId, ResolvedSource source, CreateExecutionRequest request, CancellationToken ct)
    {
        if (request.Baseline is { } asked)
        {
            if (Guid.TryParse(asked, out var id))
            {
                var execution = await store.GetExecutionAsync(projectId, id, ct) ?? throw new NotFoundException("baseline-not-found", "No such baseline execution.");
                return execution.Status == ExecutionStatus.Completed
                    ? new JsonObject { ["execution"] = id.ToString() }
                    : throw new ConflictException("baseline-not-completed", "Only a completed execution is a baseline.");
            }

            if (source.DatasetId is not { } datasetId)
                throw new RequestValidationException("baseline-tag-needs-dataset", "A baseline tag names a dataset's baseline: run a dataset, or give an execution id.");
            var tagged = await regressions.ActiveBaselineAsync(datasetId, asked, ct)
                         ?? throw new NotFoundException("baseline-not-found", $"The dataset has no '{asked}' baseline.");
            return new JsonObject { ["execution"] = tagged.ExecutionId.ToString(), ["tag"] = asked, ["id"] = tagged.Id.ToString() };
        }

        return source.DatasetId is { } dataset && await regressions.ActiveBaselineAsync(dataset, Baseline.DefaultTag, ct) is { } active
            ? new JsonObject { ["execution"] = active.ExecutionId.ToString(), ["tag"] = Baseline.DefaultTag, ["id"] = active.Id.ToString() }
            : null;
    }

    /// <summary>The server of a suite or dataset; a server named in the request must be the same one.</summary>
    private async Task<McpServer> SourceServerAsync(Guid serverId, string? requested, CancellationToken ct)
    {
        var server = await registry.GetServerAsync(serverId, ct) ?? throw new InvalidOperationException("The source's server does not exist.");
        if (requested is not null && requested != server.Key)
            throw new RequestValidationException("server-mismatch", $"The source's scenarios target server '{server.Key}', not '{requested}'.");
        return server;
    }

    /// <summary>
    /// A stored scenario version, loaded as the CLI loads a file. Its content hash must still be the one stored (and, for
    /// a dataset entry, the one published): the loader is the hash's definition, so a difference means it changed.
    /// </summary>
    private static SourceScenario Platform(string key, Domain.Scenarios.ScenarioVersion version, byte[]? expectedHash)
    {
        var result = DocumentLoader.LoadScenario(version.Content, $"{key} v{version.VersionNumber}");
        if (!result.Succeeded)
            throw new ConflictException("scenario-not-loadable", $"'{key}' v{version.VersionNumber} no longer loads: {string.Join("; ", result.Errors.Take(3))}");
        var hash = HashBytes(result.Value!.ContentHash);
        if (!hash.AsSpan().SequenceEqual(version.ContentHash) || (expectedHash is not null && !hash.AsSpan().SequenceEqual(expectedHash)))
            throw new ConflictException("content-hash-mismatch", $"'{key}' v{version.VersionNumber} does not hash to its stored content hash; it is not run.");
        return new SourceScenario(result.Value, version.VersionNumber, version.State == Domain.Scenarios.ScenarioVersionState.Approved);
    }

    /// <summary>DOMAIN-MODEL §7: everything that determines the result, pinned and hashed; never a secret value.</summary>
    private static JsonObject Manifest(Domain.Workspace.Project project, McpServer server, string environmentKey, ServerEnvironment se,
        Domain.Common.DataClassification classification, WorkerPool pool, ResolvedSource source, Dictionary<string, int> trials,
        List<(ModelConfiguration Configuration, ModelConfigurationVersion Version, AllowedModel Model, ModelProvider Provider)> targets,
        string? profileKey, AgentProfileVersion? profile, IReadOnlyList<ToolPolicy> policies) => new()
    {
        ["$v"] = 1,
        ["format"] = "sentinel/v1",
        ["project"] = project.Key,
        ["server"] = new JsonObject
        {
            ["key"] = server.Key, ["environment"] = environmentKey, ["transport"] = ApiEnum.Format(se.Transport), ["endpointHost"] = se.EndpointHost,
            ["endpointConfigHash"] = Workers.WorkerProtocolService.ConfigHash(se),   // the claim refuses a changed connection
            ["defaultToolAction"] = ApiEnum.Format(se.DefaultToolAction), ["maxParallelItems"] = se.MaxParallelItems,
        },
        ["dataClassification"] = ApiEnum.Format(classification),
        ["workerPool"] = pool.Key,
        ["source"] = source.Manifest.DeepClone(),
        ["scenarios"] = new JsonArray([.. source.Scenarios.Select(s => (JsonNode)new JsonObject
        {
            ["key"] = s.Loaded.Document.Metadata.Key, ["category"] = ApiEnum.Format(s.Loaded.Document.Metadata.Category), ["contentHash"] = s.Loaded.ContentHash,
            ["version"] = s.Version, ["trials"] = trials[s.Loaded.Document.Metadata.Key],
        })]),
        ["targets"] = new JsonArray([.. targets.Select((t, i) => (JsonNode)new JsonObject
        {
            ["ordinal"] = i + 1,
            ["modelConfiguration"] = new JsonObject
            {
                ["key"] = t.Configuration.Key, ["version"] = t.Version.VersionNumber, ["contentHash"] = Convert.ToHexStringLower(t.Version.ContentHash),
                ["provider"] = t.Provider.Key, ["model"] = t.Model.ModelId,
            },
            ["agentProfile"] = profile is null ? null : new JsonObject
            {
                ["key"] = profileKey, ["version"] = profile.VersionNumber, ["contentHash"] = Convert.ToHexStringLower(profile.ContentHash),
            },
        })]),
        ["toolPolicies"] = new JsonArray([.. policies.OrderBy(t => t.ToolName, StringComparer.Ordinal).Select(t => (JsonNode)new JsonObject
        {
            ["tool"] = t.ToolName, ["classification"] = ApiEnum.Format(t.Classification), ["action"] = ApiEnum.Format(t.Action),
            ["blockInvalidArguments"] = t.BlockInvalidArguments,
        })]),
    };

    private async Task<Execution> RequireAsync(ProjectRef project, Guid executionId, CancellationToken ct) =>
        await store.GetExecutionAsync(project.Id, executionId, ct) ?? throw new NotFoundException("execution-not-found", "No such execution.");

    private async Task<ExecutionDto> ToDtoAsync(Execution e, CancellationToken ct)
    {
        var m = JsonNode.Parse(e.Manifest)!;
        var snapshots = await store.ScenariosAsync(e.Id, ct);
        var targets = new List<ExecutionTargetDto>();
        if (snapshots.Any(s => s.Category != "agentic")) targets.Add(new ExecutionTargetDto(0, null, null, null, null));   // protocol/functional: no model
        targets.AddRange(m["targets"]!.AsArray().Select(t => new ExecutionTargetDto(
            t!["ordinal"]!.GetValue<int>(), t["modelConfiguration"]!["key"]!.GetValue<string>(), t["modelConfiguration"]!["version"]!.GetValue<int>(),
            t["agentProfile"]?["key"]?.GetValue<string>(), t["agentProfile"]?["version"]?.GetValue<int>())));
        var versions = m["scenarios"]!.AsArray().ToDictionary(x => x!["key"]!.GetValue<string>(), x => x!["version"]?.GetValue<int>());
        var scenarios = snapshots.OrderBy(s => s.Key, StringComparer.Ordinal)
            .Select(s => new ExecutionScenarioDto(s.Key, s.Title, s.Category, "sha256:" + Convert.ToHexStringLower(s.ContentHash))
            {
                Version = versions.GetValueOrDefault(s.Key),
            }).ToList();
        var src = m["source"];
        var source = new ExecutionSourceDto(src?["kind"]?.GetValue<string>() ?? "ad-hoc", src?["key"]?.GetValue<string>(), src?["version"]?.GetValue<int>(),
            src?["label"]?.GetValue<string>(), src?["manifestHash"]?.GetValue<string>(), src?["allApproved"]?.GetValue<bool>() ?? false);
        return new ExecutionDto(e.Id, ApiEnum.Format(e.Kind), ApiEnum.Format(e.Status), ApiEnum.Format(e.Trigger), m["server"]!["key"]!.GetValue<string>(),
            m["server"]!["environment"]!.GetValue<string>(), "sha256:" + Convert.ToHexStringLower(e.ManifestHash), Counters(e), targets, scenarios,
            e.RequestedByUserId, e.CreatedUtc, e.StartedUtc, e.CompletedUtc, e.CancelRequestedUtc, e.Verdict is { } v ? ApiEnum.Format(v) : null, e.VerdictReason)
        {
            ETag = Versions.ETag(e.RowVersion),
            Source = source,
            GateVerdict = e.GateVerdict is { } g ? ApiEnum.Format(g) : null,
            Gate = m["gate"] is JsonObject gate
                ? new ExecutionGateDto(gate["policy"]!.GetValue<string>(), gate["version"]!.GetValue<int>(), gate["source"]!.GetValue<string>(),
                    gate["maxErrorRate"]?.GetValue<double>())
                : null,
            Baseline = m["baseline"] is JsonObject baseline
                ? new ExecutionBaselineDto(baseline["execution"]!.GetValue<Guid>(), baseline["tag"]?.GetValue<string>())
                : null,
            Estimate = m["estimate"] is JsonObject estimate ? estimate.Deserialize<ExecutionEstimateDto>(Json) : null,
            InputTokens = e.InputTokens,
            OutputTokens = e.OutputTokens,
            CancelReason = e.CancelReason,
            LegalHold = e.LegalHold,
            LegalHoldReason = e.LegalHoldReason,
        };
    }

    private static ExecutionCounters Counters(Execution e) => new(e.TotalItems, e.CompletedItems, e.PassedItems, e.FailedItems, e.ErroredItems);

    private static bool MayCallLive(ScenarioSpec spec) =>
        (spec.ToolExecution?.Mode ?? ToolExecutionMode.Live) == ToolExecutionMode.Live
        || spec.Setup.Count > 0 || spec.Teardown.Count > 0
        || spec.ToolExecution?.OnUnmatched == UnmatchedStubBehaviour.Live;

    private static byte[] Hash(JsonNode? node) => HashBytes(JsonCanonicalizer.Hash(node));

    private static byte[] HashBytes(string sha256) => Convert.FromHexString(sha256["sha256:".Length..]);
}

public sealed class WorkerPoolService(IExecutionStore store, IUnitOfWork unitOfWork, Audit.AuditLog audit, Workers.WorkerProtocolOptions protocol, TimeProvider clock)
{
    /// <summary>Workers seen within <paramref name="hours"/> (default a day), live ones first, then by pool and instance.</summary>
    public async Task<IReadOnlyList<WorkerDto>> ListWorkersAsync(int? hours, CancellationToken ct)
    {
        if (hours is < 1 or > 24 * 30) throw new RequestValidationException("hours-invalid", "hours must be 1–720.");
        var now = clock.GetUtcNow().UtcDateTime;
        var liveSince = now.AddSeconds(-3 * protocol.HeartbeatSeconds);
        return [.. (await store.ListWorkersAsync(now.AddHours(-(hours ?? 24)), ct))
            .Select(r => ToDto(r.Worker, r.Pool, r.RunningJobs, liveSince))
            .OrderByDescending(w => w.Live).ThenBy(w => w.Pool, StringComparer.Ordinal).ThenBy(w => w.InstanceName, StringComparer.Ordinal).ThenByDescending(w => w.RegisteredUtc)];
    }

    /// <summary>
    /// Drain (finish running jobs, take no new ones: before an upgrade or scale-down), disable (take nothing) or activate.
    /// The worker learns the status at its next heartbeat; claims are refused at once.
    /// </summary>
    public async Task<WorkerDto> SetWorkerStatusAsync(Guid workerId, string action, CancellationToken ct)
    {
        var worker = await store.FindWorkerAsync(workerId, ct);
        if (worker is null || worker.Status == WorkerStatus.Retired) throw new NotFoundException("worker-not-found", "No such worker.");
        var auditAction = action switch
        {
            "drain" => "worker.drained",
            "disable" => "worker.disabled",
            "activate" => "worker.activated",
            _ => throw new RequestValidationException("action-invalid", "The action must be drain, disable or activate."),
        };
        if (action == "drain") worker.Drain();
        else if (action == "disable") worker.Disable();
        else worker.Activate();

        await audit.RecordAsync(auditAction, "worker", worker.Id.ToString(), null,
            new { worker.InstanceName, status = ApiEnum.Format(worker.Status) }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        var row = (await store.ListWorkersAsync(DateTime.MinValue, ct)).Single(r => r.Worker.Id == workerId);
        return ToDto(row.Worker, row.Pool, row.RunningJobs, clock.GetUtcNow().UtcDateTime.AddSeconds(-3 * protocol.HeartbeatSeconds));
    }

    /// <summary>
    /// Removes a registration that is no longer alive (no heartbeat for three intervals, nothing running): the list stays
    /// about the workers that exist. Its attempts and audit history keep pointing at it; a restarted process registers anew.
    /// </summary>
    public async Task RemoveWorkerAsync(Guid workerId, CancellationToken ct)
    {
        var worker = await store.FindWorkerAsync(workerId, ct) ?? throw new NotFoundException("worker-not-found", "No such worker.");
        var row = (await store.ListWorkersAsync(DateTime.MinValue, ct)).Single(r => r.Worker.Id == workerId);
        if (worker.LastHeartbeatUtc >= clock.GetUtcNow().UtcDateTime.AddSeconds(-3 * protocol.HeartbeatSeconds))
            throw new ConflictException("worker-live", "This worker is still running: drain it and stop its process first.");
        if (row.RunningJobs > 0) throw new ConflictException("worker-busy", "This worker still holds running jobs.");
        worker.Retire();
        await audit.RecordAsync("worker.removed", "worker", worker.Id.ToString(), null, new { worker.InstanceName, pool = row.Pool }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    private static WorkerDto ToDto(Worker w, string pool, int running, DateTime liveSince) =>
        new(w.Id, pool, w.ClientId, w.InstanceName, w.Version, ApiEnum.Format(w.Status), w.RegisteredUtc, w.LastHeartbeatUtc, w.CurrentLoad, running,
            w.LastHeartbeatUtc >= liveSince);

    public async Task<IReadOnlyList<WorkerPoolDto>> ListAsync(CancellationToken ct) =>
        [.. (await store.ListPoolsAsync(ct)).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new WorkerPoolDto(p.Key, p.Name, p.NetworkZone, p.Enabled))];

    public async Task<WorkerPoolDto> CreateAsync(CreateWorkerPoolRequest request, CancellationToken ct)
    {
        var pool = WorkerPool.Create(request.Key, request.Name, request.NetworkZone);
        store.AddPool(pool);
        await audit.RecordAsync("worker-pool.created", "worker-pool", pool.Key, null, new { pool.Name, pool.NetworkZone }, ct: ct);
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException("worker-pool-exists", $"Worker pool '{request.Key}' already exists.");
        }

        return new WorkerPoolDto(pool.Key, pool.Name, pool.NetworkZone, pool.Enabled);
    }
}
