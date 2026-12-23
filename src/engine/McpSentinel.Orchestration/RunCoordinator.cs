using System.Diagnostics;
using McpSentinel.Evaluation;
using McpSentinel.Evaluation.Metrics;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Orchestration;

public sealed record RunRequest
{
    public required LoadedProject Project { get; init; }
    public required IReadOnlyList<LoadedScenario> Scenarios { get; init; }
    public string? Environment { get; init; }

    /// <summary>
    /// Several environments in one run, e.g. the same server as two people: every scenario runs in each of them, except one
    /// that names its own environment, which runs only there. Wins over <see cref="Environment"/> when it has more than one.
    /// </summary>
    public IReadOnlyList<string> Environments { get; init; } = [];

    /// <summary>Model keys to evaluate agentic scenarios with; defaults to the project's default models.</summary>
    public IReadOnlyList<string>? Models { get; init; }

    /// <summary>Overrides every scenario's trial count.</summary>
    public int? Trials { get; init; }

    /// <summary>The number of the first trial (workers run one trial of an item at a time and say which one it is).</summary>
    public int FirstTrial { get; init; } = 1;

    /// <summary>Fraction of evaluated scenarios allowed to be Errored before the run is Errored (default 0: strict).</summary>
    public double MaxErrorRate { get; init; }

    /// <summary>Version label of the server under test (e.g. CI build id), recorded in the report.</summary>
    public string? ServerVersion { get; init; }

    /// <summary>Central mode: every MCP and model HTTP connection goes through this policy (SECURITY §8.2). Null in local mode.</summary>
    public EgressPolicy? Egress { get; init; }

    /// <summary>Local mode: this machine's OAuth sign-ins (ADR-022), for servers with <c>auth.type: oauth</c>.</summary>
    public OAuth.IOAuthCredentialStore? OAuthCredentials { get; init; }

    /// <summary>Central mode: the platform's token broker for delegated OAuth credentials (ADR-022, M9.2).</summary>
    public OAuth.IOAuthTokenBroker? OAuthBroker { get; init; }

    /// <summary>A refresh token held in a secret was rotated by the server (the secret is spent; the caller says so).</summary>
    public Action<string, OAuth.OAuthCredential>? OnRotatedSecretCredential { get; init; }

    /// <summary>Central mode: the platform's tool policies for the environment (SECURITY §11). Null: the local rule, <see cref="LiveTools"/>.</summary>
    public ToolPolicySet? ToolPolicies { get; init; }

    /// <summary>Tool descriptions the model reads instead of the server's.</summary>
    public LoadedCatalogOverride? CatalogOverride { get; init; }

    /// <summary>
    /// Local mode: told before the first scenario which tools of each server environment the run may call and which it
    /// blocks. Costs one more connection per environment, so it is only done when somebody listens.
    /// </summary>
    public Action<LiveToolAccess>? OnToolAccess { get; init; }
}

public enum RunVerdict { Passed, Failed, Errored }

public sealed record ScenarioRun
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public required ScenarioCategory Category { get; init; }
    public required string Type { get; init; }
    public required string Source { get; init; }
    public required string ContentHash { get; init; }
    public string? Target { get; init; }

    /// <summary>Server key (absent in reports written before M2.3).</summary>
    public string? Server { get; init; }

    /// <summary>The environment this scenario ran in (absent in reports written before 2026-12-21: the run's one environment).</summary>
    public string? Environment { get; init; }

    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Hash of the target's model configuration and agent profile (regression confounder detection, §11.1).</summary>
    public string? TargetConfigHash { get; init; }

    public required TrialSummary Summary { get; init; }
    public required IReadOnlyList<ItemEvaluation> Items { get; init; }
}

/// <summary>The catalog override a run used: its hash, and per tool what the server said and what the model read instead.</summary>
public sealed record CatalogOverrideRecord(string Key, string Server, string ContentHash, IReadOnlyList<ToolDescriptionChange> Tools);

public sealed record ToolDescriptionChange(string Tool, string? ServerDescription, string Description);

public sealed record TargetIdentity(string Target, Providers.ModelIdentity Identity);

public sealed record TargetSummary(string Target, AggregateMetrics Metrics, int Scenarios, int Passed, int Failed, int Errored, int Skipped);

