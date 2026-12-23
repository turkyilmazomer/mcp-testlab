using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using McpSentinel.Evaluation.Masking;

namespace McpSentinel.Orchestration;

/// <summary>Serialization of run reports (one definition for writing, reading and masking).</summary>
public static class ReportJson
{
    /// <summary>The same instance as <see cref="Evaluation.EvaluationJson.Options"/>: reports and evidence share one format.</summary>
    public static readonly JsonSerializerOptions Options = Evaluation.EvaluationJson.Options;
}

public sealed record MaskingSummary(string RuleSet, int MaskedValues);

/// <summary>
/// Applies masking to a finished run report (ADR-020: after evaluation, before anything is written). Only user-content
/// regions are masked — traces, assertion expected/actual/messages, outcome reasons, rule messages — never the report's
/// own structure (e.g. the field <c>inputTokens</c> must not be treated as a sensitive "token").
/// </summary>
public static class ReportMasking
{
    public static RunReport Mask(RunReport report, MaskingPolicy policy)
    {
        var masker = new Masker(policy);
        var root = JsonSerializer.SerializeToNode(report, ReportJson.Options)!.AsObject();
        var items = (root["scenarios"] as JsonArray ?? []).SelectMany(s => s!["items"] as JsonArray ?? []).OfType<JsonObject>().ToList();

        // Pass 1 learns from exactly the regions pass 2 masks: learning from the trace's own structure would turn
        // metadata such as inputTokens = 1532 into a "secret" and mask every 1532 in the report.
        foreach (var item in items)
            VisitContent(item, n => { masker.Learn(n); return n; }, t => { masker.Learn(JsonValue.Create(t)); return t; });
        foreach (var item in items)
            VisitContent(item, masker.Mask, masker.MaskText);

        var masked = root.Deserialize<RunReport>(ReportJson.Options)!;
        return masked with { Masking = new MaskingSummary(policy.RuleSetId, masker.MaskedValues) };
    }

    /// <summary>
    /// Applies <paramref name="node"/> to structured content and <paramref name="text"/> to free text, in place. Content =
    /// what the server, model or scenario author produced; the trace's own scalar metadata and the discovered tool
    /// catalog (schemas, descriptions — needed verbatim for catalog diffs) are not content.
    /// </summary>
    private static void VisitContent(JsonObject item, Func<JsonNode?, JsonNode?> node, Func<string, string> text)
    {
        if (item["trace"] is JsonObject t)
        {
            foreach (var call in (t["toolCalls"] as JsonArray ?? []).OfType<JsonObject>())
            {
                call["arguments"] = node(call["arguments"]);
                if (call["outcome"] is JsonObject o)
                {
                    if (o["text"] is { } tx) o["text"] = node(tx);
                    if (o["structuredContent"] is { } sc) o["structuredContent"] = node(sc);
                    Text(o, "protocolErrorMessage", text);
                }
            }

            foreach (var m in (t["modelCalls"] as JsonArray ?? []).OfType<JsonObject>()) Text(m, "text", text);
            foreach (var p in (t["probes"] as JsonArray ?? []).OfType<JsonObject>())
            {
                p["request"] = node(p["request"]);
                if (p["response"] is { } r) p["response"] = node(r);
            }

            foreach (var msg in (t["messages"] as JsonArray ?? []).OfType<JsonObject>()) Text(msg, "text", text);
            foreach (var asked in (t["serverInitiated"] as JsonArray ?? []).OfType<JsonObject>()) Text(asked, "message", text);   // a question may name the user
            foreach (var field in new[] { "finalResponse", "harnessError", "connectionError" }) Text(t, field, text);
        }

        foreach (var a in (item["assertions"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (a["expected"] is { } e) a["expected"] = node(e);
            if (a["actual"] is { } x) a["actual"] = node(x);
            Text(a, "message", text);
        }

        Text(item, "outcomeReason", text);
        foreach (var (_, rule) in item["rules"] as JsonObject ?? []) if (rule is JsonObject r) Text(r, "message", text);
    }

    private static void Text(JsonObject o, string field, Func<string, string> text)
    {
        if (o[field] is JsonValue v && v.GetValueKind() == JsonValueKind.String) o[field] = text(v.GetValue<string>());
    }
}
