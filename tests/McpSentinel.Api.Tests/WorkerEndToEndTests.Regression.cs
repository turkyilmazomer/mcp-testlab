using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Datasets;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Execution;
using McpSentinel.Tests.Shared;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Api.Tests;

/// <summary>
/// Central regression (EVALUATION-SPEC §11, DOMAIN-MODEL §7) end to end: a golden dataset run promoted to baseline, the
/// server changes behaviour without changing its catalog, and the next run of the dataset is stored with its comparison —
/// the engine's comparer on what the workers uploaded — showing the scenario as a significant new failure.
/// </summary>
public sealed partial class WorkerEndToEndTests
{
    private const string Gold = "/api/v1/projects/stock/datasets/gold";

    [Fact]
    public async Task A_dataset_run_is_compared_with_its_baseline_and_a_server_regression_is_a_significant_new_failure()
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
        var discovered = await DiscoverAsync(owner);   // the catalog the CI version labels are linked to
        Assert.Equal("completed", discovered.Status);

        // Run 1 passes; with no baseline yet nothing is compared.
        var first = await RunDatasetAsync(owner, "1.0.0");
        Assert.Equal("passed", first.Verdict);
        Assert.Empty(await RegressionAsync(owner, first.Id));
        Assert.Empty(await ReadAsync<List<BaselineDto>>(owner.GetAsync($"{Gold}/baselines", Ct)));

        // Promotion needs baselines.promote, a completed run of this dataset, and is audited.
        Assert.Equal(HttpStatusCode.Forbidden, (await tester.PostAsJsonAsync($"{Gold}/baselines", new PromoteBaselineRequest(first.Id), Ct)).StatusCode);
        var adHoc = await RunAsync(owner, [Functional], trials: 1);
        await WaitAsync(owner, adHoc.Id, e => e.Status == "completed");
        await ApiTokenTests.AssertProblemAsync(lead.PostAsJsonAsync($"{Gold}/baselines", new PromoteBaselineRequest(adHoc.Id), Ct), 409, "not-a-dataset-run");
        await ApiTokenTests.AssertProblemAsync(lead.PostAsJsonAsync($"{Gold}/baselines", new PromoteBaselineRequest(Guid.NewGuid()), Ct), 404, "execution-not-found");
        var baseline = await ReadAsync<BaselineDto>(lead.PostAsJsonAsync($"{Gold}/baselines", new PromoteBaselineRequest(first.Id), Ct), HttpStatusCode.Created);
        Assert.Equal(("gold", "default", first.Id, (int?)1, "passed", "QA Lead", true), (baseline.Dataset, baseline.Tag, baseline.Execution,
            baseline.DatasetVersion, baseline.Verdict, baseline.PromotedBy.DisplayName, baseline.Active));
        await ApiTokenTests.AssertProblemAsync(lead.PostAsJsonAsync($"{Gold}/baselines", new PromoteBaselineRequest(first.Id), Ct), 409, "already-baseline");

        // The server now reports one more than it should: same catalog, same scenario, new behaviour.
        await PointServerAtAsync(owner, pool, drifted.Url);

        var second = await RunDatasetAsync(owner, "1.0.1");
        Assert.Equal("failed", second.Verdict);
        var stored = Assert.Single(await RegressionAsync(owner, second.Id));
        Assert.NotNull(stored.Id);
        Assert.Equal((first.Id, baseline.Id, 1), (stored.BaselineExecution, stored.Baseline, stored.EvaluationRevision));
        Assert.Equal((1, 1, 1), (stored.Counts.Matched, stored.Counts.NewFailures, stored.Counts.SignificantNewFailures));
        var scenario = Assert.Single(stored.Scenarios);
        Assert.Equal(("inventory.stock-functional", "new-failure", "significant", "passed", "failed", 1.0, 0.0, Trials, Trials),
            (scenario.Scenario, scenario.Classification, scenario.Confidence, scenario.BaselineVerdict, scenario.CurrentVerdict, scenario.BaselinePassRate,
                scenario.CurrentPassRate, scenario.BaselineTrials, scenario.CurrentTrials));
        // Only the server differs (the CI context's version labels): the change is attributed to it.
        Assert.Equal(("server", true, "1.0.0", "1.0.1"), Assert.Single(stored.Comparability.Differences, d => d.Primary) is var d
            ? (d.Dimension, d.Primary, d.Baseline, d.Current) : default);
        Assert.False(stored.Comparability.Confounded);
        Assert.Equal("server", stored.Comparability.IntendedDimension);
        // Findings come from the items' evaluations the workers uploaded: output correctness fell.
        var finding = Assert.Single(stored.Findings);
        Assert.Equal(("metric", "outputCorrectness [(no model)]", true), (finding.Kind, finding.Subject, finding.Degradation));
        Assert.StartsWith("Dropped 100.0 % (5/5) → 0.0 % (0/5)", finding.Description, StringComparison.Ordinal);

