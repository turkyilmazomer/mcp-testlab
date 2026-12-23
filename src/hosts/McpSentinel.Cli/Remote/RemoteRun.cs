using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Executions;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Cli.Remote;

/// <summary>What <c>sentinel run --remote</c> sends and how it waits.</summary>
internal sealed record RemoteRunOptions
{
    public required LoadedProject Project { get; init; }
    /// <summary>Local scenario files; empty when <see cref="Suite"/> or <see cref="Dataset"/> names a platform source.</summary>
    public required IReadOnlyList<(LoadedScenario Scenario, string Text)> Scenarios { get; init; }

    public string? Suite { get; init; }
    public string? Dataset { get; init; }
    public string? DatasetVersion { get; init; }
    public string? Platform { get; init; }
    public string? Environment { get; init; }
    public IReadOnlyList<string>? Models { get; init; }
    public int? Trials { get; init; }
    public double? MaxErrorRate { get; init; }
    public string? ServerVersion { get; init; }

    /// <summary>Key of a quality gate policy of the platform project (a dataset's own gate cannot be replaced).</summary>
    public string? Gate { get; init; }

    /// <summary>A central run's execution id, or for a dataset a baseline tag.</summary>
    public string? Baseline { get; init; }

    public bool Wait { get; init; }
    public required IReadOnlyList<(string Format, string Path)> Reports { get; init; }
}

/// <summary>
/// A central run (ARCHITECTURE §13, USER-WORKFLOWS §6): the platform's workers execute the scenarios and the platform's
/// finalizer decides the verdict; the CLI only submits, waits and reports. Its result is release evidence, unlike a local run.
/// </summary>
internal static class RemoteRun
{
    private const int MaxDetails = 25;
    private const int MaxConsecutivePollFailures = 30;

