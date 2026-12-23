using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;

namespace McpSentinel.Api.Auth;

/// <summary>
/// Every <c>/api</c> endpoint declares its access rule, and the permission-matrix tests read these declarations
/// (SECURITY §4: "every endpoint has an authorization test across all roles"). An endpoint without one fails that test.
/// </summary>
public interface IAccessRule;

/// <summary>Needs <see cref="Permission"/>; in the project named by route value <see cref="ProjectRouteValue"/>, or globally.</summary>
public sealed record PermissionRule(string Permission, string? ProjectRouteValue) : IAccessRule;

/// <summary>Any authenticated caller; the use case itself decides (e.g. "your own tokens only").</summary>
public sealed record AnyCallerRule(string Reason) : IAccessRule;

internal static class AccessRules
{
    internal const string ProjectItem = "sentinel:project";

    /// <summary>The project the permission filter resolved and authorized for this request.</summary>
    public static ProjectRef Project(this HttpContext http) =>
        http.Items[ProjectItem] as ProjectRef ?? throw new InvalidOperationException("No project was authorized for this endpoint.");

    public static RouteHandlerBuilder RequirePermission(this RouteHandlerBuilder endpoint, string permission, string? projectRouteValue = null) =>
        endpoint.WithMetadata(new PermissionRule(permission, projectRouteValue)).AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            Guid? projectId = null;
            if (projectRouteValue is not null)
            {
                var key = http.GetRouteValue(projectRouteValue) as string ?? "";
                var project = await http.RequestServices.GetRequiredService<IProjectDirectory>().FindByKeyAsync(key, http.RequestAborted)
                    ?? throw new NotFoundException("project-not-found", $"No project '{key}'.");
                http.Items[ProjectItem] = project;
                projectId = project.Id;
            }

            await http.RequestServices.GetRequiredService<AccessEvaluator>().RequireAsync(http.GetCaller(), permission, projectId, http.RequestAborted);
            return await next(ctx);
        });

    public static RouteHandlerBuilder AllowAnyCaller(this RouteHandlerBuilder endpoint, string reason) =>
        endpoint.WithMetadata(new AnyCallerRule(reason));
}
