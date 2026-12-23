using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using McpSentinel.Cli;
using McpSentinel.Contracts.Executions;
using McpSentinel.Tests.Shared;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Api.Tests;

/// <summary>
/// <c>sentinel run --remote --wait --gate KEY --baseline ID|TAG</c> with a CI token (ARCHITECTURE §12–13): the platform's
/// gate decides the exit code exactly as a local gate does, and the reports carry the gate and the regression.
/// </summary>
public sealed partial class WorkerEndToEndTests
{
    [Fact]
    public async Task Cli_central_runs_are_gated_by_platform_policies_and_compared_with_central_baselines()
    {
        await using var good = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var drifted = await Fixtures.StartHttpAsync(Fixtures.Modern, "--stock-drift");
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, good.Url);
        await using var worker = await StartWorkerAsync(host, pool);
        Domain.Workspace.Project project;
        await using (var db = host.Db()) project = await db.Projects.SingleAsync(p => p.Key == "stock", Ct);
        var (lead, _) = await host.CallerWithRoleAsync("QA Lead", "qa-lead", project);
        var (tester, _) = await host.CallerWithRoleAsync("Tester", "tester", project);
        await PublishGoldAsync(tester, lead);
        var discovered = await DiscoverAsync(owner);   // its conformance and lint findings are what a central SARIF carries
        await ReadAsync<GatePolicyDto>(lead.PostAsJsonAsync("/api/v1/projects/stock/gate-policies", new GatePolicyContentRequest(Release), Ct), HttpStatusCode.Created);
        var ci = await CiTokenAsync(owner);
        using var dir = new TempProject("stock", good.Url, ("functional.yaml", Functional));
        string[] Dataset(string version, string name, params string[] extra) =>
            ["run", "--project", dir.ProjectFile, "--remote", "--wait", "--dataset", "gold", "--trials", "5", "--server-version", version, "--gate", "release",
             "--report", $"json:{dir.File($"{name}/run.json")}", "--report", $"junit:{dir.File($"{name}/junit.xml")}", "--report", $"md:{dir.File($"{name}/summary.md")}",
             .. extra];

        // The run passes, but the gate has no baseline for newFailures: inconclusive decides the exit code (2), as locally.
        var first = await CliAsync(host, dir, ci, Dataset("1.0.0", "first"));
        Assert.True(first.Code == ExitCodes.Errored, $"exit {first.Code}\n{first.Output}\n{first.Error}");
        Assert.Contains("Quality gate: release v1 (requested).", first.Output, StringComparison.Ordinal);
        Assert.Contains("Result: passed", first.Output, StringComparison.Ordinal);
        Assert.Contains("Quality gate release v1: inconclusive — Required data unavailable for no-new-failures.", first.Output, StringComparison.Ordinal);
        Assert.Contains("Gate: inconclusive (decides the exit code)", first.Output, StringComparison.Ordinal);
        // The headline is the gate's verdict, not the passed run's.
        Assert.Contains("## ⚠️ MCP TestLab — central run quality gate inconclusive",
            await File.ReadAllTextAsync(dir.File("first/summary.md"), Ct), StringComparison.Ordinal);
        Assert.Equal("gate-inconclusive",
            (string)XDocument.Load(dir.File("first/junit.xml")).Descendants("testcase").Single(c => (string)c.Attribute("name")! == "no-new-failures").Element("error")!.Attribute("type")!);
        Guid firstId;
        await using (var db = host.Db()) firstId = (await db.Executions.SingleAsync(Ct)).Id;

        // A CI token cannot promote; the QA lead does. The server regresses; the next dataset run pins the baseline itself.
        Assert.Equal(HttpStatusCode.Forbidden, (await host.WithBearer(ci).PostAsJsonAsync($"{Gold}/baselines", new PromoteBaselineRequest(firstId), Ct)).StatusCode);
        await ReadAsync<BaselineDto>(lead.PostAsJsonAsync($"{Gold}/baselines", new PromoteBaselineRequest(firstId), Ct), HttpStatusCode.Created);
        await PointServerAtAsync(owner, pool, drifted.Url);
        var second = await CliAsync(host, dir, ci, Dataset("1.0.1", "second"));
        Assert.True(second.Code == ExitCodes.Failed, $"exit {second.Code}\n{second.Output}\n{second.Error}");
        Assert.Contains($"Baseline: {firstId} (dataset baseline 'default').", second.Output, StringComparison.Ordinal);
        Assert.Contains($"Regression against {firstId}: Only the server differs", second.Output, StringComparison.Ordinal);
        Assert.Contains("1 new failure(s) (1 significant)", second.Output, StringComparison.Ordinal);
        Assert.Contains("✘ new failure inventory.stock-functional: significant", second.Output, StringComparison.Ordinal);
        Assert.Contains("✘ no-new-failures: newFailures == 0 failed (actual 1)", second.Output, StringComparison.Ordinal);
        Assert.Contains("✘ correctness: outputCorrectness >= 1 failed (actual 0)", second.Output, StringComparison.Ordinal);
        Assert.Contains("Gate: failed (decides the exit code)", second.Output, StringComparison.Ordinal);

