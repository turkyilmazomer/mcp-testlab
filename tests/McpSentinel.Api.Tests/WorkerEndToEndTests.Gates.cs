using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using McpSentinel.Contracts.Datasets;
using McpSentinel.Contracts.Executions;
using McpSentinel.Tests.Shared;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Api.Tests;

/// <summary>
/// Central quality gates (EVALUATION-SPEC §13) end to end: versioned policies of the project, a project default, a
/// dataset gate that binds its runs, the policy version and baseline pinned at creation, and the gate the finalizer
/// evaluates with the engine on what the workers uploaded — passed, failed, and inconclusive when data is missing or too
/// much errored.
/// </summary>
public sealed partial class WorkerEndToEndTests
{
    private const string Policies = "/api/v1/projects/stock/gate-policies";

    private const string Release = """
        apiVersion: sentinel/v1
        kind: QualityGatePolicy
        metadata: { key: release, title: Release gate }
        spec:
          rules:
            - { id: no-new-failures, metric: newFailures, op: "==", value: 0 }
            - { id: correctness, metric: outputCorrectness, op: ">=", value: 1 }
        """;

    private const string Lenient = """
        apiVersion: sentinel/v1
        kind: QualityGatePolicy
        metadata: { key: lenient, title: Lenient }
        spec:
          rules:
            - { id: anything, metric: scenarioPassRate, op: ">=", value: 0 }
            - { id: reliability, metric: erroredRate, op: "<=", value: 1 }
        """;

    [Fact]
    public async Task Runs_are_gated_by_the_pinned_policy_version_dataset_first_with_missing_data_and_errors_inconclusive()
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

