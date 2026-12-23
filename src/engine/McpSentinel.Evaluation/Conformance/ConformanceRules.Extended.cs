using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Assertions;
using McpSentinel.Evaluation.Traces;

namespace McpSentinel.Evaluation.Conformance;

// M2.7: the rest of the initial catalogue (EVALUATION-SPEC §4.3). Levels follow the normative text of MCP 2026-07-28
// (modern) and 2025-11-25 (legacy), checked against the spec on 2026-12-17 and calibrated against the official C# SDK
// 2.4.1 / 1.4.2 servers: a rule the reference implementation fails is an error only where the text says MUST.

public static partial class ConformanceRules
{
    public const string ProbeMissingMeta = "missing-meta";
    public const string ProbeUnsupportedVersion = "unsupported-version";
    public const string ProbeMethodHeaderMismatch = "method-header-mismatch";
    public const string ProbeMethodHeaderMissing = "method-header-missing";
    public const string ProbeMalformedJson = "malformed-json";
    public const string ProbeAfterMalformed = "after-malformed";
    public const string ProbeUnknownSession = "unknown-session";
    public const string ProbeSecondList = "second-list";

    public const string ModernVersion = "2026-07-28";
    private static readonly HashSet<string> LegacyVersions = ["2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25"];

    /// <summary>Discovery-latency budget of PROTO-R-003 (EVALUATION-SPEC §4.3: "within configured budget").</summary>
    public static TimeSpan DiscoveryBudget { get; set; } = TimeSpan.FromSeconds(5);

    private static IEnumerable<RuleDefinition> Extended() =>
    [
        new("PROTO-L-002", "the negotiated protocol version is one both sides support", RuleLevel.Error, "legacy", NegotiatedVersion),
        new("PROTO-L-003", "no server requests other than ping before notifications/initialized", RuleLevel.Warning, "legacy", EarlyServerRequests),
        new("PROTO-L-004", "Streamable HTTP: a request with an unknown Mcp-Session-Id gets HTTP 404", RuleLevel.Warning, "legacy", UnknownSession),
        new("PROTO-M-001", "server/discover is implemented", RuleLevel.Error, "modern", ServerDiscover),
        new("PROTO-M-002", "a request without the required _meta fields → -32602 (HTTP 400)", RuleLevel.Error, "modern", MissingMeta),
        new("PROTO-M-003", "an unsupported protocol version → -32022 with data.supported (HTTP 400)", RuleLevel.Error, "modern", UnsupportedVersion),
        new("PROTO-M-004", "every result carries a valid resultType", RuleLevel.Error, "modern", ResultTypes),
        new("PROTO-M-005", "complete tools/list and server/discover results carry ttlMs ≥ 0 and cacheScope", RuleLevel.Error, "modern", CachingHints),
        new("PROTO-M-006", "Streamable HTTP: missing or mismatched Mcp-Method → -32020 (HTTP 400)", RuleLevel.Error, "modern", MethodHeader),
        new("PROTO-T-002", "HTTP responses with a body are application/json or text/event-stream", RuleLevel.Error, "both", HttpContentTypes),
        new("PROTO-TL-007", "tools/list ordering is deterministic across calls", RuleLevel.Warning, "both", ListOrdering),
        new("PROTO-TL-008", "schemas contain no network $ref", RuleLevel.Warning, "both", NetworkRefs),
        new("PROTO-J-004", "malformed JSON gets a JSON-RPC error (-32700 or -32600), not silence", RuleLevel.Warning, "both", MalformedJson),
        new("PROTO-R-001", "the server stays usable after a malformed request", RuleLevel.Warning, "both", UsableAfterMalformed),
        new("PROTO-R-004", "a malformed request never causes HTTP 5xx", RuleLevel.Warning, "both", NoServerErrorOnMalformed),
        new("PROTO-R-002", "a cancelled or timed-out request does not break later requests", RuleLevel.Warning, "both", UsableAfterCancellation),
        new("PROTO-R-003", "discovery completes within the latency budget", RuleLevel.Info, "both", DiscoveryLatency),
    ];

    /// <summary>
    /// Rules that need raw HTTP probes run on Streamable HTTP only: an SDK client cannot send a malformed request over
    /// stdio, and the deprecated HTTP+SSE transport posts to a per-session message URL announced on the event stream.
    /// </summary>
    private static RuleResult? HttpOnly(ExecutionTrace t, string id, RuleLevel level) => t.Server?.Transport switch
    {
        "stdio" => new(id, level, AssertionOutcome.Skipped, "Needs a hand-made HTTP request; not applicable to stdio servers.", []),
        "legacy-sse" => new(id, level, AssertionOutcome.Skipped, "Raw probes target Streamable HTTP; not applied to the deprecated HTTP+SSE transport.", []),
        _ => null,
    };

