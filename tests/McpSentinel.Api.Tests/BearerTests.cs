using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using McpSentinel.Contracts.Iam;
using McpSentinel.Infrastructure.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace McpSentinel.Api.Tests;

/// <summary>IdP access tokens for the CLI / VS Code (SECURITY §3 mandatory JWT settings; S6 T08–T12).</summary>
public sealed class BearerTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private static readonly IdpUser Cem = new("cem-sub", "Cem", "cem@example.test");

    [Fact]
    public async Task A_cli_access_token_signs_the_user_in_just_in_time()
    {
        var me = await Host.WithBearer(Idp.AccessToken(Cem)).GetFromJsonAsync<MeResponse>("/api/v1/me", Ct);
        Assert.Equal("bearer", me!.AuthenticatedBy);
        Assert.Equal("Cem", me.DisplayName);

        await using var db = Host.Db();
        Assert.Equal(1, await db.Users.CountAsync(u => u.Subject == "cem-sub", Ct));
    }

    [Fact]
    public async Task Parallel_first_requests_create_one_user()
    {
        var token = Idp.AccessToken(new IdpUser("race-sub", "Race"));
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Host.WithBearer(token).GetAsync("/api/v1/me", Ct)));
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        await using var db = Host.Db();
        Assert.Equal(1, await db.Users.CountAsync(u => u.Subject == "race-sub", Ct));
    }

    public static TheoryData<string> Rejected() =>
    [
        "wrong-audience", "client-not-allowed", "worker-role", "expired-beyond-skew", "foreign-key", "wrong-issuer",
        "payload-edited", "alg-none", "id-token",
    ];

    [Theory]
    [MemberData(nameof(Rejected))]
    public async Task Invalid_or_foreign_tokens_are_401(string kind)
    {
        var token = kind switch
        {
            "wrong-audience" => Idp.AccessToken(Cem, audience: "account"),
            "client-not-allowed" => Idp.AccessToken(Cem, client: "other-app"),
            // A worker token is valid and correctly audienced: only the explicit rule keeps it off user endpoints.
            "worker-role" => Idp.AccessToken(Cem, roles: ["sentinel-worker"]),
            "expired-beyond-skew" => Idp.AccessToken(Cem, issuedAt: DateTime.UtcNow.AddMinutes(-7), lifetime: TimeSpan.FromMinutes(5)),
            "foreign-key" => Idp.AccessToken(Cem, signingKey: new RsaSecurityKey(RSA.Create(2048)) { KeyId = Idp.SigningKey.KeyId }),
            "wrong-issuer" => Idp.AccessToken(Cem, issuer: "https://attacker.example/realms/sentinel"),
            "payload-edited" => EditPayload(Idp.AccessToken(Cem), "cem-sub", "adm-sub"),
            "alg-none" => AlgNone(Idp.AccessToken(Cem)),
            "id-token" => Idp.AccessToken(Cem, client: FakeIdentityProvider.DashboardClient, audience: FakeIdentityProvider.DashboardClient),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        var response = await Host.WithBearer(token).GetAsync("/api/v1/me", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        // IncludeErrorDetails=false: the reason is logged, not returned.
        Assert.DoesNotContain("error_description", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Clock_skew_is_60_seconds_not_the_default_300()
    {
        // Expired 30 s ago: inside the 60 s skew.
        var recent = Idp.AccessToken(Cem, issuedAt: DateTime.UtcNow.AddSeconds(-330), lifetime: TimeSpan.FromMinutes(5));
        Assert.Equal(HttpStatusCode.OK, (await Host.WithBearer(recent).GetAsync("/api/v1/me", Ct)).StatusCode);

        // Expired 120 s ago: the JwtBearer default (300 s) would still accept it (S6 T09).
        var older = Idp.AccessToken(Cem, issuedAt: DateTime.UtcNow.AddSeconds(-420), lifetime: TimeSpan.FromMinutes(5));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Host.WithBearer(older).GetAsync("/api/v1/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_disabled_user_is_refused_with_a_valid_token()
    {
        var token = Idp.AccessToken(Cem);
        Assert.Equal(HttpStatusCode.OK, (await Host.WithBearer(token).GetAsync("/api/v1/me", Ct)).StatusCode);
        await Host.DisableAsync(await Host.UserAsync(Cem));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Host.WithBearer(token).GetAsync("/api/v1/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Bearer_requests_need_no_antiforgery_header()
    {
        var client = Host.WithBearer(Idp.AccessToken(Cem));
        var response = await client.PostAsJsonAsync("/api/v1/me/tokens", new CreateTokenRequest("ci", ["project.read"], 7), Ct);
        // Reaches the use case: refused for the scope (Cem holds nothing), not for anti-forgery.
        Assert.Contains("scope-not-held", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    private static string EditPayload(string jwt, string from, string to)
    {
        var parts = jwt.Split('.');
        var payload = Encoding.UTF8.GetString(Base64UrlEncoder.DecodeBytes(parts[1])).Replace(from, to, StringComparison.Ordinal);
        return parts[0] + "." + Base64UrlEncoder.Encode(payload) + "." + parts[2];
    }

    private static string AlgNone(string jwt)
    {
        var parts = jwt.Split('.');
        return Base64UrlEncoder.Encode("""{"alg":"none","typ":"JWT"}""") + "." + parts[1] + ".";
    }
}
