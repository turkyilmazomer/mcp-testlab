using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Workers;
using McpSentinel.Orchestration;
using McpSentinel.Scenarios;
using Microsoft.Extensions.Logging;

namespace McpSentinel.Worker;

/// <summary>
/// Runs one claimed job with the same engine as the CLI (ADR-005): the package's project and scenarios go through the
/// engine's own loader, secrets come from the platform under the lease and live in memory only, the report is masked by
/// the engine before anything leaves the worker. The lease heartbeat cancels the run when the execution is cancelled
/// or the lease is lost. Every connection goes through the package's egress rules and every tool call through the
/// environment's tool policies (SECURITY §8.2, §11).
/// </summary>
public sealed class JobRunner(PlatformClient platform, ILogger<JobRunner> logger, TimeSpan? heartbeat = null,
    IReadOnlyList<IPNetwork>? platformNetworks = null, long maxResponseBytes = EgressPolicy.DefaultMaxResponseBytes)
{
    public async Task RunAsync(JobPackage package, CancellationToken stopping)
    {
        using var run = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        using var heartbeatLoop = new CancellationTokenSource();
        var beats = HeartbeatAsync(package, run, heartbeatLoop.Token);
        string? error = null;
        try
        {
            var secrets = package.SecretNames.Count == 0 ? new Dictionary<string, string>() : (await platform.SecretsAsync(package.JobId, package.LeaseToken, run.Token)).Values;
            var project = DocumentLoader.LoadProject(package.Project.ToJsonString(), $"job {package.JobId}");
            if (!project.Succeeded) throw new InvalidOperationException("Invalid job package: " + string.Join("; ", project.Errors));
            var coordinator = new RunCoordinator(new LeasedSecrets(secrets));
            var policies = (Egress(package.Egress, platformNetworks, maxResponseBytes), ToolPolicies(package.ToolPolicies));
            if (package.Type == "discovery") await RunDiscoveryAsync(coordinator, project.Value!, package, policies, run.Token);
            if (package.Type == "oauth-sign-in") await RunOAuthSignInAsync(package, policies.Item1, run.Token);
            if (package.Type == "scenario-generation") await RunGenerationAsync(new LeasedSecrets(secrets), project.Value!, package, policies.Item1, run.Token);
            foreach (var item in package.Items)
            {
                run.Token.ThrowIfCancellationRequested();
                await RunItemAsync(coordinator, project.Value!, package, item, policies, run.Token);
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested && !stopping.IsCancellationRequested)
        {
            error = "cancelled";   // execution cancelled or lease lost: items without a result become errored, attempts abandoned
        }
        // Also a timeout of a call to the platform (a TaskCanceledException that is not the run's cancellation): it used to
        // escape here, the job was never completed and waited for its lease to expire.
        catch (Exception ex) when (ex is not OperationCanceledException || (!run.IsCancellationRequested && !stopping.IsCancellationRequested))
        {
            logger.LogError(ex, "Job {Job} failed in the harness", package.JobId);
            error = ex is PlatformException p ? $"platform: {p.Code ?? p.Status.ToString()}" : ex.GetType().Name + ": " + ex.Message;
        }
        finally
        {
            await heartbeatLoop.CancelAsync();
            await beats;
        }

        try
        {
            await platform.CompleteAsync(package.JobId, new CompleteJobRequest(package.LeaseToken, error), CancellationToken.None);
        }
        catch (PlatformException ex) when (ex.IsConflictOrGone)
        {
            logger.LogWarning("Job {Job}: the lease was lost before completion ({Code}); the reaper owns it now", package.JobId, ex.Code);
        }
    }

    private async Task RunItemAsync(RunCoordinator coordinator, LoadedProject project, JobPackage package, JobPackageItem item,
        (EgressPolicy Egress, ToolPolicySet Tools) policies, CancellationToken ct)
    {
        var scenario = DocumentLoader.LoadScenario(item.Scenario.ToJsonString(), $"item {item.ItemId}");
        if (!scenario.Succeeded) throw new InvalidOperationException("Invalid scenario in package: " + string.Join("; ", scenario.Errors));
        var sw = Stopwatch.StartNew();
        var report = await coordinator.RunAsync(new RunRequest
        {
            Project = project, Scenarios = [scenario.Value!], Environment = package.Environment,
            Models = item.Target is null ? null : [item.Target], Trials = 1, FirstTrial = item.Trial, MaxErrorRate = 1, Egress = policies.Egress, ToolPolicies = policies.Tools,
            OAuthBroker = new PlatformOAuthBroker(platform, package),
        }, cancellationToken: ct);
        var evaluation = report.Scenarios.Single().Items.Single();
        var evidence = JsonSerializer.SerializeToNode(evaluation, ReportJson.Options)!.AsObject();
        await DeliverAsync(() => platform.ResultAsync(item.ItemId, new ItemResultRequest(
            package.JobId, package.LeaseToken, JsonNamingPolicy.KebabCaseLower.ConvertName(evaluation.Outcome.ToString()), (int)sw.ElapsedMilliseconds,
            evaluation.FailureCategories.FirstOrDefault(), evaluation.Trace.Discovery?.CatalogHash,
            [.. evaluation.Assertions.Select(a => new AssertionOutcome(a.AssertionId, a.Type, a.Severity == Scenarios.Model.Severity.Blocking,
                JsonNamingPolicy.KebabCaseLower.ConvertName(a.Outcome.ToString()), a.Message))],
            evidence) { Reason = evaluation.OutcomeReason }, ct), ct);   // masked with the report (ReportMasking)
    }

    /// <summary>The waits between attempts to hand a result to the platform (tests shorten them).</summary>
    public static IReadOnlyList<TimeSpan> DeliveryWaits { get; set; } = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(15)];

    /// <summary>
    /// Hands an evaluated result to the platform, again after a short wait when the call failed on the way (connection
    /// error, timeout, 5xx). The test was run and judged: one failed HTTP call must not turn it into a "harness error" or
    /// make the whole job run again (repeating its tool calls). The platform stores a result once per item, so a repeat
    /// is harmless. A lost lease or a refusal (4xx) is final and not retried.
    /// </summary>
    public static async Task DeliverAsync(Func<Task> send, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await send().ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (attempt < DeliveryWaits.Count && !ct.IsCancellationRequested
                                       && ex is HttpRequestException or TaskCanceledException or PlatformException { Status: >= System.Net.HttpStatusCode.InternalServerError })
            {
                await Task.Delay(DeliveryWaits[attempt], ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Discovery as the CLI's <c>discover</c> does it (connect, tools/list, every conformance rule, lint) but through the
    /// egress policy, blocking every tool call. The raw definitions go to the platform, which hashes and stores them.
    /// </summary>
    private async Task RunDiscoveryAsync(RunCoordinator coordinator, LoadedProject project, JobPackage package,
        (EgressPolicy Egress, ToolPolicySet Tools) policies, CancellationToken ct)
    {
        var rules = string.Join(", ", Evaluation.Conformance.ConformanceRules.All.Select(r => r.Id));
        var scenario = DocumentLoader.LoadScenario($$"""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: sentinel.discover, title: Discovery and conformance, category: protocol, type: negative }
            spec:
              server: {{package.Server}}
              protocol:
                rules: [{{rules}}]
                # What else the server offers: lists only, nothing is read or run.
                probes:
            {{string.Join("\n", Offerings.Select(o => $"      - {{ id: {o.Id}, severity: advisory, request: {{ method: {o.Method} }}, expect: {{ anyOf: [{{ result: {{}} }}, {{ error: {{}} }}] }} }}"))}}
            """, "discover");
        if (!scenario.Succeeded) throw new InvalidOperationException("Discovery scenario: " + string.Join("; ", scenario.Errors));
        var report = await coordinator.RunAsync(new RunRequest
        {
            Project = project, Scenarios = [scenario.Value!], Environment = package.Environment, Trials = 1, MaxErrorRate = 1,
            Egress = policies.Egress, ToolPolicies = policies.Tools, OAuthBroker = new PlatformOAuthBroker(platform, package),
        }, cancellationToken: ct);
        var item = report.Scenarios.Single().Items.Single();
        var trace = item.Trace;
        var error = trace.HarnessError ?? trace.ConnectionError ?? (trace.Discovery is null ? "The server did not answer tools/list." : null);
        var findings = new JsonObject
        {
            ["rules"] = JsonSerializer.SerializeToNode(item.Rules.Values.OrderBy(r => r.RuleId, StringComparer.Ordinal), ReportJson.Options),
            ["lint"] = JsonSerializer.SerializeToNode(item.Lint, ReportJson.Options),
            ["offerings"] = OfferingsOf(trace),
        };
        if (error is null && findings["offerings"] is JsonObject offered && offered["resources"] is JsonArray resources && resources.Count > 0)
            await ReadResourcesAsync(coordinator, project, package, policies, resources, ct);
        await platform.DiscoveryResultAsync(package.JobId, new DiscoveryResultRequest(
            package.LeaseToken, error,
            error is null && trace.Server is { } s ? new DiscoveredServer(s.Era, s.ProtocolVersion, s.Name, s.Version, s.Transport) : null,
            error is null ? [.. trace.Discovery!.Tools.Select(t => t.Raw)] : [],
            trace.Discovery?.PaginationAborted ?? false, findings), ct);
    }

    /// <summary>How many resources are read at most: the rest are listed but not opened.</summary>
    public const int MaxResourcesRead = 30;

    /// <summary>
    /// Reads each listed resource (resources/read; reading changes nothing on the server) and notes what came back: its
    /// type, its size and its kind of content, or why it could not be read. The contents themselves are not kept.
    /// </summary>
    private async Task ReadResourcesAsync(RunCoordinator coordinator, LoadedProject project, JobPackage package,
        (EgressPolicy Egress, ToolPolicySet Tools) policies, JsonArray resources, CancellationToken ct)
    {
        var text = ReadScenarioText(package.Server ?? "", resources);
        if (text is null) return;
        var scenario = DocumentLoader.LoadScenario(text, "read-resources");
        if (!scenario.Succeeded) return;
        var report = await coordinator.RunAsync(new RunRequest
        {
            Project = project, Scenarios = [scenario.Value!], Environment = package.Environment, Trials = 1, MaxErrorRate = 1,
            Egress = policies.Egress, ToolPolicies = policies.Tools, OAuthBroker = new PlatformOAuthBroker(platform, package),
        }, cancellationToken: ct);
        AddReadResults(report.Scenarios.Single().Items.Single().Trace, resources);
    }

    /// <summary>The protocol scenario that reads the first <see cref="MaxResourcesRead"/> listed resources, or null when none has an address.</summary>
    public static string? ReadScenarioText(string server, JsonArray resources)
    {
        var read = resources.Take(MaxResourcesRead).Select((r, i) => (Index: i, Uri: r?["uri"]?.ToString())).Where(r => !string.IsNullOrEmpty(r.Uri)).ToList();
        if (read.Count == 0) return null;
        var probes = string.Join("\n", read.Select(r =>
            $"      - {{ id: read-{r.Index}, severity: advisory, request: {{ method: resources/read, params: {{ uri: {JsonSerializer.Serialize(r.Uri)} }} }}, expect: {{ anyOf: [{{ result: {{}} }}, {{ error: {{}} }}] }} }}"));
        return $$"""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: sentinel.read-resources, title: Read the resources, category: protocol, type: negative }
            spec:
              server: {{server}}
              protocol:
                probes:
            {{probes}}
            """;
    }

    /// <summary>Puts what each read returned on the listed resource, as <c>read</c>: ok, type, characters, or the error.</summary>
    public static void AddReadResults(Evaluation.Traces.ExecutionTrace trace, JsonArray resources)
    {
        foreach (var probe in trace.Probes.Where(p => p.Kind.StartsWith("custom:read-", StringComparison.Ordinal)))
        {
            if (!int.TryParse(probe.Kind["custom:read-".Length..], System.Globalization.CultureInfo.InvariantCulture, out var index) || index >= resources.Count) continue;
            if (resources[index] is not JsonObject resource) continue;
            if (probe.Response?["result"]?["contents"] is JsonArray contents)
            {
                var text = contents.Sum(c => c?["text"]?.ToString().Length ?? 0);
                var blob = contents.Sum(c => c?["blob"]?.ToString().Length ?? 0) * 3 / 4;   // base64 → bytes
                resource["read"] = new JsonObject
                {
                    ["ok"] = true, ["parts"] = contents.Count, ["characters"] = text, ["bytes"] = blob,
                    ["mimeType"] = contents.Select(c => c?["mimeType"]?.ToString()).FirstOrDefault(m => m is not null),
                };
            }
            else
            {
                var why = probe.Response?["error"]?["message"]?.ToString() ?? probe.TransportError ?? (probe.TimedOut ? "no answer in time" : "no answer");
                resource["read"] = new JsonObject { ["ok"] = false, ["error"] = why.Length <= 300 ? why : why[..300] };
            }
        }
    }

    /// <summary>The lists asked for besides the tools: the probe id, the MCP method and the array its result holds.</summary>
    private static readonly (string Id, string Method, string Key)[] Offerings =
    [
        ("offering-resources", "resources/list", "resources"),
        ("offering-resource-templates", "resources/templates/list", "resourceTemplates"),
        ("offering-prompts", "prompts/list", "prompts"),
    ];

    /// <summary>
    /// What the server offers besides its tools: the capabilities and instructions of its handshake, and the first page of
    /// its resources, resource templates and prompts. A list the server does not support is simply absent.
    /// </summary>
    public static JsonObject OfferingsOf(Evaluation.Traces.ExecutionTrace trace)
    {
        var offerings = new JsonObject();
        foreach (var message in trace.Messages.Where(m => m.Direction == Evaluation.Traces.MessageDirection.In))
        {
            JsonObject? json;
            try { json = JsonNode.Parse(message.Text) as JsonObject; }
            catch (JsonException) { continue; }
            if (json?["result"] is not JsonObject result || result["capabilities"] is not JsonObject capabilities) continue;
            offerings["capabilities"] = capabilities.DeepClone();
            if (result["instructions"] is JsonValue instructions) offerings["instructions"] = instructions.DeepClone();
            break;
        }

        foreach (var (id, method, key) in Offerings)
        {
            var probe = trace.Probes.FirstOrDefault(p => p.Kind == "custom:" + id);
            if (probe?.Response?["result"] is JsonObject result && result[key] is JsonArray list)
            {
                offerings[key] = list.DeepClone();
                if (result["nextCursor"] is JsonValue { } next && next.ToString().Length > 0) offerings[key + "More"] = true;
            }
            else if (probe?.Response?["error"] is JsonObject error && error["code"]?.GetValue<int>() != -32601)
            {
                offerings[key + "Error"] = $"{method}: {error["message"]}";
            }
        }

        return offerings;
    }

    /// <summary>
    /// One step of a dashboard OAuth sign-in (ADR-022), through the egress policy: prepare finds the server's authorization
    /// server, registers a client for the platform's return address and builds the sign-in address; exchange trades the
    /// returned code for the credential. The platform already checked the state when the browser came back (it keeps only
    /// its hash), so the exchange passes a placeholder for it. Refusals are the sign-in's error, not a harness failure.
    /// </summary>
    private async Task RunOAuthSignInAsync(JobPackage package, EgressPolicy egress, CancellationToken ct)
    {
        var step = package.OAuthSignIn ?? throw new InvalidOperationException("A sign-in job without its step.");
        var resource = new Uri(step.Resource);
        var redirect = new Uri(step.RedirectUri);
        OAuthSignInResultRequest result;
        try
        {
            using var oauth = new Orchestration.OAuth.DelegatedOAuthClient(egress.CreateHandler(EgressPurpose.Mcp));
            if (step.Phase == "prepare")
            {
                var server = await oauth.DiscoverAsync(resource, ct);
                var clientId = step.ClientId ?? await oauth.RegisterAsync(server, step.Scopes, ct, redirect);
                var started = Orchestration.OAuth.DelegatedOAuthClient.StartBrowserAuthorization(server, clientId, step.Scopes, resource, redirect);
                result = new OAuthSignInResultRequest(package.LeaseToken, null)
                {
                    AuthorizationUrl = started.Url.ToString(), State = started.State, CodeVerifier = started.CodeVerifier, ClientId = clientId,
                    Issuer = server.Issuer, TokenEndpoint = server.TokenEndpoint, IssuerInResponse = server.IssuerInResponse,
                };
            }
            else
            {
                const string verified = "checked-by-the-platform";
                var server = new Orchestration.OAuth.AuthorizationServer(step.Issuer!, step.TokenEndpoint!, null, null, []) { IssuerInResponse = step.IssuerInResponse };
                var started = new Orchestration.OAuth.BrowserAuthorization(redirect, verified, step.CodeVerifier!, redirect);
                var answer = new Dictionary<string, string> { ["code"] = step.Code!, ["state"] = verified };
                if (step.ReturnedIssuer is { } iss) answer["iss"] = iss;
                var credential = await oauth.CompleteBrowserAuthorizationAsync(server, step.ClientId!, started, answer, resource, step.Scopes, ct);
                result = new OAuthSignInResultRequest(package.LeaseToken, null) { Credential = Orchestration.OAuth.OAuthCredentialJson.Serialize(credential) };
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("OAuth sign-in step {Phase} of job {Job} failed: {Error}", step.Phase, package.JobId, ex.Message);
            result = new OAuthSignInResultRequest(package.LeaseToken, ex.Message);
        }

        await platform.OAuthSignInResultAsync(package.JobId, result, ct);
    }

    /// <summary>
    /// Scenario generation with the CLI's generator, from the platform's catalog snapshot (the server under test is not
    /// contacted) and with model calls through the egress policy. The drafts go to the platform, which validates each one.
    /// A generator failure (e.g. the model is unreachable) is reported as the request's error, not as a harness failure.
    /// </summary>
    private async Task RunGenerationAsync(ISecretResolver secrets, LoadedProject project, JobPackage package, EgressPolicy egress, CancellationToken ct)
    {
        var input = package.Generation ?? throw new InvalidOperationException("A generation job without its input.");
        if (input.Template == Evaluation.Generation.ToolClassifier.Template)
        {
            await RunToolClassificationAsync(secrets, project, package, input, egress, ct);
            return;
        }

        var existing = new List<LoadedScenario>();
        foreach (var doc in input.Existing)
        {
            var loaded = DocumentLoader.LoadScenario(doc.ToJsonString(), "existing");
            if (loaded.Succeeded) existing.Add(loaded.Value!);
        }

        GenerationResultRequest result;
        try
        {
            var generated = await new ScenarioGenerator(secrets).GenerateAsync(new GenerateRequest
            {
                Project = project, Server = package.Server!, Environment = package.Environment, Existing = existing, Tools = input.Tools, Types = input.Types,
                Count = input.Count, ModelKey = input.ModelKey, DeterministicOnly = input.ModelKey is null, AssistantOnly = input.AssistantOnly, Requirements = input.Requirements, Language = input.Language,
                Catalog = [.. input.Catalog.Select(Evaluation.Traces.ToolDefinition.FromRaw)], RequestId = input.RequestId.ToString("D"), Egress = egress,
                ReadOnlyTools = input.ReadOnlyTools.ToHashSet(StringComparer.Ordinal), ReservedKeys = input.ReservedKeys,
            }, ct);
            result = new GenerationResultRequest(package.LeaseToken, null,
                [.. generated.Drafts.Select(d => new GenerationDraft(d.Key, d.Yaml, d.Origin, d.NearDuplicateOf))], generated.Discarded, generated.Notes,
                generated.CatalogHash,
                generated.Generator is { } g ? new GeneratorIdentity(g.Provider, g.Requested, g.Resolved, g.Digest) : null, generated.ModelCalls, generated.RepairRounds);
        }
        catch (Exception ex) when (ex is GenerationException or Providers.ModelProviderException or ConfigurationException or HttpRequestException)
        {
            result = new GenerationResultRequest(package.LeaseToken, ex.Message, [], [], [], null, null, 0, 0);
        }

        await platform.GenerationResultAsync(package.JobId, result, ct);
    }

    /// <summary>
    /// "Suggest with AI": a model reads the catalog snapshot and proposes what each tool does. No tool is called and the
    /// server is not contacted; the suggestions go to the platform, which stores them as suggestions only.
    /// </summary>
    private async Task RunToolClassificationAsync(ISecretResolver secrets, LoadedProject project, JobPackage package, JobGeneration input, EgressPolicy egress, CancellationToken ct)
    {
        GenerationResultRequest result;
        try
        {
            var classified = await new ToolClassificationRunner(secrets).ClassifyAsync(new ClassifyToolsRequest
            {
                Project = project, ModelKey = input.ModelKey ?? throw new GenerationException("A tool classification needs a model."), Language = input.Language, Egress = egress,
                Catalog = [.. input.Catalog.Select(Evaluation.Traces.ToolDefinition.FromRaw)],
            }, ct);
            var g = classified.Generator;
            result = new GenerationResultRequest(package.LeaseToken, null, [], [], classified.Notes, classified.CatalogHash,
                new GeneratorIdentity(g.Provider, g.Requested, g.Resolved, g.Digest), classified.ModelCalls, classified.RepairRounds)
            {
                Suggestions = [.. classified.Suggestions.Select(s => new ToolSuggestionResult(s.Tool, s.Classification, s.Reason))],
            };
        }
        catch (Exception ex) when (ex is GenerationException or Providers.ModelProviderException or ConfigurationException or HttpRequestException)
        {
            result = new GenerationResultRequest(package.LeaseToken, ex.Message, [], [], [], null, null, 0, 0);
        }

        await platform.GenerationResultAsync(package.JobId, result, ct);
    }

    /// <summary>Lease renewal every heartbeat; cancellation requested or lease lost → the run is cancelled (ARCHITECTURE §8.3).</summary>
    private async Task HeartbeatAsync(JobPackage package, CancellationTokenSource run, CancellationToken stop)
    {
        var interval = heartbeat ?? TimeSpan.FromSeconds(15);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(interval, stop);
                var lease = await platform.ExtendLeaseAsync(package.JobId, package.LeaseToken, stop);
                if (lease.CancelRequested) await run.CancelAsync();
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (PlatformException ex) when (ex.IsConflictOrGone)
            {
                logger.LogWarning("Job {Job}: lease lost ({Code}); stopping", package.JobId, ex.Code);
                await run.CancelAsync();
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                logger.LogWarning(ex, "Job {Job}: heartbeat failed; retrying (the lease lasts longer than one interval)", package.JobId);
            }
        }
    }

    /// <summary>Rules the worker cannot parse are a harness error: refusing the job is safer than dropping a rule.</summary>
    internal static EgressPolicy Egress(IReadOnlyList<JobEgressRule> rules, IReadOnlyList<IPNetwork>? platformNetworks,
        long maxResponseBytes = EgressPolicy.DefaultMaxResponseBytes) =>
        new([.. rules.Select(r => new EgressRule(
            r.Purpose switch { "mcp" => EgressPurpose.Mcp, "llm" => EgressPurpose.Llm, _ => throw new InvalidOperationException($"Unknown egress purpose '{r.Purpose}'.") },
            r.HostPattern,
            r.Cidr is null ? null : IPNetwork.Parse(r.Cidr),
            r.Ports == "*" ? null : r.Ports.Split(',').Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToHashSet(),
            r.AllowHttp))], platformNetworks, maxResponseBytes);

    internal static ToolPolicySet ToolPolicies(JobToolPolicies policies) =>
        new(Action(policies.DefaultAction), policies.Tools.ToDictionary(t => t.Tool, t => new ToolPolicyEntry(Action(t.Action), t.BlockInvalidArguments),
            StringComparer.Ordinal));

    private static ToolPolicyAction Action(string action) => action switch
    {
        "allow" => ToolPolicyAction.Allow,
        "stub" => ToolPolicyAction.Stub,
        "block" => ToolPolicyAction.Block,
        _ => throw new InvalidOperationException($"Unknown tool action '{action}'."),
    };

    /// <summary>The secrets of this job only, held in memory for the run.</summary>
    private sealed class LeasedSecrets(IReadOnlyDictionary<string, string> values) : ISecretResolver
    {
        public string Resolve(string name) =>
            values.TryGetValue(name, out var value) ? value : throw new InvalidOperationException($"Secret '{name}' was not released for this job.");
    }
}
