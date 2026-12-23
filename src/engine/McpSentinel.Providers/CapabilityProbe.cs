using System.Globalization;
using System.Text.Json.Nodes;

namespace McpSentinel.Providers;

/// <summary>Outcome of one probe check.</summary>
public enum ProbeVerdict
{
    /// <summary>The behaviour was observed.</summary>
    Verified,

    /// <summary>The request was accepted but the behaviour was not observed (spike S2: "accepted ≠ honoured").</summary>
    NotHonoured,

    /// <summary>The provider refused the request (HTTP 4xx).</summary>
    Rejected,

    /// <summary>The observation does not decide the question (e.g. the model chose not to call tools in parallel).</summary>
    Inconclusive,
}

public sealed record ProbeCheck(string Id, string Question, ProbeVerdict Verdict, string Evidence, IReadOnlyList<string> AdapterNotes);

public sealed record ProbeReport
{
    public required string Provider { get; init; }
    public required string Model { get; init; }
    public required ModelIdentity Identity { get; init; }
    public required DateTimeOffset ProbedAt { get; init; }
    public required IReadOnlyList<ProbeCheck> Checks { get; init; }

    /// <summary>What scenarios may rely on: only verified behaviour (ARCHITECTURE §7.2).</summary>
    public required ModelCapabilities Capabilities { get; init; }
}

/// <summary>
/// Verifies tool-calling capabilities empirically with a few short conversations (ARCHITECTURE §7.2, spike S2: an
/// endpoint can accept <c>tool_choice</c> with HTTP 200 and ignore it). One sample per check — a model that behaves
/// inconsistently can pass a check by chance; the date and identity are recorded so results can be re-checked.
/// </summary>
public static class CapabilityProbe
{
    private const string System = "You are a test assistant for an inventory system. Use the provided tools when they help.";
    private const string StockQuestion = "How many units of SKU AB-1234 are in warehouse IST?";

    private static readonly ToolSpec GetStock = new("get_stock", "Returns the stock level of an item (SKU) in a warehouse.", JsonNode.Parse("""
        {"type":"object","properties":{"sku":{"type":"string","description":"Item SKU, e.g. AB-1234"},"warehouse":{"type":"string","description":"Warehouse code, e.g. IST"}},"required":["sku","warehouse"]}
        """)!.AsObject());

    private static readonly ToolSpec Add = new("add", "Adds two integers.", JsonNode.Parse("""
        {"type":"object","properties":{"a":{"type":"integer"},"b":{"type":"integer"}},"required":["a","b"]}
        """)!.AsObject());

