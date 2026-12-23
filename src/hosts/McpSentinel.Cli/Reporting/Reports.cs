using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using McpSentinel.Evaluation;
using McpSentinel.Evaluation.Assertions;
using McpSentinel.Evaluation.Gates;
using McpSentinel.Evaluation.Regression;
using McpSentinel.Evaluation.Metrics;
using McpSentinel.Orchestration;

namespace McpSentinel.Cli.Reporting;

/// <summary>Machine-readable and human reports (ARCHITECTURE §13): JSON (complete), JUnit XML (CI), Markdown (PR comments).</summary>
public static class Reports
{
    public static JsonSerializerOptions Json => ReportJson.Options;

    public static string ToJson(RunReport report) => JsonSerializer.Serialize(report, Json);

    public static string ToJUnit(RunReport report)
    {
        var suites = new XElement("testsuites",
            new XAttribute("name", "mcp-sentinel"),
            new XAttribute("tests", report.Scenarios.Count),
            new XAttribute("failures", report.Scenarios.Count(s => s.Summary.Verdict == ItemOutcome.Failed)),
            new XAttribute("errors", report.Scenarios.Count(s => s.Summary.Verdict == ItemOutcome.Errored)),
            new XAttribute("time", Seconds(report.Duration)));

        foreach (var group in report.Scenarios.GroupBy(s => (s.Target ?? "no-model") + (SeveralEnvironments(report) ? $"@{s.Environment}" : "")))
        {
            var suite = new XElement("testsuite",
                new XAttribute("name", $"{report.Project ?? "sentinel"}.{group.Key}"),
                new XAttribute("tests", group.Count()),
                new XAttribute("failures", group.Count(s => s.Summary.Verdict == ItemOutcome.Failed)),
                new XAttribute("errors", group.Count(s => s.Summary.Verdict == ItemOutcome.Errored)),
                new XAttribute("skipped", group.Count(s => s.Summary.Verdict == ItemOutcome.Skipped)),
                new XAttribute("time", Seconds(TimeSpan.FromTicks(group.SelectMany(s => s.Items).Sum(i => i.Trace.Duration.Ticks)))));

            foreach (var s in group)
            {
                var testcase = new XElement("testcase",
                    new XAttribute("classname", $"{s.Category.ToString().ToLowerInvariant()}.{group.Key}"),
                    new XAttribute("name", s.Key),
                    new XAttribute("file", s.Source),
                    new XAttribute("time", Seconds(TimeSpan.FromTicks(s.Items.Sum(i => i.Trace.Duration.Ticks)))));
                var detail = Detail(s);
                switch (s.Summary.Verdict)
                {
                    case ItemOutcome.Failed:
                        testcase.Add(new XElement("failure", new XAttribute("message", FirstReason(s, ItemOutcome.Failed)), new XAttribute("type", "failed"), detail));
                        break;
                    case ItemOutcome.Errored:
                    case ItemOutcome.Cancelled:
                        testcase.Add(new XElement("error", new XAttribute("message", FirstReason(s, ItemOutcome.Errored)), new XAttribute("type", "errored"), detail));
                        break;
                    case ItemOutcome.Skipped:
                        testcase.Add(new XElement("skipped", new XAttribute("message", FirstReason(s, ItemOutcome.Skipped))));
                        break;
                    default:
                        testcase.Add(new XElement("system-out", detail));
                        break;
                }

                suite.Add(testcase);
            }

            suites.Add(suite);
        }

        if (report.Gate is { } gate) suites.Add(GateSuite(gate));
        var document = new XDocument(new XDeclaration("1.0", "utf-8", null), suites);
        return document.Declaration + Environment.NewLine + document.ToString();
    }

