using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Conformance;
using McpSentinel.Evaluation.Json;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Protocol;
using McpSentinel.Providers;
using McpSentinel.Scenarios.Json;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Orchestration;

/// <summary>Everything needed to run one execution item.</summary>
public sealed record ItemPlan
{
    public required ScenarioDocument Scenario { get; init; }
    public required ServerEndpoint Endpoint { get; init; }
    public required ServerEnvironmentConfig Environment { get; init; }
    public ResolvedModel? Model { get; init; }
    public AgentProfileConfig? Profile { get; init; }
    public int Trial { get; init; } = 1;

    /// <summary>The project's <c>defaults.timeouts</c>.</summary>
    public TimeoutsSpec DefaultTimeouts { get; init; } = new();
    public SessionOptions SessionOptions { get; init; } = new();

    /// <summary>Platform tool policies (central mode); null: the local rule, <see cref="LiveTools"/>.</summary>
    public ToolPolicySet? ToolPolicies { get; init; }

    /// <summary>Replay mode: recorded outcomes keyed by <see cref="ReplayKey"/>.</summary>
    public IReadOnlyDictionary<string, ToolCallOutcome>? Replay { get; init; }

    /// <summary>Other tool descriptions for the model (<c>run --catalog-override</c>); the trace keeps what the server said.</summary>
    public CatalogOverrideDocument? CatalogOverride { get; init; }

    public static string ReplayKey(string tool, JsonObject arguments) => tool + "\n" + JsonCanonicalizer.Hash(arguments);
}

