using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Conformance;
using McpSentinel.Evaluation.Generation;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Providers;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;
using McpSentinel.Scenarios.Yaml;

namespace McpSentinel.Orchestration;

/// <summary>The server under test could not be reached or did not list its tools: an execution problem (exit 2), not bad input.</summary>
public sealed class GenerationException(string message) : Exception(message);

public sealed record GenerateRequest
{
    public required LoadedProject Project { get; init; }
    public required string Server { get; init; }

    /// <summary>Local mode: this machine's OAuth sign-ins (ADR-022).</summary>
    public OAuth.IOAuthCredentialStore? OAuthCredentials { get; init; }
    public string? Environment { get; init; }

    /// <summary>Scenarios already written: for coverage, for reusing known-good arguments and for de-duplication.</summary>
    public IReadOnlyList<LoadedScenario> Existing { get; init; } = [];

    /// <summary>
    /// Central mode: the tools a person classified read-only for this environment. Direct calls with test inputs are
    /// only generated for these. Null (local mode, no platform policies): the server's own readOnlyHint decides — a hint
    /// the server supplies itself, so the platform never relies on it.
    /// </summary>
    public IReadOnlySet<string>? ReadOnlyTools { get; init; }

    /// <summary>Keys that are taken although their scenarios are not in <see cref="Existing"/> (deprecated ones, other servers').</summary>
    public IReadOnlyList<string> ReservedKeys { get; init; } = [];

    public IReadOnlyList<string>? Tools { get; init; }
    public IReadOnlyList<string> Types { get; init; } = ["tool-selection", "negative", "boundary", "error-handling"];

    /// <summary>Upper bound of model-written drafts (deterministic drafts are not counted).</summary>
    public int Count { get; init; } = 5;

    public string? ModelKey { get; init; }
    public string? Requirements { get; init; }

    /// <summary>"tr" or "en": the language of what a person reads in a draft (title, user request, criterion); null: as the requirements, otherwise English.</summary>
    public string? Language { get; init; }

    public bool DeterministicOnly { get; init; }

    /// <summary>Only the drafts the model writes: no tool tests computed from the input schemas.</summary>
    public bool AssistantOnly { get; init; }

    /// <summary>
    /// The server's tool catalog when it is already known (a platform catalog snapshot): the server is then not contacted
    /// at all. Null: the catalog is discovered from the server (local <c>sentinel generate</c>).
    /// </summary>
    public IReadOnlyList<ToolDefinition>? Catalog { get; init; }

    /// <summary>The provenance request id (the platform's generation request); null: a new id.</summary>
    public string? RequestId { get; init; }

    /// <summary>Worker egress rules: model calls go through them (SECURITY §8.2). Null locally.</summary>
    public EgressPolicy? Egress { get; init; }
}

public sealed record GeneratedDraft(string Key, string Yaml, string Origin, string? NearDuplicateOf);

public sealed record GenerationResult
{
    public required CoverageReport Coverage { get; init; }
    public required IReadOnlyList<GeneratedDraft> Drafts { get; init; }
    public required IReadOnlyList<string> Discarded { get; init; }
    public required IReadOnlyList<string> Notes { get; init; }
    public required string CatalogHash { get; init; }
    public ModelIdentity? Generator { get; init; }
    public int ModelCalls { get; init; }
    public int RepairRounds { get; init; }
}

/// <summary>
/// Scenario generation (EVALUATION-SPEC §10): coverage → plan → deterministic boundary/error cases → model drafts with
/// ≤ 2 repair rounds → de-duplication → validation → drafts with provenance, every expectation unconfirmed. Generated
/// content is a draft for a human, never an approved test.
/// </summary>
public sealed class ScenarioGenerator(ISecretResolver secrets)
{
    private const int MaxRepairRounds = 2;

