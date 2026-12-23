using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Evaluation;
using McpSentinel.Evaluation.Assertions;
using McpSentinel.Evaluation.Conformance;
using McpSentinel.Evaluation.Gates;
using McpSentinel.Orchestration;

namespace McpSentinel.Cli.Reporting;

/// <summary>
/// SARIF 2.1.0 for conformance and lint findings (CI annotations, ARCHITECTURE §13) and a self-contained HTML report
/// for people. The HTML has no scripts, no remote content and a CSP that forbids both; every value is HTML-encoded —
/// tool descriptions and results come from the server under test and are untrusted (SECURITY T6).
/// </summary>
public static class SarifAndHtml
{
    // ---- SARIF ----------------------------------------------------------------------------------------------------------

    public sealed record Finding(string RuleId, RuleLevel Level, string Message, string? Scenario, string? Source, string? Tool);

    /// <summary>Failed conformance rules (per scenario run) and lint findings (deduplicated), from a run report.</summary>
    public static IReadOnlyList<Finding> Findings(RunReport report)
    {
        var list = new List<Finding>();
        foreach (var s in report.Scenarios)
        {
            var item = s.Items.FirstOrDefault();
            if (item is null) continue;
            foreach (var r in item.Rules.Values.Where(r => r.Outcome == AssertionOutcome.Failed && r.RuleId.StartsWith("PROTO", StringComparison.Ordinal)))
                list.Add(new(r.RuleId, r.Level, r.Message, s.Key, s.Source, null));
            foreach (var l in s.Items.SelectMany(i => i.Lint))
                list.Add(new(l.RuleId, l.Level, l.Message, null, null, l.Tool));
        }

        return [.. list.DistinctBy(f => (f.RuleId, f.Message, f.Scenario, f.Tool)).OrderBy(f => f.RuleId, StringComparer.Ordinal)];
    }