public sealed record RunReport
{
    public string SchemaVersion { get; init; } = "sentinel-run-report/v1";
    public required string RunId { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required TimeSpan Duration { get; init; }
    public required string EngineVersion { get; init; }
    public string? Project { get; init; }

    /// <summary>The environment of the run; of a run in several environments all of them, separated by ", ".</summary>
    public required string Environment { get; init; }
    public string? ServerVersion { get; init; }
    public required IReadOnlyList<ScenarioRun> Scenarios { get; init; }
    public required IReadOnlyList<TargetSummary> Targets { get; init; }
    public required RunVerdict Verdict { get; init; }
    public required string VerdictReason { get; init; }

    /// <summary>Set when the run ended before every scenario ran. Such a run is Errored, whatever a gate says about the rest.</summary>
    public string? StoppedReason { get; init; }

    /// <summary>Distinct tool-catalog hashes observed (more than one per server = the catalog changed during the run).</summary>
    public required IReadOnlyList<string> CatalogHashes { get; init; }

    /// <summary>Model identities as reported by providers (spike S2: often aliases).</summary>
    public required IReadOnlyList<string> ProviderModelIds { get; init; }

    /// <summary>Concrete model identity per target, resolved at execution start (Ollama digest, versioned ids, script hash).</summary>
    public IReadOnlyList<TargetIdentity> ModelIdentities { get; init; } = [];

    /// <summary>Judge model and rubrics, when judge assertions ran (EVALUATION-SPEC §8).</summary>
    public JudgeSummary? Judge { get; init; }

    /// <summary>Set when the model read other tool descriptions than the server's (<c>--catalog-override</c>).</summary>
    public CatalogOverrideRecord? CatalogOverride { get; init; }

    /// <summary>Configuration warnings, e.g. stored capability-probe results that are stale and were not used.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Masking applied to this report (always set for reports produced by <see cref="RunCoordinator"/>).</summary>
    public MaskingSummary? Masking { get; init; }

    /// <summary>Comparison with a baseline report (sentinel regress / run --baseline).</summary>
    public Evaluation.Regression.RegressionResult? Regression { get; init; }

    /// <summary>Quality gate evaluation (sentinel run --gate / regress).</summary>
    public Evaluation.Gates.GateResult? Gate { get; init; }
}

/// <summary>Runs scenarios × targets × trials locally, evaluates every item and builds the run report.</summary>
public sealed class RunCoordinator(ISecretResolver secrets, ScenarioRunner? runner = null, ItemEvaluator? evaluator = null)
{
    private readonly ScenarioRunner _runner = runner ?? new ScenarioRunner();
    private readonly ItemEvaluator _evaluator = evaluator ?? new ItemEvaluator();

