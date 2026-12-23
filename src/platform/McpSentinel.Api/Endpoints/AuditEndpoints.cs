using McpSentinel.Api.Auth;
using McpSentinel.Application.Audit;

namespace McpSentinel.Api.Endpoints;

internal static class AuditEndpoints
{
    public static void MapAudit(this RouteGroupBuilder root)
    {
        var api = root.MapGroup("").WithTags("Audit");
        var audit = api.MapGroup("/audit-events");
        audit.MapGet("", (string? actor, string? project, string? entityType, string? entityId, string? action, DateTime? from, DateTime? to, long? before, int? limit,
                AuditQueries q, CancellationToken ct) => q.SearchAsync(actor, project, entityType, entityId, action, Utc(from), Utc(to), before, limit, ct))
            .RequirePermission("audit.read");
        audit.MapPost("/verify", (AuditQueries q, CancellationToken ct) => q.VerifyAsync(ct)).RequirePermission("audit.read").RequireRateLimiting(RateLimits.Expensive);
    }

    private static DateTime? Utc(DateTime? value) => value is { } v ? v.Kind == DateTimeKind.Utc ? v : DateTime.SpecifyKind(v.ToUniversalTime(), DateTimeKind.Utc) : null;
}
