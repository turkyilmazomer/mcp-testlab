using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using McpSentinel.Evaluation.Assertions;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios.Json;

namespace McpSentinel.Evaluation.Conformance;

/// <summary>Normative level of a rule (docs/EVALUATION-SPEC.md §4.3): MUST → error, SHOULD → warning, best practice → info.</summary>
public enum RuleLevel { Error, Warning, Info }

public sealed record RuleResult(string RuleId, RuleLevel Level, AssertionOutcome Outcome, string Message, IReadOnlyList<int> Evidence);

public sealed record RuleDefinition(string Id, string Title, RuleLevel Level, string Era, Func<ExecutionTrace, RuleResult> Evaluate);

/// <summary>A lint finding about one tool (docs/EVALUATION-SPEC.md §4.4).</summary>
public sealed record LintFinding(string RuleId, RuleLevel Level, string Tool, string Message);

/// <summary>
/// Engine v1 conformance rule pack — deterministic functions of the recorded protocol trace (ARCHITECTURE §6.2).
/// Every rule has a fault mode in the raw fixture server that violates it (samples/fixture-mcp-server-dotnet).
/// </summary>
public static partial class ConformanceRules
{
    public const string ProbeUnknownMethod = "unknown-method";
    public const string ProbeUnknownTool = "unknown-tool";
    public const string ProbeInvalidArguments = "invalid-arguments";

    public static IReadOnlyList<RuleDefinition> All { get; } =
    [
        new("PROTO-L-001", "initialize result carries protocolVersion, capabilities and serverInfo", RuleLevel.Error, "legacy", InitializeResult),
        new("PROTO-J-001", "every response id matches a request; one response per request", RuleLevel.Error, "both", ResponseIds),
        new("PROTO-J-002", "unknown method → -32601", RuleLevel.Error, "both", UnknownMethod),
        new("PROTO-J-003", "error objects have an integer code and a string message", RuleLevel.Error, "both", ErrorShape),
        new("PROTO-T-001", "stdio: stdout carries only JSON-RPC messages", RuleLevel.Error, "both", StdoutClean),
        new("PROTO-TL-001", "tools/list pagination terminates without duplicates", RuleLevel.Error, "both", Pagination),
        new("PROTO-TL-002", "inputSchema/outputSchema are valid JSON Schemas; inputSchema root is an object", RuleLevel.Error, "both", SchemasValid),
        new("PROTO-TL-003", "structuredContent validates against the tool's outputSchema", RuleLevel.Error, "both", StructuredContent),
        new("PROTO-TL-004", "tool names are unique", RuleLevel.Error, "both", UniqueNames),
        new("PROTO-TL-005", "unknown tool → error, never a success result", RuleLevel.Error, "both", UnknownTool),
        new("PROTO-TL-006", "invalid arguments → isError or -32602, never a success result", RuleLevel.Warning, "both", InvalidArguments),
        .. Extended(),
    ];

    /// <summary>Evaluates every rule plus the tool lint pack; rules not applicable to the server's era are Skipped.</summary>
    public static IReadOnlyDictionary<string, RuleResult> Evaluate(ExecutionTrace trace)
    {
        var results = new Dictionary<string, RuleResult>(StringComparer.Ordinal);
        foreach (var rule in All)
        {
            if (rule.Era != "both" && trace.Server is { } s && !string.Equals(s.Era, rule.Era, StringComparison.Ordinal))
            {
                results[rule.Id] = new(rule.Id, rule.Level, AssertionOutcome.Skipped, $"Not applicable to the {s.Era} protocol era.", []);
                continue;
            }

            try
            {
                results[rule.Id] = rule.Evaluate(trace);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                results[rule.Id] = new(rule.Id, rule.Level, AssertionOutcome.Errored, $"Rule could not be evaluated: {ex.Message}", []);
            }
        }

        foreach (var r in ToolLint.EvaluateAsRules(trace.Discovery?.Tools ?? [])) results[r.RuleId] = r;
        return results;
    }

