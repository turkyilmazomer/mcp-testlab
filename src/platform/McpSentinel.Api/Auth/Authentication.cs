using System.Security.Claims;
using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace McpSentinel.Api.Auth;

/// <summary>
/// Authentication of people (SECURITY §3, spike S6): dashboard BFF session (OIDC code flow + PKCE, server-side, cookie),
/// IdP access tokens for the CLI and VS Code, and Sentinel API tokens. One policy scheme picks the handler per request.
/// </summary>
internal static class Authentication
{
    public const string Default = "sentinel";
    public const string Cookie = "session";
    public const string Oidc = "oidc";
    public const string Bearer = "bearer";
    public const string ApiToken = "api-token";
    public const string Worker = "worker";
    public const string WorkerKey = "worker-key";

    public const string SessionCookie = "__Host-sentinel";
    public const string AntiforgeryCookie = "__Host-sentinel-af";
    public const string AntiforgeryHeader = "X-XSRF-TOKEN";

    /// <summary>The schemes a worker may authenticate with: IdP client credentials (when an IdP is configured) and worker keys.</summary>
    public static string[] WorkerSchemes(SentinelAuthOptions o) => o.OidcEnabled ? [Worker, WorkerKey] : [WorkerKey];

    public static IServiceCollection AddSentinelAuthentication(this IServiceCollection services, SentinelAuthOptions o, IReadOnlyCollection<string> workerClients)
    {
        var builder = services.AddAuthentication(Default)
            .AddPolicyScheme(Default, null, p => p.ForwardDefaultSelector = http => SelectScheme(http, o.OidcEnabled))
            .AddCookie(Cookie, c =>
            {
                c.Cookie.Name = SessionCookie;
                c.Cookie.HttpOnly = true;
                c.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                c.Cookie.SameSite = o.SameSite;
                c.Cookie.Path = "/";
                c.ExpireTimeSpan = TimeSpan.FromHours(o.SessionHours);
                c.SlidingExpiration = false;
                // An API answers 401/403; it never redirects a fetch to a login page.
                c.Events.OnRedirectToLogin = ctx => Status(ctx.Response, StatusCodes.Status401Unauthorized);
                c.Events.OnRedirectToAccessDenied = ctx => Status(ctx.Response, StatusCodes.Status403Forbidden);
                c.Events.OnValidatePrincipal = ValidateSessionAsync;
            })
            .AddScheme<AuthenticationSchemeOptions, ApiTokenAuthenticationHandler>(ApiToken, null)
            .AddScheme<AuthenticationSchemeOptions, WorkerKeyAuthenticationHandler>(WorkerKey, null);
        if (o.OidcEnabled)
            builder.AddOpenIdConnect(Oidc, c =>
            {
                c.SignInScheme = Cookie;
                c.Authority = o.Authority;
                c.ClientId = o.ClientId;
                c.ClientSecret = o.ClientSecret;
                c.ResponseType = "code";
                c.UsePkce = true;
                c.SaveTokens = false;                 // S6: no tokens in the session; the Api is its own resource server
                c.MapInboundClaims = false;
                c.DisableTelemetry = true;
                c.RequireHttpsMetadata = o.RequireHttpsMetadata;
                c.GetClaimsFromUserInfoEndpoint = false;
                c.Scope.Clear();
                foreach (var scope in new[] { "openid", "profile", "email" }) c.Scope.Add(scope);
                c.TokenValidationParameters.NameClaimType = o.NameClaim;
                c.Events.OnMessageReceived = RequireIssuerParameterAsync;
                c.Events.OnTokenValidated = ctx => SignInSessionAsync(ctx, o);
                c.Events.OnRemoteFailure = ctx => LoginFailedAsync(ctx, o);
            })
            .AddJwtBearer(Bearer, j =>
            {
                j.Authority = o.Authority;
                j.Audience = o.Audience;
                j.MapInboundClaims = false;
                j.RequireHttpsMetadata = o.RequireHttpsMetadata;
                j.IncludeErrorDetails = false;
                j.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(o.ClockSkewSeconds);
                j.TokenValidationParameters.NameClaimType = o.NameClaim;
                j.Events = new JwtBearerEvents { OnTokenValidated = ctx => SignInBearerAsync(ctx, o) };
            })
            .AddJwtBearer(Worker, j =>
            {
                j.Authority = o.Authority;
                j.Audience = o.Audience;
                j.MapInboundClaims = false;
                j.RequireHttpsMetadata = o.RequireHttpsMetadata;
                j.IncludeErrorDetails = false;
                j.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(o.ClockSkewSeconds);
                j.Events = new JwtBearerEvents { OnTokenValidated = ctx => SignInWorker(ctx, o, workerClients) };
            });

        services.AddAntiforgery(a =>
        {
            a.HeaderName = AntiforgeryHeader;
            a.Cookie.Name = AntiforgeryCookie;
            a.Cookie.HttpOnly = true;
            a.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            a.Cookie.SameSite = SameSiteMode.Strict;
            a.Cookie.Path = "/";
            a.SuppressXFrameOptionsHeader = true;   // the security-header middleware sets DENY
        });
        return services;
    }