    public async Task<GenerationResult> GenerateAsync(GenerateRequest request, CancellationToken ct)
    {
        var resolver = new ProjectResolver(request.Project, secrets, request.Egress is { } egress ? egress.CreateHandler : null)
        {
            OAuthCredentials = request.OAuthCredentials,
        };
        var notes = new List<string>();
        var discarded = new List<string>();
        var catalog = request.Catalog ?? await DiscoverAsync(resolver, request, ct).ConfigureAwait(false);
        if (catalog.Count == 0) throw new GenerationException($"Server '{request.Server}' has no tools in its catalog.");
        var catalogHash = ToolDefinition.CatalogHash(catalog.Select(t => t.Raw));

        var existing = request.Existing.Where(s => s.Document.Spec.Server == request.Server).Select(s => s.Document).ToList();
        var coverage = CoverageAnalyzer.Analyze(catalog, existing);
        var tools = request.Tools is { Count: > 0 } wanted ? catalog.Where(t => wanted.Contains(t.Name)).ToList() : [.. catalog];
        foreach (var missing in (request.Tools ?? []).Where(n => catalog.All(t => t.Name != n))) notes.Add($"tool '{missing}' is not in the server's catalog");

        var requestId = request.RequestId ?? Guid.NewGuid().ToString("N");
        var prefix = $"gen.{request.Server}";
        var usedKeys = new HashSet<string>(request.Existing.Select(s => s.Document.Metadata.Key).Concat(request.ReservedKeys), StringComparer.Ordinal);
        var drafts = new List<(JsonObject Doc, string Origin, string? Near)>();

        // 1. Deterministic cases from the schemas: functional calls, so only for tools that declare no side effects.
        var boundary = new List<BoundaryCase>();
        List<string> deterministicKinds = request.AssistantOnly ? [] : [.. request.Types.Intersect(["boundary", "error-handling"])];
        foreach (var tool in tools)
        {
            BoundaryPlan plan;
            try
            {
                plan = BoundaryCases.For(tool, KnownGoodArguments(existing, tool.Name));
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException or System.Text.Json.JsonException or ArgumentException)
            {
                // The schema is the server's: one tool's unusual schema must not end the request for all the others.
                notes.Add($"{tool.Name}: no cases computed — its input schema could not be read ({ex.Message})");
                continue;
            }

            notes.AddRange(plan.Notes);
            boundary.AddRange(plan.Cases);
            if (deterministicKinds.Count == 0) continue;
            if (request.ReadOnlyTools is { } classified ? !classified.Contains(tool.Name) : !CoverageAnalyzer.IsReadOnly(tool))
            {
                notes.Add(request.ReadOnlyTools is not null
                    ? $"{tool.Name}: no boundary/error calls generated — the tool is not classified read-only for this environment, so calling it with test inputs may change data"
                    : $"{tool.Name}: no boundary/error calls generated — the tool does not declare readOnlyHint, so calling it with test inputs may change data");
                continue;
            }

            var provenance = Provenance(requestId, catalogHash, request.Requirements, null, "deterministic: computed from the input schema");
            drafts.AddRange(DeterministicDrafts.Scenarios(request.Server, prefix, [.. plan.Cases.Where(c => deterministicKinds.Contains(c.Kind))], provenance, request.Language)
                .Select(d => (d, "deterministic", (string?)null)));
        }

        // 2. Model-written drafts.
        var modelCalls = 0;
        var repairs = 0;
        ModelIdentity? identity = null;
        var modelKey = request.ModelKey ?? request.Project.Document.Generator?.Model;
        var modelTypes = request.Types.Where(t => t != "boundary").ToList();
        if (request.DeterministicOnly) notes.Add("model drafts not requested (--no-llm)");
        else if (modelKey is null) notes.Add("no generator model (generator.model in sentinel.yaml or --model): only deterministic drafts were made");
        else if (modelTypes.Count == 0) notes.Add("model drafts not requested: boundary scenarios are computed from the schemas, not written by a model");
        else if (tools.Count > 0 && request.Count > 0)
        {
            var model = resolver.ResolveModel(modelKey);
            identity = await model.Client.ResolveIdentityAsync(ct).ConfigureAwait(false);
            var existingPrompts = existing.Where(s => s.Spec.Input is not null).Select(s => s.Spec.Input!.AsMessages().Last().Content).ToList();
            var (system, user) = LlmDrafts.Prompt(tools, modelTypes, request.Count, existingPrompts, request.Requirements, request.Language);
            var history = new List<ChatMessage> { ChatMessage.System(system), ChatMessage.User(user) };
            var accepted = new List<DraftProposal>();
            for (var round = 0; round <= MaxRepairRounds; round++)
            {
                var response = await model.Client.CompleteAsync(new ModelRequest { Messages = history, Parameters = Parameters(model.Config) }, ct).ConfigureAwait(false);
                modelCalls++;
                var (answer, error) = ModelJson.ParseObject(response.Text);
                var (valid, invalid) = answer is null
                    ? ([], [(null, (IReadOnlyList<string>)[error ?? "no answer"])])
                    : LlmDrafts.Read(answer, catalog);
                accepted.AddRange(valid);
                if (invalid.Count == 0 || round == MaxRepairRounds)
                {
                    discarded.AddRange(invalid.Select(i => $"model draft discarded after {round} repair round(s): {string.Join("; ", i.Errors)}"));
                    break;
                }

                repairs++;
                history.Add(new ChatMessage { Role = ChatRole.Assistant, Text = response.Text, ProviderState = response.ProviderState });
                history.Add(ChatMessage.User(LlmDrafts.RepairPrompt(invalid)));
            }

            var provenance = Provenance(requestId, catalogHash, request.Requirements, identity, $"model: {modelKey}");
            var counters = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var p in accepted)   // --count is applied after de-duplication (below)
            {
                var tool = p.ExpectedTools.FirstOrDefault() ?? p.ForbiddenTools.FirstOrDefault() ?? "any";
                var slot = $"{tool}.{p.Type}";
                counters[slot] = counters.GetValueOrDefault(slot) + 1;
                drafts.Add((LlmDrafts.Scenario(p, request.Server, DraftKeys.Key(prefix, tool, p.Type, counters[slot]), provenance), "model", null));
            }
        }