        // Policies: gates.manage only, validated by the engine's loader, versioned by the platform.
        Assert.Equal(HttpStatusCode.Forbidden, (await tester.PostAsJsonAsync(Policies, new GatePolicyContentRequest(Release), Ct)).StatusCode);
        await ApiTokenTests.AssertProblemAsync(lead.PostAsJsonAsync(Policies, new GatePolicyContentRequest("apiVersion: sentinel/v1\nkind: QualityGatePolicy\n"), Ct),
            400, "invalid-policy");
        var release = await ReadAsync<GatePolicyDto>(lead.PostAsJsonAsync(Policies, new GatePolicyContentRequest(Release), Ct), HttpStatusCode.Created);
        Assert.Equal(("release", "Release gate", 1, "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Release.Trim()))), "QA Lead"),
            (release.Key, release.Title, release.Latest.Number, release.Latest.ContentHash, release.Latest.CreatedBy.DisplayName));
        await ApiTokenTests.AssertProblemAsync(lead.PostAsJsonAsync(Policies, new GatePolicyContentRequest(Release), Ct), 409, "policy-exists");
        await ApiTokenTests.AssertProblemAsync(lead.PostAsJsonAsync($"{Policies}/release/versions", new GatePolicyContentRequest(Release), Ct), 409, "no-change");
        await ApiTokenTests.AssertProblemAsync(lead.PostAsJsonAsync($"{Policies}/release/versions", new GatePolicyContentRequest(Lenient), Ct), 400, "key-mismatch");
        await ReadAsync<GatePolicyDto>(lead.PostAsJsonAsync(Policies, new GatePolicyContentRequest(Lenient), Ct), HttpStatusCode.Created);
        Assert.True((await ReadAsync<GatePolicyDto>(lead.PutAsJsonAsync($"{Policies}/lenient/project-default", new SetProjectDefaultGateRequest(true), Ct))).ProjectDefault);

        // Without a dataset gate, a run is gated by the project default.
        var first = await RunDatasetAsync(owner, "1.0.0");
        Assert.Equal((new ExecutionGateDto("lenient", 1, "project", null), (ExecutionBaselineDto?)null, "passed"), (first.Gate, first.Baseline, first.GateVerdict));
        var lenientGate = Assert.Single(await GateAsync(owner, first.Id));
        Assert.Equal(("lenient", 1, "passed", (Guid?)null), (lenientGate.Policy, lenientGate.PolicyVersion, lenientGate.Verdict, lenientGate.BaselineExecution));
        Assert.Equal(["anything:passed", "reliability:passed"], lenientGate.Rules.Select(r => $"{r.Id}:{r.Status}"));

        // The dataset's gate binds its runs. Without a baseline, newFailures has no data: inconclusive, never passed;
        // the policy has no reliability rule, so errors may not pass silently (erroredRate <= 0 is added).
        Assert.Equal(HttpStatusCode.Forbidden, (await tester.PutAsJsonAsync($"{Gold}/gate", new SetDatasetGateRequest("release"), Ct)).StatusCode);
        Assert.Equal("release", (await ReadAsync<DatasetDto>(lead.PutAsJsonAsync($"{Gold}/gate", new SetDatasetGateRequest("release"), Ct))).Gate);
        var second = await RunDatasetAsync(owner, "1.0.0");
        Assert.Equal((new ExecutionGateDto("release", 1, "dataset", null), "inconclusive"), (second.Gate, second.GateVerdict));
        var noBaseline = Assert.Single(await GateAsync(owner, second.Id));
        Assert.StartsWith("Required data unavailable for no-new-failures", noBaseline.Reason, StringComparison.Ordinal);
        Assert.Equal(["no-new-failures:unavailable", "correctness:passed", "cli-max-error-rate:passed"], noBaseline.Rules.Select(r => $"{r.Id}:{r.Status}"));
        Assert.Equal("erroredRate <= 0", noBaseline.Rules[2].Condition);

        await ReadAsync<BaselineDto>(lead.PostAsJsonAsync($"{Gold}/baselines", new PromoteBaselineRequest(second.Id), Ct), HttpStatusCode.Created);
        await ApiTokenTests.AssertProblemAsync(owner.PostAsJsonAsync("/api/v1/projects/stock/executions",
            new CreateExecutionRequest(null, "test", null, null, null, 1, null, null) { Dataset = "gold", Gate = "lenient" }, Ct), 409, "gate-set-by-dataset");
        await ApiTokenTests.AssertProblemAsync(owner.PostAsJsonAsync("/api/v1/projects/stock/executions",
            new CreateExecutionRequest(null, "test", null, null, null, 1, null, null) { Dataset = "gold", Baseline = "nightly" }, Ct), 404, "baseline-not-found");
        await ApiTokenTests.AssertProblemAsync(owner.PostAsJsonAsync("/api/v1/projects/stock/executions",
            new CreateExecutionRequest("inventory", "test", [Functional], null, null, 1, null, null) { Baseline = "default" }, Ct), 400, "baseline-tag-needs-dataset");

        // Version 2 is pinned by the next run; the server regressed: a new failure and wrong output fail the gate. The advisory
        // latency rule has no data (a p95 needs 20 samples) and changes nothing.
        var v2 = Release + "\n    - { id: latency, metric: toolLatencyP95Ms, op: \"<=\", value: 100000 }\n";
        Assert.Equal(2, (await ReadAsync<GatePolicyDto>(lead.PostAsJsonAsync($"{Policies}/release/versions", new GatePolicyContentRequest(v2), Ct),
            HttpStatusCode.Created)).Latest.Number);
        await PointServerAtAsync(owner, pool, drifted.Url);
        var third = await RunDatasetAsync(owner, "1.0.1");
        Assert.Equal((new ExecutionGateDto("release", 2, "dataset", null), new ExecutionBaselineDto(second.Id, "default"), "failed"),
            (third.Gate, third.Baseline, third.GateVerdict));
        var failed = Assert.Single(await GateAsync(owner, third.Id));
        Assert.Equal((2, "failed", second.Id), (failed.PolicyVersion, failed.Verdict, failed.BaselineExecution));
        Assert.Equal(["no-new-failures:failed:1:True", "correctness:failed:0:True", "latency:unavailable::False", "cli-max-error-rate:passed:0:True"],
            failed.Rules.Select(r => $"{r.Id}:{r.Status}:{r.Actual}:{r.Blocking}"));

        // An ad-hoc run may choose a gate and an explicit baseline run; against the healthy server it passes.
        await PointServerAtAsync(owner, pool, good.Url);
        var adHoc = await RunAndWaitAsync(owner, new CreateExecutionRequest("inventory", "test", [Functional], null, null, Trials, null, null)
            { Gate = "release", Baseline = third.Id.ToString() });
        Assert.Equal((new ExecutionGateDto("release", 2, "request", null), new ExecutionBaselineDto(third.Id, null), "passed"),
            (adHoc.Gate, adHoc.Baseline, adHoc.GateVerdict));

        // Too much errored (the egress policy refuses the address): the reliability rule makes the gate inconclusive.
        await PointServerAtAsync(owner, pool, new Uri($"http://127.0.0.2:{good.Url.Port}/mcp"));
        var errored = await RunDatasetAsync(owner, "1.0.2");
        Assert.Equal(("errored", "inconclusive"), (errored.Verdict, errored.GateVerdict));
        Assert.StartsWith("Reliability rule failed (cli-max-error-rate)", Assert.Single(await GateAsync(owner, errored.Id)).Reason, StringComparison.Ordinal);

        var listed = (await ReadAsync<ExecutionPage>(owner.GetAsync("/api/v1/projects/stock/executions", Ct))).Items.ToDictionary(e => e.Id, e => e.GateVerdict);
        Assert.Equal(["passed", "inconclusive", "failed", "passed", "inconclusive"],
            new[] { first.Id, second.Id, third.Id, adHoc.Id, errored.Id }.Select(id => listed[id]));

        // A pinned version never changes; every policy change is audited.
        await using (var db = host.Db())
        {
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE eval.QualityGatePolicyVersions SET Content = N'x'", Ct));
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM eval.QualityGatePolicyVersions", Ct));
            Assert.Equal(3, await db.QualityGatePolicyVersions.CountAsync(Ct));
            var actions = await db.AuditEvents.Where(e => e.Action.StartsWith("gate-policy.") || e.Action == "dataset.gate-set").Select(e => e.Action).ToListAsync(Ct);
            Assert.Equal(["dataset.gate-set", "gate-policy.created", "gate-policy.created", "gate-policy.project-default", "gate-policy.versioned"], actions.Order());
        }

        // Deleting the test set takes its published versions, its baseline and the runs made from it, with their results;
        // the tests, the ad-hoc run and the gate policies stay (everything added can be deleted).
        // As production runs: a login in the sentinel_app role, which may not delete an approval or a release decision itself.
        await using var production = new ApiHost(await AuditTests.AppLoginAsync(host.ConnectionString), Idp);
        var ownerThere = production.WithBearer(Idp.AccessToken(new IdpUser("owner", "owner")));
        Assert.Equal(HttpStatusCode.NoContent, (await ownerThere.DeleteAsync(Gold, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(Gold, Ct)).StatusCode);
        Assert.Equal([adHoc.Id], (await ReadAsync<ExecutionPage>(owner.GetAsync("/api/v1/projects/stock/executions", Ct))).Items.Select(e => e.Id));
        await using (var db = host.Db())
        {
            Assert.False(await db.GoldenDatasets.AnyAsync(Ct) || await db.DatasetVersions.AnyAsync(Ct) || await db.Baselines.AnyAsync(Ct));
            Assert.Equal(1, await db.Executions.CountAsync(Ct));
            Assert.True(await db.Scenarios.AnyAsync(Ct) && await db.QualityGatePolicyVersions.AnyAsync(Ct));
            Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "dataset.deleted", Ct));
        }