    public static string EngineVersion { get; } = typeof(RunCoordinator).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public async Task<RunReport> RunAsync(RunRequest request, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if ((request.Egress is not null || request.ToolPolicies is not null) && request.Project.Document.Secrets.Count > 0)
            throw new ConfigurationException("Secrets from commands (secrets.*.exec) are for local runs only; a central run takes them from the platform.");
        if (request.CatalogOverride is { } o && request.Scenarios.All(s => s.Document.Spec.Server != o.Document.Spec.Server || s.Document.Metadata.Category != ScenarioCategory.Agentic))
            throw new ConfigurationException($"The catalog override '{o.Document.Metadata.Key}' is for server '{o.Document.Spec.Server}', but no scenario of this run lets a model use that server.");
        var resolver = new ProjectResolver(request.Project, secrets, request.Egress is { } egress ? egress.CreateHandler : null)
        {
            OAuthCredentials = request.OAuthCredentials, OnRotatedSecretCredential = request.OnRotatedSecretCredential, OAuthBroker = request.OAuthBroker,
        };
        var sessionOptions = request.Egress is { } e ? new Protocol.SessionOptions { CreateHttpHandler = () => e.CreateHandler(EgressPurpose.Mcp) } : new Protocol.SessionOptions();
        var started = DateTimeOffset.UtcNow;
        var sw = Stopwatch.StartNew();
        var runs = new List<ScenarioRun>();
        var identities = new Dictionary<string, Providers.ModelIdentity>(StringComparer.Ordinal);
        var (judge, judgeSummary) = await PrepareJudgeAsync(request, resolver, cancellationToken).ConfigureAwait(false);

        var planned = WithEnvironments(request, resolver);
        // Resolving may spend a one-time refresh token (OAuth), so the first scenario uses what listing the tools resolved.
        var resolved = new Dictionary<(string Server, string Environment), (Protocol.ServerEndpoint, ServerEnvironmentConfig)>();
        if (request is { OnToolAccess: { } listener, ToolPolicies: null })
        {
            foreach (var (server, environment) in planned.Select(p => (p.Scenario.Document.Spec.Server, p.Environment)).Distinct())
            {
                var (endpoint, envConfig) = await resolver.ResolveServerAsync(server, environment, cancellationToken).ConfigureAwait(false);
                resolved[(server, environment)] = (endpoint, envConfig);
                listener(await LiveTools.AccessAsync(server, environment, endpoint, envConfig, sessionOptions, cancellationToken).ConfigureAwait(false));
            }
        }

        var refusedInARow = 0;
        string? stopped = null;
        foreach (var (loaded, environment) in planned)
        {
            if (stopped is not null) break;
            var scenario = loaded.Document;
            var (endpoint, envConfig) = resolved.Remove((scenario.Spec.Server, environment), out var first)
                ? first
                : await resolver.ResolveServerAsync(scenario.Spec.Server, environment, cancellationToken).ConfigureAwait(false);
            if (request.Egress is not null && endpoint.Transport == "stdio")
                throw new ConfigurationException("stdio servers are not run by central workers (ADR-009: needs the approved sandbox).");
            var defaults = request.Project.Document.Defaults.Timeouts;
            var timeouts = ScenarioRunner.EffectiveTimeouts(scenario.Spec.Evaluation.Timeouts, envConfig.Timeouts, defaults);
            var trials = request.Trials ?? scenario.Spec.Evaluation.Trials;
            var replay = scenario.Spec.ToolExecution?.Mode == ToolExecutionMode.Replay ? LoadReplay(loaded) : null;

            IReadOnlyList<string?> targets = scenario.Metadata.Category == ScenarioCategory.Agentic
                ? [.. TargetModels(request, resolver, scenario)]
                : [null];

            foreach (var target in targets)
            {
                if (stopped is not null) break;
                var model = target is null ? null : resolver.ResolveModel(target, TimeSpan.FromSeconds(timeouts.ModelCall.Seconds));
                if (model is not null && !identities.ContainsKey(model.Key))
                    identities[model.Key] = await model.Client.ResolveIdentityAsync(cancellationToken).ConfigureAwait(false);
                var profile = scenario.Metadata.Category == ScenarioCategory.Agentic ? resolver.ResolveProfile(scenario.Spec.Agent?.Profile) : null;
                var items = new List<ItemEvaluation>();
                for (var trial = request.FirstTrial; trial < request.FirstTrial + trials; trial++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report($"{scenario.Metadata.Key}{(target is null ? "" : $" [{target}]")}{(request.Environments.Count > 1 ? $" @{environment}" : "")} trial {trial}/{request.FirstTrial + trials - 1}");
                    var trace = await _runner.RunAsync(new ItemPlan
                    {
                        Scenario = scenario, Endpoint = endpoint, Environment = envConfig, Model = model, Profile = profile, Trial = trial, Replay = replay,
                        SessionOptions = sessionOptions, ToolPolicies = request.ToolPolicies, DefaultTimeouts = defaults,
                        CatalogOverride = request.CatalogOverride?.Document,
                    }, cancellationToken).ConfigureAwait(false);
                    var evaluation = _evaluator.Evaluate(scenario, trace);
                    if (judge is not null) evaluation = await judge.ApplyAsync(scenario, evaluation, cancellationToken).ConfigureAwait(false);
                    items.Add(evaluation);

                    // Every further item would end the same way, after its model calls were paid for.
                    if (trace.SkipReason is null) refusedInARow = trace.Termination == Evaluation.Traces.Termination.Credentials ? refusedInARow + 1 : 0;
                    if (refusedInARow < request.Project.Document.Defaults.StopAfterCredentialErrors) continue;
                    stopped = $"The server refused the credentials {refusedInARow} time(s) in a row: the token is not valid or has expired. The run was stopped.";
                    break;
                }

                runs.Add(new ScenarioRun
                {
                    Key = scenario.Metadata.Key,
                    Title = scenario.Metadata.Title,
                    Category = scenario.Metadata.Category,
                    Type = scenario.Metadata.Type,
                    Source = loaded.Source,
                    ContentHash = loaded.ContentHash,
                    Target = target,
                    Server = scenario.Spec.Server,
                    Environment = environment,
                    Tags = scenario.Metadata.Tags,
                    TargetConfigHash = model is null ? null : ConfigHash(model.Config, profile),
                    Summary = TrialSummary.From([.. items.Select(i => i.Outcome)], scenario.Spec.Evaluation.PassPolicy, scenario.Spec.Evaluation.MaxErroredRate),
                    Items = items,
                });
            }
        }

        var (verdict, reason) = stopped is null ? Verdict(runs, request.MaxErrorRate) : (RunVerdict.Errored, stopped);
        var report = new RunReport
        {
            RunId = Guid.NewGuid().ToString("N"),
            StartedAt = started,
            Duration = sw.Elapsed,
            EngineVersion = EngineVersion,
            Project = request.Project.Document.Metadata?.Project,
            Environment = runs.Count > 0
                ? string.Join(", ", runs.Select(r => r.Environment).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                : request.Environment ?? "",
            ServerVersion = request.ServerVersion,
            Scenarios = runs,
            Targets = [.. runs.GroupBy(r => r.Target ?? "(no model)").Select(g => new TargetSummary(
                g.Key,
                MetricsCalculator.Aggregate(g.SelectMany(r => r.Items)),
                g.Count(),
                g.Count(r => r.Summary.Verdict == ItemOutcome.Passed),
                g.Count(r => r.Summary.Verdict == ItemOutcome.Failed),
                g.Count(r => r.Summary.Verdict == ItemOutcome.Errored),
                g.Count(r => r.Summary.Verdict == ItemOutcome.Skipped)))],
            Verdict = verdict,
            VerdictReason = reason,
            StoppedReason = stopped,
            CatalogHashes = [.. runs.SelectMany(r => r.Items).Select(i => i.Trace.Discovery?.CatalogHash).OfType<string>().Distinct()],
            ProviderModelIds = [.. runs.SelectMany(r => r.Items).SelectMany(i => i.Trace.ModelCalls).Select(m => m.ProviderModelId).OfType<string>().Distinct()],
            Warnings = [.. resolver.Warnings.Distinct()],
            Judge = judgeSummary,
            CatalogOverride = Record(request.CatalogOverride, runs),
            ModelIdentities = [.. identities.OrderBy(i => i.Key, StringComparer.Ordinal).Select(i => new TargetIdentity(i.Key, i.Value))],
        };

        // ADR-020: evaluation ran on unmasked data; everything that leaves the engine is masked.
        return ReportMasking.Mask(report, resolver.MaskingPolicy());
    }

    private static CatalogOverrideRecord? Record(LoadedCatalogOverride? file, List<ScenarioRun> runs)
    {
        if (file is null) return null;
        var spec = file.Document.Spec;
        var catalog = runs.Where(r => r.Server == spec.Server).SelectMany(r => r.Items).Select(i => i.Trace.Discovery).FirstOrDefault(d => d is not null)?.Tools ?? [];
        return new CatalogOverrideRecord(file.Document.Metadata.Key, spec.Server, file.ContentHash,
            [.. spec.Tools.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => new ToolDescriptionChange(t.Key, catalog.FirstOrDefault(d => d.Name == t.Key)?.Description, t.Value.Description))]);
    }

