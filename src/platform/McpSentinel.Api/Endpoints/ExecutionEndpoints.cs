using McpSentinel.Api.Auth;
using McpSentinel.Application.Executions;
using McpSentinel.Contracts.Executions;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace McpSentinel.Api.Endpoints;

internal static class ExecutionEndpoints
{
    private const string P = "projectKey";

    public static void MapExecutions(this RouteGroupBuilder root)
    {
        var executions = root.MapGroup("/projects/{projectKey}/executions").WithTags("Executions");
        executions.MapPost("", async Task<Results<Created<ExecutionDto>, Ok<ExecutionDto>>> (HttpContext http, CreateExecutionRequest r,
                [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, ExecutionService s, CancellationToken ct) =>
            {
                // 201 for a new execution; 200 with the existing one when the same request is retried with the same key.
                var (execution, created) = await s.CreateAsync(http.GetCaller(), http.Project(), r, idempotencyKey, ct);
                return created ? TypedResults.Created($"/api/v1/projects/{http.Project().Key}/executions/{execution.Id}", execution) : TypedResults.Ok(execution);
            })
            .RequirePermission("executions.run", P).RequireRateLimiting(RateLimits.Expensive);
        // One call of one tool with typed values; read like a run: its status here, its answer at items/tool-try/0/1/trace.
        root.MapPost("/projects/{projectKey}/tool-tries", async (HttpContext http, ToolTryRequest r, ExecutionService s, CancellationToken ct) =>
            {
                var execution = await s.TryToolAsync(http.GetCaller(), http.Project(), r, ct);
                return TypedResults.Created($"/api/v1/projects/{http.Project().Key}/executions/{execution.Id}", execution);
            })
            .WithTags("Executions").RequirePermission("executions.run", P).RequireRateLimiting(RateLimits.Expensive);
        // Cost estimate (OQ-13): the same request as a run, checked the same way, nothing created.
        executions.MapPost("/estimate", (HttpContext http, CreateExecutionRequest r, ExecutionService s, CancellationToken ct) =>
                s.EstimateAsync(http.GetCaller(), http.Project(), r, ct))
            .RequirePermission("executions.run", P).RequireRateLimiting(RateLimits.Expensive);
        executions.MapGet("", (HttpContext http, DateTime? before, int? limit, ExecutionService s, CancellationToken ct) =>
                s.ListAsync(http.Project(), before is { } b ? DateTime.SpecifyKind(b.ToUniversalTime(), DateTimeKind.Utc) : null, limit, ct))
            .RequirePermission("results.read", P);
        executions.MapGet("/{executionId:guid}", async Task<Results<Ok<ExecutionDto>, StatusCodeHttpResult>> (HttpContext http, Guid executionId,
                [FromHeader(Name = "If-None-Match")] string? ifNoneMatch, ExecutionService s, CancellationToken ct) =>
            {
                // Live progress (ARCHITECTURE §14): pollers send the ETag back and get 304 until something changed.
                var (execution, etag) = await s.GetIfChangedAsync(http.Project(), executionId, ifNoneMatch, ct);
                http.Response.Headers.ETag = etag;
                return execution is null ? TypedResults.StatusCode(StatusCodes.Status304NotModified) : TypedResults.Ok(execution);
            })
            .RequirePermission("results.read", P);
        executions.MapGet("/{executionId:guid}/results", (HttpContext http, Guid executionId, ExecutionService s, CancellationToken ct) =>
                s.ResultsAsync(http.Project(), executionId, ct))
            .RequirePermission("results.read", P);
        executions.MapGet("/{executionId:guid}/criteria", (HttpContext http, Guid executionId, ExecutionService s, CancellationToken ct) =>
                s.CriteriaAsync(http.Project(), executionId, ct))
            .RequirePermission("results.read", P);
        executions.MapGet("/{executionId:guid}/items", (HttpContext http, Guid executionId, ExecutionService s, CancellationToken ct) =>
                s.ItemsAsync(http.Project(), executionId, ct))
            .RequirePermission("results.read", P);
        // Regression (EVALUATION-SPEC §11): the comparisons stored when the run finished, or one computed now with any completed run.
        // Legal hold (DATABASE-DESIGN §9): retention keeps the run's evidence while it is set.
        executions.MapPut("/{executionId:guid}/legal-hold", (HttpContext http, Guid executionId, LegalHoldRequest r, ExecutionService s, CancellationToken ct) =>
                s.SetLegalHoldAsync(http.Project(), executionId, r, ct))
            .RequirePermission("project.manage", P);
        executions.MapGet("/{executionId:guid}/regression", (HttpContext http, Guid executionId, RegressionService s, CancellationToken ct) =>
                s.ComparisonsAsync(http.Project(), executionId, ct))
            .RequirePermission("results.read", P);
        executions.MapGet("/{executionId:guid}/compare", (HttpContext http, Guid executionId, Guid baseline, string? intended, RegressionService s,
                CancellationToken ct) => s.CompareAsync(http.Project(), executionId, baseline, intended, ct))
            .RequirePermission("results.read", P);
        executions.MapGet("/{executionId:guid}/gate", (HttpContext http, Guid executionId, GateService s, CancellationToken ct) =>
                s.EvaluationsAsync(http.Project(), executionId, ct))
            .RequirePermission("results.read", P);
        // Triage (USER-WORKFLOWS §8): the run's failures with the active triage covering each; labelling an item's scenario.
        executions.MapGet("/{executionId:guid}/failures", (HttpContext http, Guid executionId, TriageService s, CancellationToken ct) =>
                s.ExecutionFailuresAsync(http.Project(), executionId, ct))
            .RequirePermission("results.read", P);
        executions.MapPost("/{executionId:guid}/items/{scenario}/{target:int}/{trial:int}/triage", (HttpContext http, Guid executionId, string scenario, int target,
                int trial, TriageRequest r, TriageService s, CancellationToken ct) =>
                s.TriageItemAsync(http.GetCaller(), http.Project(), executionId, scenario, target, trial, r, ct))
            .RequirePermission("results.triage", P);
        // An item's address is what it is: scenario key, target ordinal (0 = no model), trial (from 1).
        executions.MapGet("/{executionId:guid}/items/{scenario}/{target:int}/{trial:int}", (HttpContext http, Guid executionId, string scenario, int target, int trial,
                ExecutionService s, CancellationToken ct) => s.ItemAsync(http.Project(), executionId, scenario, target, trial, ct))
            .RequirePermission("results.read", P);
        // Tool arguments and results, model turns, raw messages (masked): raw payloads (SECURITY §4.2).
        executions.MapGet("/{executionId:guid}/items/{scenario}/{target:int}/{trial:int}/trace", (HttpContext http, Guid executionId, string scenario, int target,
                int trial, ExecutionService s, CancellationToken ct) => s.TraceAsync(http.Project(), executionId, scenario, target, trial, ct))
            .RequirePermission("results.read-raw", P);
        // executions.cancel, or the caller's own execution (checked by the use case): visibility is the gate here.
        executions.MapPost("/{executionId:guid}/cancel", (HttpContext http, Guid executionId, ExecutionService s, CancellationToken ct) =>
                s.CancelAsync(http.GetCaller(), http.Project(), executionId, ct))
            .RequirePermission("results.read", P);

        // Quality gate policies (EVALUATION-SPEC §13): versioned per project, one project default, overridable per dataset.
        var policies = root.MapGroup("/projects/{projectKey}/gate-policies").WithTags("Quality gates");
        policies.MapGet("", (HttpContext http, GateService s, CancellationToken ct) => s.ListAsync(http.Project(), ct))
            .RequirePermission("results.read", P);
        policies.MapPost("", async (HttpContext http, GatePolicyContentRequest r, GateService s, CancellationToken ct) =>
                TypedResults.Created((string?)null, await s.CreateAsync(http.GetCaller(), http.Project(), r, ct)))
            .RequirePermission("gates.manage", P);
        policies.MapGet("/{policyKey}", (HttpContext http, string policyKey, GateService s, CancellationToken ct) => s.GetAsync(http.Project(), policyKey, ct))
            .RequirePermission("results.read", P);
        policies.MapGet("/{policyKey}/versions/{number:int}", (HttpContext http, string policyKey, int number, GateService s, CancellationToken ct) =>
                s.GetVersionAsync(http.Project(), policyKey, number, ct))
            .RequirePermission("results.read", P);
        policies.MapPost("/{policyKey}/versions", async (HttpContext http, string policyKey, GatePolicyContentRequest r, GateService s, CancellationToken ct) =>
                TypedResults.Created((string?)null, await s.NewVersionAsync(http.GetCaller(), http.Project(), policyKey, r, ct)))
            .RequirePermission("gates.manage", P);
        policies.MapPut("/{policyKey}/project-default", (HttpContext http, string policyKey, SetProjectDefaultGateRequest r, GateService s, CancellationToken ct) =>
                s.SetProjectDefaultAsync(http.Project(), policyKey, r, ct))
            .RequirePermission("gates.manage", P);
        root.MapPut("/projects/{projectKey}/datasets/{datasetKey}/gate", (HttpContext http, string datasetKey, SetDatasetGateRequest r, GateService s,
                CancellationToken ct) => s.SetDatasetGateAsync(http.Project(), datasetKey, r, ct))
            .WithTags("Datasets").RequirePermission("gates.manage", P);

        var triage = root.MapGroup("/projects/{projectKey}/triage").WithTags("Triage");
        triage.MapGet("", (HttpContext http, string? scenario, bool? resolved, TriageService s, CancellationToken ct) =>
                s.ListAsync(http.Project(), scenario, resolved ?? false, ct))
            .RequirePermission("results.read", P);
        triage.MapPost("/{triageId:guid}/resolve", (HttpContext http, Guid triageId, ResolveTriageRequest r, TriageService s, CancellationToken ct) =>
                s.ResolveAsync(http.GetCaller(), http.Project(), triageId, r, ct))
            .RequirePermission("results.triage", P);

        // Release Readiness and sign-off (USER-WORKFLOWS §7): the version label is a query or body value (labels may contain '/').
        var releases = root.MapGroup("/projects/{projectKey}/servers/{serverKey}").WithTags("Releases");
        releases.MapGet("/release-versions", (HttpContext http, string serverKey, ReleaseService s, CancellationToken ct) => s.VersionsAsync(http.Project(), serverKey, ct))
            .RequirePermission("results.read", P);
        releases.MapGet("/release-readiness", (HttpContext http, string serverKey, string version, ReleaseService s, CancellationToken ct) =>
                s.ReadinessAsync(http.Project(), serverKey, version, ct))
            .RequirePermission("results.read", P);
        releases.MapGet("/release-assessments", (HttpContext http, string serverKey, string? version, ReleaseService s, CancellationToken ct) =>
                s.AssessmentsAsync(http.Project(), serverKey, version, ct))
            .RequirePermission("results.read", P);
        releases.MapGet("/release-assessments/{assessmentId:guid}", (HttpContext http, string serverKey, Guid assessmentId, ReleaseService s, CancellationToken ct) =>
                s.AssessmentAsync(http.Project(), serverKey, assessmentId, ct))
            .RequirePermission("results.read", P);
        releases.MapPost("/release-assessments", async (HttpContext http, string serverKey, ReleaseDecisionRequest r, ReleaseService s, CancellationToken ct) =>
                TypedResults.Created((string?)null, await s.DecideAsync(http.GetCaller(), http.Project(), serverKey, r, ct)))
            .RequirePermission("release.assess", P);

        var pools = root.MapGroup("/worker-pools").WithTags("Executions");
        pools.MapGet("", (WorkerPoolService s, CancellationToken ct) => s.ListAsync(ct)).RequirePermission("workers.manage");

        var workers = root.MapGroup("/workers").WithTags("Executions");
        workers.MapGet("", (int? hours, WorkerPoolService s, CancellationToken ct) => s.ListWorkersAsync(hours, ct)).RequirePermission("workers.manage");
        workers.MapDelete("/{workerId:guid}", async (Guid workerId, WorkerPoolService s, CancellationToken ct) =>
            {
                await s.RemoveWorkerAsync(workerId, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("workers.manage");
        workers.MapPost("/{workerId:guid}/{action:regex(^(drain|disable|activate)$)}", (Guid workerId, string action, WorkerPoolService s, CancellationToken ct) =>
                s.SetWorkerStatusAsync(workerId, action, ct))
            .RequirePermission("workers.manage");
        // Worker keys (SECURITY §3.2): how workers authenticate without an identity provider.
        var keys = root.MapGroup("/worker-keys").WithTags("Executions");
        keys.MapGet("", (Application.Workers.WorkerKeyService s, CancellationToken ct) => s.ListAsync(ct)).RequirePermission("workers.manage");
        keys.MapPost("", async (HttpContext http, CreateWorkerKeyRequest r, Application.Workers.WorkerKeyService s, CancellationToken ct) =>
                TypedResults.Created((string?)null, await s.CreateAsync(http.GetCaller(), r, ct)))
            .RequirePermission("workers.manage").RequireRateLimiting(RateLimits.Expensive);
        keys.MapDelete("/{keyId:guid}", async (Guid keyId, Application.Workers.WorkerKeyService s, CancellationToken ct) =>
            {
                await s.RevokeAsync(keyId, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("workers.manage");
        pools.MapPost("", async (CreateWorkerPoolRequest r, WorkerPoolService s, CancellationToken ct) =>
                TypedResults.Created((string?)null, await s.CreateAsync(r, ct)))
            .RequirePermission("workers.manage");

        // Where workers may connect (SECURITY §8.2); without a matching rule a worker refuses the connection.
        var network = root.MapGroup("/network-rules").WithTags("Executions");
        network.MapGet("", (NetworkRuleService s, CancellationToken ct) => s.ListAsync(ct)).RequirePermission("network.manage");
        network.MapPost("", async (CreateNetworkRuleRequest r, NetworkRuleService s, CancellationToken ct) =>
                TypedResults.Created((string?)null, await s.CreateAsync(r, ct)))
            .RequirePermission("network.manage");
        network.MapDelete("/{ruleId:guid}", async (Guid ruleId, NetworkRuleService s, CancellationToken ct) =>
            {
                await s.DeleteAsync(ruleId, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("network.manage");
    }
}
