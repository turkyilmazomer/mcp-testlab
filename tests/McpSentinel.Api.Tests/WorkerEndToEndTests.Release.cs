using System.Net;
using System.Net.Http.Json;
using McpSentinel.Contracts.Datasets;
using McpSentinel.Contracts.Executions;
using McpSentinel.Tests.Shared;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Api.Tests;

/// <summary>
/// Release Readiness and sign-off (USER-WORKFLOWS §7) end to end: the evidence runs of a server version (CI context
/// <c>serverVersion</c>), what blocks an approval, waivers, decisions bound to the readiness that was reviewed, and the
/// append-only record.
/// </summary>
public sealed partial class WorkerEndToEndTests
{
    private const string Releases = "/api/v1/projects/stock/servers/inventory";

    [Fact]
    public async Task Release_readiness_shows_the_version_evidence_and_a_person_signs_off_on_exactly_what_was_reviewed()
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
        await ReadAsync<GatePolicyDto>(lead.PostAsJsonAsync("/api/v1/projects/stock/gate-policies", new GatePolicyContentRequest(Release), Ct), HttpStatusCode.Created);
        await ReadAsync<DatasetDto>(lead.PutAsJsonAsync($"{Gold}/gate", new SetDatasetGateRequest("release"), Ct));

        // No run carries the version yet: nothing to approve.
        var none = await ReadinessAsync(lead, "1.0.0");
        Assert.Equal(("no-evidence", 0), (none.Recommendation, none.Runs.Count));
        await ApiTokenTests.AssertProblemAsync(lead.PostAsJsonAsync($"{Releases}/release-assessments", Decision("1.0.0", "approved", none.ReadinessHash), Ct), 409, "no-evidence");

        // 1.0.0: the run passes, but its gate is inconclusive (no baseline yet) — that blocks a plain approval.
        var first = await RunDatasetAsync(owner, "1.0.0");
        var v100 = await ReadinessAsync(lead, "1.0.0");
        Assert.Equal("not-ready", v100.Recommendation);
        var issue = Assert.Single(v100.BlockingIssues);
        Assert.Equal(($"gate:{first.Id}", "gate"), (issue.Id, issue.Kind));
        Assert.Contains("quality gate release v1 inconclusive", issue.Description, StringComparison.Ordinal);
        var run = Assert.Single(v100.Runs);
        Assert.Equal(("dataset gold v1 (q1)", "test", "passed", "inconclusive", "release v1", true), (run.Source, run.Environment, run.Verdict, run.GateVerdict, run.Gate, run.AllApproved));
        Assert.Equal([new ReleaseTargetDto("no model", 1, 1, 0, 0)], run.Targets);
        Assert.Equal("no-new-failures", Assert.Single(run.GateProblems).Id);
        Assert.Equal((0, 1), (v100.Coverage!.Requirements, v100.Coverage.ScenariosWithoutRequirement));