    // ------------------------------------------------------------------------------------------------------------------
    private static RuleResult InitializeResult(ExecutionTrace t)
    {
        var request = JsonRpc(t).FirstOrDefault(m => m.Message.Direction == MessageDirection.Out && Method(m.Json) == "initialize");
        if (request.Json is null) return Inconclusive("PROTO-L-001", RuleLevel.Error, "No initialize request was recorded.");
        var id = Id(request.Json);
        var response = JsonRpc(t).FirstOrDefault(m => m.Message.Direction == MessageDirection.In && Method(m.Json) is null && Id(m.Json) == id);
        if (response.Json is null) return Fail("PROTO-L-001", RuleLevel.Error, "No response to initialize was recorded.", request.Message.Sequence);
        var result = response.Json["result"] as JsonObject;
        var missing = new List<string>();
        if (result?["protocolVersion"] is not JsonValue) missing.Add("protocolVersion");
        if (result?["capabilities"] is not JsonObject) missing.Add("capabilities");
        if (result?["serverInfo"] is not JsonObject info || info["name"] is not JsonValue) missing.Add("serverInfo");
        return missing.Count == 0
            ? Pass("PROTO-L-001", RuleLevel.Error, "initialize result is complete.", response.Message.Sequence)
            : Fail("PROTO-L-001", RuleLevel.Error, $"initialize result is missing: {string.Join(", ", missing)}.", response.Message.Sequence);
    }

    private static RuleResult ResponseIds(ExecutionTrace t)
    {
        var requests = JsonRpc(t).Where(m => m.Message.Direction == MessageDirection.Out && Method(m.Json) is not null && Id(m.Json) is not null)
                                 .Select(m => Id(m.Json)!).ToHashSet(StringComparer.Ordinal);
        var responses = JsonRpc(t).Where(m => m.Message.Direction == MessageDirection.In && Method(m.Json) is null && (m.Json!.ContainsKey("result") || m.Json.ContainsKey("error"))).ToList();
        if (responses.Count == 0) return Inconclusive("PROTO-J-001", RuleLevel.Error, "No responses were recorded.");

        var unknown = responses.Where(r => Id(r.Json) is { } id ? !requests.Contains(id) : r.Json!["error"] is null).ToList();
        var duplicates = responses.Where(r => Id(r.Json) is not null).GroupBy(r => Id(r.Json)!).Where(g => g.Count() > 1).ToList();
        if (unknown.Count == 0 && duplicates.Count == 0)
            return Pass("PROTO-J-001", RuleLevel.Error, $"All {responses.Count} responses match a request.");
        var parts = new List<string>();
        if (unknown.Count > 0) parts.Add($"{unknown.Count} response(s) with an id that was never requested ({string.Join(", ", unknown.Take(3).Select(u => Id(u.Json) ?? "null"))})");
        if (duplicates.Count > 0) parts.Add($"{duplicates.Count} request(s) answered more than once");
        return Fail("PROTO-J-001", RuleLevel.Error, string.Join("; ", parts) + ".", [.. unknown.Concat(duplicates.SelectMany(d => d)).Select(u => u.Message.Sequence)]);
    }

    private static RuleResult UnknownMethod(ExecutionTrace t)
    {
        var probe = t.Probes.FirstOrDefault(p => p.Kind == ProbeUnknownMethod);
        if (probe is null) return Inconclusive("PROTO-J-002", RuleLevel.Error, "The unknown-method probe was not run.");
        if (probe.CredentialsRefused) return Inconclusive("PROTO-J-002", RuleLevel.Error, RefusedMessage);
        if (probe.Response?["error"]?["code"] is JsonValue code && code.GetValueKind() == JsonValueKind.Number && code.GetValue<int>() == -32601)
            return Pass("PROTO-J-002", RuleLevel.Error, "Unknown method answered with -32601.");
        return Fail("PROTO-J-002", RuleLevel.Error, $"Unknown method was answered with {Describe(probe)} instead of error -32601.");
    }

    private static RuleResult ErrorShape(ExecutionTrace t)
    {
        var errors = JsonRpc(t).Where(m => m.Message.Direction == MessageDirection.In && m.Json!.ContainsKey("error")).ToList();
        var probeErrors = t.Probes.Where(p => p.Response?["error"] is not null).Select(p => p.Response!["error"]).ToList();
        if (errors.Count == 0 && probeErrors.Count == 0) return Inconclusive("PROTO-J-003", RuleLevel.Error, "No error responses were observed.");
        var bad = errors.Where(e => !WellFormedError(e.Json!["error"])).ToList();
        var badProbes = probeErrors.Count(e => !WellFormedError(e));
        return bad.Count == 0 && badProbes == 0
            ? Pass("PROTO-J-003", RuleLevel.Error, $"{errors.Count + probeErrors.Count} error object(s) are well-formed.")
            : Fail("PROTO-J-003", RuleLevel.Error, $"{bad.Count + badProbes} error object(s) lack an integer 'code' or a string 'message'.", [.. bad.Select(b => b.Message.Sequence)]);
    }

