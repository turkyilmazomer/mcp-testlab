using System.Text.Json.Nodes;

namespace McpSentinel.Providers.Tests;

/// <summary>A model with configurable behaviour, to prove what the probe concludes from what it observes.</summary>
internal sealed class FakeModel : IModelClient
{
    public HashSet<string> Honours { get; init; } = ["auto"];
    public HashSet<string> Rejects { get; init; } = [];
    public bool Parallel { get; init; }
    public bool HonoursParallelOff { get; init; }
    public bool UsesToolResults { get; init; } = true;
    public bool Transient { get; init; }
    public List<ModelRequest> Requests { get; } = [];

    public string Provider => "fake";
    public string Model => "fake-1";
    public ModelCapabilities Capabilities { get; } = new() { ToolNames = ToolNameRules.Anthropic };

    public Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        var mode = request.ToolChoice.Mode;
        if (Transient) throw new ModelProviderException("rate limited", transient: true, 429);
        if (Rejects.Contains(mode)) throw new ModelProviderException($"tool_choice {mode} not supported", transient: false, 400);
        if (request.Messages[^1].Role == ChatRole.Tool)
            return Respond(UsesToolResults ? "There are 18 units." : "I don't know.");

        var user = request.Messages.Last(m => m.Role == ChatRole.User).Text!;
        var honoured = Honours.Contains(mode);
        return mode switch
        {
            "none" when honoured => Respond("I can't look that up."),
            "required" when honoured => Respond(null, Call("get_stock")),
            "specific" when honoured => Respond(null, Call(request.ToolChoice.Tool!)),
            _ when user.StartsWith("Say hello", StringComparison.Ordinal) => Respond("Hello!"),
            _ when user.Contains("ESB", StringComparison.Ordinal) =>
                Parallel && !(HonoursParallelOff && request.Parameters.ParallelToolCalls == false) ? Respond(null, Call("get_stock"), Call("get_stock")) : Respond(null, Call("get_stock")),
            _ => Respond(null, Call("get_stock")),
        };
    }

    public Task<ModelIdentity> ResolveIdentityAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ModelIdentity("fake", "fake-1", "fake-1-2026", "sha256:abc", "test"));

    private static ModelToolCall Call(string name) => new("c" + Guid.NewGuid().ToString("N")[..6], name, new JsonObject { ["sku"] = "AB-1234", ["warehouse"] = "IST" });

    private static Task<ModelResponse> Respond(string? text, params ModelToolCall[] calls) =>
        Task.FromResult(new ModelResponse { Text = text, ToolCalls = calls, InputTokens = 10, OutputTokens = 5, ProviderState = new JsonObject { ["turn"] = "state" } });
}

public sealed class CapabilityProbeTests
{
    private static Task<ProbeReport> Probe(FakeModel model) => CapabilityProbe.RunAsync(model, new ModelParameters { Temperature = 0 }, TestContext.Current.CancellationToken);

    private static Dictionary<string, ProbeVerdict> Verdicts(ProbeReport r) => r.Checks.ToDictionary(c => c.Id, c => c.Verdict);

    [Fact]
    public async Task Only_observed_behaviour_becomes_a_capability()
    {
        var report = await Probe(new FakeModel { Honours = ["auto", "required", "none", "specific"], Parallel = true, HonoursParallelOff = true });
        Assert.All(report.Checks, c => Assert.Equal(ProbeVerdict.Verified, c.Verdict));
        var caps = report.Capabilities;
        Assert.True(caps.Tools);
        Assert.Equal(["auto", "none", "required", "specific"], caps.ToolChoiceModes.Order(StringComparer.Ordinal));
        Assert.True(caps.ParallelToolCalls && caps.CanDisableParallelToolCalls && caps.ReturnsUsage);
        Assert.StartsWith("verified:", caps.Source, StringComparison.Ordinal);
        Assert.Equal(ToolNameRules.Anthropic, caps.ToolNames);                           // static rules carried over
        Assert.Equal("sha256:abc", report.Identity.Digest);
    }