    public static async Task<int> RunAsync(RemoteRunOptions o, CliHost host, TextWriter output, TextWriter error, CancellationToken ct)
    {
        if (o.Reports.Count > 0 && !o.Wait) return Fail(error, ExitCodes.InvalidInput, "--report needs --wait: reports are written when the run has finished.");

        if (PlatformConnection.Resolve(o.Project, o.Platform, host, error, out var exit) is not { } connection) return exit;
        var (platform, projectKey) = (connection.Platform, connection.Project);

        var platformSource = o.Suite is not null || o.Dataset is not null;
        var servers = o.Scenarios.Select(s => s.Scenario.Document.Spec.Server).Distinct(StringComparer.Ordinal).ToList();
        if (!platformSource && servers.Count != 1)
            return Fail(error, ExitCodes.InvalidInput, $"A central run targets one server; these scenarios target {string.Join(", ", servers)}. Run them separately.");
        var scenarioEnvironments = o.Scenarios.Select(s => s.Scenario.Document.Spec.Environment).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var environment = o.Environment ?? (scenarioEnvironments.Count == 1 ? scenarioEnvironments[0] : null) ?? o.Project.Document.Defaults.Environment;
        if (environment is null) return Fail(error, ExitCodes.InvalidInput, "No environment selected: pass --env or set defaults.environment in sentinel.yaml.");
        // A platform source's categories are known only to the platform: it uses the models for its agentic scenarios, if any.
        var agentic = platformSource || o.Scenarios.Any(s => s.Scenario.Document.Metadata.Category == ScenarioCategory.Agentic);
        var models = agentic ? o.Models ?? o.Project.Document.Defaults.Models : null;
        if (!agentic && o.Models is { Count: > 0 }) output.WriteLine("note: no scenario is agentic; --models is not sent.");
        if (o.Project.Document.Defaults.Gates is not null && o.Gate is null)
            output.WriteLine("note: defaults.gates is a local file and does not gate central runs: the platform applies the dataset's gate, --gate KEY, or the project's default policy.");

        SentinelCli.PrintCentralRunHeader(output, connection, platformSource ? null : servers[0],
            o.Suite is not null ? $"suite {o.Suite}" : o.Dataset is not null ? $"dataset {o.Dataset}{(o.DatasetVersion is null ? "" : $"@{o.DatasetVersion}")}" : null,
            environment, models, o.Scenarios.Count);
        var request = new CreateExecutionRequest(platformSource ? null : servers[0], environment, platformSource ? null : [.. o.Scenarios.Select(s => s.Text)],
            models is { Count: > 0 } ? models : null, null, o.Trials, Trigger(host), CiContext(host, o.ServerVersion))
        {
            MaxErrorRate = o.MaxErrorRate, Suite = o.Suite, Dataset = o.Dataset, DatasetVersion = o.DatasetVersion, Gate = o.Gate, Baseline = o.Baseline,
        };
        var api = connection.Api(host);

        ExecutionDto execution;
        try
        {
            execution = await api.CreateAsync(request, Guid.NewGuid().ToString("N"), ct).ConfigureAwait(false);
        }
        catch (PlatformException ex)
        {
            return Fail(error, ex.ExitCode, $"Could not start the central run: {ex.Message}");
        }
        catch (Exception ex) when (PlatformApi.Transient(ex))
        {
            return SentinelCli.PlatformUnreachable(error, platform, ex);
        }

        var link = new Uri(platform, $"projects/{Uri.EscapeDataString(projectKey)}/executions/{execution.Id}");
        var what = execution.Source switch
        {
            { Kind: "suite" } src => $" of suite {src.Key}",
            { Kind: "dataset" } src => $" of dataset {src.Key} v{src.Version}{(src.Label is null ? "" : $" ({src.Label})")}",
            _ => "",
        };
        output.WriteLine($"Central run {execution.Id}{what} on {execution.Server}/{environment}: {execution.Counters.Total} item(s), {execution.Scenarios.Count} scenario(s).");
        if (execution.Source is { Kind: "suite", AllApproved: false })
            output.WriteLine("note: the suite resolved to versions that are not all approved; this run is not release evidence.");
        if (execution.Gate is { } pinned)
            output.WriteLine($"Quality gate: {pinned.Policy} v{pinned.Version} ({pinned.Source switch { "dataset" => "the dataset's gate", "project" => "the project default", _ => "requested" }}).");
        if (execution.Baseline is { } against)
            output.WriteLine($"Baseline: {against.Execution}{(against.Tag is null ? "" : $" (dataset baseline '{against.Tag}')")}.");
        output.WriteLine($"  {link}");
        if (!o.Wait) return ExitCodes.Passed;

        try
        {
            execution = await WaitAsync(api, execution, host.PollInterval, output, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The pipeline was cancelled: nobody will read this run's result, so it should not keep the workers busy.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                await api.CancelAsync(execution.Id, timeout.Token).ConfigureAwait(false);
                error.WriteLine($"Cancelled; the central run {execution.Id} was asked to stop.");
            }
            catch (Exception ex) when (ex is PlatformException or HttpRequestException or OperationCanceledException)
            {
                error.WriteLine($"Cancelled; could not stop the central run {execution.Id}: {ex.Message}");
            }

            return ExitCodes.Cancelled;
        }
        catch (PlatformException ex)
        {
            return Fail(error, ex.ExitCode, $"Stopped waiting for {execution.Id} (it may still be running): {ex.Message}");
        }

        var report = await ReportAsync(api, platform, projectKey, link, execution, ct).ConfigureAwait(false);
        PrintSummary(report, output);
        await WriteReportsAsync(api, report, o.Reports, output, ct).ConfigureAwait(false);

        return ExitCode(execution);
    }

    /// <summary>Everything a finished central run's reports show, read from the platform (results.read; no raw traces).</summary>
    internal static async Task<CentralRunReport> ReportAsync(PlatformApi api, Uri platform, string projectKey, Uri link, ExecutionDto execution, CancellationToken ct)
    {
        var results = await api.ResultsAsync(execution.Id, ct).ConfigureAwait(false);
        var items = await api.ItemsAsync(execution.Id, ct).ConfigureAwait(false);
        var details = new Dictionary<ItemKey, ExecutionItemDetailDto>();
        foreach (var item in items.Where(i => i.Outcome is "failed" or "errored").Take(MaxDetails))
            details[ItemKey.Of(item)] = await api.ItemAsync(execution.Id, item, ct).ConfigureAwait(false);
        var gate = execution.GateVerdict is null ? null : (await api.GateAsync(execution.Id, ct).ConfigureAwait(false)).FirstOrDefault();
        var regression = execution.Baseline is null ? null : (await api.RegressionAsync(execution.Id, ct).ConfigureAwait(false)).FirstOrDefault();
        return new CentralRunReport(platform.ToString(), projectKey, link.ToString(), execution, results, items, details) { Gate = gate, Regression = regression };
    }

    /// <summary>
    /// Writes json | junit | md | html | sarif. SARIF carries the conformance rules and tool lint of the server's latest
    /// completed discovery in the run's environment (item traces need results.read-raw, which CI tokens do not have).
    /// </summary>
    internal static async Task WriteReportsAsync(PlatformApi api, CentralRunReport report, IReadOnlyList<(string Format, string Path)> specs, TextWriter output,
        CancellationToken ct)
    {
        foreach (var (format, path) in specs)
        {
            var content = format switch
            {
                "json" => CentralReports.ToJson(report),
                "junit" => CentralReports.ToJUnit(report),
                "html" => CentralReports.ToHtml(report),
                "sarif" => CentralReports.ToSarif(report, (await api.DiscoveriesAsync(report.Execution.Server, ct).ConfigureAwait(false))
                    .FirstOrDefault(d => d.Status == "completed" && d.Environment == report.Execution.Environment)),
                _ => CentralReports.ToMarkdown(report),
            };
            if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir) Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(path, content, ct).ConfigureAwait(false);
            output.WriteLine($"Written {format} report: {path}");
        }
    }

