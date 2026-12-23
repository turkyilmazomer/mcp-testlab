using System.Net;
using System.Net.Http.Json;
using McpSentinel.Contracts.Iam;
using McpSentinel.Infrastructure.Tests;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Api.Tests;

/// <summary>Personal access tokens and project CI tokens (SECURITY §3, threat T9).</summary>
public sealed class ApiTokenTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private static readonly IdpUser Dev = new("dev-sub", "Deniz");
    private static readonly IdpUser Owner = new("owner-sub", "Oya");

    [Fact]
    public async Task A_personal_token_is_shown_once_stored_hashed_and_limited_to_its_scopes()
    {
        var project = await Host.ProjectAsync("inventory");
        await Host.GrantAsync(await Host.UserAsync(Dev), "developer", project);
        var cli = Host.WithBearer(Idp.AccessToken(Dev));

        var created = await CreateAsync(cli, "/api/v1/me/tokens", new CreateTokenRequest("laptop", ["project.read", "executions.run"], 30));
        Assert.StartsWith("sntp_" + created.Prefix + "_", created.Token, StringComparison.Ordinal);

        await using (var db = Host.Db())
        {
            var row = await db.ApiTokens.SingleAsync(t => t.Id == created.Id, Ct);
            Assert.Equal(32, row.TokenHash.Length);
            Assert.DoesNotContain(created.Token[18..], System.Text.Json.JsonSerializer.Serialize(row), StringComparison.Ordinal);
        }

        var listed = await cli.GetFromJsonAsync<List<TokenSummary>>("/api/v1/me/tokens", Ct);
        Assert.DoesNotContain(created.Token, System.Text.Json.JsonSerializer.Serialize(listed), StringComparison.Ordinal);

        var me = await Host.WithBearer(created.Token).GetFromJsonAsync<MeResponse>("/api/v1/me", Ct);
        Assert.Equal("personal-token", me!.AuthenticatedBy);
        Assert.Equal(["executions.run", "project.read"], Assert.Single(me.Projects).Permissions);
    }

    [Fact]
    public async Task A_personal_token_never_exceeds_what_its_owner_holds_now()
    {
        var project = await Host.ProjectAsync("inventory");
        var dev = await Host.UserAsync(Dev);
        await Host.GrantAsync(dev, "developer", project);
        var created = await CreateAsync(Host.WithBearer(Idp.AccessToken(Dev)), "/api/v1/me/tokens", new CreateTokenRequest("laptop", ["project.read"], 30));

        await Host.RevokeRolesAsync(dev);
        var me = await Host.WithBearer(created.Token).GetFromJsonAsync<MeResponse>("/api/v1/me", Ct);
        Assert.Empty(me!.Projects);
    }

    [Fact]
    public async Task Scopes_must_be_known_and_held()
    {
        var project = await Host.ProjectAsync("inventory");
        await Host.GrantAsync(await Host.UserAsync(Dev), "viewer", project);
        var cli = Host.WithBearer(Idp.AccessToken(Dev));

        await AssertProblemAsync(cli.PostAsJsonAsync("/api/v1/me/tokens", new CreateTokenRequest("x", ["project.read", "no.such"], 30), Ct), 400, "unknown-scope");
        await AssertProblemAsync(cli.PostAsJsonAsync("/api/v1/me/tokens", new CreateTokenRequest("x", ["executions.run"], 30), Ct), 400, "scope-not-held");
        await AssertProblemAsync(cli.PostAsJsonAsync("/api/v1/me/tokens", new CreateTokenRequest("x", [], 30), Ct), 400, "scopes-required");
        await AssertProblemAsync(cli.PostAsJsonAsync("/api/v1/me/tokens", new CreateTokenRequest("x", ["project.read"], 91), Ct), 400, "invalid-expiry");
        await AssertProblemAsync(cli.PostAsJsonAsync("/api/v1/me/tokens", new CreateTokenRequest("x", ["project.read"], 0), Ct), 400, "invalid-expiry");
    }

    [Fact]
    public async Task Revoked_expired_tampered_or_unknown_tokens_are_401()
    {
        var project = await Host.ProjectAsync("inventory");
        await Host.GrantAsync(await Host.UserAsync(Dev), "viewer", project);
        var cli = Host.WithBearer(Idp.AccessToken(Dev));
        var revoked = await CreateAsync(cli, "/api/v1/me/tokens", new CreateTokenRequest("a", ["project.read"], 1));
        var expiring = await CreateAsync(cli, "/api/v1/me/tokens", new CreateTokenRequest("b", ["project.read"], 1));
        Assert.Equal(HttpStatusCode.OK, (await Host.WithBearer(expiring.Token).GetAsync("/api/v1/me", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await cli.DeleteAsync($"/api/v1/me/tokens/{revoked.Id}", Ct)).StatusCode);
        await AssertUnauthorizedAsync(revoked.Token);

        var last = expiring.Token[^1] == 'A' ? 'B' : 'A';
        await AssertUnauthorizedAsync(expiring.Token[..^1] + last);                                  // wrong secret, valid prefix
        await AssertUnauthorizedAsync("sntc_" + expiring.Token[5..]);                                 // personal token presented as CI
        await AssertUnauthorizedAsync("sntp_zzzzzzzzzzzz_" + expiring.Token[18..]);                   // unknown prefix
        await AssertUnauthorizedAsync("sntp_not-a-token");

        Host.Clock.Offset = TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1);
        await AssertUnauthorizedAsync(expiring.Token);
    }

    [Fact]
    public async Task Last_use_is_recorded_without_a_write_per_request()
    {
        var project = await Host.ProjectAsync("inventory");
        await Host.GrantAsync(await Host.UserAsync(Dev), "viewer", project);
        var created = await CreateAsync(Host.WithBearer(Idp.AccessToken(Dev)), "/api/v1/me/tokens", new CreateTokenRequest("a", ["project.read"], 1));

        await Host.WithBearer(created.Token).GetAsync("/api/v1/me", Ct);
        var first = await LastUsedAsync(created.Id);
        Assert.NotNull(first);
        await Host.WithBearer(created.Token).GetAsync("/api/v1/me", Ct);
        Assert.Equal(first, await LastUsedAsync(created.Id));

        Host.Clock.Offset = TimeSpan.FromMinutes(6);
        await Host.WithBearer(created.Token).GetAsync("/api/v1/me", Ct);
        Assert.True(await LastUsedAsync(created.Id) > first);
    }

    [Fact]
    public async Task Tokens_cannot_manage_tokens_and_only_their_owner_can_revoke()
    {
        var project = await Host.ProjectAsync("inventory");
        await Host.GrantAsync(await Host.UserAsync(Dev), "viewer", project);
        var created = await CreateAsync(Host.WithBearer(Idp.AccessToken(Dev)), "/api/v1/me/tokens", new CreateTokenRequest("a", ["project.read"], 1));

        var viaToken = Host.WithBearer(created.Token);
        await AssertProblemAsync(viaToken.PostAsJsonAsync("/api/v1/me/tokens", new CreateTokenRequest("b", ["project.read"], 1), Ct), 403, "interactive-sign-in-required");
        await AssertProblemAsync(viaToken.GetAsync("/api/v1/me/tokens", Ct), 403, "interactive-sign-in-required");
        await AssertProblemAsync(viaToken.DeleteAsync($"/api/v1/me/tokens/{created.Id}", Ct), 403, "interactive-sign-in-required");

        var someoneElse = Host.WithBearer(Idp.AccessToken(new IdpUser("eve-sub", "Eve")));
        await AssertProblemAsync(someoneElse.DeleteAsync($"/api/v1/me/tokens/{created.Id}", Ct), 404, "token-not-found");
        Assert.Equal(HttpStatusCode.OK, (await Host.WithBearer(created.Token).GetAsync("/api/v1/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_disabled_owner_disables_the_token()
    {
        var project = await Host.ProjectAsync("inventory");
        var dev = await Host.UserAsync(Dev);
        await Host.GrantAsync(dev, "viewer", project);
        var created = await CreateAsync(Host.WithBearer(Idp.AccessToken(Dev)), "/api/v1/me/tokens", new CreateTokenRequest("a", ["project.read"], 1));
        await Host.DisableAsync(dev);
        await AssertUnauthorizedAsync(created.Token);
    }

    [Fact]
    public async Task A_ci_token_acts_only_in_its_project_with_at_most_the_ci_service_role()
    {
        var inventory = await Host.ProjectAsync("inventory");
        var billing = await Host.ProjectAsync("billing");
        var owner = await Host.UserAsync(Owner);
        await Host.GrantAsync(owner, "project-owner", inventory);
        await Host.GrantAsync(owner, "project-owner", billing);
        var cli = Host.WithBearer(Idp.AccessToken(Owner));

        await AssertProblemAsync(cli.PostAsJsonAsync("/api/v1/projects/inventory/ci-tokens", new CreateTokenRequest("x", ["scenarios.approve"], 30), Ct),
            400, "scope-not-allowed");

        var ci = await CreateAsync(cli, "/api/v1/projects/inventory/ci-tokens", new CreateTokenRequest("pipeline", null, 30));
        Assert.StartsWith("sntc_", ci.Token, StringComparison.Ordinal);
        Assert.Equal(["executions.run", "export.data", "project.read", "results.read", "scenarios.read", "servers.read"], ci.Scopes);

        var me = await Host.WithBearer(ci.Token).GetFromJsonAsync<MeResponse>("/api/v1/me", Ct);
        Assert.Equal("ci-token", me!.AuthenticatedBy);
        var only = Assert.Single(me.Projects);
        Assert.Equal("inventory", only.ProjectKey);
        Assert.Equal(ci.Scopes, only.Permissions);
        Assert.Empty(me.GlobalPermissions);

        // Its creator's project-owner role does not leak into the token.
        await AssertProblemAsync(Host.WithBearer(ci.Token).GetAsync("/api/v1/projects/inventory/ci-tokens", Ct), 403, "permission-required");

        var listed = await cli.GetFromJsonAsync<List<TokenSummary>>("/api/v1/projects/inventory/ci-tokens", Ct);
        Assert.Equal("inventory", Assert.Single(listed!).ProjectKey);
        Assert.Empty((await cli.GetFromJsonAsync<List<TokenSummary>>("/api/v1/projects/billing/ci-tokens", Ct))!);

        await AssertProblemAsync(cli.DeleteAsync($"/api/v1/projects/billing/ci-tokens/{ci.Id}", Ct), 404, "token-not-found");
        Assert.Equal(HttpStatusCode.NoContent, (await cli.DeleteAsync($"/api/v1/projects/inventory/ci-tokens/{ci.Id}", Ct)).StatusCode);
        await AssertUnauthorizedAsync(ci.Token);
    }

    [Fact]
    public async Task Unknown_projects_are_404()
    {
        var cli = Host.WithBearer(Idp.AccessToken(Owner));
        await AssertProblemAsync(cli.GetAsync("/api/v1/projects/nope/ci-tokens", Ct), 404, "project-not-found");
    }

    private async Task<CreatedToken> CreateAsync(HttpClient client, string path, CreateTokenRequest request)
    {
        var response = await client.PostAsJsonAsync(path, request, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CreatedToken>(Ct))!;
    }

    private async Task<DateTime?> LastUsedAsync(Guid id)
    {
        await using var db = Host.Db();
        return (await db.ApiTokens.AsNoTracking().SingleAsync(t => t.Id == id, Ct)).LastUsedUtc;
    }

    private async Task AssertUnauthorizedAsync(string token) =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await Host.WithBearer(token).GetAsync("/api/v1/me", Ct)).StatusCode);

    internal static async Task AssertProblemAsync(Task<HttpResponseMessage> call, int status, string code)
    {
        var response = await call;
        var body = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {body}");
        Assert.True(body.Contains("urn:mcp-sentinel:problem:" + code, StringComparison.Ordinal), $"Expected problem '{code}', got: {body}");
    }
}