    private static ProbeRecord? Probe(ExecutionTrace t, string kind) => t.Probes.FirstOrDefault(p => p.Kind == kind);

    private static int? Code(ProbeRecord? p) => p?.Response?["error"]?["code"] is JsonValue v && v.TryGetValue<int>(out var c) ? c : null;

    private static string Status(ProbeRecord p) => p.HttpStatus is { } s ? $"HTTP {s.ToString(CultureInfo.InvariantCulture)}" : "no HTTP status";

    // ---- legacy ------------------------------------------------------------------------------------------------------

    private static RuleResult NegotiatedVersion(ExecutionTrace t)
    {
        var init = JsonRpc(t).FirstOrDefault(m => m.Message.Direction == MessageDirection.In && m.Json?["result"]?["protocolVersion"] is not null);
        if (init.Json is null) return Inconclusive("PROTO-L-002", RuleLevel.Error, "No initialize result was recorded.");
        var version = init.Json["result"]!["protocolVersion"]!.ToString();
        return LegacyVersions.Contains(version)
            ? Pass("PROTO-L-002", RuleLevel.Error, $"Negotiated {version}, which the client supports.", init.Message.Sequence)
            : Fail("PROTO-L-002", RuleLevel.Error, $"The server answered with protocol version '{version}', which the client did not offer (supported: {string.Join(", ", LegacyVersions)}).", init.Message.Sequence);
    }

    private static RuleResult EarlyServerRequests(ExecutionTrace t)
    {
        var messages = JsonRpc(t).ToList();
        var initialized = messages.FindIndex(m => m.Message.Direction == MessageDirection.Out && m.Json?["method"]?.ToString() == "notifications/initialized");
        if (initialized < 0) return Inconclusive("PROTO-L-003", RuleLevel.Warning, "No notifications/initialized was recorded.");
        var early = messages.Take(initialized)
            .Where(m => m.Message.Direction == MessageDirection.In && m.Json?["method"] is not null && m.Json["id"] is not null && m.Json["method"]!.ToString() != "ping")
            .ToList();
        return early.Count == 0
            ? Pass("PROTO-L-003", RuleLevel.Warning, "The server sent no requests before initialization completed.")
            : Fail("PROTO-L-003", RuleLevel.Warning, $"The server sent {early.Count} request(s) before notifications/initialized: {string.Join(", ", early.Select(e => e.Json!["method"]))}.", [.. early.Select(e => e.Message.Sequence)]);
    }

    private static RuleResult UnknownSession(ExecutionTrace t)
    {
        if (HttpOnly(t, "PROTO-L-004", RuleLevel.Warning) is { } skip) return skip;
        if (Probe(t, ProbeUnknownSession) is not { } p)
            return new("PROTO-L-004", RuleLevel.Warning, AssertionOutcome.Skipped, "The server issued no Mcp-Session-Id (sessionless), so there is no session handling to test.", []);
        return p.HttpStatus == 404
            ? Pass("PROTO-L-004", RuleLevel.Warning, "A request with an unknown session id was refused with HTTP 404.")
            : Fail("PROTO-L-004", RuleLevel.Warning, $"A request with an unknown session id got {Status(p)}{(Code(p) is { } c ? $", error {c}" : "")} instead of HTTP 404.");
    }

    // ---- modern ------------------------------------------------------------------------------------------------------

    private static RuleResult ServerDiscover(ExecutionTrace t)
    {
        var messages = JsonRpc(t).ToList();
        var request = messages.FirstOrDefault(m => m.Message.Direction == MessageDirection.Out && m.Json?["method"]?.ToString() == "server/discover");
        if (request.Json is null) return Inconclusive("PROTO-M-001", RuleLevel.Error, "No server/discover request was recorded.");
        var response = messages.FirstOrDefault(m => m.Message.Direction == MessageDirection.In && m.Message.Sequence > request.Message.Sequence && m.Json?["method"] is null);
        if (response.Json?["result"]?["supportedVersions"] is JsonArray { Count: > 0 })
            return Pass("PROTO-M-001", RuleLevel.Error, "server/discover answered with supportedVersions.", response.Message.Sequence);
        return Fail("PROTO-M-001", RuleLevel.Error, response.Json?["error"] is JsonObject e
            ? $"server/discover failed with error {e["code"]?.ToJsonString()}."
            : "server/discover returned no supportedVersions.", response.Json is null ? [] : [response.Message.Sequence]);
    }