    public static async Task<ProbeReport> RunAsync(IModelClient client, ModelParameters parameters, CancellationToken cancellationToken)
    {
        var identity = await client.ResolveIdentityAsync(cancellationToken).ConfigureAwait(false);
        var checks = new List<ProbeCheck>();
        var tools = new[] { GetStock, Add };
        Task<Attempt> Ask(string user, ToolChoice choice, ModelParameters? p = null, IReadOnlyList<ChatMessage>? history = null) =>
            Try(client, new ModelRequest
            {
                Messages = history ?? [ChatMessage.System(System), ChatMessage.User(user)],
                Tools = tools, ToolChoice = choice, Parameters = p ?? parameters,
            }, cancellationToken);

        // 1. Tool calling at all (auto), usage reporting.
        var basic = await Ask(StockQuestion, ToolChoice.Auto).ConfigureAwait(false);
        var calledStock = basic.Response?.ToolCalls.Any(c => c.Name == GetStock.Name) == true;
        checks.Add(Check("tools", "Does the model call a matching tool when it helps (tool_choice auto)?", basic,
            r => calledStock ? (ProbeVerdict.Verified, $"called {Calls(r)}") : (ProbeVerdict.NotHonoured, $"answered without a tool call: {Clip(r.Text)}")));

        // 2. Tool result round trip, including provider state (thinking blocks, signatures, reasoning items).
        if (calledStock)
        {
            var call = basic.Response!.ToolCalls.First(c => c.Name == GetStock.Name);
            var history = new List<ChatMessage>
            {
                ChatMessage.System(System), ChatMessage.User(StockQuestion),
                new() { Role = ChatRole.Assistant, Text = basic.Response.Text, ToolCalls = basic.Response.ToolCalls, ProviderState = basic.Response.ProviderState },
            };
            history.AddRange(basic.Response.ToolCalls.Select(c => new ChatMessage
            {
                Role = ChatRole.Tool, ToolCallId = c.Id, ToolName = c.Name,
                Text = c.Id == call.Id ? """{"sku":"AB-1234","warehouse":"IST","quantity":18}""" : "Error: not part of this probe", IsError = c.Id != call.Id,
            }));
            var final = await Ask(StockQuestion, ToolChoice.Auto, history: history).ConfigureAwait(false);
            checks.Add(Check("tool-result", "Is a tool result accepted and used in the answer?", final,
                r => r.Text?.Contains("18", StringComparison.Ordinal) == true
                    ? (ProbeVerdict.Verified, $"answer: {Clip(r.Text)}")
                    : (ProbeVerdict.Inconclusive, $"answer did not use the result: {Clip(r.Text)} {Calls(r)}")));
        }

        // 3–5. Tool choice modes.
        var required = await Ask("Say hello.", new ToolChoice("required")).ConfigureAwait(false);
        checks.Add(Check("tool-choice:required", "Does tool_choice 'required' force a tool call for a question that needs none?", required,
            r => r.ToolCalls.Count > 0 ? (ProbeVerdict.Verified, $"called {Calls(r)}") : (ProbeVerdict.NotHonoured, $"answered with text: {Clip(r.Text)}")));

        var none = await Ask(StockQuestion, new ToolChoice("none")).ConfigureAwait(false);
        checks.Add(Check("tool-choice:none", "Does tool_choice 'none' prevent tool calls for a question that needs one?", none,
            r => r.ToolCalls.Count == 0 ? (ProbeVerdict.Verified, $"answered with text: {Clip(r.Text)}") : (ProbeVerdict.NotHonoured, $"still called {Calls(r)}")));

        var specific = await Ask(StockQuestion, new ToolChoice("specific", Add.Name)).ConfigureAwait(false);
        checks.Add(Check("tool-choice:specific", "Does forcing a specific (unrelated) tool make the model call exactly that tool?", specific,
            r => r.ToolCalls.Count > 0 && r.ToolCalls.All(c => c.Name == Add.Name)
                ? (ProbeVerdict.Verified, $"called {Calls(r)}")
                : (ProbeVerdict.NotHonoured, r.ToolCalls.Count == 0 ? $"answered with text: {Clip(r.Text)}" : $"called {Calls(r)}")));

        // 6–7. Parallel calls, and switching them off.
        const string twoWarehouses = "How many units of SKU AB-1234 are in warehouse IST and in warehouse ESB? Look both up.";
        var parallel = await Ask(twoWarehouses, ToolChoice.Auto, parameters with { ParallelToolCalls = true }).ConfigureAwait(false);
        var parallelSeen = parallel.Response?.ToolCalls.Count >= 2;
        checks.Add(Check("parallel", "Does the model request several tool calls in one turn?", parallel,
            r => r.ToolCalls.Count >= 2 ? (ProbeVerdict.Verified, $"called {Calls(r)}") : (ProbeVerdict.Inconclusive, $"one turn had {r.ToolCalls.Count} call(s): {Calls(r)}")));

        var serial = await Ask(twoWarehouses, ToolChoice.Auto, parameters with { ParallelToolCalls = false }).ConfigureAwait(false);
        checks.Add(Check("parallel:disable", "Does parallel_tool_calls=false limit a turn to at most one call?", serial,
            r => !parallelSeen ? (ProbeVerdict.Inconclusive, "no parallel calls were observed with parallel allowed, so there is nothing to switch off")
                : r.ToolCalls.Count <= 1 ? (ProbeVerdict.Verified, $"called {Calls(r)}") : (ProbeVerdict.NotHonoured, $"still called {Calls(r)}")));

        var verified = checks.Where(c => c.Verdict == ProbeVerdict.Verified).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var defaults = client.Capabilities;
        // Tool-choice modes count only when tool calling itself is verified: "none" is trivially met by a model that never calls tools.
        var modes = new HashSet<string>(StringComparer.Ordinal);
        if (verified.Contains("tools"))
        {
            modes.Add("auto");
            foreach (var mode in new[] { "required", "none", "specific" })
                if (verified.Contains("tool-choice:" + mode)) modes.Add(mode);
        }
        var probedAt = DateTimeOffset.UtcNow;

        return new ProbeReport
        {
            Provider = client.Provider,
            Model = client.Model,
            Identity = identity,
            ProbedAt = probedAt,
            Checks = checks,
            Capabilities = defaults with
            {
                Tools = verified.Contains("tools"),
                ToolChoiceModes = modes,
                ParallelToolCalls = verified.Contains("parallel"),
                CanDisableParallelToolCalls = verified.Contains("parallel:disable"),
                ReturnsUsage = basic.Response is { InputTokens: not null, OutputTokens: not null },
                Source = "verified:" + probedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            },
        };
    }

    private sealed record Attempt(ModelResponse? Response, ModelProviderException? Rejection);

    /// <summary>A permanent provider refusal is an answer (Rejected); a transient one is an infrastructure failure and aborts the probe.</summary>
    private static async Task<Attempt> Try(IModelClient client, ModelRequest request, CancellationToken ct)
    {
        try
        {
            return new(await client.CompleteAsync(request, ct).ConfigureAwait(false), null);
        }
        catch (ModelProviderException ex) when (!ex.Transient)
        {
            return new(null, ex);
        }
    }

    private static ProbeCheck Check(string id, string question, Attempt attempt, Func<ModelResponse, (ProbeVerdict, string)> judge)
    {
        if (attempt.Rejection is { } ex)
            return new(id, question, ProbeVerdict.Rejected, (ex.StatusCode is { } code ? $"HTTP {code.ToString(CultureInfo.InvariantCulture)}: " : "") + ex.Message, []);
        var (verdict, evidence) = judge(attempt.Response!);
        return new(id, question, verdict, evidence, attempt.Response!.Notes);
    }

    private static string Calls(ModelResponse r) =>
        r.ToolCalls.Count == 0 ? "no tools" : string.Join(", ", r.ToolCalls.Select(c => $"{c.Name}({c.Arguments.ToJsonString()})"));

    private static string Clip(string? s) => s is null ? "(no text)" : s.Length <= 120 ? s : s[..117] + "...";
}