    [Fact]
    public async Task Accepted_but_ignored_parameters_are_not_honoured()
    {
        // Spike S2's Ollama /v1 behaviour: tool_choice and parallel_tool_calls accepted with HTTP 200 and ignored.
        var report = await Probe(new FakeModel { Honours = ["auto"], Parallel = true, HonoursParallelOff = false });
        var v = Verdicts(report);
        Assert.Equal(ProbeVerdict.NotHonoured, v["tool-choice:required"]);
        Assert.Equal(ProbeVerdict.NotHonoured, v["tool-choice:none"]);
        Assert.Equal(ProbeVerdict.NotHonoured, v["tool-choice:specific"]);
        Assert.Equal(ProbeVerdict.NotHonoured, v["parallel:disable"]);
        Assert.Equal(["auto"], report.Capabilities.ToolChoiceModes);
        Assert.False(report.Capabilities.CanDisableParallelToolCalls);
    }

    [Fact]
    public async Task Refused_modes_are_rejected_not_errors_and_missing_evidence_is_inconclusive()
    {
        // e.g. models that reject forced tool use with HTTP 400; a model that never calls tools in parallel.
        var report = await Probe(new FakeModel { Honours = ["auto", "none"], Rejects = ["required", "specific"], Parallel = false });
        var v = Verdicts(report);
        Assert.Equal(ProbeVerdict.Rejected, v["tool-choice:required"]);
        Assert.Equal(ProbeVerdict.Rejected, v["tool-choice:specific"]);
        Assert.Contains("400", report.Checks.Single(c => c.Id == "tool-choice:required").Evidence, StringComparison.Ordinal);
        Assert.Equal(ProbeVerdict.Inconclusive, v["parallel"]);
        Assert.Equal(ProbeVerdict.Inconclusive, v["parallel:disable"]);
        Assert.Equal(["auto", "none"], report.Capabilities.ToolChoiceModes.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_tool_result_check_sends_provider_state_and_error_flags_back()
    {
        var model = new FakeModel { Honours = ["auto"] };
        await Probe(model);
        var followUp = model.Requests.Single(r => r.Messages[^1].Role == ChatRole.Tool);
        var assistant = followUp.Messages.Single(m => m.Role == ChatRole.Assistant);
        Assert.Equal("state", assistant.ProviderState!["turn"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_model_that_ignores_tools_has_no_verified_capability()
    {
        var silent = await CapabilityProbe.RunAsync(new SilentModel(), new ModelParameters(), TestContext.Current.CancellationToken);
        Assert.False(silent.Capabilities.Tools);
        Assert.Empty(silent.Capabilities.ToolChoiceModes);
        Assert.DoesNotContain(silent.Checks, c => c.Id == "tool-result");
        Assert.Equal(ProbeVerdict.Verified, silent.Checks.Single(c => c.Id == "tool-choice:none").Verdict);   // observed, yet not a capability
    }

    [Fact]
    public async Task Transient_provider_failures_abort_the_probe() =>
        await Assert.ThrowsAsync<ModelProviderException>(() => Probe(new FakeModel { Transient = true }));

    private sealed class SilentModel : IModelClient
    {
        public string Provider => "fake";
        public string Model => "silent";
        public ModelCapabilities Capabilities { get; } = new();

        public Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new ModelResponse { Text = "I prefer not to use tools." });
    }
}

public sealed class ModelIdentityTests
{
    [Fact]
    public async Task A_scripted_model_is_identified_by_its_script_content()
    {
        var ct = TestContext.Current.CancellationToken;
        var a = await new ScriptedModelClient(JsonNode.Parse("""{"rules":[{"respond":{"text":"a"}}]}""")!.AsObject()).ResolveIdentityAsync(ct);
        var same = await new ScriptedModelClient(JsonNode.Parse("""{"rules":[{"respond":{"text":"a"}}]}""")!.AsObject()).ResolveIdentityAsync(ct);
        var edited = await new ScriptedModelClient(JsonNode.Parse("""{"rules":[{"respond":{"text":"b"}}]}""")!.AsObject()).ResolveIdentityAsync(ct);
        Assert.Equal(a.Fingerprint, same.Fingerprint);
        Assert.NotEqual(a.Fingerprint, edited.Fingerprint);
        Assert.StartsWith("sha256:", a.Digest, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Providers_without_an_identity_api_say_so()
    {
        var id = await ((IModelClient)new OpenAiCompatibleClient(new OpenAiCompatibleOptions { Endpoint = new Uri("http://llm.invalid/v1"), Model = "m" }))
            .ResolveIdentityAsync(TestContext.Current.CancellationToken);
        Assert.Equal("unresolved", id.Source);
        Assert.Equal("m", id.Fingerprint);
    }
}