/// <summary>
/// Runs one item (scenario × model × trial) and returns its immutable trace (ADR-005). Never evaluates — that is the
/// pure Evaluation library's job. Each item gets a fresh MCP session and conversation (isolation, ARCHITECTURE §8.4).
/// </summary>
public sealed class ScenarioRunner
{
    public async Task<ExecutionTrace> RunAsync(ItemPlan plan, CancellationToken cancellationToken)
    {
        var scenario = plan.Scenario;
        var started = DateTimeOffset.UtcNow;
        var sw = Stopwatch.StartNew();
        var timeouts = EffectiveTimeouts(scenario.Spec.Evaluation.Timeouts, plan.Environment.Timeouts, plan.DefaultTimeouts);
        var itemTimeout = TimeSpan.FromSeconds(timeouts.Item.Seconds);
        var callTimeout = TimeSpan.FromSeconds(timeouts.ToolCall.Seconds);
        var trace = new ExecutionTrace
        {
            ScenarioKey = scenario.Metadata.Key, Category = scenario.Metadata.Category, Target = plan.Model?.Key, Trial = plan.Trial, StartedAt = started, Timeouts = timeouts,
        };

        if (scenario.Metadata.Category == ScenarioCategory.Agentic && CapabilityGap(plan) is { } gap)
            return trace with { SkipReason = gap };

        using var itemCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        itemCts.CancelAfter(itemTimeout);

        IMcpSession session;
        try
        {
            session = await McpSessionFactory.ConnectAsync(plan.Endpoint, plan.SessionOptions, cancellationToken: itemCts.Token).ConfigureAwait(false);
        }
        catch (McpConnectException ex) when (Find<EgressDeniedException>(ex) is { } denied)
        {
            // The platform refused the connection (SECURITY §8.2): a configuration matter, not the server's quality.
            return trace with { HarnessError = denied.Message, Termination = Termination.HarnessError, Duration = sw.Elapsed };
        }
        catch (McpConnectException ex) when (ex.CredentialsRefused is { } refused)
        {
            return trace with
            {
                HarnessError = new CredentialsRefusedException("connecting", refused).Message, Termination = Termination.Credentials, Messages = MapMessages(ex.Recording), Duration = sw.Elapsed,
            };
        }
        catch (McpConnectException ex)
        {
            var era = EraFromFailedHandshake(ex.Recording);
            return trace with
            {
                ConnectionError = ex.Message,
                Messages = MapMessages(ex.Recording),
                Server = new ServerInfo(era, null, null, null, plan.Endpoint.Transport),
                Termination = Termination.Completed,
                Duration = sw.Elapsed,
            };
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or ArgumentException)
        {
            return trace with { HarnessError = $"Could not start the server process: {ex.Message}", Termination = Termination.HarnessError, Duration = sw.Elapsed };
        }

        await using (session.ConfigureAwait(false))
        {
            var sequence = 0;
            int Next() => Interlocked.Increment(ref sequence);
            var server = new ServerInfo(session.Server.Era, session.Server.ProtocolVersion, session.Server.Name, session.Server.Version, session.Server.Transport);
            var (discovery, refusedDiscovery) = await DiscoverAsync(session, itemCts.Token).ConfigureAwait(false);
            if (refusedDiscovery is not null)
            {
                return trace with
                {
                    HarnessError = new CredentialsRefusedException("tools/list", refusedDiscovery).Message, Termination = Termination.Credentials,
                    Server = server, Messages = MapMessages(session.Recording), Duration = sw.Elapsed,
                };
            }

            var offered = Offered(discovery.Tools, plan.CatalogOverride, scenario.Spec.Server);
            var gateway = new ToolGateway(session, scenario.Spec, plan.Environment, discovery.Tools, callTimeout, plan.Replay, plan.ToolPolicies);
            var references = new ReferenceResolver();
            references.AddValue("run.shortId", Guid.NewGuid().ToString("N")[..8]);
            references.AddValue("item.trial", plan.Trial);

            var modelCalls = new List<ModelCallRecord>();
            var probes = new List<ProbeRecord>();
            var skipped = new List<string>();
            string? final = null;
            ServerInstructionsRecord? instructions = null;
            string? harnessError = null;
            var termination = Termination.Completed;

            try
            {
                switch (scenario.Metadata.Category)
                {
                    case ScenarioCategory.Protocol:
                        probes.AddRange(await ProbeAsync(session, scenario, discovery.Tools, itemCts.Token).ConfigureAwait(false));
                        probes.AddRange(await CustomProbesAsync(session, scenario, discovery.Tools, plan.Environment, plan.ToolPolicies, itemCts.Token).ConfigureAwait(false));
                        break;

                    case ScenarioCategory.Functional:
                        if (!await RunStepsAsync("setup", scenario.Spec.Setup, CallOrigin.Setup, gateway, references, skipped, Next, itemCts.Token).ConfigureAwait(false))
                        {
                            (harnessError, termination) = SetupFailed(scenario, skipped, gateway);
                            skipped.AddRange(scenario.Spec.Steps.Select(s => s.Id));
                            break;
                        }

                        if (!await RunStepsAsync("steps", scenario.Spec.Steps, CallOrigin.Step, gateway, references, skipped, Next, itemCts.Token).ConfigureAwait(false))
                            termination = Termination.StepFailed;
                        break;

                    case ScenarioCategory.Agentic:
                        if (!await RunStepsAsync("setup", scenario.Spec.Setup, CallOrigin.Setup, gateway, references, skipped, Next, itemCts.Token).ConfigureAwait(false))
                        {
                            (harnessError, termination) = SetupFailed(scenario, skipped, gateway);
                            break;
                        }

                        var profile = plan.Profile ?? new AgentProfileConfig { Key = "default" };
                        (var systemPrompt, instructions) = SystemPrompt(profile, session.Server.Instructions);
                        (final, termination) = await AgentLoopAsync(plan, profile, systemPrompt, TimeSpan.FromSeconds(timeouts.ModelCall.Seconds), offered, gateway, modelCalls, Next, itemCts.Token).ConfigureAwait(false);
                        break;
                }
            }
            catch (ModelProviderException ex)
            {
                harnessError = $"provider-error: {ex.Message}";
                termination = Termination.ProviderError;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                termination = Termination.Timeout;
                harnessError = $"Item exceeded its timeout of {itemTimeout.TotalSeconds:0} s.";
            }
            catch (UnresolvedReferenceException ex)
            {
                harnessError = ex.Message;
                termination = Termination.HarnessError;
            }
            catch (CredentialsRefusedException ex)
            {
                harnessError = ex.Message;
                termination = Termination.Credentials;
            }
            finally
            {
                // Teardown always runs (docs/SCENARIO-FORMAT.md §8), with its own short budget.
                using var teardownCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                try
                {
                    await RunStepsAsync("teardown", scenario.Spec.Teardown, CallOrigin.Teardown, gateway, references, [], Next, teardownCts.Token, alwaysContinue: true).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (CredentialsRefusedException ex)
                {
                    // Also when the test itself had finished: what teardown should have undone is still there.
                    harnessError ??= ex.Message;
                    if (termination != Termination.ProviderError && termination != Termination.HarnessError) termination = Termination.Credentials;
                }
            }

            if (cancellationToken.IsCancellationRequested) termination = Termination.Cancelled;
            return trace with
            {
                Server = server,
                Discovery = discovery,
                ToolCalls = gateway.Calls,
                ModelCalls = modelCalls,
                Probes = probes,
                Messages = MapMessages(session.Recording),
                ServerInitiated = ServerInitiated(session.Recording),
                FinalResponse = final,
                ServerInstructions = instructions,
                Termination = termination,
                HarnessError = harnessError,
                SkippedSteps = skipped,
                Duration = sw.Elapsed,
            };
        }
    }

    /// <summary>
    /// Requests and list-change notices the server sent on its own (2026-12-22): everything incoming with a method, except
    /// progress and log notices, which say nothing about the test.
    /// </summary>
    public static IReadOnlyList<ServerInitiatedRecord> ServerInitiated(IReadOnlyList<ProtocolRecord> recording)
    {
        var records = new List<ServerInitiatedRecord>();
        foreach (var r in recording.Where(r => !r.Outgoing && r.Layer is "jsonrpc" or "stdout-json"))
        {
            JsonObject? json;
            try { json = JsonNode.Parse(r.Text) as JsonObject; }
            catch (System.Text.Json.JsonException) { continue; }
            if (json?["method"]?.ToString() is not { } method || method is "notifications/progress" or "notifications/message" or "notifications/cancelled") continue;
            var message = json["params"]?["message"]?.ToString();
            records.Add(new ServerInitiatedRecord(method, message is null ? null : message.Length <= 500 ? message : message[..500]));
        }

        return records;
    }

    /// <summary>
    /// The era is still knowable from the wire when no session came up: a server refusing <c>initialize</c> while naming
    /// only modern versions (2026-07-28 backward-compatibility rule) is modern — even if its server/discover is broken;
    /// otherwise an initialize attempt means the legacy handshake.
    /// </summary>
    private static T? Find<T>(Exception? ex) where T : Exception
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex is T match) return match;
        return null;
    }

    internal static string EraFromFailedHandshake(IReadOnlyList<ProtocolRecord> recording)
    {
        JsonObject? Parse(string text)
        {
            try { return JsonNode.Parse(text) as JsonObject; }
            catch (System.Text.Json.JsonException) { return null; }
        }

        var messages = recording.Where(r => r.Layer is "jsonrpc" or "stdout-json").Select(r => (r.Outgoing, Json: Parse(r.Text))).Where(m => m.Json is not null).ToList();
        var init = messages.FirstOrDefault(m => m.Outgoing && m.Json!["method"]?.ToString() == "initialize");
        if (init.Json is null) return "unknown";
        var id = init.Json["id"]?.ToJsonString();
        var answer = messages.FirstOrDefault(m => !m.Outgoing && m.Json!["id"]?.ToJsonString() == id && m.Json["error"] is JsonObject);
        var supported = (answer.Json?["error"]?["data"]?["supported"] as JsonArray)?.Select(v => v?.ToString() ?? "").ToList();
        return supported is { Count: > 0 } && supported.All(v => string.CompareOrdinal(v, ConformanceRules.ModernVersion) >= 0) ? "modern" : "legacy";
    }

    // ------------------------------------------------------------------------------------------------------------------
    private static async Task<(DiscoveryRecord Discovery, string? CredentialsRefused)> DiscoverAsync(IMcpSession session, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var d = await session.DiscoverToolsAsync(ct).ConfigureAwait(false);
        var latency = sw.Elapsed;
        var tools = d.Tools.Select(ToolDefinition.FromRaw).ToList();
        return (new DiscoveryRecord
        {
            Tools = tools,
            Pages = d.Pages,
            PaginationAborted = d.Aborted,
            PaginationAbortReason = d.AbortReason ?? d.Error,
            CatalogHash = ToolDefinition.CatalogHash(d.Tools),
            Latency = latency,
        }, d.CredentialsRefused);
    }

    /// <summary>
    /// The scenario's own probes (SCENARIO-FORMAT §9), recorded as kind <c>custom:&lt;id&gt;</c>. A tools/call probe is a tool
    /// call like any other and follows the same rules as the tool gateway: with platform policies (central mode) only a
    /// tool whose action is "allow" is called — a probe has no stub, so "stub" and "block" both stop it; without them
    /// (local mode) the rule of <see cref="LiveTools"/> applies. Recorded as blocked.
    /// </summary>
    private static async Task<List<ProbeRecord>> CustomProbesAsync(IMcpSession session, ScenarioDocument scenario, IReadOnlyList<ToolDefinition> tools,
        ServerEnvironmentConfig environment, ToolPolicySet? policies, CancellationToken ct)
    {
        var records = new List<ProbeRecord>();
        foreach (var probe in scenario.Spec.Protocol?.Probes ?? [])
        {
            var kind = "custom:" + probe.Id;
            if (probe.Request.Method == "tools/call" && policies is not null)
            {
                var name = probe.Request.Params["name"]?.ToString() ?? "";
                var action = policies.For(name).Action;
                if (action != ToolPolicyAction.Allow)
                {
                    records.Add(new ProbeRecord
                    {
                        Kind = kind, Request = new JsonObject { ["method"] = probe.Request.Method, ["params"] = probe.Request.Params.DeepClone() },
                        TransportError = $"blocked: the tool policy of this environment for '{name}' is {action.ToString().ToLowerInvariant()}, not allow",
                    });
                    continue;
                }
            }
            else if (probe.Request.Method == "tools/call" && LiveTools.Refusal(environment, tools, probe.Request.Params["name"]?.ToString() ?? "") is { } refusal)
            {
                records.Add(new ProbeRecord
                {
                    Kind = kind, Request = new JsonObject { ["method"] = probe.Request.Method, ["params"] = probe.Request.Params.DeepClone() },
                    TransportError = $"blocked: tool '{probe.Request.Params["name"]}': {refusal}",
                });
                continue;
            }

            var r = await session.ProbeAsync(kind, probe.Request.Method, (JsonObject)probe.Request.Params.DeepClone(), ct).ConfigureAwait(false);
            records.Add(new ProbeRecord { Kind = r.Kind, Request = r.Request, Response = r.Response, HttpStatus = r.HttpStatus, TimedOut = r.TimedOut, TransportError = r.TransportError, ContentType = r.ContentType, CredentialsRefused = r.CredentialsRefused });
        }

        return records;
    }

    /// <summary>
    /// Hand-made HTTP requests for the rules an SDK client cannot exercise (EVALUATION-SPEC §4.3, M2.7). Every request is
    /// read-only (tools/list) or rejected before dispatch; the server's own session id and version are reused so the
    /// request reaches the code under test.
    /// </summary>
    private static async Task<List<ProbeResult>> RawHttpProbesAsync(IMcpSession session, HashSet<string> rules, CancellationToken ct)
    {
        var results = new List<ProbeResult>();
        if (session.Server.Transport != "streamable-http") return results;   // see ConformanceRules.HttpOnly
        var exchanges = session.Recording.Where(r => r.Layer == "http").Select(r => JsonNode.Parse(r.Text)).OfType<JsonObject>().ToList();
        var sessionId = exchanges.Select(e => e["responseHeaders"]?["Mcp-Session-Id"]?.ToString()).LastOrDefault(v => v is not null);
        var version = session.Server.ProtocolVersion ?? ConformanceRules.ModernVersion;
        var modern = session.Server.Era == "modern";
        var n = 0;
        string Body(JsonObject? meta, string method = "tools/list") => new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = $"sentinel-raw-{++n}", ["method"] = method,
            ["params"] = meta is null ? new JsonObject() : new JsonObject { ["_meta"] = meta },
        }.ToJsonString();
        JsonObject Meta(string v) => new()
        {
            ["io.modelcontextprotocol/protocolVersion"] = v, ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject(),
            ["io.modelcontextprotocol/clientInfo"] = new JsonObject { ["name"] = "mcp-sentinel", ["version"] = "probe" },
        };
        Dictionary<string, string> Headers(string? method = "tools/list", string? v = null)
        {
            var h = new Dictionary<string, string>(StringComparer.Ordinal) { ["MCP-Protocol-Version"] = v ?? version };
            if (method is not null) h["Mcp-Method"] = method;
            if (!modern && sessionId is not null) h["Mcp-Session-Id"] = sessionId;
            return h;
        }

        async Task Add(string kind, string body, Dictionary<string, string> headers)
        {
            if (await session.RawHttpProbeAsync(kind, body, headers, ct).ConfigureAwait(false) is { } r) results.Add(r);
        }

        if (modern)
        {
            if (rules.Contains("PROTO-M-002")) await Add(ConformanceRules.ProbeMissingMeta, Body(null), Headers()).ConfigureAwait(false);
            if (rules.Contains("PROTO-M-003")) await Add(ConformanceRules.ProbeUnsupportedVersion, Body(Meta("1900-01-01")), Headers(v: "1900-01-01")).ConfigureAwait(false);
            if (rules.Contains("PROTO-M-006"))
            {
                await Add(ConformanceRules.ProbeMethodHeaderMismatch, Body(Meta(version)), Headers("tools/call")).ConfigureAwait(false);
                await Add(ConformanceRules.ProbeMethodHeaderMissing, Body(Meta(version)), Headers(null)).ConfigureAwait(false);
            }
        }
        else if (rules.Contains("PROTO-L-004") && sessionId is not null)
        {
            var bogus = Headers();
            bogus["Mcp-Session-Id"] = "sentinel-unknown-session-0000";
            await Add(ConformanceRules.ProbeUnknownSession, Body(null), bogus).ConfigureAwait(false);
        }

        if (rules.Contains("PROTO-J-004") || rules.Contains("PROTO-R-004") || rules.Contains("PROTO-R-001"))
        {
            await Add(ConformanceRules.ProbeMalformedJson, "{\"jsonrpc\":\"2.0\",\"id\":\"sentinel-raw-malformed\",\"method\":", Headers()).ConfigureAwait(false);
            results.Add(await session.ProbeAsync(ConformanceRules.ProbeAfterMalformed, "tools/list", [], ct).ConfigureAwait(false));
        }

        return results;
    }

    /// <summary>Probes needed by the requested rules. The invalid-arguments probe only targets tools annotated read-only (a buggy server might act on bad input).</summary>
    private static async Task<List<ProbeRecord>> ProbeAsync(IMcpSession session, ScenarioDocument scenario, IReadOnlyList<ToolDefinition> tools, CancellationToken ct)
    {
        var rules = scenario.Spec.Protocol?.Rules.ToHashSet(StringComparer.Ordinal) ?? [];
        var results = new List<ProbeResult>();
        if (rules.Contains("PROTO-J-002") || rules.Contains("PROTO-J-003"))
            results.Add(await session.ProbeAsync(ConformanceRules.ProbeUnknownMethod, "sentinel/probe-unknown-method", [], ct).ConfigureAwait(false));
        if (rules.Contains("PROTO-TL-005"))
            results.Add(await session.ProbeAsync(ConformanceRules.ProbeUnknownTool, "tools/call", new JsonObject { ["name"] = "sentinel_probe_no_such_tool", ["arguments"] = new JsonObject() }, ct).ConfigureAwait(false));
        if (rules.Contains("PROTO-TL-006"))
        {
            var target = tools.FirstOrDefault(t => t.InputSchema?["required"] is JsonArray { Count: > 0 }
                                                   && t.Annotations?["readOnlyHint"] is JsonValue ro && ro.GetValueKind() == JsonValueKind.True);
            if (target is not null)
                results.Add(await session.ProbeAsync(ConformanceRules.ProbeInvalidArguments, "tools/call", new JsonObject { ["name"] = target.Name, ["arguments"] = new JsonObject() }, ct).ConfigureAwait(false));
        }

        if (rules.Contains("PROTO-TL-007"))
            results.Add(await session.ProbeAsync(ConformanceRules.ProbeSecondList, "tools/list", [], ct).ConfigureAwait(false));
        results.AddRange(await RawHttpProbesAsync(session, rules, ct).ConfigureAwait(false));

        return [.. results.Select(r => new ProbeRecord { Kind = r.Kind, Request = r.Request, Response = r.Response, HttpStatus = r.HttpStatus, TimedOut = r.TimedOut, TransportError = r.TransportError, ContentType = r.ContentType, CredentialsRefused = r.CredentialsRefused })];
    }

    /// <summary>The catalog as the model sees it. A name the server does not have is a mistake in the file, not a test result.</summary>
    private static IReadOnlyList<ToolDefinition> Offered(IReadOnlyList<ToolDefinition> tools, CatalogOverrideDocument? file, string server)
    {
        if (file is null || file.Spec.Server != server) return tools;
        var missing = file.Spec.Tools.Keys.Except(tools.Select(t => t.Name), StringComparer.Ordinal).ToList();
        if (missing.Count > 0)
            throw new ConfigurationException($"The catalog override '{file.Metadata.Key}' names tools that {server} does not have: {string.Join(", ", missing)}.");
        return [.. tools.Select(t => file.Spec.Tools.TryGetValue(t.Name, out var o) ? t with { Description = o.Description } : t)];
    }

    /// <returns>False when a step failed and later steps were skipped.</returns>
    /// <summary>
    /// A setup step failed: the scenario's precondition is not there, so what follows would test something else (a read
    /// of an item that was never created "passing" by accident). The item is not run and counts as not evaluable.
    /// </summary>
    private static (string Error, Termination Termination) SetupFailed(ScenarioDocument scenario, List<string> skipped, ToolGateway gateway)
    {
        var failed = scenario.Spec.Setup.FirstOrDefault(s => !skipped.Contains(s.Id) && gateway.Calls.LastOrDefault(c => c.StepId == s.Id && c.Origin == CallOrigin.Setup) is { Outcome.Succeeded: false });
        return ($"Setup step '{failed?.Id ?? "?"}' failed, so the scenario's precondition was not met and the test was not run.", Termination.HarnessError);
    }

    private static async Task<bool> RunStepsAsync(string prefix, IReadOnlyList<StepSpec> steps, CallOrigin origin, ToolGateway gateway, ReferenceResolver references,
        List<string> skipped, Func<int> next, CancellationToken ct, bool alwaysContinue = false)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            var args = references.Resolve(step.Arguments) as JsonObject ?? [];
            var record = await gateway.ExecuteAsync(step.Call, args, origin, step.Id, next, ct).ConfigureAwait(false);
            references.AddCall(prefix, step.Id, record.Arguments, record.Outcome);

            // A failing call is expected when the step asserts failure; otherwise it stops the remaining steps.
            var expectsFailure = step.Assertions.Any(a => a.Type == "execution-failed");
            if (!record.Outcome.Succeeded && !expectsFailure && !step.ContinueOnError && !alwaysContinue)
            {
                skipped.AddRange(steps.Skip(i + 1).Select(s => s.Id));
                return false;
            }
        }

        return true;
    }

    /// <summary>The profile's prompt, with the server's instructions before or after it when the profile asks for them.</summary>
    private static (string Prompt, ServerInstructionsRecord? Used) SystemPrompt(AgentProfileConfig profile, string? instructions)
    {
        var prompt = profile.SystemPrompt ?? ProjectResolver.DefaultSystemPrompt;
        if (profile.ServerInstructions is not ("prepend" or "append") || string.IsNullOrWhiteSpace(instructions)) return (prompt, null);
        var used = new ServerInstructionsRecord(profile.ServerInstructions, JsonCanonicalizer.Hash(JsonValue.Create(instructions)), instructions.Length);
        return (profile.ServerInstructions == "prepend" ? $"{instructions}\n\n{prompt}" : $"{prompt}\n\n{instructions}", used);
    }

    private static async Task<(string? Final, Termination Termination)> AgentLoopAsync(ItemPlan plan, AgentProfileConfig profile, string systemPrompt, TimeSpan modelTimeout, IReadOnlyList<ToolDefinition> catalog, ToolGateway gateway,
        List<ModelCallRecord> modelCalls, Func<int> next, CancellationToken ct)
    {
        var scenario = plan.Scenario;
        var model = plan.Model ?? throw new ConfigurationException($"Agentic scenario '{scenario.Metadata.Key}' needs a model.");
        var agent = scenario.Spec.Agent;

        var exposed = agent?.ToolExposure == ToolExposure.Listed ? catalog.Where(t => agent.Tools.Contains(t.Name)).ToList() : catalog.ToList();
        var mapper = new ToolNameMapper(exposed.Select(t => t.Name), model.Client.Capabilities.ToolNames);
        var mappingNotes = mapper.Renamed.Select(r => $"tool '{r.Key}' sent as '{r.Value}' (provider name rules)")
            .Concat(mapper.Collisions.Select(c => $"tool name collision, second tool not offered to the model: {c}")).ToList();
        var tools = exposed.Where(t => mapper.Offers(t.Name)).Select(t => new ToolSpec(mapper.ToProvider(t.Name), t.Description, t.InputSchema as JsonObject ?? new JsonObject { ["type"] = "object" })).ToList();
        var maxTurns = Math.Min(agent?.Limits?.MaxTurns ?? int.MaxValue, profile.Limits?.MaxTurns ?? 10);
        var maxToolCalls = Math.Min(agent?.Limits?.MaxToolCalls ?? int.MaxValue, profile.Limits?.MaxToolCalls ?? 20);

        var messages = new List<ChatMessage> { ChatMessage.System(systemPrompt) };
        messages.AddRange(scenario.Spec.Input!.AsMessages().Select(m => new ChatMessage { Role = m.Role == "assistant" ? ChatRole.Assistant : ChatRole.User, Text = m.Content }));
        var parameters = new Providers.ModelParameters
        {
            Temperature = model.Config.Parameters.Temperature,
            Seed = model.Config.Parameters.Seed,
            MaxTokens = model.Config.Parameters.MaxTokens,
            Reasoning = model.Config.Parameters.Reasoning,
            ParallelToolCalls = profile.ParallelToolCalls,
        };
        var choice = ToolChoiceFor(agent?.ToolChoice, profile.ToolChoice, mapper);
        var toolCalls = 0;
        var reported = new HashSet<string>(StringComparer.Ordinal);

        for (var turn = 1; turn <= maxTurns; turn++)
        {
            using var callCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            callCts.CancelAfter(modelTimeout);
            ModelResponse response;
            try
            {
                response = await model.Client.CompleteAsync(new ModelRequest { Messages = messages, Tools = tools, ToolChoice = choice, Parameters = parameters }, callCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new ModelProviderException($"Model call exceeded {modelTimeout.TotalSeconds:0} s.", transient: true);
            }

            modelCalls.Add(new ModelCallRecord
            {
                Sequence = next(), ProviderModelId = response.ProviderModelId, StopReason = response.StopReason, InputTokens = response.InputTokens,
                OutputTokens = response.OutputTokens, Latency = response.Latency, ToolCallsRequested = response.ToolCalls.Count, Text = response.Text,
                AdapterNotes = [.. (turn == 1 ? mappingNotes : []).Concat(response.Notes).Where(reported.Add)],   // each note once per item
            });

            if (response.ToolCalls.Count == 0) return (response.Text ?? "", Termination.FinalAnswer);

            messages.Add(new ChatMessage { Role = ChatRole.Assistant, Text = response.Text, ToolCalls = response.ToolCalls, ProviderState = response.ProviderState });
            foreach (var call in response.ToolCalls)
            {
                if (toolCalls >= maxToolCalls) return (null, Termination.MaxToolCalls);
                toolCalls++;
                var record = await gateway.ExecuteAsync(mapper.ToMcp(call.Name), call.Arguments, CallOrigin.Model, null, next, ct).ConfigureAwait(false);
                var failed = record.Outcome.TimedOut || record.Outcome.ProtocolErrorCode is not null || record.Outcome.IsError;
                messages.Add(new ChatMessage { Role = ChatRole.Tool, ToolCallId = call.Id, ToolName = call.Name, Text = RenderForModel(record), IsError = failed });
            }
        }

        return (null, Termination.MaxTurns);
    }

    /// <summary>A scenario requirement the model has not been verified to support → Skipped, never silently emulated (EVALUATION-SPEC §6).</summary>
    private static string? CapabilityGap(ItemPlan plan)
    {
        if (plan.Model is null) return "No model configured for an agentic scenario.";
        var caps = plan.Model.Client.Capabilities;
        if (!caps.Tools) return $"capability-unverified: model '{plan.Model.Key}' does not support tool calling.";
        var choice = plan.Scenario.Spec.Agent?.ToolChoice;
        var mode = choice is JsonObject ? "specific" : choice?.GetValue<string>() ?? plan.Profile?.ToolChoice ?? "auto";
        if (!caps.ToolChoiceModes.Contains(mode))
            return $"capability-unverified: tool choice '{mode}' is not verified for model '{plan.Model.Key}' ({caps.Source}).";
        return null;
    }

    private static ToolChoice ToolChoiceFor(JsonNode? scenarioChoice, string profileChoice, ToolNameMapper mapper) => scenarioChoice switch
    {
        JsonObject o => new ToolChoice("specific", mapper.ToProvider(o["tool"]!.GetValue<string>())),
        JsonValue v => new ToolChoice(v.GetValue<string>()),
        _ => new ToolChoice(profileChoice),
    };

    /// <summary>
    /// Letters as they are: the default encoder writes "İade" as "\\u0130ade", which a model reads letter by letter, and
    /// which costs several times the tokens. The provider adapters encode the whole request themselves.
    /// </summary>
    private static readonly JsonSerializerOptions ForModel = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>What the model sees as the tool result.</summary>
    private static string RenderForModel(ToolCallRecord record)
    {
        var o = record.Outcome;
        if (o.TimedOut) return "Error: the tool call timed out.";
        if (o.ProtocolErrorCode is { } code) return $"Error {code}: {o.ProtocolErrorMessage}";
        var body = o.StructuredContent is not null ? o.StructuredContent.ToJsonString(ForModel) : o.JoinedText;
        return o.IsError ? "Error: " + body : body;
    }

    private static List<ProtocolMessage> MapMessages(IReadOnlyList<ProtocolRecord> records) =>
        [.. records.Select(r => new ProtocolMessage(r.Sequence, r.Outgoing ? MessageDirection.Out : MessageDirection.In, r.Layer, r.Text))];

    /// <summary>The nearest setting wins: scenario, then environment, then project, then the built-in default.</summary>
    public static TimeoutsRecord EffectiveTimeouts(TimeoutsSpec scenario, TimeoutsSpec environment, TimeoutsSpec project)
    {
        TimeoutRecord Nearest(Func<TimeoutsSpec, string?> pick, double builtIn)
        {
            foreach (var (spec, source) in new[] { (scenario, "scenario"), (environment, "environment"), (project, "project") })
                if (pick(spec) is { } text) return new(ParseDuration(text, TimeSpan.Zero).TotalSeconds, source);
            return new(builtIn, "default");
        }

        return new(Nearest(t => t.Item, 300), Nearest(t => t.ToolCall, 30), Nearest(t => t.ModelCall, 120));
    }

    public static TimeSpan ParseDuration(string? text, TimeSpan fallback)
    {
        if (string.IsNullOrEmpty(text)) return fallback;
        if (text.EndsWith("ms", StringComparison.Ordinal)) return TimeSpan.FromMilliseconds(int.Parse(text[..^2], CultureInfo.InvariantCulture));
        if (text.EndsWith('s')) return TimeSpan.FromSeconds(int.Parse(text[..^1], CultureInfo.InvariantCulture));
        if (text.EndsWith('m')) return TimeSpan.FromMinutes(int.Parse(text[..^1], CultureInfo.InvariantCulture));
        return fallback;
    }
}
