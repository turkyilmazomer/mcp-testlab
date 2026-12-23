using System.Text.Json.Nodes;
using System.Xml.Linq;
using McpSentinel.Cli.Reporting;
using McpSentinel.Tests.Shared;

namespace McpSentinel.Cli.Tests;

/// <summary>M1 acceptance criterion 5: exit codes for pass, failure, execution error and invalid input — via real commands.</summary>
[Collection(CliProcess.Name)]
public sealed class CliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sentinel-cli-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public CliTests()
    {
        var script = Path.Combine(Fixtures.RepoRoot, "samples", "scenarios", "models", "inventory.script.yaml");
        File.WriteAllText(Path.Combine(_dir, "bad.script.yaml"), """
            rules:
              - when: { turn: 1 }
                respond: { toolCalls: [ { name: adjust_stock, arguments: { sku: X, warehouse: IST, delta: 1 } } ] }
              - respond: { text: "done" }
            """);
        File.WriteAllText(Path.Combine(_dir, "sentinel.yaml"), $$"""
            apiVersion: sentinel/v1
            kind: Project
            metadata: { project: cli-test }
            servers:
              - key: inventory
                environments:
                  modern: { transport: stdio, command: dotnet, args: ["{{Fixtures.Dll(Fixtures.Modern)}}", --stdio] }
                  needs-secret: { transport: stdio, command: dotnet, args: ["{{Fixtures.Dll(Fixtures.Modern)}}", --stdio], env: { API_TOKEN: "${secret:CLI_TEST_TOKEN_NOT_SET}" } }
              - key: raw
                environments:
                  modern: { transport: stdio, command: dotnet, args: ["{{Fixtures.Dll(Fixtures.Raw)}}", --fault, duplicate-tools] }
            models:
              - { key: good, provider: scripted, model: good, script: "{{script}}" }
              - { key: bad, provider: scripted, model: bad, script: bad.script.yaml }
              - { key: offline, provider: openai-compatible, endpoint: "http://127.0.0.1:9/v1", model: none }
            defaults: { environment: modern, models: [good] }
            """);
        Directory.CreateDirectory(Path.Combine(_dir, "scenarios"));
        File.Copy(Path.Combine(Fixtures.RepoRoot, "samples", "scenarios", "inventory", "lookup-stock-by-sku.yaml"), Path.Combine(_dir, "scenarios", "lookup.yaml"));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private Task<(int Code, string Out, string Err)> Sentinel(params string[] args) => SentinelAs(Remote.CliHost.Default, args);

    private async Task<(int Code, string Out, string Err)> SentinelAs(Remote.CliHost host, params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var previous = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(_dir);
        try
        {
            var code = await SentinelCli.InvokeAsync(args, o, e, host, Ct);
            return (code, o.ToString(), e.ToString());
        }
        finally
        {
            Directory.SetCurrentDirectory(previous);
        }
    }

    /// <summary>
    /// The published report schemas (schemas/reports/) are exactly what the report types export, and are valid 2020-12
    /// schemas. SENTINEL_UPDATE_SCHEMAS=1 rewrites the files after an intended change.
    /// </summary>
    [Fact]
    public async Task Published_report_schemas_match_the_report_types()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "schemas", "sentinel-v1"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var reports = Path.Combine(directory!.FullName, "schemas", "reports");
        foreach (var (file, exported) in new[] { (ReportSchemas.CentralRunReportFile, ReportSchemas.CentralRunReport()), (ReportSchemas.RunReportFile, ReportSchemas.RunReport()) })
        {
            var path = Path.Combine(reports, file);
            if (Environment.GetEnvironmentVariable("SENTINEL_UPDATE_SCHEMAS") == "1")
            {
                Directory.CreateDirectory(reports);
                await File.WriteAllTextAsync(path, exported, Ct);
            }

            Assert.True(File.Exists(path), $"{path} is missing: run with SENTINEL_UPDATE_SCHEMAS=1");
            Assert.Equal(exported, await File.ReadAllTextAsync(path, Ct));
            Assert.Empty(Scenarios.Json.JsonSchemaValidator.ValidateSchemaDocument(JsonNode.Parse(exported)));
        }
    }

    [Fact]
    public async Task Validate_returns_0_for_valid_files()
    {
        var (code, output, _) = await Sentinel("validate", ".");
        Assert.Equal(ExitCodes.Passed, code);
        Assert.Contains("0 error(s)", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_returns_3_and_positions_for_invalid_files()
    {
        await File.WriteAllTextAsync(Path.Combine(_dir, "scenarios", "broken.yaml"), "apiVersion: sentinel/v1\nkind: Scenario\nmetadata: { key: x }\n", Ct);
        var (code, output, _) = await Sentinel("validate", "scenarios");
        Assert.Equal(ExitCodes.InvalidInput, code);
        Assert.Contains("broken.yaml(", output, StringComparison.Ordinal);
        Assert.Contains("Missing required field", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_returns_0_when_everything_passes_and_writes_reports()
    {
        var (code, output, err) = await Sentinel("run", "scenarios", "--trials", "1", "--report", "junit:out/junit.xml", "--report", "json:out/report.json", "--report", "md:out/summary.md");
        Assert.True(code == ExitCodes.Passed, output + err);
        var junit = XDocument.Load(Path.Combine(_dir, "out", "junit.xml"));
        Assert.Equal("1", junit.Root!.Attribute("tests")!.Value);
        var report = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(_dir, "out", "report.json"), Ct));
        Assert.Equal("sentinel-run-report/v1", report!["schemaVersion"]!.GetValue<string>());
        using var schema = Scenarios.Json.JsonSchemaValidator.Compile(ReportSchemas.RunReport());
        Assert.Empty(schema.Validate(report));   // the published schema describes what run writes
        Assert.Contains("MCP TestLab — Passed", await File.ReadAllTextAsync(Path.Combine(_dir, "out", "summary.md"), Ct), StringComparison.Ordinal);
        Assert.True(Directory.EnumerateFiles(Path.Combine(_dir, ".sentinel", "runs"), "report.json", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public async Task Run_returns_1_when_a_scenario_fails()
    {
        var (code, output, _) = await Sentinel("run", "scenarios", "--trials", "1", "--models", "bad", "--report", "junit:junit.xml");
        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("Failed", output, StringComparison.Ordinal);
        Assert.NotNull(XDocument.Load(Path.Combine(_dir, "junit.xml")).Descendants("failure").SingleOrDefault());
    }

    [Fact]
    public async Task Run_returns_2_when_scenarios_cannot_be_evaluated()
    {
        // Provider unreachable → infrastructure error → Errored (never Failed).
        var (code, output, _) = await Sentinel("run", "scenarios", "--trials", "1", "--models", "offline");
        Assert.Equal(ExitCodes.Errored, code);
        Assert.Contains("could not be evaluated", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_tolerates_errors_within_the_allowed_rate() =>
        Assert.Equal(ExitCodes.Passed, (await Sentinel("run", "scenarios", "--trials", "1", "--models", "good", "offline", "--max-error-rate", "0.5")).Code);

    [Theory]
    [InlineData("--env", "missing-env")]
    [InlineData("--env", "needs-secret")]
    [InlineData("--report", "pdf:x.pdf")]
    public async Task Run_returns_3_for_configuration_errors(string option, string value)
    {
        var (code, _, err) = await Sentinel("run", "scenarios", "--trials", "1", option, value);
        Assert.Equal(ExitCodes.InvalidInput, code);
        Assert.False(string.IsNullOrWhiteSpace(err));
    }

    [Fact]
    public async Task Discover_reports_conformance_and_fails_on_violations()
    {
        var (ok, okOut, _) = await Sentinel("discover", "--server", "inventory");
        Assert.Equal(ExitCodes.Passed, ok);
        Assert.Contains("era modern", okOut, StringComparison.Ordinal);
        Assert.Contains("get_stock", okOut, StringComparison.Ordinal);

        var (bad, badOut, _) = await Sentinel("discover", "--server", "raw", "--out", "discovery.json");
        Assert.Equal(ExitCodes.Failed, bad);
        Assert.Contains("✘ PROTO-TL-004", badOut, StringComparison.Ordinal);
        Assert.NotNull(JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(_dir, "discovery.json"), Ct))!["rules"]);
    }

    [Fact]
    public async Task Output_is_locale_independent()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
        try
        {
            var (_, output, _) = await Sentinel("run", "scenarios", "--trials", "1");
            Assert.Contains("100.0 %", output, StringComparison.Ordinal);
            Assert.DoesNotContain("%100,0", output, StringComparison.Ordinal);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }
    // ------------------------------------------------------------------ M2.3: regression and quality gates

    private async Task<string> Gate(string name, string rules)
    {
        var path = Path.Combine(_dir, "gates", name + ".yaml");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, $"apiVersion: sentinel/v1\nkind: QualityGatePolicy\nmetadata: {{ key: {name} }}\nspec:\n  rules:\n{rules}\n", Ct);
        return path;
    }

    [Fact]
    public async Task Compare_of_a_report_with_itself_finds_no_change()
    {
        Assert.Equal(ExitCodes.Passed, (await Sentinel("run", "scenarios", "--trials", "1", "--report", "json:base.json")).Code);
        var (code, output, err) = await Sentinel("compare", "base.json", "base.json", "--report", "md:compare.md");
        Assert.True(code == ExitCodes.Passed, output + err);
        Assert.Contains("No primary dimension differs", output, StringComparison.Ordinal);
        Assert.Contains("new failures 0", output, StringComparison.Ordinal);
        Assert.Contains("### Regression vs baseline", await File.ReadAllTextAsync(Path.Combine(_dir, "compare.md"), Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Regress_fails_on_a_new_failure_and_reports_it_everywhere()
    {
        Assert.Equal(ExitCodes.Passed, (await Sentinel("run", "scenarios", "--trials", "1", "--report", "json:base.json")).Code);

        // Same scenario and model key, but the model behind "good" changed: the built-in regression policy blocks the new failure.
        var project = Path.Combine(_dir, "sentinel.yaml");
        var yaml = await File.ReadAllTextAsync(project, Ct);
        var goodScript = Path.Combine(Fixtures.RepoRoot, "samples", "scenarios", "models", "inventory.script.yaml");
        await File.WriteAllTextAsync(project, yaml.Replace($"model: good, script: \"{goodScript}\"", "model: good, script: bad.script.yaml", StringComparison.Ordinal), Ct);
        var (code, output, err) = await Sentinel("regress", "scenarios", "--trials", "1", "--baseline", "base.json",
            "--report", "junit:regress.xml", "--report", "md:regress.md", "--report", "json:regress.json");
        Assert.True(code == ExitCodes.Failed, output + err);
        Assert.Contains("Quality gate builtin-regression: Failed", output, StringComparison.Ordinal);
        Assert.Contains("NewFailure", output, StringComparison.Ordinal);
        Assert.Contains("Only the model differs", output, StringComparison.Ordinal);          // config hash changed, key did not

        var junit = XDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_dir, "regress.xml"), Ct));
        var gateSuite = Assert.Single(junit.Root!.Elements("testsuite"), e => ((string)e.Attribute("name")!).StartsWith("quality-gate.", StringComparison.Ordinal));
        Assert.Equal("1", (string)gateSuite.Attribute("failures")!);
        Assert.Contains("NewFailure", await File.ReadAllTextAsync(Path.Combine(_dir, "regress.md"), Ct), StringComparison.Ordinal);

        var json = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(_dir, "regress.json"), Ct))!;
        Assert.Equal("failed", (string?)json["gate"]!["verdict"]);
        Assert.Equal(1, (int?)json["regression"]!["counts"]!["newFailures"]);
        // The report records what the comparison needs next time.
        Assert.Equal("inventory", (string?)json["scenarios"]![0]!["server"]);
        Assert.StartsWith("sha256:", (string?)json["scenarios"]![0]!["targetConfigHash"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Regress_without_any_common_scenario_run_is_inconclusive_not_passed()
    {
        Assert.Equal(ExitCodes.Passed, (await Sentinel("run", "scenarios", "--trials", "1", "--report", "json:base.json")).Code);
        var (code, output, _) = await Sentinel("regress", "scenarios", "--trials", "1", "--models", "bad", "--baseline", "base.json");
        Assert.Equal(ExitCodes.Errored, code);
        Assert.Contains("Nothing to compare", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_a_gate_the_gate_decides_the_exit_code()
    {
        // good passes and bad fails: the run verdict is Failed, but a 50 % selection threshold is met.
        var lenient = await Gate("lenient", "    - { metric: toolSelectionAccuracy, op: '>=', value: 0.5 }");
        var (code, output, err) = await Sentinel("run", "scenarios", "--trials", "1", "--models", "good", "bad", "--gate", lenient);
        Assert.True(code == ExitCodes.Passed, output + err);
        Assert.Contains("Result: Failed", output, StringComparison.Ordinal);
        Assert.Contains("Quality gate lenient: Passed", output, StringComparison.Ordinal);

        var strict = await Gate("strict", "    - { metric: toolSelectionAccuracy, op: '>=', value: 1.0, scope: each-target }");
        Assert.Equal(ExitCodes.Failed, (await Sentinel("run", "scenarios", "--trials", "1", "--models", "good", "bad", "--gate", strict)).Code);
    }

    [Fact]
    public async Task A_gate_never_lets_errors_pass_silently()
    {
        // The policy has no reliability rule: the strict default (0) is added, so an unreachable model is inconclusive (2).
        var gate = await Gate("selection-only", "    - { metric: toolSelectionAccuracy, op: '>=', value: 0.5 }");
        var (code, output, _) = await Sentinel("run", "scenarios", "--trials", "1", "--models", "good", "offline", "--gate", gate);
        Assert.Equal(ExitCodes.Errored, code);
        Assert.Contains("cli-max-error-rate", output, StringComparison.Ordinal);

        // An explicit --max-error-rate is honoured (it may tighten, and here it is the only reliability limit).
        Assert.Equal(ExitCodes.Passed, (await Sentinel("run", "scenarios", "--trials", "1", "--models", "good", "offline", "--gate", gate, "--max-error-rate", "0.5")).Code);
    }

    [Fact]
    public async Task Invalid_gates_and_baselines_are_rejected_before_running()
    {
        var bad = await Gate("bad", "    - { metric: toolSelectionAccuracy, op: '>=', value: 95 }");
        var (code, output, err) = await Sentinel("run", "scenarios", "--trials", "1", "--gate", bad);
        Assert.Equal(ExitCodes.InvalidInput, code);
        Assert.Contains("GATE-RATIO-RANGE", err, StringComparison.Ordinal);
        Assert.DoesNotContain("Running", output, StringComparison.Ordinal);

        Assert.Equal(ExitCodes.InvalidInput, (await Sentinel("regress", "scenarios", "--baseline", "missing.json")).Code);
        await File.WriteAllTextAsync(Path.Combine(_dir, "not-a-report.json"), "[1,2,3]", Ct);
        Assert.Equal(ExitCodes.InvalidInput, (await Sentinel("compare", "not-a-report.json", "not-a-report.json")).Code);
        Assert.NotEqual(0, (await Sentinel("regress", "scenarios")).Code);                    // --baseline is required
    }

    [Fact]
    public async Task Validate_accepts_quality_gate_policies()
    {
        await Gate("release", "    - { metric: newFailures, op: '==', value: 0, significantOnly: true }");
        var (code, output, _) = await Sentinel("validate", "gates");
        Assert.Equal(ExitCodes.Passed, code);
        Assert.Contains("1 file(s): 0 error(s)", output, StringComparison.Ordinal);
    }
    // ------------------------------------------------------------------ M2.4: capability probe

    [Fact]
    public async Task Probe_stores_verified_capabilities_that_later_runs_use()
    {
        var (code, output, err) = await Sentinel("probe", "--model", "good");
        Assert.True(code == ExitCodes.Passed, output + err);
        Assert.Contains("tool-choice:required", output, StringComparison.Ordinal);
        Assert.Contains("Identity: good · sha256:", output, StringComparison.Ordinal);
        var stored = Path.Combine(_dir, ".sentinel", "capabilities", "good.json");
        var json = JsonNode.Parse(await File.ReadAllTextAsync(stored, Ct))!;
        Assert.StartsWith("sha256:", (string?)json["configHash"], StringComparison.Ordinal);
        Assert.StartsWith("verified:", (string?)json["report"]!["capabilities"]!["source"], StringComparison.Ordinal);

        var (runCode, runOut, _) = await Sentinel("run", "scenarios", "--trials", "1");
        Assert.Equal(ExitCodes.Passed, runCode);
        Assert.DoesNotContain("stale", runOut, StringComparison.Ordinal);
        Assert.Contains("Model good: good · sha256:", runOut, StringComparison.Ordinal);

        // Changing the model configuration makes the stored results stale: warned, not used.
        var project = Path.Combine(_dir, "sentinel.yaml");
        await File.WriteAllTextAsync(project, (await File.ReadAllTextAsync(project, Ct)).Replace("model: good,", "model: good-v2,", StringComparison.Ordinal), Ct);
        var (_, staleOut, _) = await Sentinel("run", "scenarios", "--trials", "1");
        Assert.Contains("warning: Probe results for model 'good' are stale", staleOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Probe_of_an_unreachable_provider_is_an_execution_error()
    {
        var (code, _, err) = await Sentinel("probe", "--model", "offline", "--no-save");
        Assert.Equal(ExitCodes.Errored, code);
        Assert.Contains("Provider error", err, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_dir, ".sentinel", "capabilities", "offline.json")));
    }

    // ------------------------------------------------------------------ M2.5: LLM-as-judge

    [Fact]
    public async Task Judged_results_are_reported_apart_and_do_not_decide_the_exit_code()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "rubrics"));
        File.Copy(Path.Combine(Fixtures.RepoRoot, "samples", "scenarios", "rubrics", "answer-faithfulness.yaml"), Path.Combine(_dir, "rubrics", "faithfulness.yaml"));
        File.Copy(Path.Combine(Fixtures.RepoRoot, "samples", "scenarios", "inventory", "answer-faithfulness.yaml"), Path.Combine(_dir, "scenarios", "judged.yaml"));
        await File.WriteAllTextAsync(Path.Combine(_dir, "harsh.script.yaml"),
            "rules:\n  - respond: { text: '{\"verdict\": \"fail\", \"rationale\": \"Not supported by the tool result.\"}' }\n", Ct);
        var project = Path.Combine(_dir, "sentinel.yaml");
        var yaml = await File.ReadAllTextAsync(project, Ct);
        await File.WriteAllTextAsync(project, yaml.Replace("defaults:", "judge: { model: harsh }\ndefaults:", StringComparison.Ordinal)
            .Replace("models:\n", "models:\n  - { key: harsh, provider: scripted, model: harsh, script: harsh.script.yaml }\n", StringComparison.Ordinal), Ct);

        Assert.Equal(ExitCodes.Passed, (await Sentinel("validate", "rubrics")).Code);
        var (code, output, err) = await Sentinel("run", "scenarios/judged.yaml", "--trials", "1", "--report", "md:judged.md");
        Assert.True(code == ExitCodes.Passed, output + err);                               // the judge failed it, but it is advisory
        Assert.Contains("judged faithful-answer: Failed", output, StringComparison.Ordinal);
        var md = await File.ReadAllTextAsync(Path.Combine(_dir, "judged.md"), Ct);
        Assert.Contains("### Judged (LLM-as-judge, advisory — not calibrated)", md, StringComparison.Ordinal);
        Assert.Contains("Not supported by the tool result.", md, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ M2.6: scenario generation

    [Fact]
    public async Task Generate_writes_valid_drafts_and_never_overwrites()
    {
        var (code, output, err) = await Sentinel("generate", "--server", "inventory", "scenarios", "--no-llm", "--out", "drafts");
        Assert.True(code == ExitCodes.Passed, output + err);
        var files = Directory.GetFiles(Path.Combine(_dir, "drafts"), "*.yaml");
        Assert.NotEmpty(files);
        Assert.Contains("never set:", output, StringComparison.Ordinal);                   // coverage printed first

        var (validate, vOut, _) = await Sentinel("validate", "drafts");
        Assert.Equal(ExitCodes.Passed, validate);
        Assert.Contains("SCN019", vOut, StringComparison.Ordinal);                         // unconfirmed, flagged

        await File.WriteAllTextAsync(files[0], "# edited by a reviewer\n" + await File.ReadAllTextAsync(files[0], Ct), Ct);
        var (_, again, _) = await Sentinel("generate", "--server", "inventory", "scenarios", "--no-llm", "--out", "drafts");
        Assert.Contains("exists, not overwritten", again, StringComparison.Ordinal);
        Assert.StartsWith("# edited by a reviewer", await File.ReadAllTextAsync(files[0], Ct), StringComparison.Ordinal);

        var (run, runOut, runErr) = await Sentinel("run", "drafts", "--trials", "1");
        // Drafts whose expectations nobody confirmed are run but not judged: the run is not a pass (and not a failure).
        Assert.True(run == ExitCodes.Errored, runOut + runErr);
        Assert.Contains("No scenario could be evaluated", runOut + runErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_rejects_unknown_types_and_coverage_works_without_a_model()
    {
        Assert.Equal(ExitCodes.InvalidInput, (await Sentinel("generate", "--server", "inventory", "--types", "chit-chat")).Code);
        var (code, output, _) = await Sentinel("coverage", "--server", "inventory", "scenarios");
        Assert.Equal(ExitCodes.Passed, code);
        Assert.Contains("get_stock", output, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ M2.7: SARIF and HTML

    [Fact]
    public async Task Discover_writes_sarif_for_conformance_and_lint_findings()
    {
        var (_, output, _) = await Sentinel("discover", "--server", "raw", "--sarif", "findings.sarif");
        Assert.Contains("Written findings.sarif", output, StringComparison.Ordinal);
        var sarif = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(_dir, "findings.sarif"), Ct))!;
        Assert.Equal("2.1.0", (string?)sarif["version"]);
        var run = sarif["runs"]![0]!;
        Assert.Equal("MCP Sentinel", (string?)run["tool"]!["driver"]!["name"]);
        var results = run["results"]!.AsArray();
        var duplicate = results.Single(r => (string?)r!["ruleId"] == "PROTO-TL-004")!;                   // the raw server's duplicate-tools fault
        Assert.Equal("error", (string?)duplicate["level"]);
        Assert.All(results, r => Assert.Contains((string?)r!["ruleId"], run["tool"]!["driver"]!["rules"]!.AsArray().Select(x => (string?)x!["id"])));
    }

    [Fact]
    public async Task Html_reports_encode_untrusted_text_and_load_nothing()
    {
        var scenario = (await File.ReadAllTextAsync(Path.Combine(_dir, "scenarios", "lookup.yaml"), Ct))
            .Replace("title: Look up stock level by SKU", "title: \"<script>alert(1)</script> & <img src=x onerror=alert(2)>\"", StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(_dir, "scenarios", "lookup.yaml"), scenario, Ct);
        var (code, output, err) = await Sentinel("run", "scenarios", "--trials", "1", "--report", "html:report.html");
        Assert.True(code == ExitCodes.Passed, output + err);
        var html = await File.ReadAllTextAsync(Path.Combine(_dir, "report.html"), Ct);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt; &amp; &lt;img src=x onerror=alert(2)&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("default-src 'none'", html, StringComparison.Ordinal);
        Assert.DoesNotContain("http://", html.Replace("https://mcp-sentinel.invalid", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ developer experience

    private const string Escape = "\u001b[";

    [Fact]
    public async Task Without_arguments_the_cli_shows_where_to_begin_with_the_projects_own_server_and_is_not_an_error()
    {
        var (code, output, err) = await Sentinel();
        Assert.Equal((ExitCodes.Passed, ""), (code, err));
        Assert.Contains("Quick start", output, StringComparison.Ordinal);
        Assert.Contains("Project: cli-test", output, StringComparison.Ordinal);
        Assert.Contains("sentinel discover --server inventory", output, StringComparison.Ordinal);   // a real key of this project, not a placeholder
        Assert.Contains("sentinel run <paths> --remote --wait", output, StringComparison.Ordinal);
        Assert.Contains("sentinel login --platform <url>", output, StringComparison.Ordinal);   // how the platform gets to know you
        Assert.Contains(SentinelCli.QuickstartDocument, output, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(Fixtures.RepoRoot, SentinelCli.QuickstartDocument)), "the guide the CLI points to exists");
    }

    [Fact]
    public async Task Without_a_project_file_the_quick_start_begins_with_creating_one()
    {
        var empty = Directory.CreateTempSubdirectory("sentinel-empty-").FullName;
        var previous = Directory.GetCurrentDirectory();
        var o = new StringWriter();
        try
        {
            Directory.SetCurrentDirectory(empty);
            Assert.Equal(ExitCodes.Passed, await SentinelCli.InvokeAsync([], o, TextWriter.Null, Remote.CliHost.Default, Ct));
        }
        finally
        {
            Directory.SetCurrentDirectory(previous);
            Directory.Delete(empty, recursive: true);
        }

        Assert.Contains("No sentinel.yaml in this folder or above it. Create one with 'sentinel init'", o.ToString(), StringComparison.Ordinal);
        Assert.Contains("  0. Create the project file    sentinel init            # sentinel.yaml: which MCP server, where, how to connect", o.ToString(), StringComparison.Ordinal);
        Assert.Contains("sentinel discover --server <server-key>", o.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Help_groups_the_commands_by_what_they_are_for_and_lists_the_exit_codes()
    {
        var (code, output, _) = await Sentinel("--help");
        Assert.Equal(ExitCodes.Passed, code);
        foreach (var expected in new[] { "Test a server on this machine:", "Work with the platform", "run --remote", "report export", "Exit codes:", "3    invalid input", "130  cancelled", "--no-color", "--verbose" })
            Assert.Contains(expected, output, StringComparison.Ordinal);
        // Every command of the CLI is in the overview.
        foreach (var command in new[] { "init", "validate", "discover", "probe", "coverage", "generate", "import-conversation", "run", "regress", "compare", "login", "sync", "auth", "serve" })
            Assert.Contains($"  {command} ", output, StringComparison.Ordinal);
    }

    /// <summary>A command line as a shell would split it: spaces separate, double quotes keep together.</summary>
    private static IEnumerable<string> ShellWords(string line) =>
        System.Text.RegularExpressions.Regex.Matches(line, "\"([^\"]*)\"|\\S+").Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Value);

    /// <summary>The guide is checked like the help: a command in it that the CLI does not accept fails the build, not the reader.</summary>
    [Fact]
    public void Every_command_in_the_quickstart_guide_is_a_command_line_the_cli_accepts()
    {
        var guide = File.ReadAllText(Path.Combine(Fixtures.RepoRoot, SentinelCli.QuickstartDocument));
        var lines = System.Text.RegularExpressions.Regex.Matches(guide, "```bash\n(.*?)```", System.Text.RegularExpressions.RegexOptions.Singleline)
            .SelectMany(block => block.Groups[1].Value.Replace("\\\n", " ", StringComparison.Ordinal).Split('\n'))
            .SelectMany(line => System.Text.RegularExpressions.Regex.Replace(line, @"\s+#.*$", "").Split("&&"))
            .Select(line => line.Trim())
            .Where(line => line == "sentinel" || line.StartsWith("sentinel ", StringComparison.Ordinal))
            .ToList();
        Assert.True(lines.Count >= 30, $"only {lines.Count} command lines were found in the guide");
        foreach (var line in lines)
        {
            // A placeholder such as <çalıştırma-kimliği> stands for a run's id; quotes are the shell's.
            string[] args = [.. ShellWords(line).Skip(1).Select(a => a.StartsWith('<') ? Guid.Empty.ToString() : a)];
            if (args.Length == 0) continue;   // "sentinel" alone is the quick start (its own test above)
            Assert.True(SentinelCli.ParseErrors(args) is { Count: 0 }, $"'{line}' in {SentinelCli.QuickstartDocument} does not parse");
        }

        // A gate with a rule that compares with a baseline is never shown without one (it would be inconclusive, exit 2).
        Assert.All(lines.Where(l => l.Contains("--gate gates/", StringComparison.Ordinal) && !l.StartsWith("sentinel compare", StringComparison.Ordinal)),
            l => Assert.Contains("--baseline", l, StringComparison.Ordinal));

        // Every command of the CLI is in the guide, and the guide names no command the CLI does not have.
        foreach (var command in new[] { "init", "validate", "discover", "probe", "coverage", "generate", "import-conversation", "run", "regress", "compare", "login", "whoami", "logout", "report export", "sync status", "sync pull", "sync push", "auth login", "auth status", "auth export" })
            Assert.Contains("sentinel " + command, guide, StringComparison.Ordinal);
        // Every command the guide names exists: the first word after "sentinel" is one of the CLI's own.
        var known = new[] { "init", "validate", "discover", "probe", "coverage", "generate", "import-conversation", "run", "regress", "compare", "report", "sync", "auth", "login", "logout", "whoami", "serve", "--version", "--help" };
        Assert.All(lines.Where(l => l != "sentinel"), l => Assert.Contains(l.Split(' ')[1], known));
    }

    /// <summary>The files the guide shows are files the CLI accepts, and what the guide says about the gate is what happens.</summary>
    [Fact]
    public async Task The_files_shown_in_the_quickstart_guide_load_and_its_quality_gate_behaves_as_the_guide_says()
    {
        var guide = await File.ReadAllTextAsync(Path.Combine(Fixtures.RepoRoot, SentinelCli.QuickstartDocument), Ct);
        var files = System.Text.RegularExpressions.Regex.Matches(guide, "```yaml\n(.*?)```", System.Text.RegularExpressions.RegexOptions.Singleline).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(3, files.Count);
        Assert.Empty(McpSentinel.Scenarios.DocumentLoader.LoadProject(files[0], "sentinel.yaml").Issues);
        Assert.Empty(McpSentinel.Scenarios.DocumentLoader.LoadProject(files[0] + files[1], "sentinel.yaml").Issues);   // the part about secrets belongs into it
        files.RemoveAt(1);
        Assert.Empty(McpSentinel.Scenarios.DocumentLoader.LoadQualityGatePolicy(files[1], "gate.yaml").Issues);

        await File.WriteAllTextAsync(Path.Combine(_dir, "guide-gate.yaml"), files[1], Ct);
        Assert.Equal(ExitCodes.Passed, (await Sentinel("run", "scenarios", "--trials", "1", "--report", "json:base.json")).Code);
        // With the baseline the guide's commands name: the gate decides, and it passes.
        var gated = await Sentinel("run", "scenarios", "--trials", "1", "--gate", "guide-gate.yaml", "--baseline", "base.json");
        Assert.True(gated.Code == ExitCodes.Passed, gated.Out + gated.Err);
        Assert.Contains("Quality gate release@1: Passed", gated.Out, StringComparison.Ordinal);
        // Without it, as the guide warns: the comparison rule cannot be decided, and that is not a pass.
        var undecided = await Sentinel("run", "scenarios", "--trials", "1", "--gate", "guide-gate.yaml");
        Assert.Equal(ExitCodes.Errored, undecided.Code);
        Assert.Contains("newFailures needs a baseline (--baseline)", undecided.Out, StringComparison.Ordinal);
        Assert.Contains("newFailures needs a baseline (--baseline)", guide, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_command_has_help_with_examples_and_every_example_is_a_command_line_the_cli_accepts()
    {
        foreach (var (command, examples) in SentinelCli.Examples)
        {
            var (code, output, err) = await Sentinel([.. command.Split(' ').Skip(1), "--help"]);
            Assert.True(code == ExitCodes.Passed, command + err);
            Assert.Contains("Examples:", output, StringComparison.Ordinal);
            foreach (var example in examples.Where(x => x.StartsWith("sentinel ", StringComparison.Ordinal)))
            {
                Assert.Contains(example, output, StringComparison.Ordinal);
                var line = example.Split(" #")[0].Trim();
                Assert.StartsWith(command, line, StringComparison.Ordinal);
                Assert.True(SentinelCli.ParseErrors([.. ShellWords(line).Skip(1)]) is { Count: 0 }, $"'{line}' does not parse");
            }
        }

        // Value names say what is expected, not the option's name again; help with a missing required option is still help.
        var (_, run, _) = await Sentinel("run", "--help");
        Assert.Contains("--report <FORMAT:PATH>", run, StringComparison.Ordinal);
        Assert.Contains("--models <KEY>", run, StringComparison.Ordinal);
        Assert.Contains("Local or central:", run, StringComparison.Ordinal);

        // The two sign-ins are told apart where a person meets them, and every place that needs the platform token names both ways.
        var (_, login, _) = await Sentinel("login", "--help");
        Assert.Contains("Sign in to the MCP TestLab platform", login, StringComparison.Ordinal);
        Assert.Contains("use 'sentinel auth login'", login, StringComparison.Ordinal);
        var (_, auth, _) = await Sentinel("auth", "--help");
        Assert.Contains("MCP servers (the systems under test)", auth, StringComparison.Ordinal);
        Assert.Contains("use 'sentinel login'", auth, StringComparison.Ordinal);
        foreach (var command in new[] { new[] { "run" }, ["report", "export"], ["sync", "status"], ["sync", "pull"], ["sync", "push"] })
            Assert.Contains("SENTINEL_TOKEN, else the sign-in of 'sentinel login'", (await Sentinel([.. command, "--help"])).Out, StringComparison.Ordinal);

        // What a help line says holds for the command it is on, and a default is said once.
        var (_, regress, _) = await Sentinel("regress", "--help");
        Assert.DoesNotContain("--remote", regress, StringComparison.Ordinal);
        var (_, generate, _) = await Sentinel("generate", "--help");
        Assert.Contains("Maximum model-written drafts. [default: 5]", generate, StringComparison.Ordinal);
        Assert.DoesNotContain("(default: generated)", generate, StringComparison.Ordinal);
        var (_, init, _) = await Sentinel("init", "--help");
        Assert.Contains("--command <COMMAND>", init, StringComparison.Ordinal);
        Assert.Contains("--name <KEY>", init, StringComparison.Ordinal);
        // No option is shown as "--x <x>": the value's name says what it is.
        foreach (var command in SentinelCli.Examples.Keys)
            Assert.DoesNotMatch(@"--([a-z-]+) <\1>", (await Sentinel([.. command.Split(' ').Skip(1), "--help"])).Out);
        Assert.Equal(ExitCodes.Passed, (await Sentinel("report", "export", "--help")).Code);
    }

    [Fact]
    public async Task The_documented_examples_run_against_a_real_server()
    {
        Assert.Equal(ExitCodes.Passed, (await Sentinel("validate")).Code);
        Assert.Equal(ExitCodes.Passed, (await Sentinel("discover", "--server", "inventory", "--sarif", "d.sarif", "--out", "d.json")).Code);
        Assert.Equal(ExitCodes.Passed, (await Sentinel("coverage", "scenarios", "--server", "inventory")).Code);
        var (generated, gOut, gErr) = await Sentinel("generate", "scenarios", "--server", "inventory", "--no-llm", "--out", "drafts");
        Assert.True(generated == ExitCodes.Passed, gOut + gErr);
        var (code, output, err) = await Sentinel("run", "scenarios", "--models", "good", "--trials", "1", "--report", "junit:results.xml", "--report", "html:report.html");
        Assert.True(code == ExitCodes.Passed, output + err);
        Assert.True(File.Exists(Path.Combine(_dir, "results.xml")) && File.Exists(Path.Combine(_dir, "report.html")));
    }

    [Theory]
    [InlineData(new[] { "run", "--modle", "good" }, "Unrecognized option '--modle'.", "Did you mean '--models'?", "sentinel run --help")]
    [InlineData(new[] { "validat" }, "Unrecognized command or argument 'validat'.", "Did you mean 'validate'?", "sentinel --help")]
    [InlineData(new[] { "sync" }, "'sentinel sync' needs a command: status, pull, push, resolve.", "", "sentinel sync --help")]
    [InlineData(new[] { "run", "--trials", "many" }, "'many' is not a valid value for --trials: a whole number is expected.", "", "sentinel run --help")]
    [InlineData(new[] { "report", "export" }, "Option '--execution' is required.", "", "sentinel report export --help")]
    [InlineData(new[] { "regress", "scenarios" }, "Option '--baseline' is required.", "", "sentinel regress --help")]
    [InlineData(new[] { "init", "--ulr", "https://mcp.example.com/mcp" }, "Unrecognized option '--ulr'.", "Did you mean '--url'?", "sentinel init --help")]
    [InlineData(new[] { "login", "--tokn-stdin" }, "Unrecognized option '--tokn-stdin'.", "Did you mean '--token-stdin'?", "sentinel login --help")]
    [InlineData(new[] { "auth", "logn" }, "Unrecognized command or argument 'logn'.", "Did you mean 'login'?", "sentinel auth --help")]
    [InlineData(new[] { "report", "exprt" }, "Unrecognized command or argument 'exprt'.", "Did you mean 'export'?", "sentinel report --help")]
    [InlineData(new[] { "help" }, "Unrecognized command or argument 'help'.", "Help is an option: 'sentinel --help'.", "sentinel --help")]
    public async Task A_command_line_that_does_not_parse_is_invalid_input_and_says_what_to_type_instead(string[] args, string problem, string suggestion, string usage)
    {
        var (code, output, err) = await Sentinel(args);
        // 3, not the library's 1: in this CLI 1 means a scenario or the gate failed, which a mistyped pipeline step is not.
        Assert.Equal(ExitCodes.InvalidInput, code);
        Assert.Equal("", output);
        Assert.Contains("error: " + problem, err, StringComparison.Ordinal);
        if (suggestion.Length > 0) Assert.Contains(suggestion, err, StringComparison.Ordinal);
        Assert.Contains($"Run '{usage}' for usage and examples.", err, StringComparison.Ordinal);
        Assert.Equal(1, err.Split("error: ").Length - 1);                      // one mistake, one error: the value of a mistyped option is not a second one
        Assert.DoesNotContain("Usage:", err, StringComparison.Ordinal);       // the pointer, not the whole help text
        Assert.DoesNotContain("System.", err, StringComparison.Ordinal);      // no .NET type names
    }

    [Fact]
    public async Task The_only_server_or_model_is_the_default_and_with_several_a_pipeline_is_told_while_a_person_is_asked()
    {
        // One server: no --server needed.
        await File.WriteAllTextAsync(Path.Combine(_dir, "one.yaml"), $$"""
            apiVersion: sentinel/v1
            kind: Project
            servers:
              - key: only
                environments:
                  modern: { transport: stdio, command: dotnet, args: ["{{Fixtures.Dll(Fixtures.Modern)}}", --stdio] }
            defaults: { environment: modern }
            """, Ct);
        var (one, oneOut, oneErr) = await Sentinel("discover", "--project", "one.yaml");
        Assert.True(one == ExitCodes.Passed, oneOut + oneErr);
        Assert.Contains("Tools: 5", oneOut, StringComparison.Ordinal);

        // Several, and nobody to ask (tests, pipelines): an error that names them, at once.
        var silent = new Remote.CliHost { Choose = null };
        var (code, _, err) = await SentinelAs(silent, "discover");
        Assert.Equal(ExitCodes.InvalidInput, code);
        Assert.Contains("Option '--server' is required: sentinel.yaml has several servers.", err, StringComparison.Ordinal);
        Assert.Contains("Available: inventory, raw", err, StringComparison.Ordinal);
        Assert.Contains("Fix: sentinel discover --server inventory", err, StringComparison.Ordinal);
        Assert.Contains("Code: SERVER_REQUIRED", err, StringComparison.Ordinal);
        Assert.Contains("Available: good, bad, offline", (await SentinelAs(silent, "probe")).Err, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.InvalidInput, (await SentinelAs(silent, "coverage", "scenarios")).Code);
        Assert.Equal(ExitCodes.InvalidInput, (await SentinelAs(silent, "generate", "scenarios", "--no-llm")).Code);

        // A person at a terminal is asked, and the answer is used.
        var asked = new List<string>();
        var person = new Remote.CliHost { Choose = (question, options) => { asked.Add($"{question} {string.Join("|", options)}"); return "inventory"; } };
        var (chosen, chosenOut, chosenErr) = await SentinelAs(person, "discover");
        Assert.True(chosen == ExitCodes.Passed, chosenOut + chosenErr);
        Assert.Equal(["Which server? inventory|raw"], asked);
        // Naming it never asks.
        Assert.Equal(ExitCodes.Passed, (await SentinelAs(person, "discover", "--server", "inventory")).Code);
        Assert.Single(asked);
        // Giving no answer (Ctrl+D, a closed terminal) is the same error, not a hang.
        Assert.Equal(ExitCodes.InvalidInput, (await SentinelAs(new Remote.CliHost { Choose = (_, _) => null }, "discover")).Code);
    }

    [Theory]
    [InlineData("2\n", "raw")]
    [InlineData("raw\n", "raw")]                 // the key itself is accepted too
    [InlineData("9\nabc\n1\n", "inventory")]    // wrong answers are asked again
    [InlineData("9\n9\n9\n1\n", null)]         // three tries
    [InlineData("", null)]                       // end of input: nobody is there
    public void The_terminal_choice_takes_a_number_or_a_name_and_gives_up_instead_of_looping(string typed, string? expected)
    {
        var prompt = new StringWriter();
        Assert.Equal(expected, Terminal.Choose("Which server?", ["inventory", "raw"], new StringReader(typed), prompt));
        Assert.Contains("  1) inventory", prompt.ToString(), StringComparison.Ordinal);
        Assert.Contains("Ctrl+C to cancel", prompt.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Questions_and_colors_are_for_a_terminal_only()
    {
        // A CI variable is enough to never ask, whatever the streams are.
        foreach (var variable in new[] { "CI", "TF_BUILD", "GITLAB_CI", "GITHUB_ACTIONS" })
            Assert.True(Terminal.IsCi(name => name == variable ? "true" : null));
        Assert.False(Terminal.IsCi(_ => null));
        Assert.NotNull(Terminal.ConsoleChoice(_ => null, atTerminal: true));                      // a person at a terminal is asked
        Assert.Null(Terminal.ConsoleChoice(_ => null, atTerminal: false));                        // a redirected stream: nobody to ask
        Assert.Null(Terminal.ConsoleChoice(name => name == "CI" ? "1" : null, atTerminal: true)); // a pipeline with a terminal attached
        Assert.Null(Terminal.ConsoleChoice(name => name == "CI" ? "1" : null));

        Assert.True(Terminal.UseColor(true, _ => null, ["run"]));
        Assert.False(Terminal.UseColor(false, _ => null, ["run"]));                              // redirected
        Assert.False(Terminal.UseColor(true, name => name == "NO_COLOR" ? "1" : null, ["run"]));  // no-color.org
        Assert.False(Terminal.UseColor(true, name => name == "TERM" ? "dumb" : null, ["run"]));
        Assert.False(Terminal.UseColor(true, _ => null, ["run", "--no-color"]));
    }

    [Fact]
    public async Task Colors_mark_results_on_a_terminal_and_the_text_is_the_same_without_them()
    {
        await File.WriteAllTextAsync(Path.Combine(_dir, "scenarios", "broken.yaml"), "apiVersion: sentinel/v1\nkind: Scenario\nmetadata: { key: x }\n", Ct);
        var plain = await Sentinel("validate", "scenarios");
        Assert.DoesNotContain(Escape, plain.Out + plain.Err, StringComparison.Ordinal);   // not a terminal: plain text

        var colored = await SentinelAs(new Remote.CliHost { Color = true }, "validate", "scenarios");
        Assert.Equal(plain.Code, colored.Code);
        Assert.Contains(Escape + "31merror" + Escape + "0m", colored.Out, StringComparison.Ordinal);
        Assert.Equal(plain.Out, Plain(colored.Out));

        // NO_COLOR and --no-color win over the terminal.
        var noColorEnv = await SentinelAs(new Remote.CliHost { Color = true, Environment = name => name == "NO_COLOR" ? "1" : null }, "validate", "scenarios");
        Assert.Equal(plain.Out, noColorEnv.Out);
        Assert.Equal(plain.Out, (await SentinelAs(new Remote.CliHost { Color = true }, "validate", "scenarios", "--no-color")).Out);

        File.Delete(Path.Combine(_dir, "scenarios", "broken.yaml"));
        var run = await SentinelAs(new Remote.CliHost { Color = true }, "run", "scenarios", "--trials", "1");
        Assert.Contains(Escape + "32m✔" + Escape + "0m", run.Out, StringComparison.Ordinal);
        Assert.Contains("Result: " + Escape + "32mPassed", run.Out, StringComparison.Ordinal);
        // The lines with marks and verdicts are, without the codes, exactly the lines of a run that is not colored.
        var plainRun = (await Sentinel("run", "scenarios", "--trials", "1")).Out.Split('\n');
        var stripped = Plain(run.Out).Split('\n');
        foreach (var start in new[] { "✔ ", "Result: " })
            Assert.Equal(plainRun.Single(l => l.StartsWith(start, StringComparison.Ordinal)), stripped.Single(l => l.StartsWith(start, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("✔ inventory.lookup: Passed (1/1)", "\u001b[32m✔\u001b[0m inventory.lookup: Passed (1/1)")]
    [InlineData("  ✘ PROTO-J-001   error   No responses.", "  \u001b[31m✘\u001b[0m PROTO-J-001   error   No responses.")]
    [InlineData("! inventory.slow: Errored (0/1)", "\u001b[33m!\u001b[0m inventory.slow: Errored (0/1)")]
    [InlineData("Result: Failed — 1 of 4 scenario run(s) failed.", "\u001b[1mResult: \u001b[31mFailed\u001b[0m — 1 of 4 scenario run(s) failed.")]
    [InlineData("warning: the server rotated the refresh token", "\u001b[33mwarning:\u001b[0m the server rotated the refresh token")]
    [InlineData("{\"refreshToken\":\"abc\"}", "{\"refreshToken\":\"abc\"}")]             // data is never touched
    [InlineData("  - get_stock: Returns the stock level.", "  - get_stock: Returns the stock level.")]
    public void A_line_is_colored_by_what_it_says(string line, string expected)
    {
        Assert.Equal(expected, Terminal.Colorize(line));
        Assert.Equal(line, Plain(Terminal.Colorize(line)));   // colors add codes and never change the text
    }

    private static string Plain(string colored) => System.Text.RegularExpressions.Regex.Replace(colored, "\u001b\\[[0-9;]*m", "");

    [Fact]
    public async Task A_run_starts_with_what_it_runs_and_ends_with_the_counts_including_what_was_not_evaluated()
    {
        var (code, output, err) = await Sentinel("run", "scenarios", "--trials", "1");
        Assert.True(code == ExitCodes.Passed, output + err);
        Assert.Contains("· local run (on this machine)", output, StringComparison.Ordinal);
        Assert.Contains("  Project      cli-test", output, StringComparison.Ordinal);
        Assert.Contains("  Environment  modern", output, StringComparison.Ordinal);
        Assert.Contains("  Models       good", output, StringComparison.Ordinal);
        Assert.Contains("  Scenario runs  1", output, StringComparison.Ordinal);
        Assert.Contains("  Passed         1", output, StringComparison.Ordinal);
        Assert.Contains("  Pass rate      100.0 % of the evaluated runs", output, StringComparison.Ordinal);

        // A draft nobody confirmed is run but not judged: it is counted apart, and the run is not a pass.
        // Every "type: x" line of the sample is on its own line under an "- id:"; a generated draft has "confirmed: false" beside it.
        var draft = System.Text.RegularExpressions.Regex.Replace(
            await File.ReadAllTextAsync(Path.Combine(_dir, "scenarios", "lookup.yaml"), Ct),
            @"^(\s+)type: (tool-selected|argument-equals|arguments-schema-valid|tool-not-called|final-response-contains)\r?$",
            "$1type: $2\n$1confirmed: false", System.Text.RegularExpressions.RegexOptions.Multiline);
        Assert.Equal(6, draft.Split("confirmed: false").Length - 1);
        Directory.CreateDirectory(Path.Combine(_dir, "drafts-only"));
        await File.WriteAllTextAsync(Path.Combine(_dir, "drafts-only", "draft.yaml"), draft, Ct);
        var open = await Sentinel("run", "drafts-only", "--trials", "1");
        Assert.NotEqual(ExitCodes.Passed, open.Code);
        Assert.Contains("  Not evaluated  1", open.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("Pass rate", open.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Errors_say_what_happened_where_and_what_to_do_with_a_code_and_details_only_on_request()
    {
        var missing = await Sentinel("run", "scenarios", "--project", "nope.yaml");
        Assert.Equal(ExitCodes.InvalidInput, missing.Code);
        Assert.StartsWith("Project file not found: pass --project or create sentinel.yaml.", missing.Err, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(_dir, "nope.yaml"), missing.Err, StringComparison.Ordinal);
        Assert.Contains("  Fix: ", missing.Err, StringComparison.Ordinal);
        Assert.Contains("  Code: PROJECT_NOT_FOUND", missing.Err, StringComparison.Ordinal);

        Directory.CreateDirectory(Path.Combine(_dir, "empty"));
        var none = await Sentinel("run", "empty");
        Assert.Equal(ExitCodes.InvalidInput, none.Code);
        Assert.Contains("No scenario files found.", none.Err, StringComparison.Ordinal);
        Assert.Contains("sentinel generate --server <key> --no-llm", none.Err, StringComparison.Ordinal);
        Assert.Contains("  Code: NO_SCENARIOS", none.Err, StringComparison.Ordinal);

        // A server that is not there: the cause and what to check, not thirty lines of rules that could not run.
        await File.WriteAllTextAsync(Path.Combine(_dir, "down.yaml"), """
            apiVersion: sentinel/v1
            kind: Project
            servers:
              - key: down
                environments:
                  dev: { transport: streamable-http, url: "http://someone:pw-in-the-url@127.0.0.1:9/mcp?key=in-the-query" }
              - key: local
                environments:
                  dev: { transport: stdio, command: no-such-program-for-sentinel, args: ["--api-key", "key-in-the-arguments"] }
            defaults: { environment: dev }
            """, Ct);
        var down = await Sentinel("discover", "--server", "down", "--project", "down.yaml");
        Assert.Equal(ExitCodes.Failed, down.Code);   // as before
        Assert.Contains("Connection: FAILED", down.Out, StringComparison.Ordinal);
        // The address without what may be a credential: no user:password@, no query string.
        Assert.Contains("  Address: http://127.0.0.1:9/mcp" + Environment.NewLine, down.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("pw-in-the-url", down.Out + down.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("in-the-query", down.Out + down.Err, StringComparison.Ordinal);
        var local = await Sentinel("discover", "--server", "local", "--project", "down.yaml", "--verbose");
        // A program that is not there: nothing was checked, so it is "could not be evaluated" (it printed every rule as "?" and exited 0).
        Assert.Equal(ExitCodes.Errored, local.Code);
        Assert.Contains("Connection: FAILED — Could not start the server process", local.Out, StringComparison.Ordinal);
        Assert.Contains("  Command: no-such-program-for-sentinel (and 2 argument(s) from sentinel.yaml)", local.Out, StringComparison.Ordinal);
        Assert.Contains("  Code: SERVER_NOT_STARTED", local.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("PROTO-", local.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("key-in-the-arguments", local.Out + local.Err, StringComparison.Ordinal);
        Assert.Contains("  Code: MCP_CONNECTION_FAILED", down.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("Conformance:", down.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("PROTO-", down.Out, StringComparison.Ordinal);

        // A report path that cannot be written (a file where a folder is needed): said plainly as a wrong path (3),
        // not as an unexpected error with a stack trace.
        var unwritable = await Sentinel("run", "scenarios", "--trials", "1", "--report", $"junit:{Path.Combine(_dir, "sentinel.yaml", "deeper", "results.xml")}");
        Assert.True(unwritable.Code == ExitCodes.InvalidInput, unwritable.Out + unwritable.Err);
        Assert.Contains("Could not read or write a file", unwritable.Err, StringComparison.Ordinal);
        Assert.Contains("  Code: FILE_ERROR", unwritable.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", unwritable.Err, StringComparison.Ordinal);

        // Technical details only with --verbose.
        await File.WriteAllTextAsync(Path.Combine(_dir, "bad.json"), "{not json", Ct);
        var quiet = await Sentinel("compare", "bad.json", "bad.json");
        Assert.Equal(ExitCodes.InvalidInput, quiet.Code);
        Assert.DoesNotContain("   at ", quiet.Err, StringComparison.Ordinal);
        var verbose = await Sentinel("compare", "bad.json", "bad.json", "--verbose");
        Assert.Equal(ExitCodes.InvalidInput, verbose.Code);
        Assert.Contains("ConfigurationException", verbose.Err, StringComparison.Ordinal);
        Assert.Contains("   at ", verbose.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_central_run_is_never_started_by_accident_and_a_token_never_appears_in_an_error()
    {
        // Central options without --remote are refused: nothing leaves this machine.
        foreach (var option in new[] { new[] { "--wait" }, new[] { "--platform", "https://sentinel.invalid" }, new[] { "--suite", "smoke" }, new[] { "--dataset", "gold" } })
        {
            var refused = await Sentinel(["run", .. option.Contains("--suite") || option.Contains("--dataset") ? Array.Empty<string>() : ["scenarios"], .. option]);
            Assert.Equal(ExitCodes.InvalidInput, refused.Code);
            Assert.Contains("--remote", refused.Err, StringComparison.Ordinal);
        }

        // With --remote and an unreachable platform: the token is in no message, also not with --verbose.
        const string token = "tok-secret-do-not-print-123";
        var host = new Remote.CliHost { Environment = name => name switch { "SENTINEL_TOKEN" => token, "SENTINEL_URL" => "https://127.0.0.1:9", _ => null }, Choose = null };
        var (code, output, err) = await SentinelAs(host, "run", "scenarios", "--remote", "--wait", "--verbose");
        Assert.Equal(ExitCodes.PlatformUnreachable, code);
        Assert.StartsWith("The platform at https://127.0.0.1:9/ is unreachable", err, StringComparison.Ordinal);   // the first line as before
        Assert.Contains("  Fix: check SENTINEL_URL", err, StringComparison.Ordinal);
        Assert.Contains("certificate checks are never switched off", err, StringComparison.Ordinal);
        Assert.Contains("  Code: PLATFORM_UNREACHABLE", err, StringComparison.Ordinal);
        Assert.Contains("HttpRequestException", err, StringComparison.Ordinal);   // --verbose: the technical part
        Assert.DoesNotContain(token, output + err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cancelled_command_ends_with_130_and_no_stack_trace()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var o = new StringWriter();
        var e = new StringWriter();
        var previous = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(_dir);
        try
        {
            Assert.Equal(ExitCodes.Cancelled, await SentinelCli.InvokeAsync(["run", "scenarios", "--trials", "1"], o, e, Remote.CliHost.Default, cancelled.Token));
        }
        finally
        {
            Directory.SetCurrentDirectory(previous);
        }

        Assert.DoesNotContain("   at ", o.ToString() + e, StringComparison.Ordinal);
        Assert.DoesNotContain("Result: Passed", o.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Inside <c>serve --stdio</c> standard input is the protocol's stream: a command run for the editor must never read a choice from it.</summary>
    [Fact]
    public async Task A_command_run_for_an_editor_never_asks_and_never_colors()
    {
        var asked = 0;
        var host = new Remote.CliHost { Choose = (_, options) => { asked++; return options[0]; }, Color = true };
        var request = System.Text.Encoding.UTF8.GetBytes(new System.Text.Json.Nodes.JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "cli/execute",
            ["params"] = new System.Text.Json.Nodes.JsonObject { ["args"] = new System.Text.Json.Nodes.JsonArray("discover", "--project", Path.Combine(_dir, "sentinel.yaml")) },
        }.ToJsonString());
        using var input = new MemoryStream([.. System.Text.Encoding.ASCII.GetBytes($"Content-Length: {request.Length}\r\n\r\n"), .. request]);
        using var output = new MemoryStream();
        Assert.Equal(ExitCodes.Passed, await ServeProtocol.RunAsync(input, output, host, Ct));

        var frame = System.Text.Encoding.UTF8.GetString(output.ToArray());
        var result = System.Text.Json.Nodes.JsonNode.Parse(frame[(frame.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..])!["result"]!;
        Assert.Equal(ExitCodes.InvalidInput, result["exitCode"]!.GetValue<int>());
        Assert.Contains("Code: SERVER_REQUIRED", result["stderr"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.DoesNotContain(Escape, result["stderr"]!.GetValue<string>() + result["stdout"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(0, asked);
    }

    // ------------------------------------------------------------------ a terminal: width and progress in place

    private const string Erase = "\r\u001b[2K";

    /// <summary>What stays on the screen: a carriage return with "erase line" removes what was on the row before it.</summary>
    private static string Screen(string written) =>
        string.Join("\n", Plain(written).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(row => row.Split("\r\u001b[2K")[^1]));

    private static string Words(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();

    [Fact]
    public void A_line_wider_than_the_terminal_continues_under_its_last_column_and_no_word_is_cut()
    {
        const string rule = "  - PROTO-M-002   error   Needs a hand-made HTTP request; not applicable to stdio servers.";
        var wrapped = Terminal.Wrap(rule, 62);
        Assert.Equal(["  - PROTO-M-002   error   Needs a hand-made HTTP request; not", "                          applicable to stdio servers."], wrapped);

        // No table: the rest is indented a little, so it reads as the same entry.
        Assert.Equal(["  - adjust_stock: Adjusts the stock level of an item", "      by a signed delta. Mutating."],
            Terminal.Wrap("  - adjust_stock: Adjusts the stock level of an item by a signed delta. Mutating.", 52));

        // What belongs together stays together: a path (it can still be opened), an interval, a number and its unit.
        const string report = "Full report: /Users/someone/projects/inventory/.sentinel/runs/20261219-201247-b18f9022/report.json";
        Assert.Equal([report], Terminal.Wrap(report, 60));
        Assert.Equal(["✔ inventory.lookup-stock-by-sku [good]: Passed (2/2) pass rate 100 %", "    [34 %–100 %]"],
            Terminal.Wrap("✔ inventory.lookup-stock-by-sku [good]: Passed (2/2) pass rate 100 % [34 %–100 %]", 74));   // "[34" alone would fit
        Assert.Equal(["The pass rate of the evaluated runs in this group was", "    100 % today"],
            Terminal.Wrap("The pass rate of the evaluated runs in this group was 100 % today", 58));                    // "100" alone would fit

        // Nothing is lost or added but line ends and indentation; a line that fits, and an unknown width, are left alone.
        foreach (var line in new[] { rule, report, "Result: Failed — 1 of 4 scenario run(s) failed.", "" })
            foreach (var width in new[] { 0, 20, 40, 60, 100, 200 })
            {
                var pieces = Terminal.Wrap(line, width);
                Assert.Equal(Words(line), Words(string.Join(" ", pieces)));
                if (width is 0 or 20 || line.Length <= width) Assert.Equal([line], pieces);
            }
    }

    [Fact]
    public void Progress_is_redrawn_on_one_row_and_gone_when_the_next_line_comes()
    {
        var terminal = new StringWriter();
        using (var status = new Terminal.Status(terminal, width: 40, color: false, redraw: TimeSpan.FromHours(1)))
        {
            var output = new Terminal.TerminalWriter(terminal, color: false, width: 40, status, showsStatus: true);
            var error = new Terminal.TerminalWriter(terminal, color: false, width: 40, status);
            output.WriteLine("Running 2 scenario(s)…");
            output.WriteLine("  … inventory.lookup [good] trial 1/2");
            Assert.EndsWith(Erase + "  ⠋ inventory.lookup [good] trial 1/2", terminal.ToString(), StringComparison.Ordinal);   // no line end: the row is reused
            output.WriteLine("  … inventory.lookup [good] trial 2/2 with a name that is much longer than the terminal is wide");
            var drawn = terminal.ToString().Split(Erase)[^1];
            Assert.Equal(39, drawn.Length);   // never wider than the row, or it could not be erased
            error.WriteLine("warning: the server was slow");   // standard error shares the row: the progress goes first
            output.WriteLine("  … inventory.slow trial 1/1");
            output.WriteLine("✔ inventory.lookup [good]: Passed (2/2)");
            output.WriteLine("  … a step reported late");
        }

        // Leaving removes the last progress line too.
        Assert.Equal("Running 2 scenario(s)…\nwarning: the server was slow\n✔ inventory.lookup [good]: Passed (2/2)\n", Screen(terminal.ToString()));
        Assert.Contains("⠙", terminal.ToString(), StringComparison.Ordinal);   // it moves

        // While nothing else is printed the row shows that the command is alive, and for how long.
        var waiting = new StringWriter();
        using (var status = new Terminal.Status(waiting, width: 60, color: false, redraw: TimeSpan.FromMilliseconds(20)))
        {
            lock (status.Gate) status.Show("  … a model call that takes a while");
            var until = DateTime.UtcNow.AddSeconds(10);
            for (;;)
            {
                string soFar;
                lock (status.Gate) soFar = waiting.ToString();
                if (soFar.Contains(" · 1s", StringComparison.Ordinal) || DateTime.UtcNow > until) break;
                Thread.Sleep(50);
            }

            lock (status.Gate) Assert.Contains("a model call that takes a while · 1s", waiting.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task On_a_terminal_a_run_shows_progress_in_place_and_fits_its_lines_and_says_the_same_as_in_a_pipeline()
    {
        string WithoutReportPath(string text) => string.Join("\n", text.Split('\n').Where(l => !l.StartsWith("Full report:", StringComparison.Ordinal)));
        var pipeline = await Sentinel("run", "scenarios", "--trials", "2");
        Assert.Contains("  … inventory.lookup-stock-by-sku [good] trial 2/2", pipeline.Out, StringComparison.Ordinal);   // a log keeps every step
        Assert.DoesNotContain("\r", pipeline.Out.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);

        var terminal = await SentinelAs(new Remote.CliHost { InPlaceProgress = true }, "run", "scenarios", "--trials", "2");
        Assert.Equal(pipeline.Code, terminal.Code);
        Assert.Contains(Erase + "  ⠋ inventory.lookup-stock-by-sku [good] trial 1/2", terminal.Out, StringComparison.Ordinal);
        var steps = pipeline.Out.Split('\n').Where(l => !l.StartsWith("  … ", StringComparison.Ordinal));
        Assert.Equal(WithoutReportPath(string.Join("\n", steps)), WithoutReportPath(Screen(terminal.Out)));   // the steps are gone, the rest is identical

        // A narrow terminal: the same words in the same order, on rows that fit.
        var wide = await Sentinel("coverage", "scenarios", "--server", "inventory");
        var narrow = await SentinelAs(new Remote.CliHost { TerminalWidth = 50 }, "coverage", "scenarios", "--server", "inventory");
        Assert.Contains(wide.Out.Split('\n'), l => l.Length > 50);
        Assert.Equal(Words(wide.Out), Words(narrow.Out));
        Assert.All(narrow.Out.Split('\n'), l => Assert.True(l.TrimEnd('\r').Length <= 50, l));
        // And unknown or switched off: exactly the pipeline's text.
        Assert.Equal(wide.Out, (await SentinelAs(new Remote.CliHost { TerminalWidth = 0, InPlaceProgress = false }, "coverage", "scenarios", "--server", "inventory")).Out);
    }

    /// <summary>The terminal, with somebody pressing Ctrl+C the moment the first step is shown.</summary>
    private sealed class InterruptedTerminal(CancellationTokenSource interrupt) : StringWriter
    {
        public override void Write(string? value)
        {
            base.Write(value);
            if (value?.Contains('⠋', StringComparison.Ordinal) == true) interrupt.Cancel();
        }
    }

    [Fact]
    public async Task A_run_that_is_interrupted_leaves_no_progress_line_behind()
    {
        using var interrupt = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var terminal = new InterruptedTerminal(interrupt);
        var elsewhere = new StringWriter();   // standard error redirected: nothing printed there can clean the terminal's row
        var previous = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(_dir);
        int code;
        try
        {
            code = await SentinelCli.InvokeAsync(["run", "scenarios", "--trials", "3"], terminal, elsewhere, new Remote.CliHost { InPlaceProgress = true }, interrupt.Token);
        }
        finally
        {
            Directory.SetCurrentDirectory(previous);
        }

        Assert.Equal(ExitCodes.Cancelled, code);
        Assert.Contains("⠋ inventory.lookup-stock-by-sku [good] trial 1/3", terminal.ToString(), StringComparison.Ordinal);   // it was shown
        Assert.EndsWith(Erase, terminal.ToString(), StringComparison.Ordinal);                                                  // and removed
        Assert.DoesNotContain("trial", Screen(terminal.ToString()), StringComparison.Ordinal);
    }
}