    /// <summary>
    /// Sentinel tokens by marker, other bearer tokens to JwtBearer (only with an IdP), everything else to the session
    /// cookie. The worker protocol accepts worker principals only (S6 §3.5): worker keys by marker, else IdP tokens.
    /// </summary>
    internal static string SelectScheme(HttpContext http, bool oidc = true)
    {
        var header = http.Request.Headers.Authorization.ToString();
        var bearer = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
        if (http.Request.Path.StartsWithSegments("/internal"))
            return bearer is not null && Application.Workers.WorkerKeyFormat.HasMarker(bearer) || !oidc ? WorkerKey : Worker;
        if (bearer is null) return Cookie;
        return ApiTokenFormat.HasMarker(bearer) || !oidc ? ApiToken : Bearer;
    }

    /// <summary>
    /// RFC 9207: the ASP.NET Core 10 handler ignores the <c>iss</c> authorization-response parameter (S6 T06: a forged or
    /// missing <c>iss</c> still logged in). Reject a mismatch, and a missing one when the IdP advertises support.
    /// </summary>
    internal static async Task RequireIssuerParameterAsync(Microsoft.AspNetCore.Authentication.OpenIdConnect.MessageReceivedContext ctx)
    {
        var message = ctx.ProtocolMessage;
        if (string.IsNullOrEmpty(message.Code) && string.IsNullOrEmpty(message.Error)) return;   // not an authorization response
        var configuration = await ctx.Options.ConfigurationManager!.GetConfigurationAsync(ctx.HttpContext.RequestAborted);
        var iss = message.GetParameter("iss");
        if (string.IsNullOrEmpty(iss))
        {
            if (configuration.AuthorizationResponseIssParameterSupported) ctx.Fail("The authorization response has no 'iss' although the IdP advertises it (RFC 9207).");
            return;
        }

        if (!string.Equals(iss, configuration.Issuer, StringComparison.Ordinal))
            ctx.Fail("The authorization response 'iss' does not match the IdP issuer (RFC 9207).");
    }

    private static async Task SignInSessionAsync(Microsoft.AspNetCore.Authentication.OpenIdConnect.TokenValidatedContext ctx, SentinelAuthOptions o)
    {
        var identity = IdentityOf(ctx.Principal!, o);
        if (identity is null)
        {
            ctx.Fail("The ID token lacks the configured issuer or subject claim.");
            return;
        }

        try
        {
            var user = await ctx.HttpContext.RequestServices.GetRequiredService<UserSignIn>().SignInAsync(identity, interactive: true, ctx.HttpContext.RequestAborted);
            ctx.Principal = SentinelClaims.Principal(user, CallerKind.Session, Cookie);
        }
        catch (AccessDeniedException ex)
        {
            ctx.HttpContext.Items[SignInAudited] = true;   // the denial is already audited by the sign-in use case
            ctx.Fail(ex.Message);
        }
    }

    private static async Task SignInBearerAsync(Microsoft.AspNetCore.Authentication.JwtBearer.TokenValidatedContext ctx, SentinelAuthOptions o)
    {
        var principal = ctx.Principal!;
        var client = principal.FindFirst(o.ClientIdClaim)?.Value;
        if (client is null || !o.BearerClientIds.Contains(client, StringComparer.Ordinal))
        {
            ctx.Fail("The token was not issued to a client allowed to call the API for a person.");
            return;
        }

        // A worker token is valid and correctly audienced; without this check it would pass as a user (S6 §3.5).
        if (principal.FindAll(o.WorkerRoleClaim).Any(c => c.Value == o.WorkerRole))
        {
            ctx.Fail("Worker principals cannot call user endpoints.");
            return;
        }

        var identity = IdentityOf(principal, o);
        if (identity is null)
        {
            ctx.Fail("The access token lacks the configured issuer or subject claim.");
            return;
        }

        try
        {
            var user = await ctx.HttpContext.RequestServices.GetRequiredService<UserSignIn>().SignInAsync(identity, interactive: false, ctx.HttpContext.RequestAborted);
            ctx.Principal = SentinelClaims.Principal(user, CallerKind.Bearer, Bearer);
        }
        catch (AccessDeniedException ex)
        {
            ctx.Fail(ex.Message);
        }
    }

