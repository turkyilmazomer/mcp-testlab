using System.Net;
using System.Net.Http.Json;
using McpSentinel.Contracts.Iam;
using McpSentinel.Infrastructure.Tests;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Api.Tests;

/// <summary>Dashboard BFF session (SECURITY §3, spike S6 corrections 3.1–3.4).</summary>
public sealed class SessionTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private static readonly IdpUser Alice = new("alice-sub", "Alice Yılmaz", "alice@example.test");

    [Fact]
    public async Task Login_creates_the_user_and_a_hardened_session_cookie_without_tokens()
    {
        var browser = Host.Browser();
        var callback = await Host.LoginAsync(browser, Alice, returnUrl: "/projects/inventory?tab=runs");

        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal("/projects/inventory?tab=runs", callback.Headers.Location!.ToString());

        var session = Assert.Single(callback.Headers.GetValues("Set-Cookie"), c => c.StartsWith("__Host-sentinel=", StringComparison.Ordinal));
        var attributes = session.ToLowerInvariant();
        Assert.Contains("httponly", attributes, StringComparison.Ordinal);
        Assert.Contains("secure", attributes, StringComparison.Ordinal);
        Assert.Contains("samesite=strict", attributes, StringComparison.Ordinal);
        Assert.Contains("path=/", attributes, StringComparison.Ordinal);
        Assert.DoesNotContain("expires", attributes, StringComparison.Ordinal);   // browser-session cookie; ticket lifetime is server-side

        // PKCE: the code exchange carried a verifier (the fake IdP rejects a wrong one).
        var exchange = Assert.Single(Idp.TokenRequests);
        Assert.False(string.IsNullOrEmpty(exchange["code_verifier"]));

        var me = await browser.GetFromJsonAsync<MeResponse>("/api/v1/me", Ct);
        Assert.Equal("Alice Yılmaz", me!.DisplayName);
        Assert.Equal("session", me.AuthenticatedBy);
        Assert.Empty(me.GlobalPermissions);
        Assert.Empty(me.Projects);

        await using var db = Host.Db();
        var user = await db.Users.SingleAsync(u => u.Subject == "alice-sub", Ct);
        Assert.Equal(FakeIdentityProvider.Issuer, user.Issuer);
        Assert.Equal(me.UserId, user.Id);
        Assert.NotNull(user.LastLoginUtc);
    }

    [Fact]
    public async Task Return_paths_are_local_and_never_server_side()
    {
        foreach (var unsafePath in new[] { "https://evil.example/", "//evil.example/x", "/\\evil.example", "/api/v1/me", "/bff/logout", "/signin-oidc" })
        {
            var callback = await Host.LoginAsync(Host.Browser(), Alice, returnUrl: unsafePath);
            Assert.Equal("/", callback.Headers.Location!.ToString());
        }
    }

    [Fact]
    public async Task Rfc9207_forged_or_missing_iss_is_rejected_with_a_controlled_redirect()
    {
        var forged = await Host.LoginAsync(Host.Browser(), Alice, tamper: f => { f["iss"] = "https://attacker.example/realms/sentinel"; return f; });
        AssertLoginFailed(forged);

        var missing = await Host.LoginAsync(Host.Browser(), Alice, tamper: f => { f.Remove("iss"); return f; });
        AssertLoginFailed(missing);

        // An IdP that does not advertise RFC 9207 may omit iss (Entra ID / AD FS today).
        Idp.AdvertiseIssParameter = false;
        await using var host = new ApiHost(await NewDatabaseAsync(), Idp);
        var allowed = await host.LoginAsync(host.Browser(), Alice, tamper: f => { f.Remove("iss"); return f; });
        Assert.Equal("/", allowed.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Tampered_code_or_state_fails_as_a_redirect_not_a_500()
    {
        AssertLoginFailed(await Host.LoginAsync(Host.Browser(), Alice, tamper: f => { f["code"] += "x"; return f; }));
        AssertLoginFailed(await Host.LoginAsync(Host.Browser(), Alice, tamper: f => { f["state"] = "forged"; return f; }));
    }

    [Fact]
    public async Task Disabled_users_cannot_sign_in_and_lose_an_existing_session_at_once()
    {
        var browser = await Host.SignedInBrowserAsync(Alice);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/me", Ct)).StatusCode);

        await Host.DisableAsync(await Host.UserAsync(Alice));
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/me", Ct)).StatusCode);
        AssertLoginFailed(await Host.LoginAsync(Host.Browser(), Alice));
    }

    [Fact]
    public async Task Anonymous_api_calls_get_401_without_a_login_redirect()
    {
        var response = await Host.Browser().GetAsync("/api/v1/me", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal(("same-origin", "same-origin", "require-corp"), (response.Headers.GetValues("Cross-Origin-Opener-Policy").Single(),
            response.Headers.GetValues("Cross-Origin-Resource-Policy").Single(), response.Headers.GetValues("Cross-Origin-Embedder-Policy").Single()));
        Assert.Contains("camera=()", response.Headers.GetValues("Permissions-Policy").Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Session_state_changes_need_the_antiforgery_header()
    {
        var browser = await Host.SignedInBrowserAsync(Alice);
        var request = new CreateTokenRequest("laptop", ["project.read"], 30);

        var without = await browser.PostAsJsonAsync("/api/v1/me/tokens", request, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, without.StatusCode);
        Assert.Contains("urn:mcp-sentinel:problem:antiforgery", await without.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        browser.DefaultRequestHeaders.Add("X-XSRF-TOKEN", "forged");
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync("/api/v1/me/tokens", request, Ct)).StatusCode);

        // With a valid header the request reaches the use case (which then refuses the scope: Alice holds nothing).
        await ApiHost.AddAntiforgeryAsync(browser);
        var with = await browser.PostAsJsonAsync("/api/v1/me/tokens", request, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, with.StatusCode);
        Assert.Contains("urn:mcp-sentinel:problem:scope-not-held", await with.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_antiforgery_token_of_another_session_is_rejected()
    {
        var alice = await Host.SignedInBrowserAsync(Alice);
        var bob = await Host.SignedInBrowserAsync(new IdpUser("bob-sub", "Bob"));
        var bobsToken = await bob.GetFromJsonAsync<AntiforgeryToken>("/bff/antiforgery", Ct);

        alice.DefaultRequestHeaders.Add(bobsToken!.HeaderName, bobsToken.RequestToken);
        var response = await alice.PostAsJsonAsync("/api/v1/me/tokens", new CreateTokenRequest("x", ["project.read"], 1), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("antiforgery", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Logout_ends_the_session()
    {
        var browser = await Host.SignedInBrowserAsync(Alice);
        await ApiHost.AddAntiforgeryAsync(browser);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/bff/logout", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/me", Ct)).StatusCode);
    }

    private static void AssertLoginFailed(HttpResponseMessage callback)
    {
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal("/?login=failed", callback.Headers.Location!.ToString());
        Assert.DoesNotContain(callback.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : [],
            c => c.StartsWith("__Host-sentinel=", StringComparison.Ordinal) && !c.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase));
    }

    private Task<string> NewDatabaseAsync() => Sql.CreateMigratedDatabaseAsync(Ct);

    private SqlServerFixture Sql { get; } = sql;
}
