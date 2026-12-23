using McpSentinel.Api.Auth;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Registry;
using McpSentinel.Contracts.Iam;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;

namespace McpSentinel.Api.Endpoints;

internal static class IamEndpoints
{
    /// <summary>Dashboard BFF endpoints (SECURITY §3). Not part of the public /api surface.</summary>
    public static void MapBff(this IEndpointRouteBuilder app, SentinelAuthOptions options)
    {
        var bff = app.MapGroup("/bff").WithTags("Dashboard session (BFF)");

        // How people may sign in here: the sign-in page shows the identity provider button, the local form, or both.
        bff.MapGet("/sign-in-options", (LocalAccountOptions local) => new SignInOptions(options.OidcEnabled, local.Enabled))
            .AllowAnonymous();

        // What came with this installation (signed-in people only): the address of its example MCP server, if it has
        // one (Sentinel:Example:ServerUrl). Anything that is not an http(s) address counts as none.
        bff.MapGet("/installation", (IConfiguration configuration, Application.Scenarios.ScenarioOptions scenarios) =>
            new InstallationInfo(Uri.TryCreate(configuration["Sentinel:Example:ServerUrl"], UriKind.Absolute, out var example)
                && (example.Scheme == Uri.UriSchemeHttp || example.Scheme == Uri.UriSchemeHttps) ? example.ToString() : null,
                scenarios.FourEyes));

        // The browser comes back from an MCP server's sign-in page (dashboard OAuth sign-in, ADR-022). No session arrives
        // here (SameSite=Strict on a cross-site redirect): the state finds the sign-in, the sign-in's own Lax cookie proves it
        // is the browser that started it, and the dashboard page it lands on asks the signed-in person to confirm it. An
        // unknown state or another browser reveals nothing and changes nothing.
        bff.MapGet(OAuthSignInService.CallbackPath["/bff".Length..], async (HttpContext http, OAuthSignInService signIns) =>
            {
                var query = http.Request.Query.ToDictionary(q => q.Key, q => q.Value.ToString(), StringComparer.Ordinal);
                var landing = await signIns.CallbackAsync(query, http.Request.Cookies[OAuthSignInService.BrowserCookie], http.RequestAborted);
                return Results.Redirect(landing is { } l ? $"/projects/{Uri.EscapeDataString(l.ProjectKey)}/oauth/{l.SignInId}" : "/oauth/unknown");
            })
            .AllowAnonymous().RequireRateLimiting(RateLimits.SignIn);

        bff.MapGet("/login", (string? returnUrl) => options.OidcEnabled
                ? Results.Challenge(new AuthenticationProperties { RedirectUri = SafeReturnPath(returnUrl, options.PostLoginPath) }, [Authentication.Oidc])
                : Results.NotFound())
            .AllowAnonymous();

        // Local accounts (SECURITY §3.1). Anonymous, so the anti-forgery check is made here: a login form posted from
        // another site (login CSRF) carries neither the cookie nor the header token.
        bff.MapPost("/local-login", async (HttpContext http, LocalSignInRequest request, IAntiforgery antiforgery, LocalAccountService accounts) =>
            {
                if (!await antiforgery.IsRequestValidAsync(http))
                    return Results.Problem(statusCode: StatusCodes.Status400BadRequest, type: "urn:mcp-sentinel:problem:antiforgery", title: "Missing or invalid anti-forgery token.");
                var user = await accounts.SignInAsync(request, http.RequestAborted);
                var stamp = await accounts.SessionStampAsync(user.Id, http.RequestAborted);
                await http.SignInAsync(Authentication.Cookie, SentinelClaims.Principal(user, CallerKind.Session, Authentication.Cookie, stamp));
                return Results.NoContent();
            })
            .AllowAnonymous().RequireRateLimiting(RateLimits.SignIn);

        // Changing one's own password ends the account's other sessions; this one continues with a fresh cookie.
        bff.MapPost("/password", async (HttpContext http, ChangePasswordRequest request, LocalAccountService accounts) =>
            {
                var user = await accounts.ChangePasswordAsync(http.GetCaller(), request, http.RequestAborted);
                var stamp = await accounts.SessionStampAsync(user.Id, http.RequestAborted);
                await http.SignInAsync(Authentication.Cookie, SentinelClaims.Principal(user, CallerKind.Session, Authentication.Cookie, stamp));
                return TypedResults.NoContent();
            })
            .RequireAuthorization(p => p.AddAuthenticationSchemes(Authentication.Cookie).RequireAuthenticatedUser()).RequireRateLimiting(RateLimits.SignIn);

        // One's own name (local accounts); the cookie carries the name, so it is written again.
        bff.MapPost("/profile", async (HttpContext http, ChangeProfileRequest request, LocalAccountService accounts) =>
            {
                var user = await accounts.ChangeProfileAsync(http.GetCaller(), request, http.RequestAborted);
                var stamp = await accounts.SessionStampAsync(user.Id, http.RequestAborted);
                await http.SignInAsync(Authentication.Cookie, SentinelClaims.Principal(user, CallerKind.Session, Authentication.Cookie, stamp));
                return TypedResults.NoContent();
            })
            .RequireAuthorization(p => p.AddAuthenticationSchemes(Authentication.Cookie).RequireAuthenticatedUser()).RequireRateLimiting(RateLimits.SignIn);

        // Local sign-out. The IdP session stays (single sign-on); RP-initiated logout needs an id_token_hint, which the
        // BFF does not keep (SaveTokens=false).
        bff.MapPost("/logout", async (HttpContext http, Application.Audit.AuditLog audit, Application.Common.IUnitOfWork unitOfWork) =>
        {
            await audit.RecordAsync("auth.sign-out", "user", http.GetCaller().UserId.ToString(), null, ct: http.RequestAborted);
            await unitOfWork.SaveChangesAsync(http.RequestAborted);
            await http.SignOutAsync(Authentication.Cookie);
            return TypedResults.NoContent();
        }).RequireAuthorization(p => p.AddAuthenticationSchemes(Authentication.Cookie).RequireAuthenticatedUser());

        // Anonymous too: the local sign-in form needs a token before anyone is signed in. A token is bound to the user it
        // was issued for, so the dashboard fetches a new one after signing in.
        bff.MapGet("/antiforgery", (HttpContext http, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(http);
            return new AntiforgeryToken(Authentication.AntiforgeryHeader, tokens.RequestToken!);
        }).AllowAnonymous();
    }