        // On request, the same comparison is computed and not stored; an intended model change makes it confounded.
        var computed = await ReadAsync<RegressionComparisonDto>(owner.GetAsync($"/api/v1/projects/stock/executions/{second.Id}/compare?baseline={first.Id}", Ct));
        Assert.Null(computed.Id);
        Assert.Equal(stored.Counts, computed.Counts);
        Assert.Equal(stored.Scenarios, computed.Scenarios);
        Assert.True((await ReadAsync<RegressionComparisonDto>(owner.GetAsync(
            $"/api/v1/projects/stock/executions/{second.Id}/compare?baseline={first.Id}&intended=model", Ct))).Comparability.Confounded);
        // Reversed, the scenario is resolved.
        Assert.Equal("resolved", Assert.Single((await ReadAsync<RegressionComparisonDto>(owner.GetAsync(
            $"/api/v1/projects/stock/executions/{first.Id}/compare?baseline={second.Id}", Ct))).Scenarios).Classification);
        await ApiTokenTests.AssertProblemAsync(owner.GetAsync($"/api/v1/projects/stock/executions/{second.Id}/compare?baseline={second.Id}", Ct), 400, "same-execution");
        await ApiTokenTests.AssertProblemAsync(owner.GetAsync($"/api/v1/projects/stock/executions/{second.Id}/compare?baseline={first.Id}&intended=judge", Ct), 400,
            "invalid-dimension");
        Assert.Single(await RegressionAsync(owner, second.Id));

        // Promoting run 2 replaces run 1; the history stays, and only one baseline per dataset and tag is ever active.
        var replacement = await ReadAsync<BaselineDto>(lead.PostAsJsonAsync($"{Gold}/baselines", new PromoteBaselineRequest(second.Id), Ct), HttpStatusCode.Created);
        var all = await ReadAsync<List<BaselineDto>>(owner.GetAsync($"{Gold}/baselines", Ct));
        Assert.Equal([(replacement.Id, true, false), (baseline.Id, false, true)], all.Select(b => (b.Id, b.Active, b.ReplacedUtc is not null)));
        // A run that only errored (the egress policy refuses the address) measures the infrastructure: it never becomes a baseline.
        var closed = new Uri($"http://127.0.0.2:{drifted.Url.Port}/mcp");
        await PointServerAtAsync(owner, pool, closed);
        var errored = await RunDatasetAsync(owner, "1.0.2");
        Assert.Equal("errored", errored.Verdict);
        await ApiTokenTests.AssertProblemAsync(lead.PostAsJsonAsync($"{Gold}/baselines", new PromoteBaselineRequest(errored.Id), Ct), 409, "execution-errored");

        // Version tracking: each CI label is linked to the discovered catalog its run observed (1.0.0 was already the
        // discovered label; the drifted server kept its catalog); the errored run observed no catalog and links nothing.
        var versions = await ReadAsync<List<Contracts.Workspace.ServerVersionDto>>(owner.GetAsync("/api/v1/projects/stock/servers/inventory/versions", Ct));
        Assert.Equal([("1.0.0", "discovered", discovered.Snapshot!.Id, false), ("1.0.1", "ci", discovered.Snapshot.Id, false)],
            versions.OrderBy(v => v.Label, StringComparer.Ordinal).Select(v => (v.Label, v.Source, v.SnapshotId, v.LabelDrift)));

        // The dataset's quality trend: its completed runs, oldest first, with verdicts, server versions and metrics.
        var trend = await ReadAsync<DatasetTrendDto>(owner.GetAsync($"{Gold}/trends", Ct));
        Assert.Equal([(first.Id, "passed", "1.0.0", 1, 1), (second.Id, "failed", "1.0.1", 0, 1), (errored.Id, "errored", "1.0.2", 0, 1)],
            trend.Points.Select(x => (x.Execution, x.Verdict!, x.ServerVersion!, x.ResultsPassed, x.Results)));
        Assert.All(trend.Points, x => Assert.Equal((1, "test"), (x.DatasetVersion, x.Environment)));
        Assert.Equal([1.0, 0.0], trend.Points.Take(2).Select(x => x.Metrics["output-correctness"]));
        Assert.False(trend.Points[2].Metrics.ContainsKey("output-correctness"));   // nothing was evaluated in the errored run
        Assert.Equal([second.Id, errored.Id], (await ReadAsync<DatasetTrendDto>(owner.GetAsync($"{Gold}/trends?limit=2", Ct))).Points.Select(x => x.Execution));
        Assert.Empty((await ReadAsync<DatasetTrendDto>(owner.GetAsync($"{Gold}/trends?environment=prod", Ct))).Points);
        await ApiTokenTests.AssertProblemAsync(owner.GetAsync("/api/v1/projects/stock/datasets/nope/trends", Ct), 404, "dataset-not-found");