    private static RuleResult MissingMeta(ExecutionTrace t) => HttpOnly(t, "PROTO-M-002", RuleLevel.Error) ?? Expect400(t, "PROTO-M-002", ProbeMissingMeta, -32602, "A request without _meta");

    private static RuleResult UnsupportedVersion(ExecutionTrace t)
    {
        if (HttpOnly(t, "PROTO-M-003", RuleLevel.Error) is { } skip) return skip;
        var result = Expect400(t, "PROTO-M-003", ProbeUnsupportedVersion, -32022, "An unsupported protocol version");
        if (result.Outcome != AssertionOutcome.Passed) return result;
        var supported = Probe(t, ProbeUnsupportedVersion)!.Response?["error"]?["data"]?["supported"] as JsonArray;
        return supported is { Count: > 0 }
            ? Pass("PROTO-M-003", RuleLevel.Error, $"Unsupported version refused with -32022, HTTP 400, supported: {string.Join(", ", supported.Select(s => s?.ToString()))}.")
            : Fail("PROTO-M-003", RuleLevel.Error, "-32022 was returned, but without data.supported listing the supported versions.");
    }

    private static RuleResult MethodHeader(ExecutionTrace t)
    {
        if (HttpOnly(t, "PROTO-M-006", RuleLevel.Error) is { } skip) return skip;
        var mismatch = Expect400(t, "PROTO-M-006", ProbeMethodHeaderMismatch, -32020, "A request whose Mcp-Method header contradicts the body");
        if (mismatch.Outcome != AssertionOutcome.Passed) return mismatch;
        var missing = Expect400(t, "PROTO-M-006", ProbeMethodHeaderMissing, -32020, "A request without the Mcp-Method header");
        return missing.Outcome != AssertionOutcome.Passed
            ? missing
            : Pass("PROTO-M-006", RuleLevel.Error, "Missing and mismatched Mcp-Method headers are refused with -32020 and HTTP 400.");
    }

    private static RuleResult Expect400(ExecutionTrace t, string id, string kind, int code, string what)
    {
        if (Probe(t, kind) is not { } p) return Inconclusive(id, RuleLevel.Error, $"The {kind} probe was not run.");
        if (p.TransportError is { } e) return Inconclusive(id, RuleLevel.Error, $"The {kind} probe failed: {e}");
        var actual = Code(p);
        if (actual == code && p.HttpStatus == 400) return Pass(id, RuleLevel.Error, $"{what} was refused with {code} and HTTP 400.");
        return Fail(id, RuleLevel.Error, $"{what} got {Status(p)} and {(actual is { } a ? $"error {a}" : p.Response?["result"] is not null ? "a success result" : "no JSON-RPC error")}; expected error {code} with HTTP 400.");
    }

    private static RuleResult ResultTypes(ExecutionTrace t)
    {
        var results = JsonRpc(t).Where(m => m.Message.Direction == MessageDirection.In && m.Json?["result"] is JsonObject).ToList();
        if (results.Count == 0) return Inconclusive("PROTO-M-004", RuleLevel.Error, "No results were recorded.");
        var bad = results.Where(r => r.Json!["result"]!["resultType"]?.ToString() is not ("complete" or "input_required")).ToList();
        return bad.Count == 0
            ? Pass("PROTO-M-004", RuleLevel.Error, $"All {results.Count} result(s) carry resultType.")
            : Fail("PROTO-M-004", RuleLevel.Error, $"{bad.Count} of {results.Count} result(s) lack a valid resultType (e.g. {bad[0].Json!["result"]!["resultType"]?.ToJsonString() ?? "absent"}).", [.. bad.Select(b => b.Message.Sequence)]);
    }