    public static void MapIam(this RouteGroupBuilder root)
    {
        var api = root.MapGroup("").WithTags("Identity");
        api.MapGet("/me", (HttpContext http, IamQueries queries, CancellationToken ct) => queries.MeAsync(http.GetCaller(), ct))
            .AllowAnyCaller("Every caller may read its own identity and permissions.");

        var mine = api.MapGroup("/me/tokens");
        mine.MapGet("", (HttpContext http, ApiTokenService tokens, CancellationToken ct) => tokens.ListPersonalAsync(http.GetCaller(), ct))
            .AllowAnyCaller("Own tokens only; API tokens are refused by the use case.");
        mine.MapPost("", async (HttpContext http, CreateTokenRequest request, ApiTokenService tokens, CancellationToken ct) =>
                TypedResults.Created((string?)null, await tokens.CreatePersonalAsync(http.GetCaller(), request, ct)))
            .AllowAnyCaller("Scopes are limited to permissions the caller holds; API tokens are refused by the use case.").RequireRateLimiting(RateLimits.Expensive);
        mine.MapDelete("/{tokenId:guid}", async (HttpContext http, Guid tokenId, ApiTokenService tokens, CancellationToken ct) =>
            {
                await tokens.RevokePersonalAsync(http.GetCaller(), tokenId, ct);
                return TypedResults.NoContent();
            })
            .AllowAnyCaller("Own tokens only; API tokens are refused by the use case.");

        var ci = api.MapGroup("/projects/{projectKey}/ci-tokens");
        ci.MapGet("", (HttpContext http, string projectKey, ApiTokenService tokens, CancellationToken ct) => tokens.ListCiAsync(http.GetCaller(), projectKey, ct))
            .RequirePermission(ApiTokenService.CiManagePermission, "projectKey");
        ci.MapPost("", async (HttpContext http, string projectKey, CreateTokenRequest request, ApiTokenService tokens, CancellationToken ct) =>
                TypedResults.Created((string?)null, await tokens.CreateCiAsync(http.GetCaller(), projectKey, request, ct)))
            .RequirePermission(ApiTokenService.CiManagePermission, "projectKey").RequireRateLimiting(RateLimits.Expensive);
        ci.MapDelete("/{tokenId:guid}", async (HttpContext http, string projectKey, Guid tokenId, ApiTokenService tokens, CancellationToken ct) =>
            {
                await tokens.RevokeCiAsync(http.GetCaller(), projectKey, tokenId, ct);
                return TypedResults.NoContent();
            })
            .RequirePermission(ApiTokenService.CiManagePermission, "projectKey");
    }

    /// <summary>
    /// Only local paths outside the server-side areas: with SameSite=Strict (OQ-23) a login must land on the anonymous SPA
    /// shell, because the session cookie is not sent on the first request after a cross-site IdP (S6 B3).
    /// </summary>
    internal static string SafeReturnPath(string? returnUrl, string fallback)
    {
        if (string.IsNullOrEmpty(returnUrl) || !returnUrl.StartsWith('/') || returnUrl.StartsWith("//", StringComparison.Ordinal)
            || returnUrl.Contains('\\') || returnUrl.Any(char.IsControl))
            return fallback;
        var path = returnUrl.Split('?', '#')[0];
        string[] serverSide = ["/api", "/bff", "/internal", "/signin-oidc", "/signout-callback-oidc"];
        return serverSide.Any(p => path.Equals(p, StringComparison.OrdinalIgnoreCase) || path.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase))
            ? fallback
            : returnUrl;
    }
}