        await using (var db = host.Db())
        {
            Assert.Equal(2, await db.AuditEvents.CountAsync(e => e.Action == "baseline.promoted", Ct));
            var dataset = await db.GoldenDatasets.SingleAsync(Ct);
            db.Baselines.Add(Baseline.Promote(project.Id, dataset.Id, first.Id, Baseline.DefaultTag, (await db.Users.FirstAsync(Ct)).Id, DateTime.UtcNow));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }
    }

    private const int Trials = 5;


    /// <summary>The tester writes the functional scenario, the lead approves it and publishes it as dataset gold v1 (q1).</summary>
    private static async Task PublishGoldAsync(HttpClient tester, HttpClient lead)
    {
        var draft = await ReadAsync<ScenarioVersionDto>(tester.PostAsJsonAsync("/api/v1/projects/stock/scenarios", new CreateScenarioRequest(Functional, null), Ct),
            HttpStatusCode.Created);
        var submitted = await ReadAsync<ScenarioVersionDto>(SendWithETag(tester, HttpMethod.Post,
            "/api/v1/projects/stock/scenarios/inventory.stock-functional/draft/submit", draft.ETag));
        await ReadAsync<ScenarioVersionDto>(lead.PostAsJsonAsync("/api/v1/projects/stock/scenarios/inventory.stock-functional/versions/1/approve",
            new DecideRequest(submitted.ContentHash, null), Ct));
        await ReadAsync<DatasetDto>(lead.PostAsJsonAsync("/api/v1/projects/stock/datasets", new CreateDatasetRequest("gold", "Gold", "inventory", null), Ct),
            HttpStatusCode.Created);
        var entries = await ReadAsync<DatasetVersionDto>(lead.PutAsJsonAsync($"{Gold}/draft/entries/inventory.stock-functional", new PutDatasetEntryRequest(1), Ct));
        await ReadAsync<DatasetVersionDto>(lead.PostAsJsonAsync($"{Gold}/draft/publish", new PublishDatasetVersionRequest(entries.ManifestHash, "q1"), Ct));
    }

    /// <summary>Points the inventory server's test environment at another address (same pool).</summary>
    private static async Task PointServerAtAsync(HttpClient owner, string pool, Uri url)
    {
        var etag = (await owner.GetFromJsonAsync<ServerDto>("/api/v1/projects/stock/servers/inventory", Ct))!.Environments[0].ETag;
        var change = new HttpRequestMessage(HttpMethod.Put, "/api/v1/projects/stock/servers/inventory/environments/test")
        {
            Content = JsonContent.Create(new PutServerEnvironmentRequest(new JsonObject { ["transport"] = "streamable-http", ["url"] = url.ToString() },
                "internal", null, 4, pool)),
        };
        change.Headers.IfMatch.ParseAdd(etag);
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(change, Ct)).StatusCode);
    }

    private static Task<ExecutionDto> RunDatasetAsync(HttpClient owner, string serverVersion, string? gate = null, string? baseline = null) =>
        RunAndWaitAsync(owner, new CreateExecutionRequest(null, "test", null, null, null, Trials, null, new JsonObject { ["serverVersion"] = serverVersion })
            { Dataset = "gold", Gate = gate, Baseline = baseline });

    private static async Task<ExecutionDto> RunAndWaitAsync(HttpClient owner, CreateExecutionRequest request)
    {
        var created = await ReadAsync<ExecutionDto>(owner.PostAsJsonAsync("/api/v1/projects/stock/executions", request, Ct), HttpStatusCode.Created);
        var done = await WaitAsync(owner, created.Id, e => e.Status is "completed" or "failed" or "cancelled");
        Assert.Equal("completed", done.Status);
        return done;
    }

    private static Task<List<RegressionComparisonDto>> RegressionAsync(HttpClient client, Guid execution) =>
        ReadAsync<List<RegressionComparisonDto>>(client.GetAsync($"/api/v1/projects/stock/executions/{execution}/regression", Ct));

    private static async Task<T> ReadAsync<T>(Task<HttpResponseMessage> call, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await call;
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private static Task<HttpResponseMessage> SendWithETag(HttpClient client, HttpMethod method, string path, string etag)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(etag));
        return client.SendAsync(request, Ct);
    }
}