    public static string ToMarkdown(RunReport report)
    {
        var sb = new StringBuilder();
        // The heading shows what decides CI: the gate when there is one, otherwise the run verdict.
        var (icon, title, reason) = report.Gate is { } g
            ? (g.Verdict switch { GateVerdict.Passed => "✅", GateVerdict.Failed => "❌", _ => "⚠️" }, $"quality gate {g.Verdict}", g.Reason)
            : (report.Verdict switch { RunVerdict.Passed => "✅", RunVerdict.Failed => "❌", _ => "⚠️" }, report.Verdict.ToString(), report.VerdictReason);
        sb.AppendLine(CultureInfo.InvariantCulture, $"## {icon} MCP TestLab — {title}");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"{reason}  ");
        if (report.Gate is not null) sb.AppendLine(CultureInfo.InvariantCulture, $"Run: {report.Verdict} — {report.VerdictReason}  ");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Environment `{report.Environment}`{(report.ServerVersion is null ? "" : $" · server version `{report.ServerVersion}`")} · engine {report.EngineVersion} · {report.Duration.TotalSeconds:0.0} s{(Timeouts(report) is { Length: > 0 } t0 ? $"  \nTimeouts: {t0}" : "")}");
        sb.AppendLine();
        if (report.CatalogOverride is { } o)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"**Tool descriptions changed for this run** — `{o.Key}` ({o.ContentHash}); the server `{o.Server}` itself was not changed.");
            sb.AppendLine();
            sb.AppendLine("| Tool | The server says | The model read |");
            sb.AppendLine("|---|---|---|");
            foreach (var t in o.Tools) sb.AppendLine(CultureInfo.InvariantCulture, $"| `{t.Tool}` | {Cell(t.ServerDescription ?? "—")} | {Cell(t.Description)} |");
            sb.AppendLine();
        }

        if (SeveralEnvironments(report))
        {
            sb.AppendLine("| Environment | Passed | Failed | Errored | Not evaluated |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var e in EnvironmentCounts(report))
                sb.AppendLine(CultureInfo.InvariantCulture, $"| `{e.Environment}` | {e.Passed} | {e.Failed} | {e.Errored} | {e.Skipped} |");
            sb.AppendLine();
        }

        sb.AppendLine("| Scenario | Model | Verdict | Trials passed | Pass rate (95 % CI) |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var s in report.Scenarios)
        {
            var rate = s.Summary.PassRate is { } r
                ? $"{r:P0} ({s.Summary.WilsonLow:P0}–{s.Summary.WilsonHigh:P0}){(s.Summary.Flaky ? " · flaky" : "")}"
                : "n/a";
            sb.AppendLine(CultureInfo.InvariantCulture, $"| `{Name(report, s)}` | {s.Target ?? "—"} | {s.Summary.Verdict} | {s.Summary.Passed}/{s.Summary.Trials} | {rate} |");
        }

        foreach (var t in report.Targets)
        {
            var m = t.Metrics;
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"### Metrics — {t.Target}");
            sb.AppendLine();
            sb.AppendLine("| Metric | Value |");
            sb.AppendLine("|---|---|");
            sb.AppendLine(CultureInfo.InvariantCulture, $"| Tool selection accuracy | {m.ToolSelection} |");
            sb.AppendLine(CultureInfo.InvariantCulture, $"| Argument accuracy (given the right tool) | {m.ArgumentAccuracy} |");
            sb.AppendLine(CultureInfo.InvariantCulture, $"| Argument schema compliance | {m.ArgumentSchemaCompliance} |");
            sb.AppendLine(CultureInfo.InvariantCulture, $"| Tool execution success | {m.ExecutionSuccess}{(m.ExpectedFailures > 0 ? $" · {m.ExpectedFailures} expected failure(s) excluded" : "")} |");
            sb.AppendLine(CultureInfo.InvariantCulture, $"| Output correctness | {m.OutputCorrectness} |");
            sb.AppendLine(CultureInfo.InvariantCulture, $"| Multi-step accuracy | {m.MultiStep} |");
            sb.AppendLine(CultureInfo.InvariantCulture, $"| Tool latency median / p95 | {Ms(m.ToolLatency.MedianMs)} / {Ms(m.ToolLatency.P95Ms)} (n={m.ToolLatency.Samples}) |");
            sb.AppendLine(CultureInfo.InvariantCulture, $"| Tokens in / out | {m.InputTokens?.ToString(CultureInfo.InvariantCulture) ?? "n/a"} / {m.OutputTokens?.ToString(CultureInfo.InvariantCulture) ?? "n/a"} |");
        }

        JudgedMarkdown(report, sb);
        if (report.Gate is { } gate) GateMarkdown(gate, sb);
        if (report.Regression is { } regression) RegressionMarkdown(regression, sb);

        var problems = report.Scenarios.Where(s => s.Summary.Verdict is ItemOutcome.Failed or ItemOutcome.Errored).ToList();
        if (problems.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### Details");
            foreach (var s in problems)
            {
                sb.AppendLine();
                sb.AppendLine(CultureInfo.InvariantCulture, $"**`{Name(report, s)}`**{(s.Target is null ? "" : $" [{s.Target}]")} — {s.Summary.Verdict}");
                var item = s.Items.FirstOrDefault(i => i.Outcome == s.Summary.Verdict) ?? s.Items[0];
                sb.AppendLine(CultureInfo.InvariantCulture, $"- {item.OutcomeReason}");
                foreach (var a in item.Assertions.Where(a => a.Outcome is not AssertionOutcome.Passed))
                    sb.AppendLine(CultureInfo.InvariantCulture, $"- `{a.AssertionId}` ({a.Type}, {a.Severity}): {a.Outcome} — {a.Message}");
                if (item.FailureCategories.Count > 0) sb.AppendLine(CultureInfo.InvariantCulture, $"- categories: {string.Join(", ", item.FailureCategories)}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("_Results apply only to the listed model configurations and agent profiles; they do not imply compatibility with other models or MCP hosts._");
        return sb.ToString();
    }

    /// <summary>Judge results in their own, labelled section: never mixed with deterministic results (EVALUATION-SPEC §8).</summary>
    private static void JudgedMarkdown(RunReport report, StringBuilder sb)
    {
        var judged = report.Scenarios.SelectMany(s => s.Items.SelectMany((i, n) => i.Assertions.Where(a => a.Type == "judge").Select(a => (s, Trial: n + 1, a)))).ToList();
        if (judged.Count == 0) return;
        sb.AppendLine();
        sb.AppendLine("### Judged (LLM-as-judge, advisory — not calibrated)");
        sb.AppendLine();
        if (report.Judge is { } j)
            sb.AppendLine(CultureInfo.InvariantCulture, $"Judge `{j.Model}` ({j.Identity.Resolved ?? j.Identity.Requested}), {j.Samples} sample(s), majority vote. Rubrics: {string.Join(", ", j.Rubrics.Select(r => $"`{r.Ref}`"))}.");
        sb.AppendLine();
        sb.AppendLine("| Scenario | Model | Trial | Assertion | Result | Rationale |");
        sb.AppendLine("|---|---|---|---|---|---|");
        foreach (var (s, trial, a) in judged)
            sb.AppendLine(CultureInfo.InvariantCulture, $"| `{s.Key}` | {s.Target ?? "—"} | {trial} | `{a.AssertionId}` | {a.Outcome} | {Cell(a.Message)} |");
    }

    private static void GateMarkdown(GateResult gate, StringBuilder sb)
    {
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"### Quality gate `{gate.Policy}` — {gate.Verdict}");
        sb.AppendLine();
        sb.AppendLine("| Rule | Condition | Severity | Scope | Status | Actual |");
        sb.AppendLine("|---|---|---|---|---|---|");
        foreach (var r in gate.Rules)
            sb.AppendLine(CultureInfo.InvariantCulture, $"| `{r.Id}` | `{r.Condition}` | {(r.Blocking ? "blocking" : "advisory")} | {r.Scope} | {r.Status} | {Cell(r.Detail)} |");
    }

    private static void RegressionMarkdown(RegressionResult r, StringBuilder sb)
    {
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"### Regression vs baseline `{r.BaselineRunId}`");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"{(r.Comparability.Confounded ? "⚠️ " : "")}{r.Comparability.Statement}");
        foreach (var d in r.Comparability.Differences)
            sb.AppendLine(CultureInfo.InvariantCulture, $"- {d.Dimension}{(d.Primary ? "" : " (secondary)")}: `{d.Baseline}` → `{d.Current}`");
        var c = r.Counts;
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"New failures **{c.NewFailures}** (significant {c.SignificantNewFailures}) · resolved {c.Resolved} · persistent {c.PersistentFailures} · stable {c.Stable} · added {c.Added} · removed {c.Removed} · inconclusive {c.Inconclusive} · test changed {c.TestChanged} · breaking catalog changes **{c.BreakingCatalogChanges}**");

        var changed = r.Scenarios.Where(s => s.Classification != ScenarioClassification.Stable).ToList();
        if (changed.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("| Scenario | Model | Change | Baseline → current | Pass rate | Confidence |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (var s in changed)
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"| `{s.Key}{(s.Environment is null ? "" : $" @{s.Environment}")}` | {s.Target ?? "—"} | {s.Classification} | {s.BaselineVerdict?.ToString() ?? "—"} → {s.CurrentVerdict?.ToString() ?? "—"} | {Pct(s.BaselinePassRate)} → {Pct(s.CurrentPassRate)} | {s.Confidence}{(s.PValue is { } p ? $" (p = {p:0.###})" : "")} |");
        }

        if (r.ToolSelection.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("| Expected tool | Chosen: baseline | Chosen: current | Input tokens per test (median) |");
            sb.AppendLine("|---|---|---|---|");
            foreach (var t in r.ToolSelection)
                sb.AppendLine(CultureInfo.InvariantCulture, $"| `{t.Tool}` | {t.Baseline} | {t.Current} | {TokenChange(t)} |");
        }

        if (r.Findings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Behaviour and performance changes (informational unless they caused failures):");
            foreach (var f in r.Findings) sb.AppendLine(CultureInfo.InvariantCulture, $"- {(f.Degradation ? "▼ " : "")}**{f.Kind}** `{f.Subject}`: {f.Description}");
        }

        foreach (var cat in r.Catalog)
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"Tool catalog changes — server `{cat.Server}`{(cat.AffectedScenarios.Count > 0 ? $" (affected scenarios: {string.Join(", ", cat.AffectedScenarios.Select(a => $"`{a}`"))})" : "")}:");
            foreach (var ch in cat.Changes) sb.AppendLine(CultureInfo.InvariantCulture, $"- {ch.Kind}: `{ch.Tool}` — {ch.Description}");
        }
    }

    internal static string TokenChange(ToolSelectionComparison t) => t is { BaselineInputTokens: { } b, CurrentInputTokens: { } c }
        ? string.Create(CultureInfo.InvariantCulture, $"{b:0} → {c:0} ({c - b:+0;-0;0})")
        : "n/a";

    /// <summary>The limits the items ran with and where they were set, e.g. "tool call 60 s (environment)"; empty in older reports.</summary>
    internal static string Timeouts(RunReport report)
    {
        var all = report.Scenarios.SelectMany(s => s.Items).Select(i => i.Trace.Timeouts).OfType<Evaluation.Traces.TimeoutsRecord>().ToList();
        string Values(Func<Evaluation.Traces.TimeoutsRecord, Evaluation.Traces.TimeoutRecord> pick) => string.Join(", ", all.Select(pick).Distinct());
        return all.Count == 0 ? "" : $"tool call {Values(t => t.ToolCall)} · model call {Values(t => t.ModelCall)} · test {Values(t => t.Item)}";
    }

    /// <summary>True when the scenarios of the run did not all run in the same environment; only then reports name it per scenario.</summary>
    internal static bool SeveralEnvironments(RunReport report) => report.Scenarios.Select(s => s.Environment).Distinct(StringComparer.Ordinal).Skip(1).Any();

    /// <summary>The scenario key, with its environment when the run has several.</summary>
    internal static string Name(RunReport report, ScenarioRun s) => SeveralEnvironments(report) ? $"{s.Key} @{s.Environment}" : s.Key;

    internal static IEnumerable<(string? Environment, int Passed, int Failed, int Errored, int Skipped)> EnvironmentCounts(RunReport report) =>
        report.Scenarios.GroupBy(s => s.Environment, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
        {
            int Count(params ItemOutcome[] verdicts) => g.Count(s => verdicts.Contains(s.Summary.Verdict));
            return (g.Key, Count(ItemOutcome.Passed), Count(ItemOutcome.Failed), Count(ItemOutcome.Errored, ItemOutcome.Cancelled), Count(ItemOutcome.Skipped));
        });

    private static XElement GateSuite(GateResult gate)
    {
        var suite = new XElement("testsuite",
            new XAttribute("name", $"quality-gate.{gate.Policy}"),
            new XAttribute("tests", gate.Rules.Count),
            new XAttribute("failures", gate.Rules.Count(r => r.Blocking && r.Status == GateRuleStatus.Failed)),
            new XAttribute("errors", gate.Rules.Count(r => r.Blocking && r.Status == GateRuleStatus.Unavailable)),
            new XAttribute("skipped", 0),
            new XAttribute("time", "0"));
        foreach (var r in gate.Rules)
        {
            var testcase = new XElement("testcase", new XAttribute("classname", "quality-gate"), new XAttribute("name", $"{r.Id}: {r.Condition}"), new XAttribute("time", "0"));
            if (r.Blocking && r.Status == GateRuleStatus.Failed)
                testcase.Add(new XElement("failure", new XAttribute("message", r.Detail), new XAttribute("type", "gate-failed")));
            else if (r.Blocking && r.Status == GateRuleStatus.Unavailable)
                testcase.Add(new XElement("error", new XAttribute("message", r.Detail), new XAttribute("type", "gate-data-unavailable")));
            else
                testcase.Add(new XElement("system-out", $"{(r.Blocking ? "blocking" : "advisory")} {r.Status}: {r.Detail}"));
            suite.Add(testcase);
        }

        return suite;
    }

    private static string Cell(string s) => s.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    private static string Pct(double? v) => v is { } x ? x.ToString("P0", CultureInfo.InvariantCulture) : "n/a";

    private static string Detail(ScenarioRun s)
    {
        var sb = new StringBuilder();
        foreach (var (item, index) in s.Items.Select((i, n) => (i, n + 1)))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"trial {index}: {item.Outcome} — {item.OutcomeReason}");
            foreach (var a in item.Assertions)
                sb.AppendLine(CultureInfo.InvariantCulture, $"  [{a.Outcome}] {a.AssertionId} ({a.Type}): {a.Message}");
        }

        return sb.ToString();
    }

    private static string FirstReason(ScenarioRun s, ItemOutcome outcome) =>
        (s.Items.FirstOrDefault(i => i.Outcome == outcome) ?? s.Items.FirstOrDefault())?.OutcomeReason ?? s.Summary.Verdict.ToString();

    private static string Seconds(TimeSpan t) => t.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Ms(double? ms) => ms is { } v ? $"{v:0} ms" : "n/a";
}