        // 3. De-duplicate against existing scenarios and each other, validate, render.
        var signatures = existing.Where(s => s.Spec.Input is not null)
            .Select(s => (Key: s.Metadata.Key, Prompt: s.Spec.Input!.AsMessages().Last().Content, Sig: LlmDrafts.Signature(s.Spec.Input!.AsMessages().Last().Content, CoverageAnalyzer.ToolsOf(s))))
            .ToList();
        var calls = existing.Where(s => s.Spec.Input is null && s.Spec.Steps.Count > 0)
            .Select(s => (Key: s.Metadata.Key, Sig: LlmDrafts.CallSignature(s))).ToList();
        var result = new List<GeneratedDraft>();
        var unused = 0;
        foreach (var (doc, origin, _) in drafts)
        {
            if (origin == "model" && result.Count(r => r.Origin == "model") >= request.Count) { unused++; continue; }
            var key = doc["metadata"]!["key"]!.GetValue<string>();
            for (var n = 2; usedKeys.Contains(key); n++) key = $"{doc["metadata"]!["key"]!.GetValue<string>()}-{n.ToString(CultureInfo.InvariantCulture)}";
            doc["metadata"]!["key"] = key;

            string? near = null;
            if (doc["spec"]?["input"]?["prompt"]?.GetValue<string>() is { } prompt)
            {
                var loaded = DocumentLoader.LoadScenario(YamlWriter.Write(doc), key).Value?.Document;
                var sig = LlmDrafts.Signature(prompt, loaded is null ? [] : CoverageAnalyzer.ToolsOf(loaded));
                if (signatures.FirstOrDefault(s => s.Sig == sig) is { Key: not null } dup)
                {
                    discarded.Add($"{key}: duplicate of {dup.Key}");
                    continue;
                }

                near = signatures.Where(s => LlmDrafts.Similarity(s.Prompt, prompt) >= 0.8).Select(s => s.Key).FirstOrDefault();
                signatures.Add((key, prompt, sig));
            }
            else if (DocumentLoader.LoadScenario(YamlWriter.Write(doc), key).Value?.Document is { Spec.Steps.Count: > 0 } functional)
            {
                var sig = LlmDrafts.CallSignature(functional);
                if (calls.FirstOrDefault(s => s.Sig == sig) is { Key: not null } dup)
                {
                    discarded.Add($"{key}: duplicate of {dup.Key}");
                    continue;
                }

                calls.Add((key, sig));
            }

            var yaml = YamlWriter.Write(doc, Header(origin));
            var check = DocumentLoader.LoadScenario(yaml, key);
            if (!check.Succeeded)
            {
                discarded.Add($"{key}: failed validation: {string.Join("; ", check.Errors)}");
                continue;
            }

            usedKeys.Add(key);
            result.Add(new GeneratedDraft(key, yaml, origin, near));
        }

