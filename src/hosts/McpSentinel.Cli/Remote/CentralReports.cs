using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Workspace;

namespace McpSentinel.Cli.Remote;

/// <summary>
/// A finished central run as the platform reported it: the execution, the finalizer's results (scenario verdicts and
/// metrics), every item, and assertion details of up to 25 failed or errored items. No trace content: that needs
/// <c>results.read-raw</c>, which CI tokens do not have (SECURITY §4.2) — open the run on the platform for traces.
/// </summary>
/// <summary>The central run report document (<c>kind: CentralRunReport</c>, version 1), as written by <c>--report json:</c>.</summary>
public sealed record CentralRunReportDocument(string Kind, int Version, string Platform, string Project, string Link, ExecutionDto Execution,
    ExecutionResultsDto Results, IReadOnlyList<ExecutionItemDto> Items, IReadOnlyList<ExecutionItemDetailDto> Details, GateEvaluationDto? Gate,
    RegressionComparisonDto? Regression);

internal sealed record ItemKey(string Scenario, int Target, int Trial)
{
    public static ItemKey Of(ExecutionItemDto i) => new(i.Scenario, i.TargetOrdinal, i.Trial);
}

internal sealed record CentralRunReport(
    string Platform,
    string Project,
    string Link,
    ExecutionDto Execution,
    ExecutionResultsDto Results,
    IReadOnlyList<ExecutionItemDto> Items,
    IReadOnlyDictionary<ItemKey, ExecutionItemDetailDto> Details)
{
    /// <summary>The quality gate of the latest evaluation revision, when the run is gated (it then decides the exit code).</summary>
    public GateEvaluationDto? Gate { get; init; }

    /// <summary>The comparison with the run's pinned baseline, when it has one and it could be computed.</summary>
    public RegressionComparisonDto? Regression { get; init; }

    /// <summary>The run's verdict as CI reads it: the gate's when gated, else the platform's run verdict.</summary>
    public string Verdict => Execution.Status == "cancelled" ? "cancelled" : Gate?.Verdict ?? Results.Verdict ?? Execution.Status;

    /// <summary>The scenarios that newly fail compared with the baseline.</summary>
    public IEnumerable<ScenarioComparisonDto> NewFailures =>
        Regression?.Scenarios.Where(s => s.Classification == "new-failure") ?? [];

    public string TargetName(int? ordinal) => ordinal is null or 0
        ? "no-model"
        : Execution.Targets.FirstOrDefault(t => t.Ordinal == ordinal)?.ModelConfiguration ?? $"target-{ordinal}";

    /// <summary>Why a scenario on a target did not pass: per failed or errored item its reason, then its non-passed assertions.</summary>
    public IEnumerable<string> ProblemLines(string scenario, int target)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in Items.Where(i => i.Scenario == scenario && i.TargetOrdinal == target && i.Outcome is "failed" or "errored"))
        {
            var head = $"trial {item.Trial}: {item.Outcome}{(item.FailureCategory is null ? "" : $" ({item.FailureCategory})")}{(item.Reason is null ? "" : $" — {item.Reason}")}";
            if (seen.Add(head[(head.IndexOf(':', StringComparison.Ordinal) + 1)..])) yield return head;
            if (!Details.TryGetValue(ItemKey.Of(item), out var detail)) continue;
            foreach (var a in detail.Assertions.Where(a => a.Outcome != "passed"))
            {
                var line = $"- {a.Assertion} ({a.Type}{(a.Blocking ? "" : ", advisory")}): {a.Outcome}{(a.Message is null ? "" : $" — {a.Message}")}";
                if (seen.Add(line)) yield return line;
            }
        }
    }

    public static string Value(MetricValueDto m) => m.Numerator is { } n && m.Denominator is { } d
        ? $"{m.Value.ToString("P0", CultureInfo.InvariantCulture)} ({n}/{d})"
        : m.Key.EndsWith("-ms", StringComparison.Ordinal) ? $"{m.Value.ToString("0", CultureInfo.InvariantCulture)} ms" : m.Value.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>Reports of a central run (ARCHITECTURE §13): JSON (complete), JUnit XML (CI test tabs), Markdown (PR comments).</summary>
