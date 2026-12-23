using McpSentinel.Api.Auth;
using McpSentinel.Application.Workers;
using McpSentinel.Contracts.Workers;

namespace McpSentinel.Api.Endpoints;

/// <summary>Worker protocol, <c>/internal/v1</c> (ARCHITECTURE §15): worker principals only, never people or API tokens.</summary>
internal static class WorkerEndpoints
{
    public static void MapWorkerProtocol(this IEndpointRouteBuilder app, SentinelAuthOptions options)
    {
        // Not in the public OpenAPI document: the .NET worker uses McpSentinel.Contracts directly.
        var w = app.MapGroup("/internal/v1").ExcludeFromDescription()
            .RequireAuthorization(p => p.AddAuthenticationSchemes(Authentication.WorkerSchemes(options)).RequireClaim(SentinelClaims.Kind, "worker"));
        w.MapPost("/workers/register", async (HttpContext http, RegisterWorkerRequest r, WorkerProtocolService s, CancellationToken ct) =>
            TypedResults.Created((string?)null, await s.RegisterAsync(Client(http), r, ct, KeyPools(http))));
        w.MapPost("/workers/{workerId:guid}/heartbeat", (HttpContext http, Guid workerId, WorkerHeartbeatRequest r, WorkerProtocolService s, CancellationToken ct) =>
            s.HeartbeatAsync(Client(http), workerId, r, ct));
        w.MapPost("/workers/{workerId:guid}/server-checks/due", (HttpContext http, Guid workerId, WorkerProtocolService s, CancellationToken ct) =>
            s.DueServerChecksAsync(Client(http), workerId, ct));
        w.MapPost("/workers/{workerId:guid}/server-checks", async (HttpContext http, Guid workerId, ServerCheckResults r, WorkerProtocolService s, CancellationToken ct) =>
        {
            await s.ServerChecksAsync(Client(http), workerId, r, ct);
            return TypedResults.NoContent();
        });
        w.MapPost("/jobs/{jobId:guid}/claim", (HttpContext http, Guid jobId, ClaimJobRequest r, WorkerProtocolService s, CancellationToken ct) =>
            s.ClaimAsync(Client(http), jobId, r, ct));
        w.MapPost("/jobs/{jobId:guid}/heartbeat", (HttpContext http, Guid jobId, LeaseRequest r, WorkerProtocolService s, CancellationToken ct) =>
            s.ExtendLeaseAsync(Client(http), jobId, r, ct));
        w.MapPost("/jobs/{jobId:guid}/secrets", (HttpContext http, Guid jobId, LeaseRequest r, WorkerProtocolService s, CancellationToken ct) =>
            s.SecretsAsync(Client(http), jobId, r, ct));
        // ADR-022 (M9.2): the single-flight token broker for delegated OAuth credentials.
        w.MapPost("/jobs/{jobId:guid}/oauth/{secretName}/token", (HttpContext http, Guid jobId, string secretName, LeaseRequest r, WorkerProtocolService s, CancellationToken ct) =>
            s.OAuthTokenAsync(Client(http), jobId, secretName, r, ct));
        w.MapPost("/jobs/{jobId:guid}/oauth/{secretName}/token/complete", async (HttpContext http, Guid jobId, string secretName, OAuthTokenCompletion r,
            WorkerProtocolService s, CancellationToken ct) =>
        {
            await s.OAuthTokenCompleteAsync(Client(http), jobId, secretName, r, ct);
            return Results.NoContent();
        });
        w.MapPost("/items/{itemId:long}/results", async (HttpContext http, long itemId, ItemResultRequest r, WorkerProtocolService s, CancellationToken ct) =>
        {
            await s.ResultAsync(Client(http), itemId, r, ct);
            return TypedResults.NoContent();
        });
        w.MapPost("/jobs/{jobId:guid}/discovery", async (HttpContext http, Guid jobId, DiscoveryResultRequest r, WorkerProtocolService s, CancellationToken ct) =>
        {
            await s.DiscoveryResultAsync(Client(http), jobId, r, ct);
            return TypedResults.NoContent();
        });
        w.MapPost("/jobs/{jobId:guid}/oauth-sign-in", async (HttpContext http, Guid jobId, OAuthSignInResultRequest r, WorkerProtocolService s, CancellationToken ct) =>
        {
            await s.OAuthSignInResultAsync(Client(http), jobId, r, ct);
            return TypedResults.NoContent();
        });
        w.MapPost("/jobs/{jobId:guid}/generation", async (HttpContext http, Guid jobId, GenerationResultRequest r, WorkerProtocolService s, CancellationToken ct) =>
        {
            await s.GenerationResultAsync(Client(http), jobId, r, ct);
            return TypedResults.NoContent();
        });
        w.MapPost("/jobs/{jobId:guid}/complete", async (HttpContext http, Guid jobId, CompleteJobRequest r, WorkerProtocolService s, CancellationToken ct) =>
        {
            await s.CompleteAsync(Client(http), jobId, r, ct);
            return TypedResults.NoContent();
        });
    }

    private static string Client(HttpContext http) => http.User.FindFirst(SentinelClaims.WorkerClient)!.Value;

    /// <summary>The pools of the worker key the request authenticated with; null for IdP client credentials.</summary>
    private static IReadOnlyCollection<string>? KeyPools(HttpContext http) =>
        http.User.Identity?.AuthenticationType == Authentication.WorkerKey ? [.. http.User.FindAll(SentinelClaims.WorkerPool).Select(c => c.Value)] : null;
}
