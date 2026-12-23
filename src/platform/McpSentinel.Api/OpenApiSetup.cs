using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace McpSentinel.Api;

/// <summary>
/// The OpenAPI document (ARCHITECTURE §15) the TypeScript client is generated from. Served at
/// <c>/openapi/v1.json</c> to authenticated callers; a snapshot in <c>packages/api-client/openapi.json</c> is compared
/// with it by a test, so the client cannot silently drift from the Api.
/// </summary>
internal static class OpenApiSetup
{
    public const string Document = "v1";

    public static IServiceCollection AddSentinelOpenApi(this IServiceCollection services) =>
        services.AddOpenApi(Document, o => o.AddOperationTransformer(DeclareRouteParameters).AddDocumentTransformer((document, _, _) =>
        {
            document.Info = new OpenApiInfo
            {
                Title = "MCP TestLab API",
                Version = "v1",
                Description = "Platform API. Errors are RFC 9457 Problem Details with type urn:mcp-sentinel:problem:<code>. " +
                              "Editable resources return an ETag; updates require If-Match. Cookie-authenticated state changes require X-XSRF-TOKEN.",
            };
            document.Servers = [];   // same origin; no environment-specific URLs in the snapshot
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
            {
                ["bearer"] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http, Scheme = "bearer",
                    Description = "IdP access token (CLI, VS Code) or Sentinel API token (sntp_… personal, sntc_… CI).",
                },
                ["session"] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Cookie, Name = Auth.Authentication.SessionCookie,
                    Description = "Dashboard session (BFF). State changes also need the anti-forgery header from GET /bff/antiforgery.",
                },
            };
            return Task.CompletedTask;
        }));

    /// <summary>
    /// Route values that the permission filter reads (e.g. <c>{projectKey}</c>) are not handler parameters, so ASP.NET
    /// does not describe them; every <c>{name}</c> of the route template is declared as a required path parameter.
    /// </summary>
    private static Task DeclareRouteParameters(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken _)
    {
        var template = context.Description.RelativePath ?? "";
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(template, @"\{(?<name>[^}:?]+)"))
        {
            var name = m.Groups["name"].Value;
            operation.Parameters ??= [];
            if (operation.Parameters.Any(p => p.In == ParameterLocation.Path && p.Name == name)) continue;
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = name, In = ParameterLocation.Path, Required = true, Schema = new OpenApiSchema { Type = JsonSchemaType.String },
            });
        }

        return Task.CompletedTask;
    }

    /// <summary>Problem responses every /api endpoint may return; If-Match endpoints add 412/428 themselves.</summary>
    public static RouteGroupBuilder WithProblemResponses(this RouteGroupBuilder group) =>
        group.ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
}