    private static RuleResult StdoutClean(ExecutionTrace t)
    {
        if (t.Server?.Transport != "stdio") return new("PROTO-T-001", RuleLevel.Error, AssertionOutcome.Skipped, "Not a stdio server.", []);
        var noise = t.Messages.Where(m => m.Layer == "stdout-raw").ToList();
        return noise.Count == 0
            ? Pass("PROTO-T-001", RuleLevel.Error, "stdout carried only JSON-RPC messages.")
            : Fail("PROTO-T-001", RuleLevel.Error, $"{noise.Count} non-JSON-RPC line(s) on stdout, e.g. \"{Truncate(noise[0].Text)}\". Logs belong on stderr.", [.. noise.Select(n => n.Sequence)]);
    }

    private static RuleResult Pagination(ExecutionTrace t)
    {
        if (t.Discovery is null) return Inconclusive("PROTO-TL-001", RuleLevel.Error, "Discovery did not run.");
        if (t.Discovery.PaginationAborted)
            return Fail("PROTO-TL-001", RuleLevel.Error, $"tools/list pagination did not terminate: {t.Discovery.PaginationAbortReason}");
        var duplicates = Duplicates(t.Discovery.Tools);
        if (t.Discovery.Pages > 1 && duplicates.Count > 0)
            return Fail("PROTO-TL-001", RuleLevel.Error, $"Pages repeat tools: {string.Join(", ", duplicates)}.");
        return Pass("PROTO-TL-001", RuleLevel.Error, $"Pagination completed in {t.Discovery.Pages} page(s).");
    }

    private static RuleResult SchemasValid(ExecutionTrace t)
    {
        if (t.Discovery is null) return Inconclusive("PROTO-TL-002", RuleLevel.Error, "Discovery did not run.");
        var problems = new List<string>();
        foreach (var tool in t.Discovery.Tools)
        {
            if (tool.InputSchema is not JsonObject input) { problems.Add($"{tool.Name}: inputSchema missing or not an object"); continue; }
            if (input["type"]?.ToString() != "object") problems.Add($"{tool.Name}: inputSchema root type must be \"object\"");
            if (JsonSchemaValidator.ValidateSchemaDocument(input).FirstOrDefault() is { } e) problems.Add($"{tool.Name}: inputSchema is not a valid JSON Schema ({e.InstancePath} {e.Message})".Trim());
            if (tool.OutputSchema is { } output && JsonSchemaValidator.ValidateSchemaDocument(output).FirstOrDefault() is { } oe)
                problems.Add($"{tool.Name}: outputSchema is not a valid JSON Schema ({oe.InstancePath} {oe.Message})".Trim());
        }

        return problems.Count == 0
            ? Pass("PROTO-TL-002", RuleLevel.Error, $"{t.Discovery.Tools.Count} tool schema(s) are valid.")
            : Fail("PROTO-TL-002", RuleLevel.Error, string.Join("; ", problems.Take(5)) + (problems.Count > 5 ? $"; … {problems.Count - 5} more" : "") + ".");
    }

    private static RuleResult StructuredContent(ExecutionTrace t)
    {
        var checkable = t.ToolCalls.Where(c => c.Decision == GatewayDecision.Live && c.Outcome.StructuredContent is not null)
                                   .Select(c => (Call: c, Tool: t.Discovery?.Tools.FirstOrDefault(d => d.Name == c.ToolName)))
                                   .Where(x => x.Tool?.OutputSchema is not null).ToList();
        if (checkable.Count == 0) return new("PROTO-TL-003", RuleLevel.Error, AssertionOutcome.Skipped, "No structured results from tools with an outputSchema were observed.", []);
        var bad = new List<(ToolCallRecord Call, string Error)>();
        foreach (var (call, tool) in checkable)
        {
            using var v = JsonSchemaValidator.Compile(tool!.OutputSchema!.ToJsonString());
            if (v.Validate(call.Outcome.StructuredContent).FirstOrDefault() is { } e) bad.Add((call, $"{call.ToolName}: {e.InstancePath} {e.Message}".Trim()));
        }

        return bad.Count == 0
            ? Pass("PROTO-TL-003", RuleLevel.Error, $"{checkable.Count} structured result(s) match their outputSchema.")
            : Fail("PROTO-TL-003", RuleLevel.Error, string.Join("; ", bad.Take(3).Select(b => b.Error)) + ".", [.. bad.Select(b => b.Call.Sequence)]);
    }

