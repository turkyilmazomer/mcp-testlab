using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace McpSentinel.Api.Tests;

public sealed record IdpUser(string Subject, string Name, string? Email = null, string[]? Groups = null);

/// <summary>
/// A minimal in-process OIDC provider: discovery, JWKS, authorization code + PKCE (S256) token endpoint, and minted
/// access tokens. It stands in for the unknown enterprise IdP (OQ-03) the way Keycloak did in spike S6; it proves
/// Sentinel's own handler configuration, not interoperability with a particular product (S6 did that for Keycloak).
/// </summary>
public sealed class FakeIdentityProvider : IAsyncDisposable
{
    public const string Issuer = "https://idp.test/realms/sentinel";
    public const string DashboardClient = "sentinel-dashboard";
    public const string DashboardSecret = "test-only-secret";
    public const string CliClient = "sentinel-cli";
    public const string Audience = "sentinel-api";

    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, PendingCode> _codes = new();

    public RsaSecurityKey SigningKey { get; } = new(RSA.Create(2048)) { KeyId = "idp-key-1" };

    /// <summary>Advertise RFC 9207 <c>authorization_response_iss_parameter_supported</c> in discovery.</summary>
    public bool AdvertiseIssParameter { get; set; } = true;

    public ConcurrentQueue<IDictionary<string, string>> TokenRequests { get; } = new();

    private FakeIdentityProvider(WebApplication app) => _app = app;

    public HttpMessageHandler Handler => _app.GetTestServer().CreateHandler();

    public static async Task<FakeIdentityProvider> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        var idp = new FakeIdentityProvider(app);
        app.MapGet("/realms/sentinel/.well-known/openid-configuration", () => Results.Json(idp.Discovery()));
        app.MapGet("/realms/sentinel/jwks", () => Results.Json(new
        {
            keys = new[] { JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(idp.SigningKey.Rsa.ExportParameters(false)) { KeyId = idp.SigningKey.KeyId }) }
                .Select(k => new { kty = k.Kty, kid = k.Kid, use = "sig", alg = "RS256", n = k.N, e = k.E }),
        }));
        app.MapPost("/realms/sentinel/token", idp.TokenAsync);
        await app.StartAsync();
        return idp;
    }

    private Dictionary<string, object> Discovery()
    {
        var d = new Dictionary<string, object>
        {
            ["issuer"] = Issuer,
            ["authorization_endpoint"] = Issuer + "/authorize",
            ["token_endpoint"] = Issuer + "/token",
            ["jwks_uri"] = Issuer + "/jwks",
            ["response_types_supported"] = new[] { "code" },
            ["subject_types_supported"] = new[] { "public" },
            ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
            ["code_challenge_methods_supported"] = new[] { "S256" },
        };
        if (AdvertiseIssParameter) d["authorization_response_iss_parameter_supported"] = true;
        return d;
    }

    /// <summary>The user "logs in" at the authorize URL Sentinel redirected to; returns the authorization code.</summary>
    public string Authorize(Uri authorizeUrl, IdpUser user)
    {
        var q = QueryHelpers.ParseQuery(authorizeUrl.Query);
        Assert.Equal("code", q["response_type"].ToString());
        Assert.Equal("S256", q["code_challenge_method"].ToString());
        var code = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(24));
        _codes[code] = new PendingCode(q["client_id"]!, q["redirect_uri"]!, q["nonce"]!, q["code_challenge"]!, user);
        return code;
    }

    private async Task<IResult> TokenAsync(HttpRequest request)
    {
        var form = (await request.ReadFormAsync()).ToDictionary(kv => kv.Key, kv => kv.Value.ToString());
        TokenRequests.Enqueue(form);
        if (form.GetValueOrDefault("grant_type") != "authorization_code" || !_codes.TryRemove(form.GetValueOrDefault("code") ?? "", out var pending))
            return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
        if (form.GetValueOrDefault("client_id") != pending.ClientId || form.GetValueOrDefault("client_secret") != DashboardSecret
            || form.GetValueOrDefault("redirect_uri") != pending.RedirectUri)
            return Results.Json(new { error = "invalid_client" }, statusCode: 400);
        var challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(form.GetValueOrDefault("code_verifier") ?? "")));
        if (challenge != pending.CodeChallenge)
            return Results.Json(new { error = "invalid_grant", error_description = "PKCE verification failed" }, statusCode: 400);

        var accessToken = AccessToken(pending.User, client: pending.ClientId);
        var atHash = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(accessToken))[..16]);
        var idToken = Sign(new Dictionary<string, object>
        {
            ["sub"] = pending.User.Subject, ["name"] = pending.User.Name, ["nonce"] = pending.Nonce, ["azp"] = pending.ClientId, ["at_hash"] = atHash,
            ["email"] = pending.User.Email ?? "", ["groups"] = pending.User.Groups ?? [],
        }, audience: pending.ClientId, lifetime: TimeSpan.FromMinutes(5));
        return Results.Json(new { access_token = accessToken, id_token = idToken, token_type = "Bearer", expires_in = 300 });
    }

    /// <summary>An access token as the IdP would issue it to a client (default: the CLI, for the Sentinel API).</summary>
    public string AccessToken(IdpUser user, string client = CliClient, string audience = Audience, string[]? roles = null,
        TimeSpan? lifetime = null, DateTime? issuedAt = null, SecurityKey? signingKey = null, string issuer = Issuer)
    {
        var claims = new Dictionary<string, object> { ["sub"] = user.Subject, ["name"] = user.Name, ["azp"] = client };
        if (user.Email is not null) claims["email"] = user.Email;
        if (roles is not null) claims["roles"] = roles;
        if (user.Groups is not null) claims["groups"] = user.Groups;
        return Sign(claims, audience, lifetime ?? TimeSpan.FromMinutes(5), issuedAt, signingKey, issuer);
    }

    private string Sign(Dictionary<string, object> claims, string audience, TimeSpan lifetime, DateTime? issuedAt = null, SecurityKey? key = null, string issuer = Issuer)
    {
        var iat = issuedAt ?? DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Claims = claims,
            IssuedAt = iat,
            NotBefore = iat,
            Expires = iat + lifetime,
            SigningCredentials = new SigningCredentials(key ?? SigningKey, SecurityAlgorithms.RsaSha256),
        });
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private sealed record PendingCode(string ClientId, string RedirectUri, string Nonce, string CodeChallenge, IdpUser User);
}
