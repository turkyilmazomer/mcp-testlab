using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Audit;
using McpSentinel.Contracts.Iam;
using McpSentinel.Contracts.Secrets;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Infrastructure.Tests;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Api.Tests;

/// <summary>Audit events in the same transaction as the change, hash chain, query and verification (SECURITY §9, DATABASE-DESIGN §7).</summary>
public sealed class AuditTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private const string SecretValue = "never-in-the-audit-log-42";

    private SqlServerFixture Sql { get; } = sql;

    [Fact]
    public async Task Changes_sign_ins_and_denials_are_recorded_with_their_actor_and_the_chain_verifies()
    {
        var project = await Host.ProjectAsync("stock");
        var (owner, ownerUser) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        var (developer, developerUser) = await Host.CallerWithRoleAsync("dev", "developer", project);
        var (auditor, _) = await Host.CallerWithRoleAsync("auditor", "auditor");

        await Host.SignedInBrowserAsync(new IdpUser("ayse", "Ayşe"));
        var token = await (await owner.PostAsJsonAsync("/api/v1/me/tokens", new CreateTokenRequest("laptop", ["project.read"], 7), Ct))
            .Content.ReadFromJsonAsync<CreatedToken>(Ct);
        await owner.PutAsJsonAsync("/api/v1/projects/stock/secrets/STOCK_TOKEN", new PutSecretRequest(SecretValue, null), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, (await developer.PostAsync("/api/v1/projects/stock/archive", null, Ct)).StatusCode);
        // An API-token caller is recorded as the token, on behalf of its owner.
        Assert.Equal(HttpStatusCode.Forbidden, (await Host.WithBearer(token!.Token).GetAsync("/api/v1/me/tokens", Ct)).StatusCode);

        var events = (await auditor.GetFromJsonAsync<AuditPage>("/api/v1/audit-events?limit=500", Ct))!.Items;
        Assert.Contains(events, e => e is { Action: "auth.sign-in", Outcome: "success", ActorDisplay: "Ayşe" });
        var created = Assert.Single(events, e => e.Action == "token.created");
        Assert.Equal((ownerUser.Id.ToString(), "user"), (created.ActorId, created.ActorType));
        Assert.Equal(token.Prefix, created.Changes!["tokenPrefix"]!.GetValue<string>());
        var secret = Assert.Single(events, e => e.Action == "secret.created");
        Assert.Equal(("stock", 1), (secret.ProjectKey, secret.Changes!["version"]!.GetValue<int>()));

        var denied = events.Where(e => e.Action == "authorization.denied").ToList();
        Assert.Contains(denied, e => e.ActorId == developerUser.Id.ToString() && e.EntityId == "POST /api/v1/projects/stock/archive" && e.ProjectKey == "stock" && e.Outcome == "denied");
        var byToken = Assert.Single(denied, e => e.ActorType == "token");
        Assert.Equal((token.Id.ToString(), ownerUser.Id), (byToken.ActorId, byToken.OnBehalfOfUserId!.Value));

        // Never a secret value or a token secret, anywhere in the table.
        await using (var db = Host.Db())
        {
            var all = string.Join("\n", await db.AuditEvents.Select(e => e.Changes ?? "").ToListAsync(Ct));
            Assert.DoesNotContain(SecretValue, all, StringComparison.Ordinal);
            Assert.DoesNotContain(token.Token, all, StringComparison.Ordinal);
            Assert.DoesNotContain(token.Token[18..], all, StringComparison.Ordinal);
        }

        var verification = await VerifyAsync(auditor);
        Assert.True(verification.Valid, verification.Problem);
        Assert.Equal((1L, (long)events.Count), (verification.FirstSequence!.Value, verification.LastSequence!.Value));
        Assert.Equal(events.Max(e => e.Sequence), verification.LastSequence);
        Assert.Equal(events.OrderByDescending(e => e.Sequence).First().Hash, verification.HeadHash);
    }

    [Fact]
    public async Task A_failed_change_leaves_no_audit_event()
    {
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest("stock-team", "Stock", null), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest("stock-team", "Again", null), Ct)).StatusCode);
        var page = await admin.GetFromJsonAsync<AuditPage>("/api/v1/audit-events?action=team.created", Ct);
        Assert.Single(page!.Items);
        Assert.True((await VerifyAsync(admin)).Valid);
    }

    [Fact]
    public async Task Sign_in_failures_and_disabled_users_are_recorded_once()
    {
        var (auditor, _) = await Host.CallerWithRoleAsync("auditor", "auditor");
        await Host.LoginAsync(Host.Browser(), new IdpUser("x", "X"), tamper: f => { f["iss"] = "https://attacker.example/"; return f; });
        var mehmet = new IdpUser("mehmet", "Mehmet");
        await Host.DisableAsync(await Host.UserAsync(mehmet));
        await Host.LoginAsync(Host.Browser(), mehmet);

        var events = (await auditor.GetFromJsonAsync<AuditPage>("/api/v1/audit-events?action=auth.sign-in", Ct))!.Items;
        var failed = Assert.Single(events, e => e.Outcome == "failed");
        Assert.Equal(("system", "anonymous"), (failed.ActorType, failed.ActorId));
        Assert.Contains("RFC 9207", failed.Changes!["reason"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("Mehmet", Assert.Single(events, e => e.Outcome == "denied").ActorDisplay);
    }

    [Fact]
    public async Task Concurrent_writers_produce_one_unbroken_chain()
    {
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        var responses = await Task.WhenAll(Enumerable.Range(0, 24).Select(i =>
            admin.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest($"team-{i:00}", $"Team {i}", null), Ct)));
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));

        var verification = await VerifyAsync(admin);
        Assert.True(verification.Valid, verification.Problem);
        Assert.Equal(24, verification.EventsChecked);
        await using var db = Host.Db();
        Assert.Equal(Enumerable.Range(1, 24).Select(i => (long)i), await db.AuditEvents.OrderBy(e => e.ChainSequence).Select(e => e.ChainSequence).ToListAsync(Ct));
    }

    [Theory]
    [InlineData("UPDATE audit.AuditEvents SET ActorDisplay = N'Somebody else' WHERE ChainSequence = 3", 3L, "does not match")]
    [InlineData("UPDATE audit.AuditEvents SET Changes = NULL WHERE ChainSequence = 2", 2L, "does not match")]
    [InlineData("DELETE audit.AuditEvents WHERE ChainSequence = 3", 4L, "missing")]
    [InlineData("UPDATE audit.AuditEvents SET PrevHash = 0x00 WHERE ChainSequence = 4", 4L, "does not match")]
    public async Task Tampering_by_a_privileged_database_user_is_detected(string tamper, long brokenAt, string problem)
    {
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        for (var i = 0; i < 5; i++) await admin.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest($"team-{i}", $"Team {i}", "grp"), Ct);
        Assert.True((await VerifyAsync(admin)).Valid);

        await using (var db = Host.Db())
            await db.Database.ExecuteSqlRawAsync(tamper, Ct);   // the test login is sysadmin; the application login cannot do this

        var verification = await VerifyAsync(admin);
        Assert.False(verification.Valid);
        Assert.Equal(brokenAt, verification.BrokenAtSequence);
        Assert.Contains(problem, verification.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Queries_filter_and_page_newest_first()
    {
        var project = await Host.ProjectAsync("stock");
        var (owner, ownerUser) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        for (var i = 0; i < 5; i++) await owner.PutAsJsonAsync($"/api/v1/projects/stock/secrets/S{i}", new PutSecretRequest("v", null), Ct);
        await admin.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest("other", "Other", null), Ct);

        var first = (await admin.GetFromJsonAsync<AuditPage>("/api/v1/audit-events?project=stock&limit=2", Ct))!;
        Assert.Equal(["S4", "S3"], first.Items.Select(e => e.EntityId));
        var second = (await admin.GetFromJsonAsync<AuditPage>($"/api/v1/audit-events?project=stock&limit=2&before={first.NextBefore}", Ct))!;
        Assert.Equal(["S2", "S1"], second.Items.Select(e => e.EntityId));
        var last = (await admin.GetFromJsonAsync<AuditPage>($"/api/v1/audit-events?project=stock&limit=2&before={second.NextBefore}", Ct))!;
        Assert.Equal(["S0"], last.Items.Select(e => e.EntityId));
        Assert.Null(last.NextBefore);

        Assert.All((await admin.GetFromJsonAsync<AuditPage>($"/api/v1/audit-events?actor={ownerUser.Id}", Ct))!.Items, e => Assert.Equal(ownerUser.Id.ToString(), e.ActorId));
        Assert.Equal("team.created", Assert.Single((await admin.GetFromJsonAsync<AuditPage>("/api/v1/audit-events?entityType=team", Ct))!.Items).Action);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/v1/audit-events?project=nope", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_revoked_role_assignment_stays_in_temporal_history()
    {
        var project = await Host.ProjectAsync("stock");
        var (owner, _) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        var dev = await Host.UserAsync(new IdpUser("dev", "Dev"));
        var granted = await (await owner.PostAsJsonAsync("/api/v1/projects/stock/members", new GrantRoleRequest("developer", dev.Id, null), Ct))
            .Content.ReadFromJsonAsync<RoleAssignmentDto>(Ct);
        await owner.DeleteAsync($"/api/v1/projects/stock/members/{granted!.Id}", Ct);

        await using var db = Host.Db();
        Assert.False(await db.RoleAssignments.AnyAsync(a => a.Id == granted.Id, Ct));
        var history = await db.RoleAssignments.TemporalAll().Where(a => a.Id == granted.Id).ToListAsync(Ct);
        Assert.Equal(dev.Id, Assert.Single(history).UserId);   // "who could do what at time T" survives the revocation
    }

    [Fact]
    public async Task The_application_login_can_run_the_platform_but_cannot_rewrite_the_audit_log()
    {
        // A login in the sentinel_app role only (deployment/sql/10-roles.sql), as production runs: every grant the
        // flows need must exist, and the audit table stays append-only for it.
        var appConnection = await AppLoginAsync(Host.ConnectionString);
        await using var host = new ApiHost(appConnection, Idp);
        var project = await Host.ProjectAsync("stock");
        var admin = new IdpUser("admin", "Admin");
        await Host.GrantAsync(await Host.UserAsync(admin), "platform-admin");
        var owner = new IdpUser("owner", "Owner");
        await Host.GrantAsync(await Host.UserAsync(owner), "project-owner", project);

        var adminClient = host.WithBearer(Idp.AccessToken(admin));
        var ownerClient = host.WithBearer(Idp.AccessToken(owner));
        Assert.Equal(HttpStatusCode.Created, (await adminClient.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest("t-app", "T", null), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ownerClient.PostAsJsonAsync("/api/v1/projects/stock/environments", new EnvironmentRequest("test", false), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ownerClient.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("srv", "Server"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ownerClient.PutAsJsonAsync("/api/v1/projects/stock/servers/srv/environments/test",
            new PutServerEnvironmentRequest(new JsonObject { ["transport"] = "streamable-http", ["url"] = "https://srv.test/mcp" }, "internal", null, null), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ownerClient.PutAsJsonAsync("/api/v1/projects/stock/secrets/TOKEN", new PutSecretRequest("v", null), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ownerClient.PostAsJsonAsync("/api/v1/projects/stock/servers/srv/environments/test/secret-bindings",
            new BindSecretRequest("TOKEN"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ownerClient.PostAsJsonAsync("/api/v1/me/tokens", new CreateTokenRequest("t", ["project.read"], 1), Ct)).StatusCode);
        var verification = await VerifyAsync(adminClient);
        Assert.True(verification.Valid, verification.Problem);
        Assert.True(verification.EventsChecked >= 6);

        Assert.Equal(229, await Infrastructure.Tests.Sql.ErrorOfAsync(appConnection, "UPDATE audit.AuditEvents SET ActorDisplay = N'x'", Ct));
        Assert.Equal(229, await Infrastructure.Tests.Sql.ErrorOfAsync(appConnection, "DELETE audit.AuditEvents", Ct));
    }

    private static async Task<ChainVerificationDto> VerifyAsync(HttpClient client)
    {
        var response = await client.PostAsync("/api/v1/audit-events/verify", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ChainVerificationDto>(Ct))!;
    }

    /// <summary>A login with the application role only, as production runs: what works as sysadmin may be denied to it.</summary>
    internal static async Task<string> AppLoginAsync(string sysadminConnection)
    {
        var login = "app_" + Guid.NewGuid().ToString("N")[..10];
        var password = "Aa1!" + Guid.NewGuid().ToString("N");
        await Infrastructure.Tests.Sql.RunScriptAsync(sysadminConnection, $"""
            CREATE LOGIN [{login}] WITH PASSWORD = N'{password}', CHECK_POLICY = OFF;
            CREATE USER [{login}] FOR LOGIN [{login}];
            ALTER ROLE sentinel_app ADD MEMBER [{login}];
            """, Ct);
        return new SqlConnectionStringBuilder(sysadminConnection) { UserID = login, Password = password }.ConnectionString;
    }
}