        // Deleting a server leaves the project's other servers alone; deleting the project then takes its gate policies,
        // whose versions cannot otherwise be deleted.
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new global::McpSentinel.Contracts.Workspace.RegisterServerRequest("other", "Other"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ownerThere.DeleteAsync("/api/v1/projects/stock/servers/inventory", Ct)).StatusCode);
        await using (var db = host.Db())
        {
            Assert.Equal(["other"], await db.McpServers.Select(s => s.Key).ToListAsync(Ct));
            Assert.False(await db.Executions.AnyAsync(Ct));
            Assert.Equal(3, await db.QualityGatePolicyVersions.CountAsync(Ct));
        }

        var gone = await ownerThere.DeleteAsync("/api/v1/projects/stock?confirm=stock", Ct);
        Assert.True(gone.StatusCode == HttpStatusCode.NoContent, await gone.Content.ReadAsStringAsync(Ct));
        await using (var db = host.Db())
            Assert.False(await db.Projects.AnyAsync(Ct) || await db.McpServers.AnyAsync(Ct) || await db.QualityGatePolicyVersions.AnyAsync(Ct));
    }

    private static Task<List<GateEvaluationDto>> GateAsync(HttpClient client, Guid execution) =>
        ReadAsync<List<GateEvaluationDto>>(client.GetAsync($"/api/v1/projects/stock/executions/{execution}/gate", Ct));
}