        var junit = XDocument.Load(dir.File("second/junit.xml"));
        var gateSuite = junit.Descendants("testsuite").Single(s => ((string)s.Attribute("name")!).EndsWith(".quality-gate", StringComparison.Ordinal));
        Assert.Equal(("3", "2", "0"), ((string)gateSuite.Attribute("tests")!, (string)gateSuite.Attribute("failures")!, (string)gateSuite.Attribute("errors")!));
        Assert.Equal("3", (string)junit.Root!.Attribute("failures")!);   // the scenario and two gate rules
        var markdown = await File.ReadAllTextAsync(dir.File("second/summary.md"), Ct);
        Assert.Contains("## ❌ MCP TestLab — central run quality gate failed", markdown, StringComparison.Ordinal);
        Assert.Contains("| `no-new-failures` | `newFailures == 0` | overall | blocking | failed | 1 |", markdown, StringComparison.Ordinal);
        Assert.Contains("- new failure `inventory.stock-functional`: significant", markdown, StringComparison.Ordinal);
        var json = JsonNode.Parse(await File.ReadAllTextAsync(dir.File("second/run.json"), Ct))!;
        Assert.Equal(("failed", 1, firstId.ToString()), (json["gate"]!["verdict"]!.GetValue<string>(), json["regression"]!["counts"]!["newFailures"]!.GetValue<int>(),
            json["regression"]!["baselineExecution"]!.GetValue<string>()));
        Guid secondId;
        await using (var db = host.Db()) secondId = (await db.Executions.OrderByDescending(e => e.CreatedUtc).FirstAsync(Ct)).Id;

        // The JSON report is what its published schema says.
        using (var schema = Scenarios.Json.JsonSchemaValidator.Compile(Cli.Reporting.ReportSchemas.CentralRunReport()))
            Assert.Empty(schema.Validate(json));

        // report export: the same documents for a finished run by id, plus HTML and SARIF; exit 0 (an export is not a gate).
        var export = await CliAsync(host, dir, ci, ["report", "export", "--execution", secondId.ToString(), "--project", dir.ProjectFile,
            "--report", $"html:{dir.File("export/report.html")}", "--report", $"sarif:{dir.File("export/report.sarif")}", "--report", $"md:{dir.File("export/summary.md")}"]);
        Assert.True(export.Code == ExitCodes.Passed, $"exit {export.Code}\n{export.Output}\n{export.Error}");
        Assert.Equal(await File.ReadAllTextAsync(dir.File("second/summary.md"), Ct), await File.ReadAllTextAsync(dir.File("export/summary.md"), Ct));
        var html = await File.ReadAllTextAsync(dir.File("export/report.html"), Ct);
        Assert.Contains("MCP TestLab — central run <span class=\"failed\">quality gate failed</span>", html, StringComparison.Ordinal);
        Assert.Contains("<code>newFailures == 0</code>", html, StringComparison.Ordinal);
        Assert.Contains("<code>outputCorrectness &gt;= 1</code>", html, StringComparison.Ordinal);   // platform text is encoded
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        var sarif = JsonNode.Parse(await File.ReadAllTextAsync(dir.File("export/report.sarif"), Ct))!;
        var lint = discovered.Findings!["lint"]!.AsArray().Count;
        var failedRules = discovered.Findings["rules"]!.AsArray().Count(r => r!["outcome"]!.GetValue<string>() == "failed" && r["ruleId"]!.GetValue<string>().StartsWith("PROTO", StringComparison.Ordinal));
        Assert.Equal(("2.1.0", lint + failedRules), (sarif["version"]!.GetValue<string>(), sarif["runs"]![0]!["results"]!.AsArray().Count));
        Assert.True(lint + failedRules > 0, "the fixture's catalog has lint findings to carry");
        var missing = await CliAsync(host, dir, ci, ["report", "export", "--execution", Guid.NewGuid().ToString(), "--project", dir.ProjectFile, "--report", "json:x.json"]);
        Assert.Equal(ExitCodes.InvalidInput, missing.Code);
        Assert.Contains("execution-not-found", missing.Error, StringComparison.Ordinal);

        // Local files with an explicit central baseline: against the healthy server the gate passes (exit 0).
        await PointServerAtAsync(owner, pool, good.Url);
        var third = await CliAsync(host, dir, ci,
            ["run", dir.Path, "--project", dir.ProjectFile, "--remote", "--wait", "--trials", "5", "--gate", "release", "--baseline", secondId.ToString()]);
        Assert.True(third.Code == ExitCodes.Passed, $"exit {third.Code}\n{third.Output}\n{third.Error}");
        Assert.Contains($"Baseline: {secondId}.", third.Output, StringComparison.Ordinal);
        Assert.Contains("Gate: passed (decides the exit code)", third.Output, StringComparison.Ordinal);

        // Local files are not central gates or baselines; unknown keys are the platform's refusal (3); nothing is created.
        var count = await CountExecutionsAsync(host);
        var file = await CliAsync(host, dir, ci, ["run", dir.Path, "--project", dir.ProjectFile, "--remote", "--gate", "gates/release.yaml"]);
        Assert.Equal(ExitCodes.InvalidInput, file.Code);
        Assert.Contains("--gate names a quality gate policy of the platform project by its key", file.Error, StringComparison.Ordinal);
        var report = await CliAsync(host, dir, ci, ["run", "--project", dir.ProjectFile, "--remote", "--dataset", "gold", "--baseline", "out/run.json"]);
        Assert.Equal(ExitCodes.InvalidInput, report.Code);
        Assert.Contains("--baseline is a central run's execution id or a dataset baseline tag", report.Error, StringComparison.Ordinal);
        var unknown = await CliAsync(host, dir, ci, ["run", dir.Path, "--project", dir.ProjectFile, "--remote", "--gate", "nope"]);
        Assert.Equal(ExitCodes.InvalidInput, unknown.Code);
        Assert.Contains("gate-policy-not-found", unknown.Error, StringComparison.Ordinal);
        Assert.Equal(count, await CountExecutionsAsync(host));
    }

    private static async Task<int> CountExecutionsAsync(ApiHost host)
    {
        await using var db = host.Db();
        return await db.Executions.CountAsync(Ct);
    }
}
