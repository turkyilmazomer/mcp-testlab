using System.Text.Encodings.Web;
using McpSentinel.Application.Iam;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace McpSentinel.Api.Auth;

/// <summary>Authenticates <c>Authorization: Bearer sntp_…/sntc_…</c> (personal and CI tokens).</summary>
internal sealed class ApiTokenAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, ApiTokenService tokens)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();

        var caller = await tokens.AuthenticateAsync(header["Bearer ".Length..].Trim(), Context.RequestAborted);
        if (caller is null) return AuthenticateResult.Fail("Invalid, expired or revoked token.");

        SentinelClaims.SetCaller(Context, caller);
        var identity = new System.Security.Claims.ClaimsIdentity(
            [new(SentinelClaims.UserId, caller.UserId.ToString()), new(SentinelClaims.Kind, SentinelClaims.KindName(caller.Kind))], Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new(identity), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
        return Task.CompletedTask;
    }
}