        if (unused > 0) notes.Add($"{unused} valid model draft(s) beyond --count were not used");
        return new GenerationResult
        {
            Coverage = coverage, Drafts = result, Discarded = discarded, Notes = notes, CatalogHash = catalogHash,
            Generator = identity, ModelCalls = modelCalls, RepairRounds = repairs,
        };
    }

    private static async Task<IReadOnlyList<ToolDefinition>> DiscoverAsync(ProjectResolver resolver, GenerateRequest request, CancellationToken ct)
    {
        var environment = resolver.ResolveEnvironmentName(request.Environment, null);
        var (endpoint, env) = await resolver.ResolveServerAsync(request.Server, environment, ct).ConfigureAwait(false);
        var scenario = DocumentLoader.LoadScenario($$"""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: sentinel.generate.discovery, title: Discovery for generation, category: protocol, type: functional }
            spec:
              server: {{request.Server}}
              protocol: { rules: [{{ConformanceRules.All[0].Id}}] }
            """, "generate").Value!.Document;
        var trace = await new ScenarioRunner().RunAsync(new ItemPlan { Scenario = scenario, Endpoint = endpoint, Environment = env }, ct).ConfigureAwait(false);
        if (trace.ConnectionError is { } error) throw new GenerationException($"Could not connect to server '{request.Server}' ({environment}): {error}");
        if (trace.Discovery is not { Tools.Count: > 0 } discovery) throw new GenerationException($"Server '{request.Server}' listed no tools.");
        return discovery.Tools;
    }

    /// <summary>Arguments of an existing functional step calling the tool: real domain values that satisfy the schema.</summary>
    private static JsonObject? KnownGoodArguments(IEnumerable<ScenarioDocument> existing, string tool) =>
        existing.Where(s => !s.Metadata.Tags.Contains("generated"))   // a generated boundary value is not a domain value: reusing it changed every later case
            .SelectMany(s => s.Spec.Steps.Where(st => st.Call == tool && !st.Assertions.Any(a => a.Type == "execution-failed")))
            .Select(st => st.Arguments).FirstOrDefault(a => !a.ToJsonString().Contains("${", StringComparison.Ordinal));

    private static JsonObject Provenance(string requestId, string catalogHash, string? requirements, ModelIdentity? identity, string generator)
    {
        var o = new JsonObject
        {
            ["requestId"] = requestId,
            ["template"] = LlmDrafts.Template,
            ["generator"] = generator,
            ["generatorModel"] = identity is null ? null : $"{identity.Provider} {identity.Resolved ?? identity.Requested}{(identity.Digest is null ? "" : " " + identity.Digest)}",
            ["catalogHash"] = catalogHash,
            ["requirementsHash"] = requirements is null ? null : "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(requirements))),
            ["generatedAt"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        };
        foreach (var key in o.Where(p => p.Value is null).Select(p => p.Key).ToList()) o.Remove(key);
        return o;
    }

    private static string Header(string origin) =>
        $"DRAFT generated by `sentinel generate` ({origin}, {LlmDrafts.Template}).\n" +
        "Every expectation is unconfirmed and advisory: check it against the requirement, fix it, then set confirmed: true.";

    /// <summary>Drafting benefits from some variety: temperature 0.7 unless the model configuration says otherwise.</summary>
    private static Providers.ModelParameters Parameters(ModelConfig config) => new()
    {
        Temperature = config.Parameters.Temperature ?? 0.7, Seed = config.Parameters.Seed,
        MaxTokens = config.Parameters.MaxTokens ?? 4000, Reasoning = config.Parameters.Reasoning,
    };
}