    /// <summary>Polls with the execution's ETag (304 while nothing changed) until it is completed, failed or cancelled.</summary>
    private static async Task<ExecutionDto> WaitAsync(PlatformApi api, ExecutionDto execution, TimeSpan interval, TextWriter output, CancellationToken ct)
    {
        var etag = execution.ETag;
        var failures = 0;
        var shown = "";
        while (!Terminal(execution.Status))
        {
            await Task.Delay(interval, ct).ConfigureAwait(false);
            try
            {
                var (changed, current) = await api.GetAsync(execution.Id, etag, ct).ConfigureAwait(false);
                failures = 0;
                etag = current;
                if (changed is null) continue;
                execution = changed;
            }
            catch (Exception ex) when (PlatformApi.Transient(ex) && !ct.IsCancellationRequested)
            {
                // An Api restart or a load balancer hiccup must not fail a long pipeline run; a lasting outage does.
                if (++failures >= MaxConsecutivePollFailures) throw new PlatformException(ExitCodes.PlatformUnreachable, ex.Message);
                continue;
            }

            var c = execution.Counters;
            var line = $"{execution.Status}: {c.Completed}/{c.Total} done ({c.Passed} passed, {c.Failed} failed, {c.Errored} errored)";
            if (line != shown) output.WriteLine($"  … {line}");
            shown = line;
        }

        return execution;
    }

    internal static bool Terminal(string status) => status is "completed" or "failed" or "cancelled";

    /// <summary>
    /// ARCHITECTURE §12, as for a local run: with a gate the gate decides (1 = failed, 2 = inconclusive), otherwise the
    /// platform's run verdict; a run cancelled on the platform is 130 like a local cancel.
    /// </summary>
    private static int ExitCode(ExecutionDto e) => e.Status == "cancelled"
        ? ExitCodes.Cancelled
        : (e.GateVerdict ?? e.Verdict) switch { "passed" => ExitCodes.Passed, "failed" => ExitCodes.Failed, _ => ExitCodes.Errored };

    private static string Trigger(CliHost host) =>
        new[] { "CI", "TF_BUILD", "JENKINS_URL", "GITLAB_CI", "GITHUB_ACTIONS" }.Any(v => !string.IsNullOrEmpty(host.Environment(v))) ? "ci" : "cli";

