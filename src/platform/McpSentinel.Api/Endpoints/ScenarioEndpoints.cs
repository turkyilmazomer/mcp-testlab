using McpSentinel.Api.Auth;
using McpSentinel.Application.Common;
using McpSentinel.Application.Scenarios;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Domain.Scenarios;

namespace McpSentinel.Api.Endpoints;

/// <summary>The scenario lifecycle (DOMAIN-MODEL §5). Versions are addressed by number; the draft also as <c>…/draft</c>.</summary>
internal static class ScenarioEndpoints
{
    private const string P = "projectKey";

    public static void MapScenarios(this RouteGroupBuilder root)
    {
        var scenarios = root.MapGroup("/projects/{projectKey}/scenarios").WithTags("Scenarios");
        scenarios.MapGet("", (HttpContext http, string? state, string? tag, string? tool, string? server, ScenarioService s, CancellationToken ct) =>
                s.ListAsync(http.Project(), new ScenarioFilter(state, tag, tool, server), ct))
            .RequirePermission("scenarios.read", P);
        scenarios.MapPost("", async (HttpContext http, CreateScenarioRequest r, ScenarioService s, CancellationToken ct) =>
                TaggedCreated(http, await s.CreateAsync(http.GetCaller(), http.Project(), r, ct)))
            .RequirePermission("scenarios.edit", P);
        scenarios.MapGet("/{scenarioKey}", (HttpContext http, string scenarioKey, ScenarioService s, CancellationToken ct) =>
                s.GetAsync(http.Project(), scenarioKey, ct))
            .RequirePermission("scenarios.read", P);
        scenarios.MapGet("/{scenarioKey}/versions/{number:int}", async (HttpContext http, string scenarioKey, int number, ScenarioService s, CancellationToken ct) =>
                Tagged(http, await s.GetVersionAsync(http.Project(), scenarioKey, number, ct)))
            .RequirePermission("scenarios.read", P);
        scenarios.MapPut("/{scenarioKey}/draft", async (HttpContext http, string scenarioKey, UpdateDraftRequest r, ScenarioService s, CancellationToken ct) =>
                Tagged(http, await s.UpdateDraftAsync(http.GetCaller(), http.Project(), scenarioKey, r, IfMatch(http), ct)))
            .RequirePermission("scenarios.edit", P)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed).ProducesProblem(StatusCodes.Status428PreconditionRequired);
        scenarios.MapPost("/{scenarioKey}/revisions", async (HttpContext http, string scenarioKey, ScenarioService s, CancellationToken ct) =>
                TaggedCreated(http, await s.NewRevisionAsync(http.GetCaller(), http.Project(), scenarioKey, ct)))
            .RequirePermission("scenarios.edit", P);
        scenarios.MapPost("/{scenarioKey}/draft/submit", async (HttpContext http, string scenarioKey, ScenarioService s, CancellationToken ct) =>
                Tagged(http, await s.SubmitAsync(http.Project(), scenarioKey, IfMatch(http), ct)))
            .RequirePermission("scenarios.submit", P)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed).ProducesProblem(StatusCodes.Status428PreconditionRequired);
        scenarios.MapPost("/{scenarioKey}/versions/{number:int}/reviews", async (HttpContext http, string scenarioKey, int number, AddReviewRequest r,
                ScenarioService s, CancellationToken ct) => Tagged(http, await s.ReviewAsync(http.GetCaller(), http.Project(), scenarioKey, number, r, ct)))
            .RequirePermission("scenarios.approve", P);
        scenarios.MapPost("/{scenarioKey}/versions/{number:int}/approve", async (HttpContext http, string scenarioKey, int number, DecideRequest r,
                ScenarioService s, CancellationToken ct) =>
                Tagged(http, await s.DecideAsync(http.GetCaller(), http.Project(), scenarioKey, number, ApprovalDecision.Approved, r, ct)))
            .RequirePermission("scenarios.approve", P);
        scenarios.MapPost("/{scenarioKey}/versions/{number:int}/reject", async (HttpContext http, string scenarioKey, int number, DecideRequest r,
                ScenarioService s, CancellationToken ct) =>
                Tagged(http, await s.DecideAsync(http.GetCaller(), http.Project(), scenarioKey, number, ApprovalDecision.Rejected, r, ct)))
            .RequirePermission("scenarios.approve", P);
        scenarios.MapPost("/{scenarioKey}/deprecate", (HttpContext http, string scenarioKey, DeprecateScenarioRequest r, ScenarioService s, CancellationToken ct) =>
                s.DeprecateAsync(http.Project(), scenarioKey, r, ct))
            .RequirePermission("scenarios.deprecate", P);
        scenarios.MapDelete("/{scenarioKey}", async (HttpContext http, string scenarioKey, ScenarioService s, CancellationToken ct) =>
            {
                await s.DeleteAsync(http.Project(), scenarioKey, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("scenarios.deprecate", P)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // Central generation (M5.5): a worker drafts scenarios from the environment's latest catalog snapshot; poll the request.
        var generations = root.MapGroup("/projects/{projectKey}/generation-requests").WithTags("Scenarios");
        generations.MapPost("", async (HttpContext http, CreateGenerationRequest r, GenerationService s, CancellationToken ct) =>
                TypedResults.Created((string?)null, await s.RequestAsync(http.GetCaller(), http.Project(), r, ct)))
            .RequirePermission("scenarios.generate", P).RequireRateLimiting(RateLimits.Expensive);
        // "Suggest with AI" for an environment's tools: a generation request with template tool-classification@1 (poll it below).
        root.MapPost("/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/tool-classification-suggestions",
                async (HttpContext http, string serverKey, string environmentKey, CreateToolClassificationRequest r, GenerationService s, CancellationToken ct) =>
                    TypedResults.Created((string?)null, await s.RequestToolClassificationAsync(http.GetCaller(), http.Project(), serverKey, environmentKey, r, ct)))
            .WithTags("Servers").RequirePermission("toolpolicy.manage", P).RequireRateLimiting(RateLimits.Expensive);
        generations.MapGet("", (HttpContext http, int? limit, GenerationService s, CancellationToken ct) => s.ListAsync(http.Project(), limit, ct))
            .RequirePermission("scenarios.read", P);
        generations.MapGet("/{id:guid}", (HttpContext http, Guid id, GenerationService s, CancellationToken ct) => s.GetAsync(http.Project(), id, ct))
            .RequirePermission("scenarios.read", P);

        // Requirements & Coverage (USER-WORKFLOWS §3.1) of one server, computed from the stored versions.
        // Catalog diff and impact (USER-WORKFLOWS §7): two discovered snapshots, by default the latest and the one before it.
        root.MapGet("/projects/{projectKey}/servers/{serverKey}/catalog-impact", (HttpContext http, string serverKey, Guid? from, Guid? to, CatalogImpactService s,
                CancellationToken ct) => s.GetAsync(http.Project(), serverKey, from, to, ct))
            .WithTags("Coverage").RequirePermission("scenarios.read", P);
        root.MapGet("/projects/{projectKey}/coverage", (HttpContext http, string server, CoverageService s, CancellationToken ct) => s.GetAsync(http.Project(), server, ct))
            .WithTags("Scenarios").RequirePermission("scenarios.read", P);

        // YAML ↔ platform synchronization (USER-WORKFLOWS §5): `sentinel sync status|pull|push`, `sync pull --dataset`.
        var sync = root.MapGroup("/projects/{projectKey}/sync").WithTags("Sync");
        sync.MapGet("/scenarios", (HttpContext http, ScenarioService s, CancellationToken ct) => s.SyncIndexAsync(http.Project(), ct))
            .RequirePermission("scenarios.read", P);
        sync.MapGet("/scenarios/{scenarioKey}/versions/{number:int}", (HttpContext http, string scenarioKey, int number, ScenarioService s, CancellationToken ct) =>
                s.ExportAsync(http.Project(), scenarioKey, number, ct))
            .RequirePermission("scenarios.read", P);
        sync.MapPost("/push", (HttpContext http, SyncPushRequest r, ScenarioService s, CancellationToken ct) => s.PushAsync(http.GetCaller(), http.Project(), r, ct))
            .RequirePermission("scenarios.edit", P);
        sync.MapGet("/datasets/{datasetKey}", (HttpContext http, string datasetKey, string? version, Application.Datasets.DatasetService s, CancellationToken ct) =>
                s.ExportAsync(http.Project(), datasetKey, version, ct))
            .RequirePermission("scenarios.read", P);
    }

    /// <summary>A version's rowversion as a strong ETag: editing and submitting the draft send it back in If-Match.</summary>
    private static Microsoft.AspNetCore.Http.HttpResults.Ok<ScenarioVersionDto> Tagged(HttpContext http, ScenarioVersionDto version)
    {
        http.Response.Headers.ETag = version.ETag;
        return TypedResults.Ok(version);
    }

    private static Microsoft.AspNetCore.Http.HttpResults.Created<ScenarioVersionDto> TaggedCreated(HttpContext http, ScenarioVersionDto version)
    {
        http.Response.Headers.ETag = version.ETag;
        return TypedResults.Created((string?)null, version);
    }

    private static byte[]? IfMatch(HttpContext http) => Versions.FromIfMatch(http.Request.Headers.IfMatch.ToString());
}