    private static List<(LoadedScenario Scenario, string Environment)> WithEnvironments(RunRequest request, ProjectResolver resolver)
    {
        var several = request.Environments.Distinct(StringComparer.Ordinal).ToList();
        if (several.Count < 2)
            return [.. request.Scenarios.Select(s => (s, resolver.ResolveEnvironmentName(several.FirstOrDefault() ?? request.Environment, s.Document)))];

        var runs = new List<(LoadedScenario, string)>();
        foreach (var environment in several)
            runs.AddRange(request.Scenarios.Where(s => (s.Document.Spec.Environment ?? environment) == environment).Select(s => (s, environment)));
        foreach (var s in request.Scenarios.Where(s => s.Document.Spec.Environment is { } own && !several.Contains(own)))
            resolver.Warnings.Add($"Not run: scenario '{s.Document.Metadata.Key}' is for environment '{s.Document.Spec.Environment}', which this run does not include ({string.Join(", ", several)}).");
        return runs;
    }

    /// <summary>CI semantics (ARCHITECTURE §12): errors above the allowed rate first, then failures.</summary>
    public static (RunVerdict Verdict, string Reason) Verdict(IReadOnlyList<ScenarioRun> runs, double maxErrorRate)
    {
        var (verdict, reason) = RunVerdicts.Decide([.. runs.Select(r => r.Summary.Verdict)], maxErrorRate);
        return (verdict switch { ItemOutcome.Passed => RunVerdict.Passed, ItemOutcome.Failed => RunVerdict.Failed, _ => RunVerdict.Errored }, reason);
    }