    public static string ToSarif(IReadOnlyList<Finding> findings, string engineVersion, string? server = null)
    {
        var titles = ConformanceRules.All.ToDictionary(r => r.Id, r => r.Title, StringComparer.Ordinal);
        var rules = new JsonArray([.. findings.Select(f => f.RuleId).Distinct().Order(StringComparer.Ordinal).Select(id => (JsonNode)new JsonObject
        {
            ["id"] = id,
            ["shortDescription"] = new JsonObject { ["text"] = titles.GetValueOrDefault(id, id.StartsWith("TOOL-LINT", StringComparison.Ordinal) ? "Tool catalog lint (EVALUATION-SPEC §4.4)" : id) },
            ["helpUri"] = "https://mcp-sentinel.invalid/docs/EVALUATION-SPEC.md#4-protocol-conformance",
            ["defaultConfiguration"] = new JsonObject { ["level"] = Level(findings.First(f => f.RuleId == id).Level) },
        })]);
        var results = new JsonArray([.. findings.Select(f =>
        {
            var result = new JsonObject
            {
                ["ruleId"] = f.RuleId,
                ["level"] = Level(f.Level),
                ["message"] = new JsonObject { ["text"] = f.Tool is null ? f.Message : $"{f.Tool}: {f.Message}" },
            };
            var location = new JsonObject();
            if (f.Source is not null)
                location["physicalLocation"] = new JsonObject { ["artifactLocation"] = new JsonObject { ["uri"] = f.Source.Replace('\\', '/') } };
            var logical = new JsonArray();
            if (f.Tool is not null) logical.Add(new JsonObject { ["name"] = f.Tool, ["fullyQualifiedName"] = server is null ? f.Tool : $"{server}/{f.Tool}", ["kind"] = "function" });
            if (f.Scenario is not null) logical.Add(new JsonObject { ["name"] = f.Scenario, ["kind"] = "module" });
            if (logical.Count > 0) location["logicalLocations"] = logical;
            if (location.Count > 0) result["locations"] = new JsonArray(location);
            return (JsonNode)result;
        })]);
        var sarif = new JsonObject
        {
            ["$schema"] = "https://json.schemastore.org/sarif-2.1.0.json",
            ["version"] = "2.1.0",
            ["runs"] = new JsonArray(new JsonObject
            {
                ["tool"] = new JsonObject
                {
                    ["driver"] = new JsonObject
                    {
                        ["name"] = "MCP Sentinel", ["semanticVersion"] = engineVersion, ["informationUri"] = "https://mcp-sentinel.invalid/", ["rules"] = rules,
                    },
                },
                ["results"] = results,
            }),
        };
        return sarif.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static string Level(RuleLevel level) => level switch { RuleLevel.Error => "error", RuleLevel.Warning => "warning", _ => "note" };

    // ---- HTML -----------------------------------------------------------------------------------------------------------

    public static string ToHtml(RunReport report)
    {
        var sb = new StringBuilder();
        string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        var (verdict, reason) = report.Gate is { } g ? ($"Quality gate {g.Verdict}", g.Reason) : (report.Verdict.ToString(), report.VerdictReason);
        var tone = (report.Gate?.Verdict.ToString() ?? report.Verdict.ToString()) switch { "Passed" => "ok", "Failed" => "bad", _ => "warn" };

        sb.Append(CultureInfo.InvariantCulture, $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>MCP TestLab — {{E(report.Project ?? "run")}} — {{E(verdict)}}</title>
            <style>
              :root { --ok:#1a7f37; --bad:#cf222e; --warn:#9a6700; --muted:#57606a; --line:#d0d7de; --bg:#f6f8fa; }
              @media (prefers-color-scheme: dark) { :root { --ok:#3fb950; --bad:#f85149; --warn:#d29922; --muted:#8b949e; --line:#30363d; --bg:#161b22; }
                body { background:#0d1117; color:#e6edf3; } }
              body { font: 14px/1.5 system-ui, -apple-system, "Segoe UI", sans-serif; margin: 2rem auto; max-width: 1100px; padding: 0 1rem; }
              h1 { font-size: 1.5rem; margin-bottom: .25rem; } h2 { font-size: 1.15rem; margin-top: 2rem; border-bottom: 1px solid var(--line); }
              .verdict { font-weight: 600; } .ok { color: var(--ok); } .bad { color: var(--bad); } .warn { color: var(--warn); }
              .muted { color: var(--muted); } table { border-collapse: collapse; width: 100%; margin: .5rem 0; }
              th, td { text-align: left; padding: .35rem .5rem; border-bottom: 1px solid var(--line); vertical-align: top; }
              th { background: var(--bg); font-weight: 600; } td.num { text-align: right; font-variant-numeric: tabular-nums; }
              code { font: 12px ui-monospace, SFMono-Regular, Menlo, monospace; } .judged { border-left: 3px solid var(--warn); padding-left: .5rem; }
            </style>
            </head>
            <body>
            <h1>MCP TestLab — <span class="verdict {{tone}}">{{E(verdict)}}</span></h1>
            <p>{{E(reason)}}</p>
            <p class="muted">Project {{E(report.Project ?? "—")}} · environment <code>{{E(report.Environment)}}</code>{{(report.ServerVersion is null ? "" : $" · server version <code>{E(report.ServerVersion)}</code>")}} · engine {{E(report.EngineVersion)}} · {{E(report.StartedAt.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture))}} · {{report.Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}} s</p>
            """);
        if (Reports.Timeouts(report) is { Length: > 0 } timeouts) sb.Append(CultureInfo.InvariantCulture, $"<p class=\"muted\">Timeouts: {E(timeouts)}</p>");
        if (report.Gate is not null) sb.Append(CultureInfo.InvariantCulture, $"<p class=\"muted\">Run: {E(report.Verdict.ToString())} — {E(report.VerdictReason)}</p>");
        foreach (var w in report.Warnings) sb.Append(CultureInfo.InvariantCulture, $"<p class=\"warn\">⚠ {E(w)}</p>");

        if (report.CatalogOverride is { } o)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<h2>Tool descriptions changed for this run</h2><p>The model read <code>{E(o.Key)}</code> (<code>{E(o.ContentHash)}</code>); the server <code>{E(o.Server)}</code> itself was not changed.</p><table><tr><th>Tool</th><th>The server says</th><th>The model read</th></tr>");
            foreach (var t in o.Tools)
                sb.Append(CultureInfo.InvariantCulture, $"<tr><td><code>{E(t.Tool)}</code></td><td>{E(t.ServerDescription ?? "—")}</td><td>{E(t.Description)}</td></tr>");
            sb.Append("</table>");
        }

        if (Reports.SeveralEnvironments(report))
        {
            sb.Append("<h2>Environments</h2><table><tr><th>Environment</th><th class=\"num\">Passed</th><th class=\"num\">Failed</th><th class=\"num\">Errored</th><th class=\"num\">Not evaluated</th></tr>");
            foreach (var e in Reports.EnvironmentCounts(report))
                sb.Append(CultureInfo.InvariantCulture, $"<tr><td><code>{E(e.Environment)}</code></td><td class=\"num\">{e.Passed}</td><td class=\"num\">{e.Failed}</td><td class=\"num\">{e.Errored}</td><td class=\"num\">{e.Skipped}</td></tr>");
            sb.Append("</table>");
        }

        sb.Append("<h2>Scenarios</h2><table><tr><th>Scenario</th><th>Model</th><th>Verdict</th><th class=\"num\">Trials passed</th><th>Pass rate (95 % CI)</th><th>Reason</th></tr>");
        foreach (var s in report.Scenarios)
        {
            var rate = s.Summary.PassRate is { } r
                ? $"{r.ToString("P0", CultureInfo.InvariantCulture)} ({s.Summary.WilsonLow?.ToString("P0", CultureInfo.InvariantCulture)}–{s.Summary.WilsonHigh?.ToString("P0", CultureInfo.InvariantCulture)}){(s.Summary.Flaky ? " · flaky" : "")}"
                : "n/a";
            var item = s.Items.FirstOrDefault(i => i.Outcome == s.Summary.Verdict) ?? s.Items.FirstOrDefault();
            sb.Append(CultureInfo.InvariantCulture, $"<tr><td><code>{E(Reports.Name(report, s))}</code><br><span class=\"muted\">{E(s.Title)}</span></td><td>{E(s.Target ?? "—")}</td><td class=\"{Tone(s.Summary.Verdict)}\">{E(s.Summary.Verdict.ToString())}</td><td class=\"num\">{s.Summary.Passed}/{s.Summary.Trials}</td><td>{E(rate)}</td><td>{E(item?.OutcomeReason)}</td></tr>");
        }

        sb.Append("</table>");

        foreach (var t in report.Targets)
        {
            var m = t.Metrics;
            sb.Append(CultureInfo.InvariantCulture, $"<h2>Metrics — {E(t.Target)}</h2><table>");
            foreach (var (name, value) in new[]
            {
                ("Tool selection accuracy", m.ToolSelection.ToString()), ("Argument accuracy (given the right tool)", m.ArgumentAccuracy.ToString()),
                ("Argument schema compliance", m.ArgumentSchemaCompliance.ToString()),
                ("Tool execution success", m.ExecutionSuccess + (m.ExpectedFailures > 0 ? $" · {m.ExpectedFailures} expected failure(s) excluded" : "")),
                ("Output correctness", m.OutputCorrectness.ToString()), ("Multi-step accuracy", m.MultiStep.ToString()),
                ("Tool latency median / p95", $"{Ms(m.ToolLatency.MedianMs)} / {Ms(m.ToolLatency.P95Ms)} (n={m.ToolLatency.Samples})"),
            })
                sb.Append(CultureInfo.InvariantCulture, $"<tr><th>{E(name)}</th><td>{E(value)}</td></tr>");
            sb.Append("</table>");
        }

        var judged = report.Scenarios.SelectMany(s => s.Items.SelectMany(i => i.Assertions.Where(a => a.Type == "judge").Select(a => (s, a)))).ToList();
        if (judged.Count > 0)
        {
            sb.Append("<h2>Judged (LLM-as-judge, advisory — not calibrated)</h2><div class=\"judged\"><table><tr><th>Scenario</th><th>Assertion</th><th>Result</th><th>Rationale</th></tr>");
            foreach (var (s, a) in judged)
                sb.Append(CultureInfo.InvariantCulture, $"<tr><td><code>{E(s.Key)}</code> {E(s.Target)}</td><td><code>{E(a.AssertionId)}</code></td><td>{E(a.Outcome.ToString())}</td><td>{E(a.Message)}</td></tr>");
            sb.Append("</table></div>");
        }

        if (report.Gate is { } gate)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<h2>Quality gate <code>{E(gate.Policy)}</code> — {E(gate.Verdict.ToString())}</h2><table><tr><th>Rule</th><th>Condition</th><th>Severity</th><th>Status</th><th>Actual</th></tr>");
            foreach (var r in gate.Rules)
                sb.Append(CultureInfo.InvariantCulture, $"<tr><td><code>{E(r.Id)}</code></td><td><code>{E(r.Condition)}</code></td><td>{(r.Blocking ? "blocking" : "advisory")}</td><td class=\"{(r.Status == GateRuleStatus.Passed ? "ok" : r.Status == GateRuleStatus.Failed ? "bad" : "warn")}\">{E(r.Status.ToString())}</td><td>{E(r.Detail)}</td></tr>");
            sb.Append("</table>");
        }

        if (report.Regression is { } reg)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<h2>Regression vs baseline <code>{E(reg.BaselineRunId)}</code></h2><p>{E(reg.Comparability.Statement)}</p>");
            var c = reg.Counts;
            sb.Append(CultureInfo.InvariantCulture, $"<p>New failures <strong>{c.NewFailures}</strong> (significant {c.SignificantNewFailures}) · resolved {c.Resolved} · persistent {c.PersistentFailures} · stable {c.Stable} · added {c.Added} · removed {c.Removed} · inconclusive {c.Inconclusive} · test changed {c.TestChanged} · breaking catalog changes <strong>{c.BreakingCatalogChanges}</strong></p>");
            if (reg.ToolSelection.Count > 0)
            {
                sb.Append("<table><tr><th>Expected tool</th><th>Chosen: baseline</th><th>Chosen: current</th><th>Input tokens per test (median)</th></tr>");
                foreach (var t in reg.ToolSelection)
                    sb.Append(CultureInfo.InvariantCulture, $"<tr><td><code>{E(t.Tool)}</code></td><td>{E(t.Baseline.ToString())}</td><td>{E(t.Current.ToString())}</td><td>{E(Reports.TokenChange(t))}</td></tr>");
                sb.Append("</table>");
            }

            foreach (var f in reg.Findings) sb.Append(CultureInfo.InvariantCulture, $"<p>{(f.Degradation ? "▼ " : "")}<strong>{E(f.Kind.ToString())}</strong> <code>{E(f.Subject)}</code>: {E(f.Description)}</p>");
        }

        var findings = Findings(report);
        if (findings.Count > 0)
        {
            sb.Append("<h2>Conformance and lint findings</h2><table><tr><th>Rule</th><th>Level</th><th>Where</th><th>Finding</th></tr>");
            foreach (var f in findings)
                sb.Append(CultureInfo.InvariantCulture, $"<tr><td><code>{E(f.RuleId)}</code></td><td>{E(Level(f.Level))}</td><td>{E(f.Tool ?? f.Scenario)}</td><td>{E(f.Message)}</td></tr>");
            sb.Append("</table>");
        }

        sb.Append("<p class=\"muted\">Results apply only to the listed model configurations and agent profiles; they do not imply compatibility with other models or MCP hosts.</p></body></html>\n");
        return sb.ToString();
    }

    private static string Tone(ItemOutcome o) => o switch { ItemOutcome.Passed => "ok", ItemOutcome.Failed => "bad", _ => "warn" };

    private static string Ms(double? ms) => ms is { } v ? v.ToString("0", CultureInfo.InvariantCulture) + " ms" : "n/a";
}
