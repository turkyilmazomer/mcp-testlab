using McpSentinel.Api.Auth;
using McpSentinel.Application.Secrets;
using McpSentinel.Contracts.Secrets;
using Microsoft.AspNetCore.Http.HttpResults;

namespace McpSentinel.Api.Endpoints;

/// <summary>Built-in secret store and bindings (SECURITY §6). No endpoint returns a secret value.</summary>
internal static class SecretEndpoints
{
    private const string P = "projectKey";

    public static void MapSecrets(this RouteGroupBuilder root)
    {
        var api = root.MapGroup("").WithTags("Secrets");
        // Project secrets: credentials of the project's MCP servers.
        var project = api.MapGroup("/projects/{projectKey}/secrets");
        project.MapGet("", (HttpContext http, SecretService s, CancellationToken ct) => s.ListAsync(http.Project(), ct))
            .RequirePermission("project.read", P);
        project.MapPut("/{name}", async (HttpContext http, string name, PutSecretRequest r, SecretService s, CancellationToken ct) =>
                Put(await s.PutAsync(http.Project(), name, r, ct)))
            .RequirePermission("secrets.bind", P);
        project.MapDelete("/{name}", async (HttpContext http, string name, SecretService s, CancellationToken ct) =>
            {
                await s.DeleteAsync(http.Project(), name, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("secrets.bind", P);

        var bindings = api.MapGroup("/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/secret-bindings");
        bindings.MapPost("", async (HttpContext http, string serverKey, string environmentKey, BindSecretRequest r, SecretService s, CancellationToken ct) =>
                TypedResults.Created((string?)null, await s.BindServerEnvironmentAsync(http.GetCaller(), http.Project(), serverKey, environmentKey, r, ct)))
            .RequirePermission("secrets.bind", P);
        bindings.MapDelete("/{secretName}", async (HttpContext http, string serverKey, string environmentKey, string secretName, SecretService s, CancellationToken ct) =>
            {
                await s.UnbindServerEnvironmentAsync(http.Project(), serverKey, environmentKey, secretName, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("secrets.bind", P);

        // Global secrets: model provider credentials, managed with the providers.
        var global = api.MapGroup("/secrets");
        global.MapGet("", (SecretService s, CancellationToken ct) => s.ListAsync(null, ct)).RequirePermission("providers.manage");
        global.MapPut("/{name}", async (string name, PutSecretRequest r, SecretService s, CancellationToken ct) => Put(await s.PutAsync(null, name, r, ct)))
            .RequirePermission("providers.manage");
        global.MapDelete("/{name}", async (string name, SecretService s, CancellationToken ct) =>
            {
                await s.DeleteAsync(null, name, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("providers.manage");

        var credential = api.MapGroup("/model-providers/{providerKey}/credential-binding");
        credential.MapGet("", (string providerKey, SecretService s, CancellationToken ct) => s.ListProviderBindingsAsync(providerKey, ct))
            .RequirePermission("providers.manage");
        credential.MapPost("", async (HttpContext http, string providerKey, SecretService s, CancellationToken ct) =>
                TypedResults.Created((string?)null, await s.BindProviderCredentialAsync(http.GetCaller(), providerKey, ct)))
            .RequirePermission("providers.manage");
        credential.MapDelete("", async (string providerKey, SecretService s, CancellationToken ct) =>
            {
                await s.UnbindProviderCredentialAsync(providerKey, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission("providers.manage");
    }

    /// <summary>201 when the secret was created, 200 when it was rotated.</summary>
    private static Results<Created<SecretDto>, Ok<SecretDto>> Put((SecretDto Secret, bool Created) result) =>
        result.Created ? TypedResults.Created((string?)null, result.Secret) : TypedResults.Ok(result.Secret);
}
