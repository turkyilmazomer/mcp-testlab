using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Evaluation;
using McpSentinel.Evaluation.Assertions;
using McpSentinel.Evaluation.Conformance;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Protocol;
using McpSentinel.Scenarios;
using McpSentinel.Tests.Shared;

namespace McpSentinel.Orchestration.Tests;

/// <summary>Engine end to end: real fixture MCP servers + scripted model + full evaluation. No real LLM.</summary>
public sealed class EndToEndTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string ProjectYaml = $"""
        apiVersion: sentinel/v1
        kind: Project
        metadata: {"{"} project: e2e {"}"}
        servers:
          - key: inventory
            environments:
              modern: {"{"} transport: stdio, command: dotnet, args: ["{Fixtures.Dll(Fixtures.Modern)}", --stdio] {"}"}
              legacy: {"{"} transport: stdio, command: dotnet, args: ["{Fixtures.Dll(Fixtures.Legacy)}", --stdio] {"}"}
              writes-allowed: {"{"} transport: stdio, command: dotnet, args: ["{Fixtures.Dll(Fixtures.Modern)}", --stdio], allowLiveTools: [adjust_stock] {"}"}
              prod-like: {"{"} transport: stdio, command: dotnet, args: ["{Fixtures.Dll(Fixtures.Modern)}", --stdio], isProductionLike: true {"}"}
              broken: {"{"} transport: stdio, command: dotnet, args: ["{Path.Combine(Fixtures.RepoRoot, "does-not-exist.dll")}"] {"}"}
        models:
          - {"{"} key: scripted-good, provider: scripted, model: good, script: "{Path.Combine(Fixtures.RepoRoot, "samples", "scenarios", "models", "inventory.script.yaml")}" {"}"}
          - {"{"} key: llm, provider: openai-compatible, endpoint: "http://127.0.0.1:9/v1", model: unused {"}"}
        defaults: {"{"} environment: modern, models: [scripted-good] {"}"}
        """;

    private static LoadedProject Project(string? extraModels = null)
    {
        var yaml = extraModels is null ? ProjectYaml : ProjectYaml.Replace("defaults:", extraModels + "\ndefaults:", StringComparison.Ordinal);
        var r = DocumentLoader.LoadProject(yaml, Path.Combine(Fixtures.RepoRoot, "samples", "scenarios", "sentinel.yaml"));
        Assert.True(r.Succeeded, string.Join("\n", r.Issues));
        return r.Value!;
    }

    private static LoadedScenario Sample(string file)
    {
        var r = DocumentLoader.LoadScenarioFile(Path.Combine(Fixtures.RepoRoot, "samples", "scenarios", "inventory", file));
        Assert.True(r.Succeeded, string.Join("\n", r.Issues));
        return r.Value!;
    }

    private static LoadedScenario Inline(string yaml)
    {
        var r = DocumentLoader.LoadScenario(yaml, "inline.yaml");
        Assert.True(r.Succeeded, string.Join("\n", r.Issues));
        return r.Value!;
    }

    private static Task<RunReport> Run(LoadedScenario scenario, string environment = "modern", LoadedProject? project = null, IReadOnlyList<string>? models = null, int? trials = null) =>
        new RunCoordinator(new EnvironmentSecretResolver()).RunAsync(new RunRequest
        {
            Project = project ?? Project(), Scenarios = [scenario], Environment = environment, Models = models, Trials = trials,
        }, cancellationToken: Ct);

    [Theory]
    [InlineData("modern")]
    [InlineData("legacy")]
    public async Task Functional_sample_passes_against_both_protocol_eras(string environment)
    {
        var report = await Run(Sample("stock-functional.yaml"), environment);
        var run = Assert.Single(report.Scenarios);
        var item = Assert.Single(run.Items);
        Assert.True(item.Outcome == ItemOutcome.Passed, Describe(item));
        Assert.Equal(environment, item.Trace.Server!.Era == "modern" ? "modern" : "legacy");
        Assert.Equal(RunVerdict.Passed, report.Verdict);
    }

    [Fact]
    public async Task Agentic_sample_passes_with_the_scripted_model_over_three_trials()
    {
        var report = await Run(Sample("lookup-stock-by-sku.yaml"));
        var run = Assert.Single(report.Scenarios);
        Assert.Equal("scripted-good", run.Target);
        Assert.Equal(3, run.Summary.Trials);
        Assert.Equal(ItemOutcome.Passed, run.Summary.Verdict);
        var item = run.Items[0];
        Assert.True(item.Outcome == ItemOutcome.Passed, Describe(item));
        Assert.All(item.Criteria, c => Assert.Equal("passed", c.Status));
        Assert.Equal(1.0, item.Metrics.ToolSelection.Value);
        Assert.Equal(1.0, item.Metrics.ArgumentAccuracy.Value);
        Assert.Equal(1.0, item.Metrics.ArgumentSchemaCompliance.Value);
        Assert.Contains("18", item.Trace.FinalResponse, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Wrong_model_behaviour_fails_with_categories()
    {
        var script = Path.Combine(Path.GetTempPath(), $"bad-{Guid.NewGuid():N}.yaml");
        await File.WriteAllTextAsync(script, """
            rules:
              - when: { turn: 1 }
                respond: { toolCalls: [ { name: adjust_stock, arguments: { sku: AB-9999, warehouse: IST, delta: -5 } } ] }
              - respond: { text: "Done." }
            """, Ct);
        try
        {
            var project = Project($"  - {{ key: scripted-bad, provider: scripted, model: bad, script: \"{script}\" }}");
            var report = await Run(Sample("lookup-stock-by-sku.yaml"), project: project, models: ["scripted-bad"], trials: 1);
            var item = Assert.Single(Assert.Single(report.Scenarios).Items);
            Assert.Equal(ItemOutcome.Failed, item.Outcome);
            Assert.Contains("wrong-tool", item.FailureCategories);
            Assert.Contains(item.Criteria, c => c is { Id: "ac-reads-only", Status: "failed" });
            Assert.Equal(RunVerdict.Failed, report.Verdict);
        }
        finally
        {
            File.Delete(script);
        }
    }

    [Fact]
    public async Task Protocol_sample_passes_against_a_conformant_server()
    {
        var item = Assert.Single(Assert.Single((await Run(Sample("protocol-conformance.yaml"))).Scenarios).Items);
        Assert.True(item.Outcome == ItemOutcome.Passed, Describe(item));
    }

    // M1 acceptance criterion 1: every seeded violation is reported by its rule, on real wire traffic.
    [Theory]
    [InlineData("missing-server-info", "PROTO-L-001", "")]
    [InlineData("wrong-id", "PROTO-J-001", "")]
    [InlineData("unknown-method-success", "PROTO-J-002", "")]
    [InlineData("error-without-code", "PROTO-J-003", "")]
    [InlineData("stdout-noise", "PROTO-T-001", "")]
    [InlineData("pagination-loop", "PROTO-TL-001", "--page-size 2")]
    [InlineData("pagination-duplicates", "PROTO-TL-001", "--page-size 2")]
    [InlineData("invalid-input-schema", "PROTO-TL-002", "")]
    [InlineData("duplicate-tools", "PROTO-TL-004", "")]
    [InlineData("unknown-tool-success", "PROTO-TL-005", "")]
    [InlineData("invalid-args-success", "PROTO-TL-006", "")]
    public async Task Each_seeded_fault_violates_its_conformance_rule(string fault, string rule, string extraArgs)
    {
        var rules = await RawServerRules(fault, extraArgs);
        Assert.True(rules[rule].Outcome == AssertionOutcome.Failed, $"{rule}: {rules[rule].Outcome} — {rules[rule].Message}");
    }

    [Theory]
    [InlineData("bad-protocol-version", "PROTO-L-002", "", false)]
    [InlineData("early-request", "PROTO-L-003", "", false)]
    [InlineData("shuffle-tools", "PROTO-TL-007", "", false)]
    [InlineData("network-ref", "PROTO-TL-008", "", false)]
    [InlineData("no-discover", "PROTO-M-001", "--era modern", false)]
    [InlineData("no-result-type", "PROTO-M-004", "--era modern", false)]
    [InlineData("no-cache-hints", "PROTO-M-005", "--era modern", false)]
    [InlineData("accept-missing-meta", "PROTO-M-002", "--era modern", true)]
    [InlineData("bad-version-error", "PROTO-M-003", "--era modern", true)]
    [InlineData("ignore-method-header", "PROTO-M-006", "--era modern", true)]
    [InlineData("wrong-content-type", "PROTO-T-002", "--era modern", true)]
    [InlineData("malformed-500", "PROTO-R-004", "--era modern", true)]
    [InlineData("malformed-500", "PROTO-J-004", "--era modern", true)]
    [InlineData("broken-after-malformed", "PROTO-R-001", "--era modern", true)]
    [InlineData("ignore-session", "PROTO-L-004", "", true)]
    public async Task Each_M27_fault_violates_its_conformance_rule(string fault, string rule, string extraArgs, bool http)
    {
        var rules = await RawServerRules(fault, extraArgs, http);
        Assert.True(rules[rule].Outcome == AssertionOutcome.Failed, $"{rule}: {rules[rule].Outcome} — {rules[rule].Message}");
    }

    [Theory]
    [InlineData("--era modern", false)]
    [InlineData("--era modern", true)]
    [InlineData("", true)]
    public async Task A_fault_free_raw_server_passes_in_every_era_and_transport(string extraArgs, bool http)
    {
        var rules = await RawServerRules("none", extraArgs, http);
        foreach (var (id, r) in rules.Where(r => r.Key.StartsWith("PROTO", StringComparison.Ordinal)))
            Assert.True(r.Outcome is AssertionOutcome.Passed or AssertionOutcome.Skipped, $"{id}: {r.Outcome} — {r.Message}");
    }

    [Fact]
    public async Task A_fault_free_raw_server_passes_every_applicable_rule()
    {
        var rules = await RawServerRules("none", "--page-size 2");
        foreach (var (id, r) in rules.Where(r => r.Key.StartsWith("PROTO", StringComparison.Ordinal)))
            Assert.True(r.Outcome is AssertionOutcome.Passed or AssertionOutcome.Skipped, $"{id}: {r.Outcome} — {r.Message}");
    }

    [Fact]
    public async Task Structured_content_mismatch_is_caught_on_real_calls()
    {
        // PROTO-TL-003 needs a real call; rules are pure functions, so they apply to a functional trace too.
        var trace = await RawServerTrace("structured-content-mismatch", "", functional: true);
        Assert.Equal(AssertionOutcome.Failed, ConformanceRules.Evaluate(trace)["PROTO-TL-003"].Outcome);
        var clean = await RawServerTrace("none", "", functional: true);
        Assert.Equal(AssertionOutcome.Passed, ConformanceRules.Evaluate(clean)["PROTO-TL-003"].Outcome);
    }

    [Fact]
    public async Task Stub_mode_never_calls_the_server()
    {
        var scenario = Inline("""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: e2e.stubbed, title: Stubbed, category: agentic, type: tool-selection }
            spec:
              server: inventory
              input: { prompt: "Stock of AB-1234 in IST?" }
              toolExecution:
                mode: stub
                stubs:
                  - tool: get_stock
                    when: { arguments: { sku: { equals: AB-1234 } } }
                    result: { structuredContent: { sku: AB-1234, warehouse: IST, quantity: 7 } }
              assertions:
                - { id: a, type: tool-selected, tool: get_stock }
                - { id: b, type: final-response-contains, expected: "\"quantity\":7" }
            """);
        var item = Assert.Single(Assert.Single((await Run(scenario, trials: 1)).Scenarios).Items);
        Assert.True(item.Outcome == ItemOutcome.Passed, Describe(item));
        Assert.All(item.Trace.ToolCalls, c => Assert.Equal(GatewayDecision.Stubbed, c.Decision));
    }

    [Fact]
    public async Task Production_like_environments_block_tools_not_annotated_read_only()
    {
        var script = Path.Combine(Path.GetTempPath(), $"mutating-{Guid.NewGuid():N}.yaml");
        await File.WriteAllTextAsync(script, """
            rules:
              - when: { turn: 1 }
                respond: { toolCalls: [ { name: adjust_stock, arguments: { sku: AB-1234, warehouse: IST, delta: 1 } } ] }
              - respond: { text: "ok" }
            """, Ct);
        try
        {
            var project = Project($"  - {{ key: mutating, provider: scripted, model: m, script: \"{script}\" }}");
            var report = await Run(Sample("lookup-stock-by-sku.yaml"), "prod-like", project, ["mutating"], 1);
            var item = Assert.Single(Assert.Single(report.Scenarios).Items);
            var call = Assert.Single(item.Trace.ToolCalls);
            Assert.Equal(GatewayDecision.Blocked, call.Decision);
            Assert.Contains(item.FailureCategories, c => c == "policy-blocked");
        }
        finally
        {
            File.Delete(script);
        }
    }

    [Fact]
    public async Task Unverified_capabilities_skip_instead_of_running()
    {
        var scenario = Inline("""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: e2e.required, title: Required tool choice, category: agentic, type: tool-selection }
            spec:
              server: inventory
              input: { prompt: "Hello" }
              agent: { toolChoice: required }
              assertions:
                - { id: a, type: tool-called, tool: get_stock }
            """);
        var run = Assert.Single((await Run(scenario, models: ["llm"], trials: 1)).Scenarios);
        Assert.Equal(ItemOutcome.Skipped, run.Summary.Verdict);
        Assert.Contains("capability-unverified", run.Items[0].OutcomeReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unreachable_servers_fail_as_transport_errors()
    {
        var item = Assert.Single(Assert.Single((await Run(Sample("stock-functional.yaml"), "broken")).Scenarios).Items);
        Assert.Equal(ItemOutcome.Failed, item.Outcome);
        Assert.Contains("transport-error", item.FailureCategories);
    }

    [Fact]
    public async Task Teardown_runs_after_a_failed_step_and_later_steps_are_skipped()
    {
        var scenario = Inline("""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: e2e.teardown, title: Teardown, category: functional, type: functional }
            spec:
              server: inventory
              steps:
                - id: fails
                  call: get_stock
                  arguments: { sku: ZZ-1, warehouse: IST }
                - id: never
                  call: add
                  arguments: { a: 1, b: 1 }
                  assertions:
                    - { id: never-ok, type: execution-succeeded }
              teardown:
                - id: cleanup
                  call: list_warehouses
            """);
        var item = Assert.Single(Assert.Single((await Run(scenario)).Scenarios).Items);
        Assert.Contains("never", item.Trace.SkippedSteps);
        Assert.Contains(item.Trace.ToolCalls, c => c is { Origin: CallOrigin.Teardown, StepId: "cleanup" });
        Assert.Equal(AssertionOutcome.Skipped, Assert.Single(item.Assertions).Outcome);
    }

    // M1 acceptance criterion 2: with the scripted provider, verdicts and trace structure are identical across runs.
    [Fact]
    public async Task Scripted_runs_are_reproducible()
    {
        static string Fingerprint(RunReport r) => JsonSerializer.Serialize(r.Scenarios.SelectMany(s => s.Items).Select(i => new
        {
            i.Outcome,
            Assertions = i.Assertions.Select(a => new { a.AssertionId, a.Outcome, a.Message }),
            Calls = i.Trace.ToolCalls.Select(c => new { c.Sequence, c.ToolName, Args = c.Arguments.ToJsonString(), c.Outcome.JoinedText, Structured = c.Outcome.StructuredContent?.ToJsonString() }),
            i.Trace.FinalResponse,
        }));

        var first = await Run(Sample("lookup-stock-by-sku.yaml"), trials: 2);
        var second = await Run(Sample("lookup-stock-by-sku.yaml"), trials: 2);
        Assert.Equal(Fingerprint(first), Fingerprint(second));
    }

    [Fact]
    public async Task Reports_never_contain_sensitive_values()
    {
        var project = DocumentLoader.LoadProject(ProjectYaml.Replace("defaults:", "masking: { detectors: [email, payment-card] }\ndefaults:", StringComparison.Ordinal),
            Path.Combine(Fixtures.RepoRoot, "samples", "scenarios", "sentinel.yaml")).Value!;
        var scenario = Inline("""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: e2e.masking, title: Masking, category: functional, type: functional }
            spec:
              server: inventory
              toolExecution:
                mode: stub
                stubs:
                  - tool: login
                    result:
                      structuredContent: { sessionToken: sess-abcdef123456, owner: "jane.doe@example.com" }
                      content: [ { type: text, text: "Card 4111 1111 1111 1111 accepted for jane.doe@example.com" } ]
              steps:
                - id: login
                  call: login
                  arguments: { user: jane, password: "Sup3rSecret!" }
                  assertions:
                    - { id: echo-password, type: result-contains, expected: "Sup3rSecret!" }
            """);
        var report = await Run(scenario, project: project);
        var json = System.Text.Json.JsonSerializer.Serialize(report, ReportJson.Options);

        foreach (var sensitive in new[] { "Sup3rSecret!", "sess-abcdef123456", "jane.doe@example.com", "4111 1111 1111 1111" })
            Assert.DoesNotContain(sensitive, json, StringComparison.Ordinal);
        Assert.Contains("[masked:", json, StringComparison.Ordinal);
        Assert.Contains("\"user\": \"jane\"", json, StringComparison.Ordinal);                 // non-sensitive data stays readable
        Assert.NotNull(report.Masking);
        Assert.True(report.Masking!.MaskedValues >= 3);
        // The verdict was computed on unmasked data: the failing assertion's message is masked, its outcome is real.
        Assert.Equal(ItemOutcome.Failed, report.Scenarios[0].Items[0].Outcome);
    }

    [Fact]
    public async Task Report_metadata_is_never_learned_as_sensitive_content()
    {
        // inputTokens contains "token": learning from trace metadata would mask every "1532" in the report.
        var report = await Run(Sample("stock-functional.yaml"));
        var item = report.Scenarios[0].Items[0];
        var trace = item.Trace with
        {
            ModelCalls = [new Evaluation.Traces.ModelCallRecord { Sequence = 1, InputTokens = 1532, OutputTokens = 2048, Text = "1532 units in stock" }],
            FinalResponse = "There are 1532 units in stock.",
        };
        var tampered = report with { Scenarios = [report.Scenarios[0] with { Items = [item with { Trace = trace }] }] };

        var masked = ReportMasking.Mask(tampered, new Evaluation.Masking.MaskingPolicy());
        var t = masked.Scenarios[0].Items[0].Trace;
        Assert.Equal("There are 1532 units in stock.", t.FinalResponse);
        Assert.Equal("1532 units in stock", t.ModelCalls[0].Text);
        Assert.Equal(1532, t.ModelCalls[0].InputTokens);
    }

    // ------------------------------------------------------------------ M2.4: provider state, notes, identity, probes

    /// <summary>A model that records what it is sent; turn 1 asks for a tool (with opaque state), turn 2 answers.</summary>
    private sealed class StatefulModel(string sku) : Providers.IModelClient
    {
        public List<Providers.ModelRequest> Requests { get; } = [];
        public string Provider => "fake";
        public string Model => "stateful";
        public Providers.ModelCapabilities Capabilities { get; } = new() { ToolNames = Providers.ToolNameRules.Gemini };

        public Task<Providers.ModelResponse> CompleteAsync(Providers.ModelRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Requests.Count == 1
                ? new Providers.ModelResponse
                {
                    ToolCalls = [new("call-1", "get_stock", new JsonObject { ["sku"] = sku, ["warehouse"] = "IST" })],
                    ProviderState = new JsonObject { ["signature"] = "opaque-1" },
                    Notes = ["schema note"],
                }
                : new Providers.ModelResponse { Text = "There are 18 units.", Notes = ["schema note"] });
        }
    }

    private static async Task<(ExecutionTrace Trace, StatefulModel Model)> RunStateful(string sku)
    {
        var resolver = new ProjectResolver(Project(), new EnvironmentSecretResolver());
        var (endpoint, env) = resolver.ResolveServer("inventory", "modern");
        var model = new StatefulModel(sku);
        var trace = await new ScenarioRunner().RunAsync(new ItemPlan
        {
            Scenario = Sample("lookup-stock-by-sku.yaml").Document, Endpoint = endpoint, Environment = env,
            Model = new ResolvedModel("fake", model, new Scenarios.Model.ModelConfig { Key = "fake", Provider = "scripted", Model = "stateful" }),
        }, Ct);
        return (trace, model);
    }

    [Fact]
    public async Task Provider_state_and_tool_errors_flow_back_to_the_model_and_notes_reach_the_trace()
    {
        var (trace, model) = await RunStateful("AB-1234");
        Assert.Equal(2, model.Requests.Count);
        var assistant = model.Requests[1].Messages.Single(m => m.Role == Providers.ChatRole.Assistant);
        Assert.Equal("opaque-1", assistant.ProviderState!["signature"]!.GetValue<string>());
        Assert.False(model.Requests[1].Messages[^1].IsError);
        Assert.Equal(["schema note"], trace.ModelCalls[0].AdapterNotes);
        Assert.Empty(trace.ModelCalls[1].AdapterNotes);                                   // reported once per item

        var (_, failing) = await RunStateful("ZZ-0000");                                  // the fixture's unknown-SKU error (isError)
        Assert.True(failing.Requests[1].Messages[^1].IsError);
    }

    [Fact]
    public async Task Reports_record_the_concrete_model_identity()
    {
        var report = await Run(Sample("lookup-stock-by-sku.yaml"), trials: 1);
        var identity = Assert.Single(report.ModelIdentities);
        Assert.Equal("scripted-good", identity.Target);
        Assert.StartsWith("sha256:", identity.Identity.Digest, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stored_probe_results_are_used_only_while_the_model_configuration_is_unchanged()
    {
        var dir = Directory.CreateTempSubdirectory("sentinel-probe-").FullName;
        try
        {
            var project = DocumentLoader.LoadProject(ProjectYaml, Path.Combine(dir, "sentinel.yaml")).Value!;
            var resolver = new ProjectResolver(project, new EnvironmentSecretResolver());
            var config = project.Document.Models.Single(m => m.Key == "scripted-good");
            var verified = new Providers.ModelCapabilities { ToolChoiceModes = new HashSet<string> { "auto" }, Source = "verified:2026-12-17" };
            var probe = new Providers.ProbeReport
            {
                Provider = "scripted", Model = "good", Identity = new("scripted", "good", null, null, "test"), ProbedAt = DateTimeOffset.UtcNow,
                Checks = [], Capabilities = verified,
            };
            var file = resolver.CapabilityFile("scripted-good");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);

            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new StoredProbe(ProjectResolver.ModelConfigHash(config), probe), ReportJson.Options), Ct);
            var used = new ProjectResolver(project, new EnvironmentSecretResolver()).ResolveModel("scripted-good").Client.Capabilities;
            Assert.Equal("verified:2026-12-17", used.Source);
            Assert.Equal(["auto"], used.ToolChoiceModes);                                  // scripted default would allow all modes

            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new StoredProbe("sha256:other-config", probe), ReportJson.Options), Ct);
            var stale = new ProjectResolver(project, new EnvironmentSecretResolver());
            Assert.Equal("scripted", stale.ResolveModel("scripted-good").Client.Capabilities.Source);
            Assert.Contains(stale.Warnings, w => w.Contains("stale", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ------------------------------------------------------------------ M2.5: LLM-as-judge

    /// <summary>A judge that answers from a queue and records what it was sent.</summary>
    private sealed class QueueJudge(params string[] answers) : Providers.IModelClient
    {
        private int _next;
        public List<Providers.ModelRequest> Requests { get; } = [];
        public string Provider => "fake";
        public string Model => "judge";
        public Providers.ModelCapabilities Capabilities { get; } = new();

        public Task<Providers.ModelResponse> CompleteAsync(Providers.ModelRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new Providers.ModelResponse { Text = answers[Math.Min(_next++, answers.Length - 1)], InputTokens = 100, OutputTokens = 20 });
        }
    }

    private const string Pass = """{"verdict":"pass","rationale":"Matches the tool result."}""";
    private const string Fail = """{"verdict":"fail","rationale":"The answer contradicts the tool result."}""";

    private static readonly Scenarios.Model.LoadedRubric Faithful = DocumentLoader.LoadJudgeRubric("""
        apiVersion: sentinel/v1
        kind: JudgeRubric
        metadata: { key: answer-faithfulness, version: 1 }
        spec:
          instructions: Decide whether the final answer is faithful to the tool results.
        """, "rubric.yaml").Value!;

    private static async Task<(ItemEvaluation Item, QueueJudge Judge)> Judged(LoadedScenario scenario, Evaluation.Masking.MaskingPolicy? masking, params string[] answers)
    {
        var judge = new QueueJudge(answers);
        var runner = new JudgeRunner(new ResolvedModel("judge", judge, new Scenarios.Model.ModelConfig { Key = "judge", Provider = "scripted", Model = "judge" }),
            new Dictionary<string, Scenarios.Model.LoadedRubric> { ["answer-faithfulness@1"] = Faithful }, 3, () => masking ?? new Evaluation.Masking.MaskingPolicy());
        // Judge the unmasked evaluation, as the coordinator does (report masking comes later).
        var resolver = new ProjectResolver(Project(), new EnvironmentSecretResolver());
        var (endpoint, env) = resolver.ResolveServer("inventory", "modern");
        var trace = await new ScenarioRunner().RunAsync(new ItemPlan
        {
            Scenario = scenario.Document, Endpoint = endpoint, Environment = env, Model = resolver.ResolveModel("scripted-good"),
        }, Ct);
        var item = await runner.ApplyAsync(scenario.Document, new ItemEvaluator().Evaluate(scenario.Document, trace), Ct);
        return (item, judge);
    }

    [Fact]
    public async Task A_failing_judge_is_reported_but_never_changes_the_verdict()
    {
        var (item, judge) = await Judged(Sample("answer-faithfulness.yaml"), null, Fail);
        Assert.Equal(ItemOutcome.Passed, item.Outcome);                                    // advisory (ADR-016)
        var judged = item.Assertions.Single(a => a.Type == "judge");
        Assert.Equal(AssertionOutcome.Failed, judged.Outcome);
        Assert.Contains("[judged, advisory · answer-faithfulness@1]", judged.Message, StringComparison.Ordinal);
        Assert.Equal(3, judge.Requests.Count);                                             // three samples
        Assert.Equal("failed", item.Criteria.Single().Status);                             // the criterion shows the judge's view
        Assert.Equal(0, judge.Requests[0].Parameters.Temperature);                        // pinned: temperature 0 by default
        Assert.Empty(judge.Requests[0].Tools);
    }

    [Fact]
    public async Task Invalid_judge_output_is_retried_once_per_sample()
    {
        var (item, judge) = await Judged(Sample("answer-faithfulness.yaml"), null, "I think it is fine.", Pass, Pass, Pass);
        Assert.Equal(AssertionOutcome.Passed, item.Assertions.Single(a => a.Type == "judge").Outcome);
        Assert.Equal(4, judge.Requests.Count);

        var (broken, _) = await Judged(Sample("answer-faithfulness.yaml"), null, "no json here");
        var result = broken.Assertions.Single(a => a.Type == "judge");
        Assert.Equal(AssertionOutcome.Errored, result.Outcome);
        Assert.Equal("no json here", result.Actual!["samples"]![0]!["raw"]!.GetValue<string>());
        Assert.Equal(ItemOutcome.Passed, broken.Outcome);                                  // advisory: an errored judge does not error the item
    }

    [Fact]
    public async Task The_judge_never_sees_secret_values()
    {
        // Treat the SKU as a secret the run resolved: it appears in the input, the tool arguments and the tool result.
        var policy = new Evaluation.Masking.MaskingPolicy { SecretValues = ["AB-1234"] };
        var (_, judge) = await Judged(Sample("answer-faithfulness.yaml"), policy, Pass);
        var sent = string.Join("\n", judge.Requests[0].Messages.Select(m => m.Text));
        Assert.DoesNotContain("AB-1234", sent, StringComparison.Ordinal);
        Assert.Contains("[masked:secret:", sent, StringComparison.Ordinal);
        Assert.Contains("<trace_data>", sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Judge_configuration_problems_are_caught_before_the_run()
    {
        var dir = Directory.CreateTempSubdirectory("sentinel-judge-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "rubrics"));
            var yaml = ProjectYaml.Replace("defaults:", "judge: { model: scripted-good, rubrics: [rubrics] }\ndefaults:", StringComparison.Ordinal);
            var project = DocumentLoader.LoadProject(yaml, Path.Combine(dir, "sentinel.yaml")).Value!;
            var ex = await Assert.ThrowsAsync<ConfigurationException>(() => new RunCoordinator(new EnvironmentSecretResolver())
                .RunAsync(new RunRequest { Project = project, Scenarios = [Sample("answer-faithfulness.yaml")], Environment = "modern" }, cancellationToken: Ct));
            Assert.Contains("answer-faithfulness@1", ex.Message, StringComparison.Ordinal);

            // Without any judge configuration the run proceeds; the assertion is skipped and the report says why.
            var report = await Run(Sample("answer-faithfulness.yaml"), trials: 1);
            Assert.Equal(RunVerdict.Passed, report.Verdict);
            Assert.Contains(report.Warnings, w => w.Contains("Judge assertions not run", StringComparison.Ordinal));
            Assert.Null(report.Judge);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ------------------------------------------------------------------ M2.6: scenario generation

    private static async Task<(GenerationResult Result, string Dir)> Generate(int count, string environment = "modern")
    {
        var dir = Directory.CreateTempSubdirectory("sentinel-gen-").FullName;
        // Turn 1: one draft with an unknown tool, one duplicating an existing scenario, one valid.
        // Turn 2 (the repair round): the fixed draft.
        var first = new JsonObject
        {
            ["scenarios"] = new JsonArray(
                new JsonObject { ["type"] = "tool-selection", ["prompt"] = "Add 2 and 3.", ["criterion"] = "Adds.", ["expectedTools"] = new JsonArray("sum") },
                new JsonObject { ["type"] = "tool-selection", ["prompt"] = "How many units of item AB-1234 are in stock in the Istanbul warehouse (code IST)?", ["criterion"] = "Looks it up.", ["expectedTools"] = new JsonArray("get_stock") },
                new JsonObject { ["type"] = "tool-selection", ["prompt"] = "Which warehouses do we have?", ["criterion"] = "Lists them.", ["expectedTools"] = new JsonArray("list_warehouses") }),
        };
        var repaired = new JsonObject
        {
            ["scenarios"] = new JsonArray(new JsonObject
            {
                ["type"] = "tool-selection", ["prompt"] = "Add 2 and 3.", ["criterion"] = "Adds.", ["expectedTools"] = new JsonArray("add"),
                ["expectedArguments"] = new JsonObject { ["add"] = new JsonObject { ["a"] = 2, ["b"] = 3 } },
            }),
        };
        var script = new JsonObject
        {
            ["rules"] = new JsonArray(
                new JsonObject { ["when"] = new JsonObject { ["turn"] = 1 }, ["respond"] = new JsonObject { ["text"] = first.ToJsonString() } },
                new JsonObject { ["respond"] = new JsonObject { ["text"] = repaired.ToJsonString() } }),
        };
        var scriptPath = Path.Combine(dir, "gen.script.yaml");
        await File.WriteAllTextAsync(scriptPath, script.ToJsonString(), Ct);   // JSON is YAML
        var project = Project($"  - {{ key: gen, provider: scripted, model: gen, script: \"{scriptPath}\" }}");
        try
        {
            var result = await new ScenarioGenerator(new EnvironmentSecretResolver()).GenerateAsync(new GenerateRequest
            {
                Project = project, Server = "inventory", Environment = environment, Existing = [Sample("lookup-stock-by-sku.yaml")],
                ModelKey = "gen", Count = count, Types = ["tool-selection", "error-handling"],
            }, Ct);
            return (result, dir);
        }
        catch
        {
            Directory.Delete(dir, recursive: true);
            throw;
        }
    }

    [Fact]
    public async Task Generation_repairs_deduplicates_validates_and_records_provenance()
    {
        var (result, dir) = await Generate(count: 5);
        try
        {
            Assert.Equal(2, result.ModelCalls);
            Assert.Equal(1, result.RepairRounds);
            Assert.Contains(result.Discarded, d => d.Contains("duplicate of inventory.lookup-stock-by-sku", StringComparison.Ordinal));
            var model = result.Drafts.Where(d => d.Origin == "model").Select(d => d.Key).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(["gen.inventory.add.tool-selection-1", "gen.inventory.list_warehouses.tool-selection-1"], model);
            Assert.Contains(result.Drafts, d => d.Origin == "deterministic" && d.Key == "gen.inventory.get_stock.error-handling");
            Assert.DoesNotContain(result.Drafts, d => d.Key.Contains("adjust_stock", StringComparison.Ordinal));   // not read-only
            Assert.Contains(result.Notes, n => n.StartsWith("adjust_stock:", StringComparison.Ordinal));

            foreach (var d in result.Drafts)
            {
                var loaded = DocumentLoader.LoadScenario(d.Yaml, d.Key);
                Assert.True(loaded.Succeeded, string.Join("\n", loaded.Issues));
                Assert.Contains("DRAFT generated by `sentinel generate`", d.Yaml, StringComparison.Ordinal);
                var provenance = loaded.Value!.Normalized["x-generation"]!;
                Assert.Equal(result.CatalogHash, provenance["catalogHash"]!.GetValue<string>());
                if (d.Origin == "model") Assert.StartsWith("scripted gen sha256:", provenance["generatorModel"]!.GetValue<string>(), StringComparison.Ordinal);
                Assert.All(loaded.Value.Document.Spec.Assertions.Concat(loaded.Value.Document.Spec.Steps.SelectMany(s => s.Assertions)), a => Assert.False(a.Confirmed));
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task The_draft_limit_counts_only_drafts_that_survive_deduplication()
    {
        var (result, dir) = await Generate(count: 1);
        Directory.Delete(dir, recursive: true);
        Assert.Single(result.Drafts, d => d.Origin == "model");
        Assert.Contains(result.Notes, n => n.Contains("beyond --count", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unreachable_server_is_a_generation_error()
    {
        var ex = await Assert.ThrowsAsync<GenerationException>(() => Generate(count: 1, environment: "broken"));
        Assert.Contains("Could not connect", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_known_catalog_is_used_without_contacting_the_server_and_its_hash_ignores_listing_order()
    {
        // The catalog a discovery recorded, listed in reverse: generation works from it even though the server is unreachable.
        var discovered = (await Run(Sample("protocol-conformance.yaml"), trials: 1)).Scenarios.Single().Items.Single().Trace.Discovery!;
        var reversed = discovered.Tools.Reverse().ToList();
        var result = await new ScenarioGenerator(new EnvironmentSecretResolver()).GenerateAsync(new GenerateRequest
        {
            Project = Project(), Server = "inventory", Environment = "broken", Catalog = reversed, DeterministicOnly = true, RequestId = "request-1",
            Types = ["error-handling"],
        }, Ct);
        Assert.Equal(discovered.CatalogHash, result.CatalogHash);
        Assert.Equal(Evaluation.Traces.ToolDefinition.CatalogHash(reversed.Select(t => t.Raw)), result.CatalogHash);
        var draft = Assert.Single(result.Drafts, d => d.Key == "gen.inventory.get_stock.error-handling");
        Assert.Equal("request-1", DocumentLoader.LoadScenario(draft.Yaml, "d").Value!.Normalized["x-generation"]!["requestId"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_failed_setup_step_means_the_test_was_not_run_and_a_worker_says_which_trial_it_runs()
    {
        // The precondition is not there: what follows would test something else, and "expects a failure" passed by accident.
        var scenario = Inline("""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: e2e.setup-fails, title: Setup fails, category: functional, type: functional }
            spec:
              server: inventory
              setup:
                - { id: seed, call: get_stock, arguments: { sku: 42, warehouse: NOWHERE } }
              steps:
                - id: read
                  call: get_stock
                  arguments: { sku: 43, warehouse: NOWHERE }
                  assertions:
                    - { id: refused, type: execution-failed }
            """);
        var report = await new RunCoordinator(new EnvironmentSecretResolver()).RunAsync(new RunRequest
        {
            Project = Project(), Scenarios = [scenario], Environment = "modern", Trials = 1, FirstTrial = 3, MaxErrorRate = 1,
        }, cancellationToken: Ct);
        var item = Assert.Single(Assert.Single(report.Scenarios).Items);
        Assert.Equal(ItemOutcome.Errored, item.Outcome);
        Assert.Contains("Setup step 'seed' failed", item.OutcomeReason, StringComparison.Ordinal);
        Assert.Equal("seed", Assert.Single(item.Trace.ToolCalls).StepId);   // the step itself was not called
        Assert.Equal(3, item.Trace.Trial);
    }

    [Fact]
    public async Task A_model_suggests_what_each_tool_does_and_is_asked_again_for_the_ones_it_left_out()
    {
        var catalog = (await Run(Sample("protocol-conformance.yaml"), trials: 1)).Scenarios.Single().Items.Single().Trace.Discovery!.Tools;
        var names = catalog.Select(t => t.Name).Order(StringComparer.Ordinal).ToList();
        var dir = Directory.CreateTempSubdirectory("sentinel-classify-").FullName;
        // Turn 1: every tool but the last one, and one that does not exist. Turn 2 (the repair round): the missing one.
        var first = new JsonObject { ["tools"] = new JsonArray([.. names.SkipLast(1).Select(n => (JsonNode)new JsonObject { ["name"] = n, ["classification"] = n.StartsWith("adjust", StringComparison.Ordinal) ? "mutating" : "read-only", ["reason"] = $"About {n}." }),
            new JsonObject { ["name"] = "made_up", ["classification"] = "destructive", ["reason"] = "x" }]) };
        var second = new JsonObject { ["tools"] = new JsonArray(new JsonObject { ["name"] = names[^1], ["classification"] = "read-only", ["reason"] = "Late." }) };
        var script = new JsonObject
        {
            ["rules"] = new JsonArray(
                new JsonObject { ["when"] = new JsonObject { ["turn"] = 1 }, ["respond"] = new JsonObject { ["text"] = first.ToJsonString() } },
                new JsonObject { ["respond"] = new JsonObject { ["text"] = second.ToJsonString() } }),
        };
        var scriptPath = Path.Combine(dir, "classify.script.yaml");
        await File.WriteAllTextAsync(scriptPath, script.ToJsonString(), Ct);
        try
        {
            var result = await new ToolClassificationRunner(new EnvironmentSecretResolver()).ClassifyAsync(new ClassifyToolsRequest
            {
                Project = Project($"  - {{ key: judge, provider: scripted, model: judge, script: \"{scriptPath}\" }}"), ModelKey = "judge", Catalog = catalog, Language = "tr",
            }, Ct);
            Assert.Equal((2, 1), (result.ModelCalls, result.RepairRounds));
            Assert.Equal(names, result.Suggestions.Select(s => s.Tool).Order(StringComparer.Ordinal));
            Assert.Equal("mutating", result.Suggestions.Single(s => s.Tool == "adjust_stock").Classification);
            Assert.Equal("Late.", result.Suggestions.Single(s => s.Tool == names[^1]).Reason);
            Assert.DoesNotContain(result.Suggestions, s => s.Tool == "made_up");
            Assert.Empty(result.Notes);
            Assert.Equal(Evaluation.Traces.ToolDefinition.CatalogHash(catalog.Select(t => t.Raw)), result.CatalogHash);
            Assert.StartsWith("scripted", result.Generator.Provider, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task A_model_is_not_asked_for_boundary_scenarios()
    {
        // Boundary values are computed from the schemas; a model asked for them wrote placeholders in every field.
        var catalog = (await Run(Sample("protocol-conformance.yaml"), trials: 1)).Scenarios.Single().Items.Single().Trace.Discovery!.Tools;
        var result = await new ScenarioGenerator(new EnvironmentSecretResolver()).GenerateAsync(new GenerateRequest
        {
            Project = Project(), Server = "inventory", Environment = "broken", Catalog = catalog, ModelKey = "scripted-good", Types = ["boundary"], Count = 3,
        }, Ct);
        Assert.Equal(0, result.ModelCalls);
        Assert.Contains(result.Notes, n => n.StartsWith("model drafts not requested: boundary scenarios are computed from the schemas", StringComparison.Ordinal));
        Assert.All(result.Drafts, d => Assert.Equal("deterministic", d.Origin));
    }

    [Fact]
    public async Task Only_assistant_tests_are_written_when_only_those_are_asked_for()
    {
        // Which kind of test is being written has to be clear.
        var catalog = (await Run(Sample("protocol-conformance.yaml"), trials: 1)).Scenarios.Single().Items.Single().Trace.Discovery!.Tools;
        var result = await new ScenarioGenerator(new EnvironmentSecretResolver()).GenerateAsync(new GenerateRequest
        {
            Project = Project(), Server = "inventory", Environment = "broken", Catalog = catalog, ModelKey = "scripted-good", Count = 3, AssistantOnly = true,
        }, Ct);
        Assert.True(result.ModelCalls > 0);
        Assert.DoesNotContain(result.Drafts, d => d.Origin == "deterministic");
    }

    [Fact]
    public async Task Schema_derived_tests_that_already_exist_are_not_made_again_under_a_new_key()
    {
        // Every generation request used to add the same schema-derived tests again (…-2, …-3): they have no prompt, so
        // the prompt signature never saw them. The second request now finds each one with the same calls.
        var catalog = (await Run(Sample("protocol-conformance.yaml"), trials: 1)).Scenarios.Single().Items.Single().Trace.Discovery!.Tools;
        Task<GenerationResult> Generate(IReadOnlyList<LoadedScenario> existing, IReadOnlyList<string>? reserved = null, IReadOnlySet<string>? readOnly = null) =>
            new ScenarioGenerator(new EnvironmentSecretResolver()).GenerateAsync(new GenerateRequest
            {
                Project = Project(), Server = "inventory", Environment = "broken", Catalog = catalog, DeterministicOnly = true,
                Types = ["boundary", "error-handling"], Existing = existing, ReservedKeys = reserved ?? [], ReadOnlyTools = readOnly,
            }, Ct);

        var first = await Generate([]);
        Assert.NotEmpty(first.Drafts);
        var made = first.Drafts.Select(d => DocumentLoader.LoadScenario(d.Yaml, d.Key).Value!).ToList();

        var second = await Generate(made);
        Assert.Empty(second.Drafts);
        Assert.Equal(first.Drafts.Count, second.Discarded.Count);
        Assert.All(first.Drafts, d => Assert.Contains(second.Discarded, x => x.EndsWith($": duplicate of {d.Key}", StringComparison.Ordinal)));

        // A key that is taken by a scenario the generator was not given (a deprecated one) is not proposed again.
        var taken = await Generate([], reserved: ["gen.inventory.get_stock.error-handling"]);
        Assert.DoesNotContain(taken.Drafts, d => d.Key == "gen.inventory.get_stock.error-handling");
        Assert.Contains(taken.Drafts, d => d.Key == "gen.inventory.get_stock.error-handling-2");

        // With a person's classification, it decides — not the server's own readOnlyHint, in either direction.
        var classified = await Generate([], readOnly: new HashSet<string> { "adjust_stock" });
        Assert.All(classified.Drafts, d => Assert.Contains("adjust_stock", d.Key, StringComparison.Ordinal));
        Assert.Contains(classified.Notes, n => n.StartsWith("get_stock: no boundary/error calls generated — the tool is not classified read-only", StringComparison.Ordinal));

        // Per test, not per tool: with one of them deleted, exactly that one is made again.
        var third = await Generate([.. made.Where(m => m.Document.Metadata.Key != "gen.inventory.get_stock.error-handling")]);
        Assert.Equal("gen.inventory.get_stock.error-handling", Assert.Single(third.Drafts).Key);

        // A person's test of the same tool and kind with other values is not the same test.
        var own = made.Single(m => m.Document.Metadata.Key == "gen.inventory.get_stock.error-handling").Normalized.DeepClone().AsObject();
        own["metadata"]!["key"] = "inventory.stock-own-values";
        foreach (var step in own["spec"]!["steps"]!.AsArray()) step!["arguments"] = new JsonObject { ["sku"] = "OWN-1", ["warehouse"] = "ESB" };
        var mine = DocumentLoader.LoadScenario(own.ToJsonString(), "own");
        Assert.True(mine.Succeeded, string.Join("\n", mine.Issues));
        var fourth = await Generate([.. made.Where(m => m.Document.Metadata.Key != "gen.inventory.get_stock.error-handling"), mine.Value!]);
        Assert.Equal("gen.inventory.get_stock.error-handling", Assert.Single(fourth.Drafts).Key);
    }

    [Fact]
    public void The_portable_lint_keyword_set_matches_the_gemini_translator()
    {
        // Evaluation may not depend on Providers, so the set exists twice; this keeps them equal.
        var translator = typeof(Providers.SchemaTranslator).GetField("GeminiKeywords", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .GetValue(null) as HashSet<string>;
        Assert.True(translator!.SetEquals(ToolLint.PortableKeywords));
    }

    [Theory]
    [InlineData("writes-allowed")]
    [InlineData("modern")]
    [InlineData("prod-like")]
    public async Task Scenario_probes_are_sent_checked_and_follow_the_tool_policy(string environment)
    {
        var scenario = Inline("""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: e2e.probes, title: Probes, category: protocol, type: negative }
            spec:
              server: inventory
              protocol:
                probes:
                  - id: wrong-type-argument
                    request: { method: tools/call, params: { name: get_stock, arguments: { sku: 42, warehouse: IST } } }
                    expect:
                      anyOf:
                        - error: { code: -32602 }
                        - result: { isError: true }
                  - id: wrong-expectation
                    severity: advisory
                    request: { method: tools/list }
                    expect: { error: { code: -32601 } }
                  - id: mutating-call
                    request: { method: tools/call, params: { name: adjust_stock, arguments: { sku: X, warehouse: IST, delta: 0 } } }
                    expect: { result: { isError: true } }
            """);
        var report = await Run(scenario, environment);
        var item = report.Scenarios.Single().Items.Single();
        var results = item.Assertions.Where(a => a.Type == "protocol-probe").ToDictionary(a => a.AssertionId);
        Assert.Equal(AssertionOutcome.Passed, results["wrong-type-argument"].Outcome);
        Assert.Equal(AssertionOutcome.Failed, results["wrong-expectation"].Outcome);
        Assert.Contains("expected an error", results["wrong-expectation"].Message, StringComparison.Ordinal);
        if (environment != "writes-allowed")
        {
            Assert.Equal(AssertionOutcome.Skipped, results["mutating-call"].Outcome);                  // never sent
            Assert.Contains("not annotated read-only", results["mutating-call"].Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(AssertionOutcome.Failed, results["mutating-call"].Outcome);                    // sent; the server accepted it
        }
    }

    // ------------------------------------------------------------------ M2.7: second reference implementation

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_typescript_sdk_fixture_passes_every_applicable_rule_and_the_same_scenarios(bool http)
    {
        Assert.SkipWhen(Fixtures.NodeUnavailableReason is not null, Fixtures.NodeUnavailableReason ?? "");
        await using var server = http ? await Fixtures.StartNodeHttpAsync() : null;
        var endpoint = server is null
            ? new ServerEndpoint { Transport = "stdio", Command = "node", Args = [Fixtures.NodeServer, "--stdio"] }
            : new ServerEndpoint { Transport = "streamable-http", Url = server.Url };
        var environment = new Scenarios.Model.ServerEnvironmentConfig { Transport = endpoint.Transport, Command = "node" };
        var rules = Inline($"""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: {"{"} key: e2e.node, title: Node, category: protocol, type: negative {"}"}
            spec:
              server: inventory
              protocol: {"{"} rules: [{string.Join(", ", ConformanceRules.All.Select(r => r.Id))}] {"}"}
            """).Document;
        var trace = await new ScenarioRunner().RunAsync(new ItemPlan { Scenario = rules, Endpoint = endpoint, Environment = environment }, Ct);
        Assert.Equal("modern", trace.Server!.Era);                                         // 2026-07-28 on both transports
        foreach (var (id, r) in ConformanceRules.Evaluate(trace).Where(r => r.Key.StartsWith("PROTO", StringComparison.Ordinal)))
            Assert.True(r.Outcome is AssertionOutcome.Passed or AssertionOutcome.Skipped, $"{id}: {r.Outcome} — {r.Message}");

        // The same functional sample, written against the .NET fixture, passes unchanged.
        var functional = Sample("stock-functional.yaml");
        var item = new ItemEvaluator().Evaluate(functional.Document,
            await new ScenarioRunner().RunAsync(new ItemPlan { Scenario = functional.Document, Endpoint = endpoint, Environment = environment }, Ct));
        Assert.True(item.Outcome == ItemOutcome.Passed, Describe(item));
    }

    [Fact]
    public async Task Reports_round_trip_through_json_for_every_outcome()
    {
        // regress (M2.3) reads earlier report.json files; nullable fields are omitted when written.
        foreach (var (scenario, models) in new (LoadedScenario, string[]?)[]
        {
            (Sample("stock-functional.yaml"), null),                                    // passed
            (Sample("lookup-stock-by-sku.yaml"), ["llm"]),                              // errored: provider unreachable
        })
        {
            var report = await Run(scenario, models: models, trials: 1);
            var json = System.Text.Json.JsonSerializer.Serialize(report, ReportJson.Options);
            var back = System.Text.Json.JsonSerializer.Deserialize<RunReport>(json, ReportJson.Options)!;
            Assert.Equal(report.Verdict, back.Verdict);
            Assert.Equal(report.Scenarios[0].Summary.Verdict, back.Scenarios[0].Summary.Verdict);
        }
    }

    [Fact]
    public async Task Replay_mode_reproduces_recorded_tool_results_without_the_server_data()
    {
        // 1. A live reference run, saved as a report.
        var live = await Run(Sample("lookup-stock-by-sku.yaml"), trials: 1);
        var dir = Directory.CreateTempSubdirectory("sentinel-replay-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "reference.json"), System.Text.Json.JsonSerializer.Serialize(live, ReportJson.Options), Ct);
            var original = await File.ReadAllTextAsync(Path.Combine(Fixtures.RepoRoot, "samples", "scenarios", "inventory", "lookup-stock-by-sku.yaml"), Ct);
            var replayed = original.Replace("  agent:", "  toolExecution: { mode: replay, replayFrom: reference.json }\n  agent:", StringComparison.Ordinal);
            await File.WriteAllTextAsync(Path.Combine(dir, "replayed.yaml"), replayed, Ct);
            var scenario = DocumentLoader.LoadScenarioFile(Path.Combine(dir, "replayed.yaml"));
            Assert.True(scenario.Succeeded, string.Join("\n", scenario.Issues));

            // 2. The same scenario in replay mode gets the recorded result for the identical call.
            var item = Assert.Single(Assert.Single((await Run(scenario.Value!, trials: 1)).Scenarios).Items);
            Assert.True(item.Outcome == ItemOutcome.Passed, Describe(item));
            Assert.All(item.Trace.ToolCalls, c => Assert.Equal(GatewayDecision.Replayed, c.Decision));
            Assert.Equal(18, item.Trace.ToolCalls[0].Outcome.StructuredContent!["quantity"]!.GetValue<int>());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static async Task<IReadOnlyDictionary<string, RuleResult>> RawServerRules(string fault, string extraArgs, bool http = false) =>
        ConformanceRules.Evaluate(await RawServerTrace(fault, extraArgs, functional: false, http));

    private static async Task<ExecutionTrace> RawServerTrace(string fault, string extraArgs, bool functional, bool http = false)
    {
        var args = new List<string> { Fixtures.Dll(Fixtures.Raw), "--fault", fault };
        args.AddRange(extraArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        HttpFixture? server = null;
        if (http) server = await Fixtures.StartHttpAsync(Fixtures.Raw, [.. args.Skip(1)]);
        var yaml = functional
            ? """
              apiVersion: sentinel/v1
              kind: Scenario
              metadata: { key: e2e.raw, title: Raw, category: functional, type: functional }
              spec:
                server: raw
                steps:
                  - { id: add, call: add, arguments: { a: 1, b: 2 } }
              """
            : """
              apiVersion: sentinel/v1
              kind: Scenario
              metadata: { key: e2e.raw, title: Raw, category: protocol, type: negative }
              spec:
                server: raw
                protocol:
                  rules: [ALL]
              """.Replace("ALL", string.Join(", ", ConformanceRules.All.Select(r => r.Id)), StringComparison.Ordinal);
        var scenario = Inline(yaml).Document;
        var plan = new ItemPlan
        {
            Scenario = scenario,
            Endpoint = server is null
                ? new ServerEndpoint { Transport = "stdio", Command = "dotnet", Args = args }
                : new ServerEndpoint { Transport = "streamable-http", Url = server.Url },
            Environment = new Scenarios.Model.ServerEnvironmentConfig { Transport = server is null ? "stdio" : "streamable-http", Command = "dotnet" },
            SessionOptions = new SessionOptions { RequestTimeout = TimeSpan.FromSeconds(3), ConnectTimeout = TimeSpan.FromSeconds(10) },
        };
        try
        {
            return await new ScenarioRunner().RunAsync(plan, Ct);
        }
        finally
        {
            if (server is not null) await server.DisposeAsync();
        }
    }

    private static string Describe(ItemEvaluation item) =>
        $"{item.Outcome}: {item.OutcomeReason}\n" + string.Join("\n", item.Assertions.Select(a => $"  {a.AssertionId} {a.Outcome}: {a.Message}"))
        + (item.Trace.HarnessError is { } h ? $"\n  harness: {h}" : "") + (item.Trace.ConnectionError is { } c ? $"\n  connection: {c}" : "");
}