    /// <summary>Where the run came from, from the CI system's standard variables (never secrets: ids, a commit, a version label).</summary>
    private static JsonObject? CiContext(CliHost host, string? serverVersion)
    {
        string? First(params string[] names) => names.Select(host.Environment).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        var context = new JsonObject();
        if (serverVersion is not null) context["serverVersion"] = serverVersion;
        if (First("GITHUB_SHA", "CI_COMMIT_SHA", "BUILD_SOURCEVERSION", "GIT_COMMIT") is { } commit) context["commit"] = commit;
        if (First("GITHUB_RUN_ID", "CI_PIPELINE_ID", "BUILD_BUILDID", "BUILD_NUMBER") is { } build) context["build"] = build;
        if (First("GITHUB_REF_NAME", "CI_COMMIT_REF_NAME", "BUILD_SOURCEBRANCHNAME", "GIT_BRANCH") is { } branch) context["branch"] = branch;
        return context.Count == 0 ? null : context;
    }

    private static void PrintSummary(CentralRunReport r, TextWriter output)
    {
        output.WriteLine();
        if (r.Execution.Status == "cancelled") output.WriteLine("The central run was cancelled.");
        foreach (var s in r.Results.Scenarios)
        {
            var rate = s.PassRate is { } p ? $" pass rate {p:P0} [{s.WilsonLow:P0}–{s.WilsonHigh:P0}]" : "";
            output.WriteLine($"{Mark(s.Verdict)} {s.Scenario}{(s.ModelConfiguration is null ? "" : $" [{s.ModelConfiguration}]")}: {s.Verdict} ({s.Passed}/{s.Trials}){rate}{(s.Flaky ? " flaky" : "")}");
            foreach (var line in r.ProblemLines(s.Scenario, s.TargetOrdinal).Take(6)) output.WriteLine($"    {line}");
        }

        output.WriteLine();
        foreach (var t in r.Results.Metrics.Where(m => m.Scope == "target").GroupBy(m => m.TargetOrdinal))
            output.WriteLine($"[{r.TargetName(t.Key)}] {string.Join(" · ", t.Select(m => $"{m.Key} {CentralRunReport.Value(m)}"))}");
        if (r.Regression is { } reg)
        {
            output.WriteLine();
            output.WriteLine($"Regression against {reg.BaselineExecution}: {reg.Comparability.Statement}");
            var c = reg.Counts;
            output.WriteLine($"  {c.NewFailures} new failure(s) ({c.SignificantNewFailures} significant), {c.Resolved} resolved, {c.PersistentFailures} persistent, " +
                             $"{c.Stable} stable, {c.TestChanged} test changed, {c.BreakingCatalogChanges} breaking catalog change(s)");
            foreach (var s in r.NewFailures)
                output.WriteLine($"  ✘ new failure {s.Scenario}{(s.Target is null ? "" : $" [{s.Target}]")}: {s.Confidence} — {s.Note}");
        }
        else if (r.Execution.Baseline is not null)
        {
            output.WriteLine();
            output.WriteLine($"Regression against {r.Execution.Baseline.Execution}: no comparison was stored (see the execution on the platform).");
        }

        if (r.Gate is { } gate)
        {
            output.WriteLine();
            output.WriteLine($"Quality gate {gate.Policy} v{gate.PolicyVersion}: {gate.Verdict} — {gate.Reason}");
            foreach (var rule in gate.Rules)
            {
                var actual = rule.Actual is { } a ? $" (actual {a.ToString("0.####", CultureInfo.InvariantCulture)})" : "";
                output.WriteLine($"  {(rule.Status == "passed" ? "✔" : rule.Blocking ? "✘" : "-")} {rule.Id}: {rule.Condition} {rule.Status}{actual}{(rule.Blocking ? "" : " [advisory]")}");
            }
        }

        output.WriteLine($"Result: {r.Results.Verdict ?? r.Execution.Status} — {r.Results.VerdictReason ?? r.Execution.VerdictReason ?? "no verdict"}");
        if (r.Gate is not null) output.WriteLine($"Gate: {r.Gate.Verdict} (decides the exit code)");
        output.WriteLine($"Execution: {r.Link}");
    }

    private static string Mark(string verdict) => verdict switch { "passed" => "✔", "failed" => "✘", "skipped" => "-", _ => "!" };

    private static int Fail(TextWriter error, int code, string message)
    {
        error.WriteLine(message);
        return code;
    }
}
