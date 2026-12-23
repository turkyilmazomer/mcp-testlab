using System.Security.Claims;
using System.Text.Encodings.Web;
using McpSentinel.Application.Workers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace McpSentinel.Api.Auth;

/// <summary>
/// Authenticates <c>Authorization: Bearer sntw_…</c> on the worker protocol (SECURITY §3.2): workers of installations
/// without an identity provider. The principal is the key's worker client with the pools the key may serve.
/// </summary>
internal sealed class WorkerKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, WorkerKeyService keys)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();

        var worker = await keys.AuthenticateAsync(header["Bearer ".Length..].Trim(), Context.RequestAborted);
        if (worker is null) return AuthenticateResult.Fail("Invalid or revoked worker key.");

        List<Claim> claims = [new(SentinelClaims.WorkerClient, worker.ClientId), new(SentinelClaims.Kind, "worker")];
        claims.AddRange(worker.Pools.Select(p => new Claim(SentinelClaims.WorkerPool, p)));
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
        return Task.CompletedTask;
    }
}
