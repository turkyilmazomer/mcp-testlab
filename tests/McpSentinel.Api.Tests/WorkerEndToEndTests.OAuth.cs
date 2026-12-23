using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Secrets;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Orchestration.OAuth;
using McpSentinel.Tests.Shared;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Api.Tests;

/// <summary>
/// The platform's single-flight token broker (ADR-022, M9.2) with real workers against the fixture's own OAuth server,
/// which rotates refresh tokens on every use and revokes the sign-in when a spent one comes back. Many items on two
/// workers must refresh once, keep the rotated credential in the secret, and never present a token twice; a refused
/// sign-in is remembered until a person stores a new credential.
/// </summary>
public sealed partial class WorkerEndToEndTests
{
    private const string OAuthSecret = "INVENTORY_OAUTH";

    [Fact]
    public async Task Central_runs_share_one_refresh_keep_the_rotated_credential_and_stop_when_the_sign_in_is_refused()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern, "--oauth");
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        var credential = await SignInAsync(fixture.Url);

        // A person stores the credential (from `sentinel auth export`) as a bound secret and points the environment at it.
        Assert.True((await owner.PutAsJsonAsync($"/api/v1/projects/stock/secrets/{OAuthSecret}", new PutSecretRequest(OAuthCredentialJson.Serialize(credential), "Partner sign-in"), Ct)).IsSuccessStatusCode);
        await ReconnectAsync(owner, fixture.Url, new JsonObject
        {
            ["type"] = "oauth", ["scopes"] = new JsonArray("flights:search"), ["refreshToken"] = $"${{secret:{OAuthSecret}}}",
        });
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test/secret-bindings",
            new Contracts.Secrets.BindSecretRequest(OAuthSecret), Ct)).StatusCode);

        // Eight items on two workers at once: one refresh, the access token shared from the platform's cache.
        await using var first = await StartWorkerAsync(host, pool, "oauth-a");
        await using var second = await StartWorkerAsync(host, pool, "oauth-b");
        var run = await RunAsync(owner, [Functional], trials: 8);
        var done = await WaitAsync(owner, run.Id, e => e.Status is "completed" or "failed" or "cancelled");
        Assert.Equal(("completed", "passed", 8), (done.Status, done.Verdict, done.Counters.Passed));
        var counters = await OAuthCountersAsync(fixture.Url);
        Assert.Equal((1, 0), (counters["refreshes"]!.GetValue<int>(), counters["reuseDetected"]!.GetValue<int>()));

        await using (var db = host.Db())
        {
            // The rotated credential is the secret's next version; the refresh credential was never released to a job.
            Assert.Equal(2, (await db.Secrets.SingleAsync(s => s.Name == OAuthSecret, Ct)).Version);
            var released = await db.AuditEvents.Where(e => e.Action == "secret.released").Select(e => e.Changes).ToListAsync(Ct);
            Assert.DoesNotContain(released, d => d!.Contains(OAuthSecret, StringComparison.Ordinal));
            Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "oauth.token-refreshed", Ct));
            var state = await db.OAuthTokenStates.SingleAsync(Ct);
            Assert.Equal((2, (string?)null, (Guid?)null), (state.SecretVersion, state.InvalidReason, state.GrantId));
            Assert.DoesNotContain("access-", System.Text.Encoding.UTF8.GetString(state.AccessTokenCiphertext!), StringComparison.Ordinal);   // encrypted

            // The cached access token runs out: the next run refreshes with the rotated token, not the spent one.
            await db.OAuthTokenStates.ExecuteUpdateAsync(u => u.SetProperty(s => s.AccessTokenExpiresUtc, DateTime.UtcNow.AddSeconds(-1)), Ct);
        }

        Assert.Equal("passed", (await WaitAsync(owner, (await RunAsync(owner, [Functional], trials: 2)).Id, e => e.Status == "completed")).Verdict);
        counters = await OAuthCountersAsync(fixture.Url);
        Assert.Equal((2, 0), (counters["refreshes"]!.GetValue<int>(), counters["reuseDetected"]!.GetValue<int>()));

        // A person stores an old copy (a spent token): the server refuses it and revokes the sign-in; the broker remembers.
        Assert.True((await owner.PutAsJsonAsync($"/api/v1/projects/stock/secrets/{OAuthSecret}", new PutSecretRequest(OAuthCredentialJson.Serialize(credential), null), Ct)).IsSuccessStatusCode);
        var refused = await WaitAsync(owner, (await RunAsync(owner, [Functional], trials: 2)).Id, e => e.Status is "completed" or "failed");
        Assert.Equal(("errored", 0), (refused.Verdict, refused.Counters.Passed));
        Assert.Equal(1, (await OAuthCountersAsync(fixture.Url))["reuseDetected"]!.GetValue<int>());
        await using (var db = host.Db())
        {
            Assert.Equal("invalid_grant", (await db.OAuthTokenStates.SingleAsync(Ct)).InvalidReason);
            Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "oauth.sign-in-invalid", Ct));
        }

        var again = await WaitAsync(owner, (await RunAsync(owner, [Functional], trials: 1)).Id, e => e.Status is "completed" or "failed");
        Assert.Equal("errored", again.Verdict);
        Assert.Equal(1, (await OAuthCountersAsync(fixture.Url))["reuseDetected"]!.GetValue<int>());   // fails fast: nothing presented again

        // A new sign-in, stored as a new secret version, starts over.
        var renewed = await SignInAsync(fixture.Url);
        Assert.True((await owner.PutAsJsonAsync($"/api/v1/projects/stock/secrets/{OAuthSecret}", new PutSecretRequest(OAuthCredentialJson.Serialize(renewed), null), Ct)).IsSuccessStatusCode);
        Assert.Equal("passed", (await WaitAsync(owner, (await RunAsync(owner, [Functional], trials: 1)).Id, e => e.Status == "completed")).Verdict);
    }

    [Fact]
    public async Task Sign_in_to_the_server_from_the_dashboard_stores_and_binds_the_credential_without_any_command()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern, "--oauth");
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        await using var worker = await StartWorkerAsync(host, pool);

        // OAuth chosen, no secret named: the platform names it and the connection refers to it.
        await ReconnectAsync(owner, fixture.Url, new JsonObject { ["type"] = "oauth", ["scopes"] = new JsonArray("flights:search") });
        var connection = (await owner.GetFromJsonAsync<ServerDto>("/api/v1/projects/stock/servers/inventory", Ct))!.Environments.Single().Connection;
        var secretName = Application.Registry.ServerRegistryService.OAuthSecretName("inventory", "test");
        Assert.Equal("${secret:" + secretName + "}", connection["auth"]!["refreshToken"]!.GetValue<string>());

        // Starting a sign-in stores a credential for the whole project: a viewer may not.
        await using (var db = host.Db())
        {
            var (viewer, _) = await host.CallerWithRoleAsync("viewer", "viewer", await db.Projects.SingleAsync(p => p.Key == "stock", Ct));
            Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync("/api/v1/projects/stock/servers/inventory/environments/test/oauth-sign-ins", null, Ct)).StatusCode);
        }

        // A sign-in never overwrites a secret that is not this environment's credential.
        Assert.True((await owner.PutAsJsonAsync($"/api/v1/projects/stock/secrets/{secretName}", new Contracts.Secrets.PutSecretRequest("someone-elses-value", null), Ct)).IsSuccessStatusCode);
        var taken = await owner.PostAsync("/api/v1/projects/stock/servers/inventory/environments/test/oauth-sign-ins", null, Ct);
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Contains("oauth-secret-taken", await taken.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/projects/stock/secrets/{secretName}", Ct)).StatusCode);

        // "Sign in to the server": a worker finds the authorization server and prepares the sign-in address.
        var started = await owner.PostAsync("/api/v1/projects/stock/servers/inventory/environments/test/oauth-sign-ins", null, Ct);
        Assert.True(started.StatusCode == HttpStatusCode.Created, await started.Content.ReadAsStringAsync(Ct));
        var signIn = (await started.Content.ReadFromJsonAsync<OAuthSignInDto>(Ct))!;
        signIn = await UntilSignInAsync(owner, signIn.Id, s => s.Status is "awaiting-user" or "failed");
        Assert.True(signIn.Status == "awaiting-user", signIn.Error);
        var authorize = new Uri(signIn.AuthorizationUrl!);
        Assert.Contains("code_challenge_method=S256", authorize.Query, StringComparison.Ordinal);
        Assert.Contains("redirect_uri=" + Uri.EscapeDataString("https://localhost/bff/oauth/callback"), authorize.Query, StringComparison.Ordinal);

        // The browser: the server's sign-in page (the fixture approves at once) sends it back to the platform.
        using var page = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var back = (await page.GetAsync(authorize, Ct)).Headers.Location!;
        Assert.Equal("/bff/oauth/callback", back.AbsolutePath);
        var browser = host.Browser();   // no session: SameSite=Strict cookies do not come with a cross-site redirect

        // The sign-in belongs to the browser that started it. Someone else who has the address (it is shown to nobody but
        // the starter) and signs in with their own account lands nowhere, and nothing is stored.
        Domain.Workspace.Project stock;
        await using (var db = host.Db()) stock = await db.Projects.SingleAsync(p => p.Key == "stock", Ct);
        var (watcher, _) = await host.CallerWithRoleAsync("watcher", "viewer", stock);
        var seen = (await watcher.GetFromJsonAsync<OAuthSignInDto>($"/api/v1/projects/stock/oauth-sign-ins/{signIn.Id}", Ct))!;
        Assert.Equal(("awaiting-user", (string?)null), (seen.Status, seen.AuthorizationUrl));
        Assert.Equal("/oauth/unknown", (await browser.GetAsync(back.PathAndQuery, Ct)).Headers.Location!.ToString());
        Assert.Equal("awaiting-user", (await owner.GetFromJsonAsync<OAuthSignInDto>($"/api/v1/projects/stock/oauth-sign-ins/{signIn.Id}", Ct))!.Status);

        var setCookie = started.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("sentinel-oauth-sign-in=", StringComparison.Ordinal));
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/bff/oauth", setCookie, StringComparison.OrdinalIgnoreCase);
        async Task<HttpResponseMessage> ComeBack(string pathAndQuery, string cookie)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, pathAndQuery);
            request.Headers.Add("Cookie", cookie);
            return await browser.SendAsync(request, Ct);
        }

        Assert.Equal("/oauth/unknown", (await ComeBack(back.PathAndQuery, "sentinel-oauth-sign-in=Zm9yZ2Vk")).Headers.Location!.ToString());   // a made-up cookie
        var landing = await ComeBack(back.PathAndQuery, setCookie.Split(';')[0]);
        Assert.Equal(HttpStatusCode.Redirect, landing.StatusCode);
        Assert.Equal($"/projects/stock/oauth/{signIn.Id}", landing.Headers.Location!.ToString());
        Assert.Equal("/oauth/unknown", (await browser.GetAsync("/bff/oauth/callback?code=x&state=forged", Ct)).Headers.Location!.ToString());

        // Only the person who started it can finish it.
        Domain.Workspace.Project project;
        await using (var db = host.Db()) project = await db.Projects.SingleAsync(p => p.Key == "stock", Ct);
        var (colleague, _) = await host.CallerWithRoleAsync("colleague", "project-owner", project);
        Assert.Equal(HttpStatusCode.Forbidden, (await colleague.PostAsync($"/api/v1/projects/stock/oauth-sign-ins/{signIn.Id}/confirm", null, Ct)).StatusCode);
        var confirmed = await owner.PostAsync($"/api/v1/projects/stock/oauth-sign-ins/{signIn.Id}/confirm", null, Ct);
        Assert.True(confirmed.IsSuccessStatusCode, await confirmed.Content.ReadAsStringAsync(Ct));
        signIn = await UntilSignInAsync(owner, signIn.Id, s => s.Status is "completed" or "failed");
        Assert.True(signIn.Status == "completed", signIn.Error);

        // The credential is the environment's bound secret; the code and verifier are gone; a reload changes nothing.
        await using (var db = host.Db())
        {
            var secret = await db.Secrets.SingleAsync(s => s.Name == secretName, Ct);
            Assert.Equal(1, secret.Version);
            Assert.Single(await db.SecretBindings.Where(b => b.SecretName == secretName && b.InvalidatedUtc == null).ToListAsync(Ct));
            var stored = await db.OAuthSignIns.SingleAsync(Ct);
            Assert.Equal((null, (byte[]?)null), (stored.CodeCiphertext, stored.VerifierCiphertext));
            Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "oauth.sign-in-completed", Ct));
        }

        Assert.Equal($"/projects/stock/oauth/{signIn.Id}", (await ComeBack(back.PathAndQuery, setCookie.Split(';')[0])).Headers.Location!.ToString());

        // Tests now reach the server with that sign-in, through the token broker.
        var run = await WaitAsync(owner, (await RunAsync(owner, [Functional], trials: 2)).Id, e => e.Status is "completed" or "failed");
        Assert.Equal(("completed", "passed"), (run.Status, run.Verdict));
        Assert.Equal(1, (await OAuthCountersAsync(fixture.Url))["refreshes"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_sign_in_the_server_refuses_reports_why()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);   // no OAuth metadata at all
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        await using var worker = await StartWorkerAsync(host, pool);
        await ReconnectAsync(owner, fixture.Url, new JsonObject { ["type"] = "oauth" });
        var started = await owner.PostAsync("/api/v1/projects/stock/servers/inventory/environments/test/oauth-sign-ins", null, Ct);
        var signIn = await UntilSignInAsync(owner, (await started.Content.ReadFromJsonAsync<OAuthSignInDto>(Ct))!.Id, s => s.Status is "awaiting-user" or "failed");
        Assert.Equal("failed", signIn.Status);
        Assert.Contains("protected resource metadata", signIn.Error, StringComparison.Ordinal);
    }

    private static async Task<OAuthSignInDto> UntilSignInAsync(HttpClient owner, Guid id, Func<OAuthSignInDto, bool> until)
    {
        OAuthSignInDto? last = null;
        for (var i = 0; i < 300; i++)
        {
            last = await owner.GetFromJsonAsync<OAuthSignInDto>($"/api/v1/projects/stock/oauth-sign-ins/{id}", Ct);
            if (until(last!)) return last!;
            await Task.Delay(100, Ct);
        }

        Assert.Fail($"The sign-in did not get there: {last?.Status} {last?.Error}");
        return last!;
    }

    /// <summary>The person's sign-in (device flow; the fixture approves on the second poll).</summary>
    private static async Task<OAuthCredential> SignInAsync(Uri url)
    {
        using var oauth = new DelegatedOAuthClient();
        var server = await oauth.DiscoverAsync(url, Ct);
        var client = await oauth.RegisterAsync(server, ["flights:search"], Ct);
        var device = await oauth.StartDeviceAuthorizationAsync(server, client, ["flights:search"], url, Ct);
        return await oauth.CompleteDeviceAuthorizationAsync(server, client, device, url, ["flights:search"], (_, _) => Task.CompletedTask, Ct);
    }

    private static async Task ReconnectAsync(HttpClient owner, Uri url, JsonObject auth, string? expect = null)
    {
        const string path = "/api/v1/projects/stock/servers/inventory";
        var etag = (await owner.GetFromJsonAsync<ServerDto>(path, Ct))!.Environments.Single().ETag;
        var request = new HttpRequestMessage(HttpMethod.Put, path + "/environments/test")
        {
            Content = JsonContent.Create(new PutServerEnvironmentRequest(new JsonObject { ["transport"] = "streamable-http", ["url"] = url.ToString(), ["auth"] = auth },
                "internal", "allow", 4, (await owner.GetFromJsonAsync<ServerDto>(path, Ct))!.Environments.Single().WorkerPool)),
        };
        request.Headers.IfMatch.ParseAdd(etag);
        var response = await owner.SendAsync(request, Ct);
        if (expect is null) Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        else Assert.Contains(expect, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    private static async Task<JsonObject> OAuthCountersAsync(Uri url)
    {
        using var http = new HttpClient();
        return (await http.GetFromJsonAsync<JsonObject>(new Uri(url, "/fixture/oauth"), Ct))!;
    }
}