    /// <summary>
    /// Workers: client-credentials tokens from an allow-listed IdP client (<c>azp</c>) holding the worker role. The
    /// principal is the client, not a person (S6 §3.5: role and allowlist together).
    /// </summary>
    private static Task SignInWorker(Microsoft.AspNetCore.Authentication.JwtBearer.TokenValidatedContext ctx, SentinelAuthOptions o,
        IReadOnlyCollection<string> workerClients)
    {
        var principal = ctx.Principal!;
        var client = principal.FindFirst(o.ClientIdClaim)?.Value;
        if (client is null || !workerClients.Contains(client))
            ctx.Fail("The token was not issued to an allow-listed worker client.");
        else if (!principal.FindAll(o.WorkerRoleClaim).Any(c => c.Value == o.WorkerRole))
            ctx.Fail("Worker tokens must carry the worker role.");
        else
            ctx.Principal = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(SentinelClaims.WorkerClient, client), new Claim(SentinelClaims.Kind, "worker")], Worker));
        return Task.CompletedTask;
    }

    /// <summary>
    /// A user disabled in Sentinel loses the session on the next request, not when the cookie expires; so does a session
    /// of a local account issued before its password was changed or reset.
    /// </summary>
    private static async Task ValidateSessionAsync(CookieValidatePrincipalContext ctx)
    {
        var stamp = long.TryParse(ctx.Principal?.FindFirst(SentinelClaims.PasswordStamp)?.Value, System.Globalization.CultureInfo.InvariantCulture, out var ticks) ? ticks : (long?)null;
        var active = Guid.TryParse(ctx.Principal?.FindFirst(SentinelClaims.UserId)?.Value, out var id)
                     && await ctx.HttpContext.RequestServices.GetRequiredService<UserSignIn>().IsSessionValidAsync(id, stamp, ctx.HttpContext.RequestAborted);
        if (active) return;
        ctx.RejectPrincipal();
        await ctx.HttpContext.SignOutAsync(Cookie);
    }

    private const string SignInAudited = "sentinel:sign-in-audited";

    /// <summary>S6 §3.3: a failed callback is a controlled redirect to the SPA shell, never an unhandled 500. It is audited.</summary>
    private static async Task LoginFailedAsync(RemoteFailureContext ctx, SentinelAuthOptions o)
    {
        var services = ctx.HttpContext.RequestServices;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("McpSentinel.Api.Authentication");
        logger.LogWarning(ctx.Failure, "Sign-in failed");
        if (!ctx.HttpContext.Items.ContainsKey(SignInAudited))
        {
            try
            {
                var unitOfWork = services.GetRequiredService<IUnitOfWork>();
                unitOfWork.DiscardChanges();
                await services.GetRequiredService<Application.Audit.AuditLog>().RecordAsync("auth.sign-in", "user", null, null,
                    new { method = "session", reason = ctx.Failure?.Message }, Domain.Audit.AuditOutcome.Failed, Application.Audit.AuditActor.Anonymous);
                await unitOfWork.SaveChangesAsync(ctx.HttpContext.RequestAborted);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Could not audit a failed sign-in");
            }
        }

        ctx.Response.Redirect(o.PostLoginPath + "?login=failed");
        ctx.HandleResponse();
    }

    private static ExternalIdentity? IdentityOf(ClaimsPrincipal principal, SentinelAuthOptions o)
    {
        var issuer = principal.FindFirst("iss")?.Value;
        var subject = principal.FindFirst(o.SubjectClaim)?.Value;
        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(subject)) return null;
        var name = principal.FindFirst(o.NameClaim)?.Value ?? principal.FindFirst("preferred_username")?.Value;
        IReadOnlyCollection<string>? groups = string.IsNullOrEmpty(o.GroupsClaim) ? null : [.. principal.FindAll(o.GroupsClaim).Select(c => c.Value)];
        return new ExternalIdentity(issuer, subject, name, principal.FindFirst(o.EmailClaim)?.Value, groups);
    }

    private static Task Status(HttpResponse response, int status)
    {
        response.StatusCode = status;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Cookie-authenticated state changes need the anti-forgery header (SECURITY §3). Bearer and API-token requests carry
    /// no ambient credential, so they are exempt.
    /// </summary>
    public static IApplicationBuilder UseSessionAntiforgery(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        var method = http.Request.Method;
        if (!(HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method))
            && SentinelClaims.IsSession(http.User)
            && !await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http))
        {
            await Problems.WriteAsync(http, StatusCodes.Status400BadRequest, "antiforgery", "Missing or invalid anti-forgery token.");
            return;
        }

        await next(http);
    });
}