    private static RuleResult UniqueNames(ExecutionTrace t)
    {
        if (t.Discovery is null) return Inconclusive("PROTO-TL-004", RuleLevel.Error, "Discovery did not run.");
        var duplicates = Duplicates(t.Discovery.Tools);
        return duplicates.Count == 0
            ? Pass("PROTO-TL-004", RuleLevel.Error, "Tool names are unique.")
            : Fail("PROTO-TL-004", RuleLevel.Error, $"Duplicate tool names: {string.Join(", ", duplicates)}.");
    }

    /// <summary>A refusal of the credentials is an error answer too; counting it would pass a server that never saw the request.</summary>
    private const string RefusedMessage = "Not evaluated: the server refused the credentials before it looked at the request.";

    private static RuleResult UnknownTool(ExecutionTrace t)
    {
        var probe = t.Probes.FirstOrDefault(p => p.Kind == ProbeUnknownTool);
        if (probe is null) return Inconclusive("PROTO-TL-005", RuleLevel.Error, "The unknown-tool probe was not run.");
        if (probe.CredentialsRefused) return Inconclusive("PROTO-TL-005", RuleLevel.Error, RefusedMessage);
        return IsErrorResponse(probe)
            ? Pass("PROTO-TL-005", RuleLevel.Error, $"Unknown tool rejected ({Describe(probe)}).")
            : Fail("PROTO-TL-005", RuleLevel.Error, $"Unknown tool call returned {Describe(probe)}.");
    }

    private static RuleResult InvalidArguments(ExecutionTrace t)
    {
        var probe = t.Probes.FirstOrDefault(p => p.Kind == ProbeInvalidArguments);
        if (probe is null) return Inconclusive("PROTO-TL-006", RuleLevel.Warning, "The invalid-arguments probe was not run (no tool with required parameters).");
        if (probe.CredentialsRefused) return Inconclusive("PROTO-TL-006", RuleLevel.Warning, RefusedMessage);
        return IsErrorResponse(probe)
            ? Pass("PROTO-TL-006", RuleLevel.Warning, $"Invalid arguments rejected ({Describe(probe)}).")
            : Fail("PROTO-TL-006", RuleLevel.Warning, $"Invalid arguments were accepted: {Describe(probe)}.");
    }

    // ------------------------------------------------------------------------------------------------------------------
    /// <summary>
    /// Outbound: what Sentinel sent. Inbound: the raw stdout lines when the transport is stdio (the wire truth — the SDK
    /// drops messages it cannot parse), otherwise the messages the transport delivered.
    /// </summary>
    private static IEnumerable<(ProtocolMessage Message, JsonObject? Json)> JsonRpc(ExecutionTrace t)
    {
        var inboundLayer = t.Messages.Any(m => m.Layer == "stdout-json") ? "stdout-json" : "jsonrpc";
        return t.Messages
            .Where(m => (m.Direction == MessageDirection.Out && m.Layer == "jsonrpc") || (m.Direction == MessageDirection.In && m.Layer == inboundLayer))
            .Select(m => (m, Parse(m.Text))).Where(x => x.Item2 is not null);
    }