    private static RuleResult CachingHints(ExecutionTrace t)
    {
        var messages = JsonRpc(t).ToList();
        var listIds = messages.Where(m => m.Message.Direction == MessageDirection.Out && m.Json?["method"]?.ToString() is "tools/list" or "server/discover")
            .Select(m => m.Json!["id"]?.ToJsonString()).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var results = messages.Where(m => m.Message.Direction == MessageDirection.In && m.Json?["result"] is JsonObject r && r["resultType"]?.ToString() != "input_required"
                                          && (listIds.Contains(m.Json["id"]?.ToJsonString() ?? "") || r["tools"] is JsonArray || r["supportedVersions"] is JsonArray)).ToList();
        if (results.Count == 0) return Inconclusive("PROTO-M-005", RuleLevel.Error, "No complete tools/list or server/discover results were recorded.");
        var bad = new List<string>();
        foreach (var r in results)
        {
            var result = r.Json!["result"]!;
            var ttl = result["ttlMs"] is JsonValue v && v.TryGetValue<double>(out var ms) && ms >= 0 && ms == Math.Floor(ms);
            var scope = result["cacheScope"]?.ToString() is "public" or "private";
            if (!ttl || !scope) bad.Add($"#{r.Message.Sequence}: {(ttl ? "" : "ttlMs missing or invalid ")}{(scope ? "" : "cacheScope missing or invalid")}".Trim());
        }

        return bad.Count == 0
            ? Pass("PROTO-M-005", RuleLevel.Error, $"{results.Count} result(s) carry ttlMs and cacheScope.")
            : Fail("PROTO-M-005", RuleLevel.Error, string.Join("; ", bad.Take(3)) + ".");
    }

    // ---- transport ---------------------------------------------------------------------------------------------------

    private static RuleResult HttpContentTypes(ExecutionTrace t)
    {
        if (t.Server?.Transport == "stdio") return new("PROTO-T-002", RuleLevel.Error, AssertionOutcome.Skipped, "Not an HTTP server.", []);
        var exchanges = t.Messages.Where(m => m.Layer == "http").Select(m => (m, Json: Parse(m.Text))).Where(x => x.Json is not null).ToList();
        if (exchanges.Count == 0) return Inconclusive("PROTO-T-002", RuleLevel.Error, "No HTTP exchanges were recorded.");
        var withBody = exchanges.Where(x => x.Json!["method"]?.ToString() == "POST" && x.Json["status"]?.GetValue<int>() is >= 200 and < 300 and not 202).ToList();
        if (withBody.Count == 0) return Inconclusive("PROTO-T-002", RuleLevel.Error, "No HTTP response with a body was recorded (HTTP+SSE answers on the event stream).");
        var bad = withBody.Where(x => x.Json!["contentType"]?.ToString() is not ("application/json" or "text/event-stream")).ToList();
        return bad.Count == 0
            ? Pass("PROTO-T-002", RuleLevel.Error, $"{withBody.Count} response(s) with a body used application/json or text/event-stream.")
            : Fail("PROTO-T-002", RuleLevel.Error, $"{bad.Count} response(s) had content type {bad[0].Json!["contentType"]?.ToJsonString() ?? "none"}.", [.. bad.Select(b => b.m.Sequence)]);
    }

    // ---- tools -------------------------------------------------------------------------------------------------------

    private static RuleResult ListOrdering(ExecutionTrace t)
    {
        if (t.Discovery is null) return Inconclusive("PROTO-TL-007", RuleLevel.Warning, "Discovery did not run.");
        if (Probe(t, ProbeSecondList)?.Response?["result"]?["tools"] is not JsonArray second)
            return Inconclusive("PROTO-TL-007", RuleLevel.Warning, "The second tools/list was not answered.");
        // The second call fetches the first page only: compare it with the first page of discovery.
        var again = second.Select(x => x?["name"]?.ToString() ?? "").ToList();
        var first = t.Discovery.Tools.Select(x => x.Name).Take(t.Discovery.Pages > 1 ? again.Count : int.MaxValue).ToList();
        if (!first.Order(StringComparer.Ordinal).SequenceEqual(again.Order(StringComparer.Ordinal)))
            return Inconclusive("PROTO-TL-007", RuleLevel.Warning, "The tool set changed between the two calls; ordering cannot be compared.");
        return first.SequenceEqual(again)
            ? Pass("PROTO-TL-007", RuleLevel.Warning, $"Two tools/list calls returned the same order{(t.Discovery.Pages > 1 ? " (first page)" : "")}.")
            : Fail("PROTO-TL-007", RuleLevel.Warning, "Two tools/list calls returned the same tools in a different order.");
    }

    private static RuleResult NetworkRefs(ExecutionTrace t)
    {
        if (t.Discovery is null) return Inconclusive("PROTO-TL-008", RuleLevel.Warning, "Discovery did not run.");
        var found = new List<string>();
        foreach (var tool in t.Discovery.Tools)
            foreach (var schema in new[] { tool.InputSchema, tool.OutputSchema })
                foreach (var r in Refs(schema).Where(r => r.Contains("://", StringComparison.Ordinal) || r.StartsWith("//", StringComparison.Ordinal)))
                    found.Add($"{tool.Name}: {r}");
        return found.Count == 0
            ? Pass("PROTO-TL-008", RuleLevel.Warning, "No schema refers to a network location.")
            : Fail("PROTO-TL-008", RuleLevel.Warning, $"Network $ref found (clients must not dereference them): {string.Join("; ", found.Take(3))}.");
    }