internal static class CentralReports
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>A versioned document (<c>kind: CentralRunReport</c>), not the local <c>report.json</c>: the platform holds the evidence.</summary>
    public static string ToJson(CentralRunReport r) => JsonSerializer.Serialize(Document(r), Json);

    /// <summary>The JSON report as a typed document: its schema is published (<c>schemas/reports/central-run-report.v1.schema.json</c>).</summary>
    public static CentralRunReportDocument Document(CentralRunReport r) => new(
        "CentralRunReport", 1, r.Platform, r.Project, r.Link, r.Execution, r.Results, r.Items,
        [.. r.Details.Values.OrderBy(d => d.Item.Scenario, StringComparer.Ordinal).ThenBy(d => d.Item.TargetOrdinal).ThenBy(d => d.Item.Trial)], r.Gate, r.Regression);

    /// <summary>The serializer options of the JSON report (and of its schema export).</summary>
    public static JsonSerializerOptions JsonOptions => Json;

    /// <summary>
    /// SARIF 2.1.0 of the server as the run met it: the failed conformance rules and the tool lint of the latest completed
    /// discovery of the run's server and environment (item traces need results.read-raw). Empty results without one.
    /// </summary>
    public static string ToSarif(CentralRunReport r, DiscoveryDto? discovery)
    {
        var findings = new List<Reporting.SarifAndHtml.Finding>();
        if (discovery?.Findings is { } f)
        {
            foreach (var rule in f["rules"]?.Deserialize<List<Evaluation.Conformance.RuleResult>>(Evaluation.EvaluationJson.Options) ?? [])
                if (rule.Outcome == Evaluation.Assertions.AssertionOutcome.Failed && rule.RuleId.StartsWith("PROTO", StringComparison.Ordinal))
                    findings.Add(new(rule.RuleId, rule.Level, rule.Message, null, null, null));
            foreach (var lint in f["lint"]?.Deserialize<List<Evaluation.Conformance.LintFinding>>(Evaluation.EvaluationJson.Options) ?? [])
                findings.Add(new(lint.RuleId, lint.Level, lint.Message, null, null, lint.Tool));
        }

        return Reporting.SarifAndHtml.ToSarif([.. findings.DistinctBy(x => (x.RuleId, x.Message, x.Tool)).OrderBy(x => x.RuleId, StringComparer.Ordinal)],
            Orchestration.RunCoordinator.EngineVersion, r.Execution.Server);
    }

    public static string ToJUnit(CentralRunReport r)
    {
        var scenarios = r.Results.Scenarios;
        var suites = new XElement("testsuites",
            new XAttribute("name", "mcp-sentinel"),
            new XAttribute("tests", scenarios.Count),
            new XAttribute("failures", scenarios.Count(s => s.Verdict == "failed")),
            new XAttribute("errors", scenarios.Count(s => s.Verdict is "errored" or "cancelled")),
            new XAttribute("time", Seconds(r.Items.Sum(i => i.DurationMs ?? 0))));
        foreach (var group in scenarios.GroupBy(s => s.TargetOrdinal))
        {
            var target = r.TargetName(group.Key);
            var suite = new XElement("testsuite",
                new XAttribute("name", $"{r.Project}.{target}"),
                new XAttribute("tests", group.Count()),
                new XAttribute("failures", group.Count(s => s.Verdict == "failed")),
                new XAttribute("errors", group.Count(s => s.Verdict is "errored" or "cancelled")),
                new XAttribute("skipped", group.Count(s => s.Verdict == "skipped")),
                new XAttribute("time", Seconds(r.Items.Where(i => i.TargetOrdinal == group.Key).Sum(i => i.DurationMs ?? 0))));
            foreach (var s in group)
            {
                var category = r.Execution.Scenarios.FirstOrDefault(x => x.Key == s.Scenario)?.Category ?? "scenario";
                var testcase = new XElement("testcase",
                    new XAttribute("classname", $"{category}.{target}"),
                    new XAttribute("name", s.Scenario),
                    new XAttribute("time", Seconds(r.Items.Where(i => i.Scenario == s.Scenario && i.TargetOrdinal == s.TargetOrdinal).Sum(i => i.DurationMs ?? 0))));
                var lines = r.ProblemLines(s.Scenario, s.TargetOrdinal).ToList();
                var message = lines.FirstOrDefault() ?? $"{s.Verdict} ({s.Passed}/{s.Trials} trials passed)";
                var detail = $"{s.Verdict}: {s.Passed}/{s.Trials} trials passed ({s.Policy}){(s.Flaky ? ", flaky" : "")}\n{string.Join("\n", lines)}\n{r.Link}";
                testcase.Add(s.Verdict switch
                {
                    "failed" => new XElement("failure", new XAttribute("message", message), new XAttribute("type", "failed"), detail),
                    "errored" or "cancelled" => new XElement("error", new XAttribute("message", message), new XAttribute("type", s.Verdict), detail),
                    "skipped" => new XElement("skipped", new XAttribute("message", message)),
                    _ => new XElement("system-out", detail),
                });
                suite.Add(testcase);
            }

            suites.Add(suite);
        }

        if (r.Gate is { } gate)
        {
            // The gate as one suite: a failed blocking rule is a failure, a blocking rule without data an error (inconclusive).
            var rules = gate.Rules;
            var suite = new XElement("testsuite",
                new XAttribute("name", $"{r.Project}.quality-gate"),
                new XAttribute("tests", rules.Count),
                new XAttribute("failures", rules.Count(x => x.Blocking && x.Status == "failed")),
                new XAttribute("errors", rules.Count(x => x.Blocking && x.Status == "unavailable")),
                new XAttribute("time", "0.000"));
            foreach (var rule in rules)
            {
                var text = $"{rule.Condition} ({rule.Scope}{(rule.Blocking ? "" : ", advisory")}): {rule.Status}{(rule.Actual is { } a ? $", actual {a.ToString("0.####", CultureInfo.InvariantCulture)}" : "")}" +
                           $"{(string.IsNullOrEmpty(rule.Detail) ? "" : $" — {rule.Detail}")}\n{gate.Policy} v{gate.PolicyVersion}: {gate.Verdict} — {gate.Reason}\n{r.Link}";
                var testcase = new XElement("testcase", new XAttribute("classname", "quality-gate"), new XAttribute("name", rule.Id), new XAttribute("time", "0.000"));
                testcase.Add((rule.Blocking, rule.Status) switch
                {
                    (true, "failed") => new XElement("failure", new XAttribute("message", text.Split('\n')[0]), new XAttribute("type", "gate-failed"), text),
                    (true, "unavailable") => new XElement("error", new XAttribute("message", text.Split('\n')[0]), new XAttribute("type", "gate-inconclusive"), text),
                    _ => new XElement("system-out", text),
                });
                suite.Add(testcase);
            }

            suites.Add(suite);
            suites.SetAttributeValue("tests", (int)suites.Attribute("tests")! + rules.Count);
            suites.SetAttributeValue("failures", (int)suites.Attribute("failures")! + rules.Count(x => x.Blocking && x.Status == "failed"));
            suites.SetAttributeValue("errors", (int)suites.Attribute("errors")! + rules.Count(x => x.Blocking && x.Status == "unavailable"));
        }

        var document = new XDocument(new XDeclaration("1.0", "utf-8", null), suites);
        return document.Declaration + Environment.NewLine + document;
    }

    public static string ToMarkdown(CentralRunReport r)
    {
        var verdict = r.Verdict;
        var icon = verdict switch { "passed" => "✅", "failed" => "❌", _ => "⚠️" };
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"## {icon} MCP TestLab — central run {(r.Gate is null ? "" : "quality gate ")}{verdict}");
        sb.AppendLine();
        if (r.Gate is { } g)
            sb.AppendLine(CultureInfo.InvariantCulture, $"Quality gate `{Cell(g.Policy)}` v{g.PolicyVersion}: {g.Reason}  ");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Run verdict: {r.Results.Verdict ?? r.Execution.Status} — {r.Results.VerdictReason ?? r.Execution.VerdictReason ?? "No verdict."}  ");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Server `{r.Execution.Server}` · environment `{r.Execution.Environment}` · manifest `{r.Execution.ManifestHash}` · [execution]({r.Link})");
        sb.AppendLine();
        sb.AppendLine("| Scenario | Model | Verdict | Trials passed | Pass rate (95 % CI) |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var s in r.Results.Scenarios)
        {
            var rate = s.PassRate is { } p
                ? $"{p.ToString("P0", CultureInfo.InvariantCulture)} ({s.WilsonLow?.ToString("P0", CultureInfo.InvariantCulture)}–{s.WilsonHigh?.ToString("P0", CultureInfo.InvariantCulture)}){(s.Flaky ? " · flaky" : "")}"
                : "n/a";
            sb.AppendLine(CultureInfo.InvariantCulture, $"| `{Cell(s.Scenario)}` | {Cell(s.ModelConfiguration ?? "—")} | {s.Verdict} | {s.Passed}/{s.Trials} | {rate} |");
        }

        foreach (var t in r.Results.Metrics.Where(m => m.Scope == "target").GroupBy(m => m.TargetOrdinal))
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"### Metrics — {Cell(r.TargetName(t.Key))}");
            sb.AppendLine();
            sb.AppendLine("| Metric | Value |");
            sb.AppendLine("|---|---|");
            foreach (var m in t) sb.AppendLine(CultureInfo.InvariantCulture, $"| {m.Key} | {CentralRunReport.Value(m)} (n={m.Samples}) |");
        }

        if (r.Gate is { } gate)
        {
            sb.AppendLine();
            sb.AppendLine("### Quality gate");
            sb.AppendLine();
            sb.AppendLine("| Rule | Condition | Scope | Severity | Result | Actual |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (var rule in gate.Rules)
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"| `{Cell(rule.Id)}` | `{Cell(rule.Condition)}` | {rule.Scope} | {(rule.Blocking ? "blocking" : "advisory")} | {rule.Status} | {(rule.Actual is { } a ? a.ToString("0.####", CultureInfo.InvariantCulture) : "—")} |");
        }

        if (r.Regression is { } reg)
        {
            var c = reg.Counts;
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"### Regression — baseline [{reg.BaselineExecution}]({Cell(r.Link[..(r.Link.LastIndexOf('/') + 1)])}{reg.BaselineExecution})");
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"{Cell(reg.Comparability.Statement)}  ");
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"{c.NewFailures} new failure(s) ({c.SignificantNewFailures} significant) · {c.Resolved} resolved · {c.PersistentFailures} persistent · {c.Stable} stable · {c.TestChanged} test changed · {c.Added} added · {c.Removed} removed · {c.BreakingCatalogChanges} breaking catalog change(s)");
            foreach (var s in r.NewFailures)
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"- new failure `{Cell(s.Scenario)}`{(s.Target is null ? "" : $" [{Cell(s.Target)}]")}: {s.Confidence} — {Cell(s.Note)}");
        }

        var problems = r.Results.Scenarios.Where(s => s.Verdict is "failed" or "errored").ToList();
        if (problems.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### Details");
            foreach (var s in problems)
            {
                sb.AppendLine();
                sb.AppendLine(CultureInfo.InvariantCulture, $"**`{Cell(s.Scenario)}`**{(s.ModelConfiguration is null ? "" : $" [{Cell(s.ModelConfiguration)}]")} — {s.Verdict}");
                foreach (var line in r.ProblemLines(s.Scenario, s.TargetOrdinal))
                    sb.AppendLine(CultureInfo.InvariantCulture, $"- {Cell(line.TrimStart('-', ' '))}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("_Results apply only to the listed model configurations and agent profiles; they do not imply compatibility with other models or MCP hosts._");
        return sb.ToString();
    }

    /// <summary>
    /// A self-contained HTML page for people: no scripts, no external resources, every platform text encoded. The same
    /// content as the Markdown summary, with the gate, regression, results per target, metrics and problem details.
    /// </summary>
    public static string ToHtml(CentralRunReport r)
    {
        static string E(string? text) => System.Net.WebUtility.HtmlEncode(text ?? "");
        var sb = new StringBuilder();
        var verdict = r.Verdict;
        sb.Append(CultureInfo.InvariantCulture, $$"""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8"><title>MCP TestLab — central run {{E(verdict)}}</title>
            <style>
            body{font-family:system-ui,sans-serif;margin:2rem;max-width:72rem;color:#1b1b1b}
            table{border-collapse:collapse;margin:.5rem 0 1.5rem}th,td{border:1px solid #c8c8c8;padding:.25rem .5rem;text-align:left;vertical-align:top}
            th{background:#f3f3f3}.passed{color:#0b6a0b}.failed{color:#a4262c}.other{color:#8a5300}.muted{color:#5f5f5f}
            </style></head><body>
            <h1>MCP TestLab — central run <span class="{{(verdict == "passed" ? "passed" : verdict == "failed" ? "failed" : "other")}}">{{E((r.Gate is null ? "" : "quality gate ") + verdict)}}</span></h1>
            <p>Server <code>{{E(r.Execution.Server)}}</code> · environment <code>{{E(r.Execution.Environment)}}</code> · manifest <code>{{E(r.Execution.ManifestHash)}}</code> · <a href="{{E(r.Link)}}">execution on the platform</a></p>
            <p>Run verdict: {{E(r.Results.Verdict ?? r.Execution.Status)}} — {{E(r.Results.VerdictReason ?? r.Execution.VerdictReason ?? "No verdict.")}}</p>

            """);
        if (r.Gate is { } g)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<h2>Quality gate {E(g.Policy)} v{g.PolicyVersion}: {E(g.Verdict)}</h2><p>{E(g.Reason)}</p>\n");
            sb.Append("<table><tr><th>Rule</th><th>Condition</th><th>Scope</th><th>Severity</th><th>Result</th><th>Actual</th></tr>\n");
            foreach (var rule in g.Rules)
                sb.Append(CultureInfo.InvariantCulture,
                    $"<tr><td>{E(rule.Id)}</td><td><code>{E(rule.Condition)}</code></td><td>{E(rule.Scope)}</td><td>{(rule.Blocking ? "blocking" : "advisory")}</td><td>{E(rule.Status)}</td><td>{(rule.Actual is { } a ? a.ToString("0.####", CultureInfo.InvariantCulture) : "—")}</td></tr>\n");
            sb.Append("</table>\n");
        }

        if (r.Regression is { } reg)
        {
            var c = reg.Counts;
            sb.Append(CultureInfo.InvariantCulture, $"<h2>Regression against {E(reg.BaselineExecution.ToString())}</h2><p>{(reg.Comparability.Confounded ? "<strong>Confounded comparison.</strong> " : "")}{E(reg.Comparability.Statement)}</p>\n");
            sb.Append(CultureInfo.InvariantCulture, $"<p>{c.NewFailures} new failure(s) ({c.SignificantNewFailures} significant) · {c.Resolved} resolved · {c.PersistentFailures} persistent · {c.Stable} stable · {c.TestChanged} test changed · {c.BreakingCatalogChanges} breaking catalog change(s)</p>\n<ul>\n");
            foreach (var s in r.NewFailures) sb.Append(CultureInfo.InvariantCulture, $"<li>new failure <code>{E(s.Scenario)}</code>{(s.Target is null ? "" : $" [{E(s.Target)}]")}: {E(s.Confidence)} — {E(s.Note)}</li>\n");
            sb.Append("</ul>\n");
        }

        sb.Append("<h2>Scenarios</h2><table><tr><th>Scenario</th><th>Model</th><th>Verdict</th><th>Trials passed</th><th>Pass rate (95 % CI)</th></tr>\n");
        foreach (var s in r.Results.Scenarios)
        {
            var rate = s.PassRate is { } p
                ? $"{p.ToString("P0", CultureInfo.InvariantCulture)} ({s.WilsonLow?.ToString("P0", CultureInfo.InvariantCulture)}–{s.WilsonHigh?.ToString("P0", CultureInfo.InvariantCulture)}){(s.Flaky ? " · flaky" : "")}"
                : "n/a";
            sb.Append(CultureInfo.InvariantCulture,
                $"<tr><td><code>{E(s.Scenario)}</code> {E(s.Title)}</td><td>{E(s.ModelConfiguration ?? "—")}</td><td class=\"{(s.Verdict == "passed" ? "passed" : s.Verdict == "failed" ? "failed" : "other")}\">{E(s.Verdict)}</td><td>{s.Passed}/{s.Trials}</td><td>{E(rate)}</td></tr>\n");
        }

        sb.Append("</table>\n");
        foreach (var t in r.Results.Metrics.Where(m => m.Scope == "target").GroupBy(m => m.TargetOrdinal))
        {
            sb.Append(CultureInfo.InvariantCulture, $"<h3>Metrics — {E(r.TargetName(t.Key))}</h3><table><tr><th>Metric</th><th>Value</th></tr>\n");
            foreach (var m in t) sb.Append(CultureInfo.InvariantCulture, $"<tr><td>{E(m.Key)}</td><td>{E(CentralRunReport.Value(m))} (n={m.Samples})</td></tr>\n");
            sb.Append("</table>\n");
        }

        var problems = r.Results.Scenarios.Where(s => s.Verdict is "failed" or "errored").ToList();
        if (problems.Count > 0)
        {
            sb.Append("<h2>Details</h2>\n");
            foreach (var s in problems)
            {
                sb.Append(CultureInfo.InvariantCulture, $"<h3><code>{E(s.Scenario)}</code>{(s.ModelConfiguration is null ? "" : $" [{E(s.ModelConfiguration)}]")} — {E(s.Verdict)}</h3><ul>\n");
                foreach (var line in r.ProblemLines(s.Scenario, s.TargetOrdinal)) sb.Append(CultureInfo.InvariantCulture, $"<li>{E(line.TrimStart('-', ' '))}</li>\n");
                sb.Append("</ul>\n");
            }
        }

        sb.Append("<p class=\"muted\">Results apply only to the listed model configurations and agent profiles. They do not imply compatibility with other models, versions or MCP hosts.</p>\n</body></html>\n");
        return sb.ToString();
    }

    private static string Seconds(long ms) => (ms / 1000.0).ToString("0.000", CultureInfo.InvariantCulture);

    /// <summary>Server and model text in a Markdown table: pipes and line breaks would break the table.</summary>
    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
}