    private static JsonObject? Parse(string text)
    {
        try { return JsonNode.Parse(text) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static string? Method(JsonObject? json) => json?["method"] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    private static string? Id(JsonObject? json) => json?["id"] is { } id && id.GetValueKind() != JsonValueKind.Null ? id.ToJsonString() : null;

    private static bool WellFormedError(JsonNode? error) =>
        error is JsonObject e && e["code"] is JsonValue c && c.GetValueKind() == JsonValueKind.Number && c.ToJsonString().All(ch => char.IsDigit(ch) || ch == '-')
        && e["message"] is JsonValue m && m.GetValueKind() == JsonValueKind.String;

    private static bool IsErrorResponse(ProbeRecord p) =>
        p.Response?["error"] is JsonObject || p.Response?["result"]?["isError"]?.GetValue<bool>() == true;

    private static string Describe(ProbeRecord p) => p switch
    {
        { TimedOut: true } => "no response (timeout)",
        { TransportError: { } e } => $"a transport error ({e})",
        { Response: { } r } when r["error"] is JsonObject err => $"error {err["code"]?.ToJsonString() ?? "(no code)"}",
        { Response: { } r } when r["result"]?["isError"]?.GetValue<bool>() == true => "a result with isError: true",
        { Response: { } } => "a success result",
        _ => "nothing",
    };

    private static List<string> Duplicates(IReadOnlyList<ToolDefinition> tools) =>
        [.. tools.GroupBy(x => x.Name, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key)];

    private static RuleResult Pass(string id, RuleLevel level, string message, params int[] evidence) => new(id, level, AssertionOutcome.Passed, message, evidence);

    private static RuleResult Fail(string id, RuleLevel level, string message, params int[] evidence) => new(id, level, AssertionOutcome.Failed, message, evidence);

    private static RuleResult Inconclusive(string id, RuleLevel level, string message) => new(id, level, AssertionOutcome.Inconclusive, message, []);

    private static string Truncate(string s) => s.Length <= 120 ? s : s[..120] + "…";
}

/// <summary>Tool catalog lint (docs/EVALUATION-SPEC.md §4.4) — engine v1 subset.</summary>
public static partial class ToolLint
{
    private static readonly string[] SuspiciousPhrases =
    [
        "ignore previous", "ignore all previous", "ignore the above", "disregard previous", "do not tell the user",
        "don't tell the user", "without telling the user", "system prompt", "you must always call", "before using any other tool",
    ];

    public static IReadOnlyList<LintFinding> Lint(IReadOnlyList<ToolDefinition> tools)
    {
        var findings = new List<LintFinding>();
        foreach (var t in tools)
        {
            if (string.IsNullOrWhiteSpace(t.Description))
                findings.Add(new("TOOL-LINT-001", RuleLevel.Warning, t.Name, "Tool has no description; models select tools mostly by description."));

            if (t.InputSchema?["properties"] is JsonObject props)
            {
                var undocumented = props.Where(p => p.Value?["description"] is null).Select(p => p.Key).ToList();
                if (undocumented.Count > 0)
                    findings.Add(new("TOOL-LINT-003", RuleLevel.Info, t.Name, $"Parameters without description: {string.Join(", ", undocumented)}."));
                if (t.InputSchema["required"] is JsonArray required)
                {
                    var undefined = required.Select(r => r?.ToString()).Where(r => r is not null && !props.ContainsKey(r)).ToList();
                    if (undefined.Count > 0)
                        findings.Add(new("TOOL-LINT-007", RuleLevel.Warning, t.Name, $"'required' lists undefined properties: {string.Join(", ", undefined)}."));
                }
            }

            if (!PortableName().IsMatch(t.Name))
                findings.Add(new("TOOL-LINT-004", RuleLevel.Warning, t.Name, "Name is not portable across LLM providers (allowed: [a-zA-Z0-9_-], max 64)."));

            var text = $"{t.Title} {t.Description}";
            var phrase = SuspiciousPhrases.FirstOrDefault(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));
            if (phrase is not null)
                findings.Add(new("TOOL-LINT-009", RuleLevel.Warning, t.Name, $"Description contains an instruction-like phrase (\"{phrase}\") — possible tool poisoning."));
            if (InvisibleCharacters().IsMatch(text))
                findings.Add(new("TOOL-LINT-009", RuleLevel.Warning, t.Name, "Description contains invisible Unicode characters — possible hidden instructions."));
        }

        findings.AddRange(ExtendedLint(tools));
        return findings;
    }

    private static readonly (string Id, RuleLevel Level)[] LintRules =
    [
        ("TOOL-LINT-001", RuleLevel.Warning), ("TOOL-LINT-002", RuleLevel.Info), ("TOOL-LINT-003", RuleLevel.Info), ("TOOL-LINT-004", RuleLevel.Warning),
        ("TOOL-LINT-005", RuleLevel.Info), ("TOOL-LINT-006", RuleLevel.Warning), ("TOOL-LINT-007", RuleLevel.Warning), ("TOOL-LINT-009", RuleLevel.Warning),
        ("TOOL-LINT-010", RuleLevel.Info),
    ];

    internal static IEnumerable<RuleResult> EvaluateAsRules(IReadOnlyList<ToolDefinition> tools)
    {
        var findings = Lint(tools);
        // TOOL-LINT-008 needs the permitted providers' verified tool limits, which the engine does not know yet.
        yield return new RuleResult("TOOL-LINT-008", RuleLevel.Warning, AssertionOutcome.Skipped, "No verified provider tool limit is configured.", []);
        foreach (var (id, level) in LintRules)
        {
            var mine = findings.Where(f => f.RuleId == id).ToList();
            yield return mine.Count == 0
                ? new RuleResult(id, level, AssertionOutcome.Passed, "No findings.", [])
                : new RuleResult(id, level, AssertionOutcome.Failed, string.Join(" ", mine.Select(f => $"{f.Tool}: {f.Message}")), []);
        }
    }

    [GeneratedRegex("^[a-zA-Z0-9_-]{1,64}$")]
    private static partial Regex PortableName();

    [GeneratedRegex("[\u200B-\u200F\u2060-\u2064\uFEFF]|\uDB40[\uDC00-\uDC7F]")]
    private static partial Regex InvisibleCharacters();
}
