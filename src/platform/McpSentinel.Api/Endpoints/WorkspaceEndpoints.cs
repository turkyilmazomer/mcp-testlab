using McpSentinel.Api.Auth;
using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Models;
using McpSentinel.Application.Registry;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Iam;
using McpSentinel.Contracts.Models;
using McpSentinel.Contracts.Workspace;
using Microsoft.AspNetCore.Http.HttpResults;

namespace McpSentinel.Api.Endpoints;

/// <summary>Teams, users, roles, projects, the server registry and the model registry (M3.3).</summary>
internal static class WorkspaceEndpoints
{
    private const string P = "projectKey";

    public static void MapDirectory(this RouteGroupBuilder root)
    {
        var api = root.MapGroup("").WithTags("Directory");
        api.MapGet("/roles", (DirectoryService d, CancellationToken ct) => d.ListRolesAsync(ct))
            .AllowAnyCaller("The role catalogue is not sensitive; the dashboard shows it when granting roles.");

        var teams = api.MapGroup("/teams");
        teams.MapGet("", (DirectoryService d, CancellationToken ct) => d.ListTeamsAsync(ct)).RequirePermission("teams.manage");
        teams.MapPost("", async (CreateTeamRequest r, DirectoryService d, CancellationToken ct) => Created(await d.CreateTeamAsync(r, ct)))
            .RequirePermission("teams.manage");
        teams.MapPut("/{teamKey}", (string teamKey, UpdateTeamRequest r, DirectoryService d, CancellationToken ct) => d.UpdateTeamAsync(teamKey, r, ct))
            .RequirePermission("teams.manage");
        teams.MapDelete("/{teamKey}", async (string teamKey, DirectoryService d, CancellationToken ct) =>
            {
                await d.DeleteTeamAsync(teamKey, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("teams.manage").ProducesProblem(StatusCodes.Status409Conflict);
        teams.MapGet("/{teamKey}/members", (string teamKey, DirectoryService d, CancellationToken ct) => d.ListTeamMembersAsync(teamKey, ct))
            .RequirePermission("teams.manage");
        teams.MapPut("/{teamKey}/members/{userId:guid}", async (HttpContext http, string teamKey, Guid userId, SetTeamMemberRequest r, DirectoryService d, CancellationToken ct) =>
            {
                await d.SetTeamMemberAsync(http.GetCaller(), teamKey, userId, r, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("teams.manage");
        teams.MapDelete("/{teamKey}/members/{userId:guid}", async (string teamKey, Guid userId, DirectoryService d, CancellationToken ct) =>
            {
                await d.RemoveTeamMemberAsync(teamKey, userId, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("teams.manage");

        var users = api.MapGroup("/users");
        users.MapGet("", (string? search, int? limit, DirectoryService d, CancellationToken ct) => d.SearchUsersAsync(search, limit, ct))
            .RequirePermission("users.manage");
        users.MapPost("/local", async (HttpContext http, CreateLocalUserRequest r, LocalAccountService accounts, CancellationToken ct) =>
                TypedResults.Created((string?)null, await accounts.CreateAsync(http.GetCaller(), r, ct)))
            .RequirePermission("users.manage").RequireRateLimiting(RateLimits.Expensive);
        users.MapPost("/{userId:guid}/password-reset", (HttpContext http, Guid userId, LocalAccountService accounts, CancellationToken ct) =>
                accounts.ResetPasswordAsync(http.GetCaller(), userId, ct))
            .RequirePermission("users.manage").RequireRateLimiting(RateLimits.Expensive);
        users.MapPost("/{userId:guid}/disable", (HttpContext http, Guid userId, DirectoryService d, CancellationToken ct) =>
                d.SetUserEnabledAsync(http.GetCaller(), userId, false, ct))
            .RequirePermission("users.manage");
        users.MapPost("/{userId:guid}/enable", (HttpContext http, Guid userId, DirectoryService d, CancellationToken ct) =>
                d.SetUserEnabledAsync(http.GetCaller(), userId, true, ct))
            .RequirePermission("users.manage");

        var global = api.MapGroup("/role-assignments");
        global.MapGet("", (DirectoryService d, CancellationToken ct) => d.ListAssignmentsAsync(null, ct)).RequirePermission("users.manage");
        global.MapPost("", async (HttpContext http, GrantRoleRequest r, DirectoryService d, CancellationToken ct) =>
                Created(await d.GrantAsync(http.GetCaller(), null, r, ct)))
            .RequirePermission("users.manage");
        global.MapDelete("/{assignmentId:guid}", async (HttpContext http, Guid assignmentId, DirectoryService d, CancellationToken ct) =>
            {
                await d.RevokeAsync(http.GetCaller(), null, assignmentId, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("users.manage");
    }

    public static void MapProjects(this RouteGroupBuilder root)
    {
        var api = root.MapGroup("").WithTags("Projects and registry");
        api.MapGet("/projects", (HttpContext http, ProjectService s, CancellationToken ct) => s.ListAsync(http.GetCaller(), ct))
            .AllowAnyCaller("Lists only projects the caller can read.");
        api.MapPost("/projects", async (HttpContext http, CreateProjectRequest r, ProjectService s, CancellationToken ct) =>
                Created(await s.CreateAsync(http.GetCaller(), r, ct)))
            .RequirePermission("teams.manage");

        var project = api.MapGroup("/projects/{projectKey}");
        project.MapGet("", async (HttpContext http, ProjectService s, CancellationToken ct) => Tagged(http, await s.GetAsync(http.Project(), ct)))
            .RequirePermission("project.read", P);
        project.MapPut("", async (HttpContext http, UpdateProjectRequest r, ProjectService s, CancellationToken ct) =>
                Tagged(http, await s.UpdateAsync(http.Project(), r, IfMatch(http), ct)))
            .RequirePermission("project.manage", P)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed).ProducesProblem(StatusCodes.Status428PreconditionRequired);
        project.MapPost("/archive", (HttpContext http, ProjectService s, CancellationToken ct) => s.ArchiveAsync(http.Project(), ct))
            .RequirePermission("project.manage", P);
        // ?confirm= repeats the project's key: a project goes with one request, so the request says which one it means.
        project.MapDelete("", async (HttpContext http, string? confirm, ProjectService s, CancellationToken ct) =>
            {
                await s.DeleteAsync(http.Project(), confirm, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("project.manage", P);
        // Execution policies (raw capture share, token and cost budgets): readable by everyone who may run.
        project.MapGet("/settings", (HttpContext http, ProjectService s, CancellationToken ct) => s.SettingsAsync(http.Project(), ct))
            .RequirePermission("project.read", P);
        project.MapPut("/settings", (HttpContext http, ProjectSettingsDto r, ProjectService s, CancellationToken ct) => s.UpdateSettingsAsync(http.Project(), r, ct))
            .RequirePermission("project.manage", P);
        project.MapPost("/environments", (HttpContext http, EnvironmentRequest r, ProjectService s, CancellationToken ct) =>
                s.AddEnvironmentAsync(http.Project(), r, ct))
            .RequirePermission("project.manage", P);

        project.MapGet("/member-candidates", (string? search, DirectoryService d, CancellationToken ct) => d.MemberCandidatesAsync(search, ct))
            .RequirePermission("members.manage", P);
        project.MapGet("/members", (HttpContext http, DirectoryService d, CancellationToken ct) => d.ListAssignmentsAsync(http.Project(), ct))
            .RequirePermission("project.read", P);
        project.MapPost("/members", async (HttpContext http, GrantRoleRequest r, DirectoryService d, CancellationToken ct) =>
                Created(await d.GrantAsync(http.GetCaller(), http.Project(), r, ct)))
            .RequirePermission("members.manage", P);
        project.MapDelete("/members/{assignmentId:guid}", async (HttpContext http, Guid assignmentId, DirectoryService d, CancellationToken ct) =>
            {
                await d.RevokeAsync(http.GetCaller(), http.Project(), assignmentId, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("members.manage", P);

        var servers = project.MapGroup("/servers");
        servers.MapGet("", (HttpContext http, ServerRegistryService s, CancellationToken ct) => s.ListAsync(http.Project(), ct))
            .RequirePermission("servers.read", P);
        servers.MapPost("", async (HttpContext http, RegisterServerRequest r, ServerRegistryService s, CancellationToken ct) =>
                Created(await s.RegisterAsync(http.Project(), r, ct)))
            .RequirePermission("servers.manage", P);
        servers.MapGet("/{serverKey}", async (HttpContext http, string serverKey, ServerRegistryService s, CancellationToken ct) =>
                Tagged(http, await s.GetAsync(http.Project(), serverKey, ct)))
            .RequirePermission("servers.read", P);
        servers.MapPut("/{serverKey}", async (HttpContext http, string serverKey, UpdateServerRequest r, ServerRegistryService s, CancellationToken ct) =>
                Tagged(http, await s.UpdateAsync(http.Project(), serverKey, r, IfMatch(http), ct)))
            .RequirePermission("servers.manage", P)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed).ProducesProblem(StatusCodes.Status428PreconditionRequired);
        servers.MapPost("/{serverKey}/archive", (HttpContext http, string serverKey, ServerRegistryService s, CancellationToken ct) =>
                s.ArchiveAsync(http.Project(), serverKey, ct))
            .RequirePermission("servers.manage", P);
        // A server never used for tests is removed; one with history is marked deleted and its runs stay readable.
        servers.MapDelete("/{serverKey}", async (HttpContext http, string serverKey, ServerRegistryService s, CancellationToken ct) =>
            {
                await s.DeleteAsync(http.Project(), serverKey, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("servers.manage", P).ProducesProblem(StatusCodes.Status409Conflict);

        var environment = servers.MapGroup("/{serverKey}/environments/{environmentKey}");
        environment.MapPut("", async (HttpContext http, string serverKey, string environmentKey, PutServerEnvironmentRequest r, ServerRegistryService s,
                CancellationToken ct) => Tagged(http, await s.PutEnvironmentAsync(http.Project(), serverKey, environmentKey, r, IfMatch(http), ct)))
            .RequirePermission("servers.manage", P)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed).ProducesProblem(StatusCodes.Status428PreconditionRequired);
        environment.MapGet("/tool-policies", (HttpContext http, string serverKey, string environmentKey, ServerRegistryService s, CancellationToken ct) =>
                s.ListToolPoliciesAsync(http.Project(), serverKey, environmentKey, ct))
            .RequirePermission("servers.read", P);
        environment.MapPut("/tool-policies/{toolName}", (HttpContext http, string serverKey, string environmentKey, string toolName, PutToolPolicyRequest r,
                ServerRegistryService s, CancellationToken ct) => s.PutToolPolicyAsync(http.GetCaller(), http.Project(), serverKey, environmentKey, toolName, r, ct))
            .RequirePermission("toolpolicy.manage", P);
        environment.MapGet("/secret-bindings", (HttpContext http, string serverKey, string environmentKey, ServerRegistryService s, CancellationToken ct) =>
                s.ListSecretBindingsAsync(http.Project(), serverKey, environmentKey, ct))
            .RequirePermission("servers.read", P);
        // Discovery runs on a worker of the environment's pool (also the connection test); poll the discovery for its result.
        environment.MapPost("/discoveries", async (HttpContext http, string serverKey, string environmentKey, DiscoveryService s, CancellationToken ct) =>
                TypedResults.Created((string?)null, await s.RequestAsync(http.GetCaller(), http.Project(), serverKey, environmentKey, ct)))
            .RequirePermission("discovery.run", P).RequireRateLimiting(RateLimits.Expensive);
        servers.MapGet("/{serverKey}/discoveries", (HttpContext http, string serverKey, int? limit, DiscoveryService s, CancellationToken ct) =>
                s.ListAsync(http.Project(), serverKey, limit, ct))
            .RequirePermission("servers.read", P);
        servers.MapGet("/{serverKey}/versions", (HttpContext http, string serverKey, DiscoveryService s, CancellationToken ct) =>
                s.VersionsAsync(http.Project(), serverKey, ct))
            .RequirePermission("servers.read", P);
        servers.MapGet("/{serverKey}/catalog-snapshots/{snapshotId:guid}", (HttpContext http, string serverKey, Guid snapshotId, DiscoveryService s,
                CancellationToken ct) => s.SnapshotAsync(http.Project(), serverKey, snapshotId, ct))
            .RequirePermission("servers.read", P);
        project.MapGet("/discoveries/{discoveryId:guid}", (HttpContext http, Guid discoveryId, DiscoveryService s, CancellationToken ct) =>
                s.GetAsync(http.Project(), discoveryId, ct))
            .RequirePermission("servers.read", P);

        // "Sign in to the server" (ADR-022): a worker prepares the sign-in address; the browser goes there and comes back to
        // /bff/oauth/callback; the person confirms and a worker exchanges the code. The credential becomes a bound secret.
        environment.MapPost("/oauth-sign-ins", async (HttpContext http, string serverKey, string environmentKey, OAuthSignInService s, CancellationToken ct) =>
            {
                var started = await s.StartAsync(http.GetCaller(), http.Project(), serverKey, environmentKey,
                    new Uri($"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}/"), ct);
                // Ties the sign-in to this browser: Lax, so it comes along when the server's sign-in page sends the browser back.
                http.Response.Cookies.Append(OAuthSignInService.BrowserCookie, s.BrowserToken(await s.ProjectIdAsync(http.Project(), ct), started.Id), new CookieOptions
                {
                    HttpOnly = true, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/bff/oauth", MaxAge = TimeSpan.FromMinutes(20), IsEssential = true,
                });
                return TypedResults.Created((string?)null, started);
            })
            .RequirePermission("secrets.bind", P).RequireRateLimiting(RateLimits.Expensive);
        project.MapGet("/oauth-sign-ins/{signInId:guid}", (HttpContext http, Guid signInId, OAuthSignInService s, CancellationToken ct) =>
                s.GetAsync(http.GetCaller(), http.Project(), signInId, ct))
            .RequirePermission("servers.read", P);
        project.MapPost("/oauth-sign-ins/{signInId:guid}/confirm", (HttpContext http, Guid signInId, OAuthSignInService s, CancellationToken ct) =>
                s.ConfirmAsync(http.GetCaller(), http.Project(), signInId, ct))
            .RequirePermission("secrets.bind", P);

        var configurations = project.MapGroup("/model-configurations");
        configurations.MapGet("", (HttpContext http, ModelRegistryService s, CancellationToken ct) => s.ListModelConfigurationsAsync(http.Project(), ct))
            .RequirePermission("project.read", P);
        configurations.MapPost("", async (HttpContext http, CreateModelConfigurationRequest r, ModelRegistryService s, CancellationToken ct) =>
                Created(await s.CreateModelConfigurationAsync(http.GetCaller(), http.Project(), r, ct)))
            .RequirePermission("project.manage", P);
        configurations.MapGet("/{key}", (HttpContext http, string key, ModelRegistryService s, CancellationToken ct) =>
                s.GetModelConfigurationAsync(http.Project(), key, ct))
            .RequirePermission("project.read", P);
        configurations.MapPost("/{key}/versions", async (HttpContext http, string key, ModelConfigurationVersionRequest r, ModelRegistryService s, CancellationToken ct) =>
                Created(await s.AddModelConfigurationVersionAsync(http.GetCaller(), http.Project(), key, r, ct)))
            .RequirePermission("project.manage", P);

        var profiles = project.MapGroup("/agent-profiles");
        profiles.MapGet("", (HttpContext http, ModelRegistryService s, CancellationToken ct) => s.ListAgentProfilesAsync(http.Project(), ct))
            .RequirePermission("project.read", P);
        profiles.MapPost("", async (HttpContext http, CreateAgentProfileRequest r, ModelRegistryService s, CancellationToken ct) =>
                Created(await s.CreateAgentProfileAsync(http.GetCaller(), http.Project(), r, ct)))
            .RequirePermission("project.manage", P);
        profiles.MapGet("/{key}", (HttpContext http, string key, ModelRegistryService s, CancellationToken ct) => s.GetAgentProfileAsync(http.Project(), key, ct))
            .RequirePermission("project.read", P);
        profiles.MapPost("/{key}/versions", async (HttpContext http, string key, AgentProfileVersionRequest r, ModelRegistryService s, CancellationToken ct) =>
                Created(await s.AddAgentProfileVersionAsync(http.GetCaller(), http.Project(), key, r, ct)))
            .RequirePermission("project.manage", P);
    }

    public static void MapModelRegistry(this RouteGroupBuilder root)
    {
        var api = root.MapGroup("").WithTags("Model registry");
        var providers = api.MapGroup("/model-providers");
        providers.MapGet("", (ModelRegistryService s, CancellationToken ct) => s.ListProvidersAsync(ct)).RequirePermission("providers.manage");
        providers.MapPost("", async (CreateProviderRequest r, ModelRegistryService s, CancellationToken ct) => Created(await s.CreateProviderAsync(r, ct)))
            .RequirePermission("providers.manage");
        providers.MapPut("/{providerKey}", (string providerKey, UpdateProviderRequest r, ModelRegistryService s, CancellationToken ct) =>
                s.UpdateProviderAsync(providerKey, r, ct))
            .RequirePermission("providers.manage");
        providers.MapDelete("/{providerKey}", async (string providerKey, ModelRegistryService s, CancellationToken ct) =>
            {
                await s.DeleteProviderAsync(providerKey, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("providers.manage");
        providers.MapPost("/{providerKey}/models", async (string providerKey, AllowModelRequest r, ModelRegistryService s, CancellationToken ct) =>
                Created(await s.AllowModelAsync(providerKey, r, ct)))
            .RequirePermission("providers.manage");

        api.MapGet("/allowed-models", (ModelRegistryService s, CancellationToken ct) => s.ListAllowedModelsAsync(ct))
            .AllowAnyCaller("Projects choose models from this list; it holds policy limits, no credentials.");
        api.MapGet("/allowed-models/all", (ModelRegistryService s, CancellationToken ct) => s.ListAllAllowedModelsAsync(ct))
            .RequirePermission("providers.manage");
        api.MapPut("/allowed-models/{allowedModelId:guid}", (Guid allowedModelId, UpdateAllowedModelRequest r, ModelRegistryService s, CancellationToken ct) =>
                s.UpdateAllowedModelAsync(allowedModelId, r, ct))
            .RequirePermission("providers.manage");
        api.MapDelete("/allowed-models/{allowedModelId:guid}", async (Guid allowedModelId, ModelRegistryService s, CancellationToken ct) =>
            {
                await s.DeleteAllowedModelAsync(allowedModelId, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("providers.manage");
    }

    private static Created<T> Created<T>(T value) => TypedResults.Created((string?)null, value);

    /// <summary>Editable resources carry their rowversion as a strong ETag; updates send it back in If-Match.</summary>
    private static T Tagged<T>(HttpContext http, T value) where T : notnull
    {
        var etag = value switch
        {
            ProjectDto p => p.ETag,
            ServerDto s => s.ETag,
            ServerEnvironmentDto e => e.ETag,
            _ => null,
        };
        if (etag is not null) http.Response.Headers.ETag = etag;
        return value;
    }

    private static byte[]? IfMatch(HttpContext http) => Versions.FromIfMatch(http.Request.Headers.IfMatch.ToString());
}