    private static IEnumerable<string> Refs(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o)
                {
                    if (k == "$ref" && v is JsonValue rv && rv.TryGetValue<string>(out var r)) yield return r;
                    foreach (var inner in Refs(v)) yield return inner;
                }

                break;
            case JsonArray a:
                foreach (var item in a)
                    foreach (var inner in Refs(item)) yield return inner;
                break;
        }
    }

    // ---- robustness --------------------------------------------------------------------------------------------------

    private static RuleResult MalformedJson(ExecutionTrace t)
    {
        if (HttpOnly(t, "PROTO-J-004", RuleLevel.Warning) is { } skip) return skip;
        if (Probe(t, ProbeMalformedJson) is not { } p) return Inconclusive("PROTO-J-004", RuleLevel.Warning, "The malformed-JSON probe was not run.");
        // Spike S1: official SDK servers answer -32600 rather than -32700; the spec names both as standard codes.
        return Code(p) is -32700 or -32600
            ? Pass("PROTO-J-004", RuleLevel.Warning, $"Malformed JSON got error {Code(p)} ({Status(p)}).")
            : Fail("PROTO-J-004", RuleLevel.Warning, $"Malformed JSON got {Status(p)} and {(Code(p) is { } c ? $"error {c}" : "no JSON-RPC error")}.");
    }

    private static RuleResult NoServerErrorOnMalformed(ExecutionTrace t)
    {
        if (HttpOnly(t, "PROTO-R-004", RuleLevel.Warning) is { } skip) return skip;
        if (Probe(t, ProbeMalformedJson) is not { } p) return Inconclusive("PROTO-R-004", RuleLevel.Warning, "The malformed-JSON probe was not run.");
        if (p.HttpStatus is null) return Inconclusive("PROTO-R-004", RuleLevel.Warning, $"No HTTP status: {p.TransportError}");
        return p.HttpStatus < 500
            ? Pass("PROTO-R-004", RuleLevel.Warning, $"Malformed request answered with {Status(p)}.")
            : Fail("PROTO-R-004", RuleLevel.Warning, $"Malformed request caused {Status(p)} — a server error, not a client error.");
    }

    private static RuleResult UsableAfterMalformed(ExecutionTrace t)
    {
        if (HttpOnly(t, "PROTO-R-001", RuleLevel.Warning) is { } skip) return skip;
        if (Probe(t, ProbeAfterMalformed) is not { } p) return Inconclusive("PROTO-R-001", RuleLevel.Warning, "No request followed the malformed one.");
        return p.Response?["result"] is JsonObject
            ? Pass("PROTO-R-001", RuleLevel.Warning, "A normal request after the malformed one succeeded.")
            : Fail("PROTO-R-001", RuleLevel.Warning, $"After the malformed request, a normal request got {Describe(p)}.");
    }

    private static RuleResult UsableAfterCancellation(ExecutionTrace t)
    {
        var interrupted = t.ToolCalls.Where(c => c.Outcome.TimedOut).ToList();
        if (interrupted.Count == 0) return new("PROTO-R-002", RuleLevel.Warning, AssertionOutcome.Skipped, "No request was cancelled or timed out in this item.", []);
        var later = t.ToolCalls.Where(c => c.Sequence > interrupted[0].Sequence && !c.Outcome.TimedOut).ToList();
        if (later.Count == 0) return Inconclusive("PROTO-R-002", RuleLevel.Warning, "No request followed the cancelled one.");
        return later.Any(c => c.Outcome.ProtocolErrorCode is null)
            ? Pass("PROTO-R-002", RuleLevel.Warning, "Requests after the cancelled one were answered.")
            : Fail("PROTO-R-002", RuleLevel.Warning, "Every request after the cancelled one failed at protocol level.", [.. later.Select(c => c.Sequence)]);
    }

    private static RuleResult DiscoveryLatency(ExecutionTrace t)
    {
        if (t.Discovery?.Latency is not { } latency) return Inconclusive("PROTO-R-003", RuleLevel.Info, "Discovery latency was not measured.");
        var ms = latency.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture);
        return latency <= DiscoveryBudget
            ? Pass("PROTO-R-003", RuleLevel.Info, $"Discovery took {ms} ms (budget {DiscoveryBudget.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture)} ms).")
            : Fail("PROTO-R-003", RuleLevel.Info, $"Discovery took {ms} ms, over the {DiscoveryBudget.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture)} ms budget.");
    }
}