        // A person with release.assess decides — never a token, never a tester; approval needs every blocking issue waived.
        Assert.Equal(HttpStatusCode.Forbidden, (await tester.PostAsJsonAsync($"{Releases}/release-assessments", Decision("1.0.0", "approved", v100.ReadinessHash), Ct)).StatusCode);
        var pat = await (await lead.PostAsJsonAsync("/api/v1/me/tokens", new Contracts.Iam.CreateTokenRequest("assess", ["release.assess", "results.read"], 1), Ct))
            .Content.ReadFromJsonAsync<Contracts.Iam.CreatedToken>(Ct);
        await ApiTokenTests.AssertProblemAsync(host.WithBearer(pat!.Token).PostAsJsonAsync($"{Releases}/release-assessments",
            Decision("1.0.0", "rejected", v100.ReadinessHash), Ct), 403, "interactive-sign-in-required");
        await ApiTokenTests.AssertProblemAsync(lead.PostAsJsonAsync($"{Releases}/release-assessments", Decision("1.0.0", "approved", v100.ReadinessHash), Ct), 409, "not-ready");
        await ApiTokenTests.AssertProblemAsync(lead.PostAsJsonAsync($"{Releases}/release-assessments", Decision("1.0.0", "approved-with-waiver", v100.ReadinessHash), Ct),
            400, "waiver-missing");
        await ApiTokenTests.AssertProblemAsync(lead.PostAsJsonAsync($"{Releases}/release-assessments",
            Decision("1.0.0", "approved-with-waiver", v100.ReadinessHash, ("gate:none", "x")), Ct), 400, "unknown-issue");
        await ApiTokenTests.AssertProblemAsync(lead.PostAsJsonAsync($"{Releases}/release-assessments",
            Decision("1.0.0", "approved-with-waiver", v100.ReadinessHash, (issue.Id, " ")), Ct), 400, "waiver-reason-required");
        var waived = await ReadAsync<ReleaseAssessmentDto>(lead.PostAsJsonAsync($"{Releases}/release-assessments",
            Decision("1.0.0", "approved-with-waiver", v100.ReadinessHash, (issue.Id, "First release: there is no baseline to regress against.")), Ct), HttpStatusCode.Created);
        Assert.Equal(("approved-with-waiver", "QA Lead", v100.ReadinessHash, issue.Id), (waived.Decision, waived.DecidedBy.DisplayName, waived.EvidenceHash, Assert.Single(waived.Waivers).Issue));
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(v100), System.Text.Json.JsonSerializer.Serialize(waived.Evidence));   // the snapshot that was reviewed

        // 1.0.1: the server regressed; the gate fails. A triage changes the readiness, so a decision on the old one is refused.
        await ReadAsync<BaselineDto>(lead.PostAsJsonAsync($"{Gold}/baselines", new PromoteBaselineRequest(first.Id), Ct), HttpStatusCode.Created);
        await PointServerAtAsync(owner, pool, drifted.Url);
        var second = await RunDatasetAsync(owner, "1.0.1");
        var v101 = await ReadinessAsync(lead, "1.0.1");
        Assert.Equal(("not-ready", $"gate:{second.Id}"), (v101.Recommendation, Assert.Single(v101.BlockingIssues).Id));
        var regression = Assert.Single(v101.Runs).Regression!;
        Assert.Equal((first.Id, 1), (regression.BaselineExecution, regression.NewFailures));
        Assert.Equal(["inventory.stock-functional"], regression.NewFailureScenarios);
        Assert.Empty(v101.OpenTriage);
        await ReadAsync<TriageDto>(tester.PostAsJsonAsync($"/api/v1/projects/stock/executions/{second.Id}/items/inventory.stock-functional/0/1/triage",
            new TriageRequest("server-defect", "INV-77", null), Ct));
        await ApiTokenTests.AssertProblemAsync(lead.PostAsJsonAsync($"{Releases}/release-assessments", Decision("1.0.1", "rejected", v101.ReadinessHash), Ct), 409,
            "readiness-changed");
        var current = await ReadinessAsync(lead, "1.0.1");
        Assert.Equal(("server-defect", "INV-77"), (Assert.Single(current.OpenTriage).Label, current.OpenTriage[0].DefectRef));
        await ApiTokenTests.AssertProblemAsync(lead.PostAsJsonAsync($"{Releases}/release-assessments",
            Decision("1.0.1", "rejected", current.ReadinessHash, ($"gate:{second.Id}", "x")), Ct), 400, "waivers-not-allowed");
        Assert.Equal("rejected", (await ReadAsync<ReleaseAssessmentDto>(lead.PostAsJsonAsync($"{Releases}/release-assessments",
            Decision("1.0.1", "rejected", current.ReadinessHash), Ct), HttpStatusCode.Created)).Decision);

        // 1.0.2: fixed; the gate passes against the baseline — ready, approved without a waiver. A rerun supersedes the earlier run.
        await PointServerAtAsync(owner, pool, good.Url);
        var third = await RunDatasetAsync(owner, "1.0.2");
        var fourth = await RunDatasetAsync(owner, "1.0.2");
        var v102 = await ReadinessAsync(lead, "1.0.2");
        Assert.Equal(("ready", fourth.Id, third.Id), (v102.Recommendation, Assert.Single(v102.Runs).Execution, Assert.Single(v102.Superseded)));
        Assert.Empty(v102.BlockingIssues);
        await ApiTokenTests.AssertProblemAsync(lead.PostAsJsonAsync($"{Releases}/release-assessments",
            Decision("1.0.2", "approved-with-waiver", v102.ReadinessHash), Ct), 400, "nothing-to-waive");
        var approved = await ReadAsync<ReleaseAssessmentDto>(lead.PostAsJsonAsync($"{Releases}/release-assessments",
            Decision("1.0.2", "approved", v102.ReadinessHash), Ct), HttpStatusCode.Created);

        // The versions with their latest decision; the history; one assessment with its evidence; append-only; audited.
        var versions = await ReadAsync<List<ReleaseVersionDto>>(lead.GetAsync($"{Releases}/release-versions", Ct));
        Assert.Equal([("1.0.2", 2, "approved"), ("1.0.1", 1, "rejected"), ("1.0.0", 1, "approved-with-waiver")],
            versions.Select(v => (v.Version, v.Runs, v.LatestDecision)));
        Assert.Equal(3, (await ReadAsync<List<ReleaseAssessmentDto>>(owner.GetAsync($"{Releases}/release-assessments", Ct))).Count);
        Assert.All(await ReadAsync<List<ReleaseAssessmentDto>>(owner.GetAsync($"{Releases}/release-assessments?version=1.0.2", Ct)), a => Assert.Null(a.Evidence));
        Assert.Equal(fourth.Id, (await ReadAsync<ReleaseAssessmentDto>(owner.GetAsync($"{Releases}/release-assessments/{approved.Id}", Ct))).Evidence!.Runs[0].Execution);
        await using (var db = host.Db())
        {
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE eval.ReleaseAssessments SET Justification = N'forged'", Ct));
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM eval.ReleaseAssessments", Ct));
            Assert.Equal(3, await db.ReleaseAssessments.CountAsync(Ct));
            Assert.Equal(3, await db.AuditEvents.CountAsync(e => e.Action == "release.assessed", Ct));
        }

        // Deleting the server takes everything that names it: approved tests, the published
        // dataset and its baseline, runs with their results, gate evaluations, triage and the release decisions. The
        // audit log stays, and the immutability triggers still refuse a delete outside the purge.
        // As production runs: a login in the sentinel_app role, which may not delete an approval or a release decision itself.
        await using var production = new ApiHost(await AuditTests.AppLoginAsync(host.ConnectionString), Idp);
        var ownerThere = production.WithBearer(Idp.AccessToken(new IdpUser("owner", "owner")));
        var deleted = await ownerThere.DeleteAsync("/api/v1/projects/stock/servers/inventory", Ct);
        Assert.True(deleted.StatusCode == HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/projects/stock/executions/{fourth.Id}", Ct)).StatusCode);
        Assert.Empty((await ReadAsync<ExecutionPage>(owner.GetAsync("/api/v1/projects/stock/executions", Ct))).Items);
        await using (var db = host.Db())
        {
            Assert.False(await db.McpServers.AnyAsync(Ct) || await db.ServerEnvironments.AnyAsync(Ct) || await db.Discoveries.AnyAsync(Ct));
            Assert.False(await db.Executions.AnyAsync(Ct) || await db.ExecutionItems.AnyAsync(Ct) || await db.Attempts.AnyAsync(Ct)
                || await db.ExecutionArtifacts.AnyAsync(Ct) || await db.AssertionResults.AnyAsync(Ct) || await db.Jobs.AnyAsync(Ct));
            Assert.False(await db.Scenarios.AnyAsync(Ct) || await db.ScenarioVersions.AnyAsync(Ct) || await db.TestSuites.AnyAsync(Ct));
            Assert.False(await db.GoldenDatasets.AnyAsync(Ct) || await db.DatasetVersions.AnyAsync(Ct) || await db.Baselines.AnyAsync(Ct));
            Assert.False(await db.GateEvaluations.AnyAsync(Ct) || await db.RegressionComparisons.AnyAsync(Ct) || await db.FailureTriage.AnyAsync(Ct)
                || await db.MetricValues.AnyAsync(Ct) || await db.ScenarioResults.AnyAsync(Ct) || await db.ReleaseAssessments.AnyAsync(Ct));
            Assert.False(await db.ToolCatalogSnapshots.AnyAsync(Ct) || await db.ToolDefinitionContents.AnyAsync(Ct) || await db.ToolPolicies.AnyAsync(Ct));
            Assert.Equal(3, await db.AuditEvents.CountAsync(e => e.Action == "release.assessed", Ct));
            Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "server.deleted", Ct));
            Assert.True(await db.QualityGatePolicies.AnyAsync(Ct));   // the project's gate policy is not the server's
        }
    }

    private static Task<ReleaseReadinessDto> ReadinessAsync(HttpClient client, string version) =>
        ReadAsync<ReleaseReadinessDto>(client.GetAsync($"{Releases}/release-readiness?version={Uri.EscapeDataString(version)}", Ct));

    private static ReleaseDecisionRequest Decision(string version, string decision, string hash, params (string Issue, string Reason)[] waivers) =>
        new(version, decision, $"Decision on {version}.", [.. waivers.Select(w => new ReleaseWaiverDto(w.Issue, w.Reason))], hash);
}
