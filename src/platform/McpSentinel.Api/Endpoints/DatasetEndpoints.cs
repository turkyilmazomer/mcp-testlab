using McpSentinel.Api.Auth;
using McpSentinel.Application.Datasets;
using McpSentinel.Application.Executions;
using McpSentinel.Application.Scenarios;
using McpSentinel.Contracts.Datasets;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Scenarios;

namespace McpSentinel.Api.Endpoints;

/// <summary>Test suites (DOMAIN-MODEL §4) and golden datasets (§6). Dataset versions are addressed by number; the draft also as <c>…/draft</c>.</summary>
internal static class DatasetEndpoints
{
    private const string P = "projectKey";

    public static void MapSuitesAndDatasets(this RouteGroupBuilder root)
    {
        var suites = root.MapGroup("/projects/{projectKey}/suites").WithTags("Suites");
        suites.MapGet("", (HttpContext http, SuiteService s, CancellationToken ct) => s.ListAsync(http.Project(), ct))
            .RequirePermission("scenarios.read", P);
        suites.MapPost("", async (HttpContext http, CreateSuiteRequest r, SuiteService s, CancellationToken ct) =>
                TypedResults.Created((string?)null, await s.CreateAsync(http.Project(), r, ct)))
            .RequirePermission("scenarios.edit", P);
        suites.MapGet("/{suiteKey}", (HttpContext http, string suiteKey, SuiteService s, CancellationToken ct) => s.GetAsync(http.Project(), suiteKey, ct))
            .RequirePermission("scenarios.read", P);
        suites.MapPut("/{suiteKey}", (HttpContext http, string suiteKey, UpdateSuiteRequest r, SuiteService s, CancellationToken ct) =>
                s.UpdateAsync(http.Project(), suiteKey, r, ct))
            .RequirePermission("scenarios.edit", P);
        suites.MapDelete("/{suiteKey}", async (HttpContext http, string suiteKey, SuiteService s, CancellationToken ct) =>
            {
                await s.DeleteAsync(http.Project(), suiteKey, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("scenarios.edit", P);
        suites.MapPut("/{suiteKey}/entries/{scenarioKey}", (HttpContext http, string suiteKey, string scenarioKey, PutSuiteEntryRequest r, SuiteService s,
                CancellationToken ct) => s.PutEntryAsync(http.Project(), suiteKey, scenarioKey, r, ct))
            .RequirePermission("scenarios.edit", P);
        suites.MapDelete("/{suiteKey}/entries/{scenarioKey}", (HttpContext http, string suiteKey, string scenarioKey, SuiteService s, CancellationToken ct) =>
                s.RemoveEntryAsync(http.Project(), suiteKey, scenarioKey, ct))
            .RequirePermission("scenarios.edit", P);

        var datasets = root.MapGroup("/projects/{projectKey}/datasets").WithTags("Datasets");
        datasets.MapGet("", (HttpContext http, DatasetService s, CancellationToken ct) => s.ListAsync(http.Project(), ct))
            .RequirePermission("scenarios.read", P);
        datasets.MapPost("", async (HttpContext http, CreateDatasetRequest r, DatasetService s, CancellationToken ct) =>
                TypedResults.Created((string?)null, await s.CreateAsync(http.GetCaller(), http.Project(), r, ct)))
            .RequirePermission("datasets.manage", P);
        datasets.MapGet("/{datasetKey}", (HttpContext http, string datasetKey, DatasetService s, CancellationToken ct) => s.GetAsync(http.Project(), datasetKey, ct))
            .RequirePermission("scenarios.read", P);
        datasets.MapDelete("/{datasetKey}", async (HttpContext http, string datasetKey, DatasetService s, CancellationToken ct) =>
            {
                await s.DeleteAsync(http.Project(), datasetKey, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("datasets.manage", P);
        datasets.MapGet("/{datasetKey}/versions/{number:int}", (HttpContext http, string datasetKey, int number, DatasetService s, CancellationToken ct) =>
                s.GetVersionAsync(http.Project(), datasetKey, number, ct))
            .RequirePermission("scenarios.read", P);
        datasets.MapGet("/{datasetKey}/diff", (HttpContext http, string datasetKey, int from, int to, DatasetService s, CancellationToken ct) =>
                s.DiffAsync(http.Project(), datasetKey, from, to, ct))
            .RequirePermission("scenarios.read", P);
        datasets.MapPost("/{datasetKey}/versions", async (HttpContext http, string datasetKey, DatasetService s, CancellationToken ct) =>
                TypedResults.Created((string?)null, await s.NewVersionAsync(http.GetCaller(), http.Project(), datasetKey, ct)))
            .RequirePermission("datasets.manage", P);
        datasets.MapPut("/{datasetKey}/draft/entries/{scenarioKey}", (HttpContext http, string datasetKey, string scenarioKey, PutDatasetEntryRequest r,
                DatasetService s, CancellationToken ct) => s.PutEntryAsync(http.Project(), datasetKey, scenarioKey, r, ct))
            .RequirePermission("datasets.manage", P);
        datasets.MapDelete("/{datasetKey}/draft/entries/{scenarioKey}", (HttpContext http, string datasetKey, string scenarioKey, DatasetService s,
                CancellationToken ct) => s.RemoveEntryAsync(http.Project(), datasetKey, scenarioKey, ct))
            .RequirePermission("datasets.manage", P);
        datasets.MapPost("/{datasetKey}/draft/update-to-latest", (HttpContext http, string datasetKey, DatasetService s, CancellationToken ct) =>
                s.UpdateToLatestAsync(http.Project(), datasetKey, ct))
            .RequirePermission("datasets.manage", P);
        datasets.MapPost("/{datasetKey}/draft/publish", (HttpContext http, string datasetKey, PublishDatasetVersionRequest r, DatasetService s, CancellationToken ct) =>
                s.PublishAsync(http.GetCaller(), http.Project(), datasetKey, r, ct))
            .RequirePermission("datasets.publish", P);
        datasets.MapPost("/{datasetKey}/versions/{number:int}/retire", (HttpContext http, string datasetKey, int number, RetireDatasetVersionRequest r,
                DatasetService s, CancellationToken ct) => s.RetireAsync(http.GetCaller(), http.Project(), datasetKey, number, r, ct))
            .RequirePermission("datasets.publish", P);
        // Quality trends: the dataset's completed runs with their verdicts and metrics, oldest first.
        datasets.MapGet("/{datasetKey}/trends", (HttpContext http, string datasetKey, string? environment, int? limit, RegressionService s, CancellationToken ct) =>
                s.TrendAsync(http.Project(), datasetKey, environment, limit, ct))
            .RequirePermission("results.read", P);
        // Baselines (DOMAIN-MODEL §7): a finished run of the dataset becomes the reference later runs are compared with.
        datasets.MapGet("/{datasetKey}/baselines", (HttpContext http, string datasetKey, RegressionService s, CancellationToken ct) =>
                s.BaselinesAsync(http.Project(), datasetKey, ct))
            .RequirePermission("results.read", P);
        datasets.MapPost("/{datasetKey}/baselines", async (HttpContext http, string datasetKey, PromoteBaselineRequest r, RegressionService s,
                CancellationToken ct) => TypedResults.Created((string?)null, await s.PromoteAsync(http.GetCaller(), http.Project(), datasetKey, r, ct)))
            .RequirePermission("baselines.promote", P);
    }
}