    /// <summary>
    /// Recorded live results of this scenario from a reference report (docs/EVALUATION-SPEC.md §6.3). Reports are masked,
    /// so replay reproduces masked data — assertions on masked values are not meaningful in replay mode.
    /// </summary>
    private static Dictionary<string, Evaluation.Traces.ToolCallOutcome> LoadReplay(LoadedScenario loaded)
    {
        var relative = loaded.Document.Spec.ToolExecution!.ReplayFrom!;
        var path = Path.GetFullPath(relative, Path.GetDirectoryName(Path.GetFullPath(loaded.Source)) ?? Directory.GetCurrentDirectory());
        if (!File.Exists(path)) throw new ConfigurationException($"Replay source not found: {path}");
        RunReport? reference;
        try
        {
            reference = System.Text.Json.JsonSerializer.Deserialize<RunReport>(File.ReadAllText(path), ReportJson.Options);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new ConfigurationException($"Replay source {path} is not a run report: {ex.Message}");
        }

        var map = new Dictionary<string, Evaluation.Traces.ToolCallOutcome>(StringComparer.Ordinal);
        foreach (var call in reference!.Scenarios.Where(s => s.Key == loaded.Document.Metadata.Key)
                     .SelectMany(s => s.Items).SelectMany(i => i.Trace.ToolCalls)
                     .Where(c => c.Decision == Evaluation.Traces.GatewayDecision.Live && c.Origin is Evaluation.Traces.CallOrigin.Model or Evaluation.Traces.CallOrigin.Step))
        {
            map.TryAdd(ItemPlan.ReplayKey(call.ToolName, call.Arguments), call.Outcome);
        }

        if (map.Count == 0) throw new ConfigurationException($"Replay source {path} contains no live tool calls for scenario '{loaded.Document.Metadata.Key}'.");
        return map;
    }

    /// <summary>
    /// Fails fast on judge misconfiguration (unknown rubric) before anything runs. Without a judge configuration, judge
    /// assertions stay Skipped and the report says so — they are advisory, so the run itself is unaffected.
    /// </summary>
    private static async Task<(JudgeRunner? Runner, JudgeSummary? Summary)> PrepareJudgeAsync(RunRequest request, ProjectResolver resolver, CancellationToken ct)
    {
        var refs = request.Scenarios.SelectMany(s => s.Document.Spec.Assertions).Where(a => a.Type == "judge")
            .Select(a => a.Config["rubric"]!.GetValue<string>()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (refs.Count == 0) return (null, null);
        if (request.Project.Document.Judge is not { } config)
        {
            resolver.Warnings.Add($"Judge assertions not run (rubrics {string.Join(", ", refs)}): no judge configured — set judge.model in {request.Project.Source}.");
            return (null, null);
        }

        var rubrics = JudgeRunner.LoadRubrics(request.Project, config);
        var missing = refs.Where(r => !rubrics.ContainsKey(r)).ToList();
        if (missing.Count > 0)
            throw new ConfigurationException($"Judge rubric(s) not found: {string.Join(", ", missing)} (searched {string.Join(", ", config.Rubrics)}; available: {(rubrics.Count == 0 ? "none" : string.Join(", ", rubrics.Keys))}).");

        var model = resolver.ResolveModel(config.Model);
        var identity = await model.Client.ResolveIdentityAsync(ct).ConfigureAwait(false);
        var summary = new JudgeSummary(config.Model, identity, config.Samples,
            [.. refs.Select(r => new RubricRef(r, rubrics[r].ContentHash, Path.GetRelativePath(request.Project.BaseDirectory, rubrics[r].Source)))]);
        return (new JudgeRunner(model, rubrics, config.Samples, resolver.MaskingPolicy), summary);
    }

    /// <summary>The model configuration and agent profile as declared (secret references, never secret values).</summary>
    private static string ConfigHash(ModelConfig model, AgentProfileConfig? profile) =>
        Scenarios.Json.JsonCanonicalizer.Hash(new System.Text.Json.Nodes.JsonObject
        {
            ["model"] = System.Text.Json.JsonSerializer.SerializeToNode(model, ReportJson.Options),
            ["profile"] = profile is null ? null : System.Text.Json.JsonSerializer.SerializeToNode(profile, ReportJson.Options),
        });

    private static IEnumerable<string> TargetModels(RunRequest request, ProjectResolver resolver, ScenarioDocument scenario)
    {
        var requested = request.Models is { Count: > 0 } m ? m : resolver.Project.Defaults.Models;
        if (requested.Count == 0) throw new ConfigurationException($"Agentic scenario '{scenario.Metadata.Key}' needs a model: pass --models or set defaults.models.");
        var include = scenario.Spec.Evaluation.Models?.Include;
        // On workers a model arrives as its configuration version (key.vN): matching the bare key only left every item of
        // such a scenario without a result (a harness error).
        return include is { Count: > 0 } ? requested.Where(r => ModelInclusion.Includes(include, r)) : requested;
    }
}
