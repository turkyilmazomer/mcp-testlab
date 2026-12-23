using System.Net;
using System.Net.Http.Json;
using McpSentinel.Application.Iam;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Iam;
using McpSentinel.Contracts.Workers;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Iam;
using McpSentinel.Infrastructure.Tests;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Api.Tests;

/// <summary>
/// Built-in local accounts and worker keys (SECURITY §3.1, §3.2, decision D9): an installation can run without an
/// identity provider.
/// </summary>
public sealed class LocalAccountTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private const string BootstrapPassword = "Bootstrap-Secret-42";

    private static readonly Dictionary<string, string> Local = new()
    {
        ["Sentinel:Authentication:LocalAccounts:Enabled"] = "true",
        ["Sentinel:Bootstrap:LocalAdminUserName"] = "Admin",
        ["Sentinel:Bootstrap:LocalAdminPassword"] = BootstrapPassword,
        ["Sentinel:RateLimits:SignInPerMinute"] = "1000",
    };

    private async Task<ApiHost> HostAsync(IReadOnlyDictionary<string, string>? extra = null)
    {
        var settings = new Dictionary<string, string>(Local);
        foreach (var (k, v) in extra ?? new Dictionary<string, string>()) settings[k] = v;
        var host = new ApiHost(await Sql.CreateMigratedDatabaseAsync(Ct), Idp, settings);
        _hosts.Add(host);
        return host;
    }

    private readonly List<ApiHost> _hosts = [];

    private SqlServerFixture Sql { get; } = sql;

    public override async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts) await host.DisposeAsync();
        await base.DisposeAsync();
    }

    private static async Task<HttpResponseMessage> SignInAsync(HttpClient browser, string user, string password, string? newPassword = null)
    {
        await ApiHost.AddAntiforgeryAsync(browser);
        var response = await browser.PostAsJsonAsync("/bff/local-login", new LocalSignInRequest(user, password, newPassword), Ct);
        if (response.IsSuccessStatusCode) await ApiHost.AddAntiforgeryAsync(browser);   // a token is bound to the signed-in user
        return response;
    }

    private static async Task<HttpClient> AdminAsync(ApiHost host, string password = "Lighthouse-Keeper-2026!")
    {
        var browser = host.Browser();
        Assert.Equal(HttpStatusCode.Conflict, (await SignInAsync(browser, "admin", BootstrapPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SignInAsync(browser, "admin", BootstrapPassword, password)).StatusCode);
        return browser;
    }

    private static async Task<string> Problem(HttpResponseMessage response) => await response.Content.ReadAsStringAsync(Ct);

    [Theory]
    [InlineData("""{"spec":{"input":{"prompt":"How many AB-1234 are in Istanbul?"}}}""", "How many AB-1234 are in Istanbul?")]
    [InlineData("""{"spec":{"input":{"messages":[{"role":"system","content":"Be brief."},{"role":"user","content":"Hello."},{"role":"assistant","content":"Hi."},{"content":"Stock of AB-1234?"}]}}}""", "Hello.\nStock of AB-1234?")]
    [InlineData("""{"spec":{"steps":[{"id":"read","call":"get_stock"}]}}""", null)]
    [InlineData("""{"spec":{"input":{"prompt":"  "}}}""", null)]
    [InlineData("not json", null)]
    public void The_record_of_a_test_in_a_run_says_what_the_user_wrote(string content, string? expected) =>
        // The record showed what the model did, not what it had been asked.
        Assert.Equal(expected, Application.Executions.ExecutionService.UserInputOf(content));

    [Fact]
    public async Task An_installation_tells_signed_in_people_the_address_of_its_example_server_or_that_it_has_none()
    {
        // The one-machine package and the development stack come with an example MCP server; a company's installation
        // does not. The Getting-started page asks, instead of guessing from the name of a worker pool.
        var with = await HostAsync(new Dictionary<string, string> { ["Sentinel:Example:ServerUrl"] = "http://127.0.0.1:8444/mcp" });
        Assert.Equal(HttpStatusCode.Unauthorized, (await with.Browser().GetAsync("/bff/installation", Ct)).StatusCode);   // not for someone who is not signed in
        Assert.Equal(new InstallationInfo("http://127.0.0.1:8444/mcp", FourEyes: true), await (await AdminAsync(with)).GetFromJsonAsync<InstallationInfo>("/bff/installation", Ct));

        var without = await HostAsync();
        Assert.Equal(new InstallationInfo(null, FourEyes: true), await (await AdminAsync(without)).GetFromJsonAsync<InstallationInfo>("/bff/installation", Ct));   // two people unless the installation says otherwise

        // An installation one person uses (the one-machine package) switches the second person off, and says so.
        var nonsense = await HostAsync(new Dictionary<string, string> { ["Sentinel:Example:ServerUrl"] = "file:///etc/passwd", ["Sentinel:Scenarios:FourEyes"] = "false" });
        Assert.Equal(new InstallationInfo(null, FourEyes: false), await (await AdminAsync(nonsense)).GetFromJsonAsync<InstallationInfo>("/bff/installation", Ct));
    }

    [Fact]
    public async Task The_bootstrap_admin_chooses_a_password_at_first_sign_in_and_manages_local_accounts()
    {
        var host = await HostAsync();
        var options = await host.Browser().GetFromJsonAsync<SignInOptions>("/bff/sign-in-options", Ct);
        Assert.Equal(new SignInOptions(Oidc: true, LocalAccounts: true), options);

        var browser = host.Browser();
        var first = await SignInAsync(browser, "admin", BootstrapPassword);
        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        Assert.Contains("password-change-required", await Problem(first), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/me", Ct)).StatusCode);   // no session yet

        var weak = await SignInAsync(browser, "admin", BootstrapPassword, "short");
        Assert.Contains("weak-password", await Problem(weak), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, (await SignInAsync(browser, "ADMIN", BootstrapPassword, "Lighthouse-Keeper-2026!")).StatusCode);

        var me = await browser.GetFromJsonAsync<MeResponse>("/api/v1/me", Ct);
        Assert.True(me!.LocalAccount);
        Assert.Contains("users.manage", me.GlobalPermissions);
        // The bootstrap password does not work any more, and a second bootstrap is impossible once an admin exists.
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(host.Browser(), "admin", BootstrapPassword)).StatusCode);

        // The admin creates a person; the temporary password is shown once and must be changed.
        var created = await browser.PostAsJsonAsync("/api/v1/users/local", new CreateLocalUserRequest("ayse", "Ayşe Yılmaz", "ayse@example.com"), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var temporary = (await created.Content.ReadFromJsonAsync<TemporaryPassword>(Ct))!;
        Assert.Equal(20, temporary.Password.Length);
        var duplicate = await browser.PostAsJsonAsync("/api/v1/users/local", new CreateLocalUserRequest("Ayse", "Other", null), Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var users = await browser.GetFromJsonAsync<List<UserDto>>("/api/v1/users", Ct);
        Assert.Equal("ayse", users!.Single(u => u.Id == temporary.UserId).UserName);

        var ayse = host.Browser();
        Assert.Equal(HttpStatusCode.Conflict, (await SignInAsync(ayse, "ayse", temporary.Password)).StatusCode);
        Assert.Contains("password-unchanged", await Problem(await SignInAsync(ayse, "ayse", temporary.Password, temporary.Password)), StringComparison.Ordinal);
        Assert.Contains("weak-password", await Problem(await SignInAsync(ayse, "ayse", temporary.Password, "ayse-password-1")), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, (await SignInAsync(ayse, "ayse", temporary.Password, "Tulip-Garden-2026")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ayse.GetAsync("/api/v1/me", Ct)).StatusCode);

        // A reset ends her session, and only the new temporary password works.
        var reset = await browser.PostAsync($"/api/v1/users/{temporary.UserId}/password-reset", null, Ct);
        var again = (await reset.Content.ReadFromJsonAsync<TemporaryPassword>(Ct))!;
        Assert.Equal(HttpStatusCode.Unauthorized, (await ayse.GetAsync("/api/v1/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(host.Browser(), "ayse", "Tulip-Garden-2026")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SignInAsync(host.Browser(), "ayse", again.Password)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsync($"/api/v1/users/{me.UserId}/password-reset", null, Ct)).StatusCode);   // not oneself

        // Stored: a slow salted hash, never a password; the audit has the story without any password in it.
        await using var db = host.Db();
        var hashes = await db.LocalCredentials.Select(c => c.PasswordHash).ToListAsync(Ct);
        Assert.All(hashes, h => Assert.StartsWith($"pbkdf2-sha512${PasswordHashing.Iterations}$", h, StringComparison.Ordinal));
        var audit = await db.AuditEvents.OrderBy(e => e.ChainSequence).ToListAsync(Ct);
        foreach (var action in new[] { "user.created", "role.granted", "user.password-changed", "user.password-reset", "auth.sign-in" })
            Assert.Contains(audit, e => e.Action == action);
        var text = string.Join("\n", audit.Select(e => e.Changes));
        foreach (var secret in new[] { BootstrapPassword, "Lighthouse-Keeper-2026!", temporary.Password, "Tulip-Garden-2026", again.Password })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
            Assert.DoesNotContain(hashes, h => h.Contains(secret, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Wrong_names_and_passwords_look_alike_and_repeated_failures_lock_the_account()
    {
        var host = await HostAsync();
        var admin = await AdminAsync(host);
        var temporary = (await (await admin.PostAsJsonAsync("/api/v1/users/local", new CreateLocalUserRequest("deniz", "Deniz", null), Ct))
            .Content.ReadFromJsonAsync<TemporaryPassword>(Ct))!;
        Assert.Equal(HttpStatusCode.NoContent, (await SignInAsync(host.Browser(), "deniz", temporary.Password, "Harbour-Lights-77")).StatusCode);

        var unknown = await SignInAsync(host.Browser(), "nobody", "Harbour-Lights-77");
        var wrong = await SignInAsync(host.Browser(), "deniz", "wrong-password-1");
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        string Strip(string body) => System.Text.RegularExpressions.Regex.Replace(body, "\"traceId\":\"[^\"]*\"", "");
        Assert.Equal(Strip(await Problem(unknown)), Strip(await Problem(wrong)));   // nothing tells which one was wrong

        for (var i = 0; i < 4; i++) await SignInAsync(host.Browser(), "deniz", "wrong-password-1");   // 5 in a row: locked
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(host.Browser(), "deniz", "Harbour-Lights-77")).StatusCode);
        host.Clock.Offset = TimeSpan.FromMinutes(16);
        Assert.Equal(HttpStatusCode.NoContent, (await SignInAsync(host.Browser(), "deniz", "Harbour-Lights-77")).StatusCode);

        await using var db = host.Db();
        var reasons = (await db.AuditEvents.Where(e => e.Action == "auth.sign-in" && e.Outcome == Domain.Audit.AuditOutcome.Failed).ToListAsync(Ct))
            .Select(e => e.Changes!).ToList();
        foreach (var reason in new[] { "unknown-user", "\"wrong-password\"", "wrong-password-locked", "\"locked\"" })
            Assert.Contains(reasons, r => r.Contains(reason, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sign_in_needs_the_anti_forgery_token_and_is_rate_limited_per_address()
    {
        var host = await HostAsync(new Dictionary<string, string> { ["Sentinel:RateLimits:SignInPerMinute"] = "3" });
        var forged = await host.Browser().PostAsJsonAsync("/bff/local-login", new LocalSignInRequest("admin", BootstrapPassword), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Contains("antiforgery", await Problem(forged), StringComparison.Ordinal);

        var browser = host.Browser();
        await ApiHost.AddAntiforgeryAsync(browser);
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
            statuses.Add((await browser.PostAsJsonAsync("/bff/local-login", new LocalSignInRequest("nobody", "wrong-password-1"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
    }

    [Fact]
    public async Task Changing_the_password_ends_the_other_sessions_and_keeps_this_one()
    {
        var host = await HostAsync();
        var admin = await AdminAsync(host);
        var other = host.Browser();
        Assert.Equal(HttpStatusCode.NoContent, (await SignInAsync(other, "admin", "Lighthouse-Keeper-2026!")).StatusCode);

        var wrong = await admin.PostAsJsonAsync("/bff/password", new ChangePasswordRequest("not-the-password", "Northern-Star-Route-99"), Ct);
        Assert.Contains("wrong-current-password", await Problem(wrong), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PostAsJsonAsync("/bff/password", new ChangePasswordRequest("Lighthouse-Keeper-2026!", "Northern-Star-Route-99"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/v1/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("/api/v1/me", Ct)).StatusCode);

        // People from the identity provider change their password there.
        var idpUser = await host.SignedInBrowserAsync(new IdpUser("idp-sub", "From the IdP"));
        await ApiHost.AddAntiforgeryAsync(idpUser);
        var refused = await idpUser.PostAsJsonAsync("/bff/password", new ChangePasswordRequest("x", "Whatever-Password-1"), Ct);
        Assert.Contains("not-a-local-account", await Problem(refused), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_local_account_changes_its_own_name_and_an_identity_provider_account_does_not()
    {
        var host = await HostAsync();
        var admin = await AdminAsync(host);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/bff/profile", new ChangeProfileRequest("Deniz Yılmaz"), Ct)).StatusCode);
        Assert.Equal("Deniz Yılmaz", (await admin.GetFromJsonAsync<MeResponse>("/api/v1/me", Ct))!.DisplayName);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/bff/profile", new ChangeProfileRequest("  "), Ct)).StatusCode);

        // It stays after signing in again, with the same user name and password.
        var again = host.Browser();
        Assert.Equal(HttpStatusCode.NoContent, (await SignInAsync(again, "admin", "Lighthouse-Keeper-2026!")).StatusCode);
        Assert.Equal("Deniz Yılmaz", (await again.GetFromJsonAsync<MeResponse>("/api/v1/me", Ct))!.DisplayName);
        await using (var db = host.Db())
        {
            var changes = System.Text.Json.Nodes.JsonNode.Parse((await db.AuditEvents.SingleAsync(e => e.Action == "user.renamed", Ct)).Changes!)!;
            Assert.Equal("Deniz Yılmaz", (string?)changes["to"]);
        }

        var idpUser = await host.SignedInBrowserAsync(new IdpUser("idp-sub", "From the IdP"));
        await ApiHost.AddAntiforgeryAsync(idpUser);
        Assert.Contains("not-a-local-account", await Problem(await idpUser.PostAsJsonAsync("/bff/profile", new ChangeProfileRequest("Someone Else"), Ct)), StringComparison.Ordinal);
        Assert.Equal("From the IdP", (await idpUser.GetFromJsonAsync<MeResponse>("/api/v1/me", Ct))!.DisplayName);
    }

    [Fact]
    public async Task A_disabled_local_user_cannot_sign_in_and_nobody_resets_a_password_beyond_their_own_rights()
    {
        var host = await HostAsync();
        var admin = await AdminAsync(host);
        var created = (await (await admin.PostAsJsonAsync("/api/v1/users/local", new CreateLocalUserRequest("ece", "Ece", null), Ct))
            .Content.ReadFromJsonAsync<TemporaryPassword>(Ct))!;
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/v1/users/{created.UserId}/disable", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(host.Browser(), "ece", created.Password, "Quiet-River-2026")).StatusCode);

        // A user administrator who is not a Platform Admin cannot take over the admin's account by a reset.
        await using (var db = host.Db())
        {
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO iam.Roles (Id, [Key], Name, Scope, IsSystem) SELECT NEWID(), 'user-admin', 'User admin', Scope, 0 FROM iam.Roles WHERE [Key] = 'auditor';
                INSERT INTO iam.RolePermissions (RoleId, PermissionId)
                    SELECT r.Id, p.Id FROM iam.Roles r CROSS JOIN iam.Permissions p WHERE r.[Key] = 'user-admin' AND p.[Key] = 'users.manage';
                """, Ct);
        }

        var (userAdmin, _) = await host.CallerWithRoleAsync("user-admin-sub", "user-admin");
        var adminId = (await admin.GetFromJsonAsync<MeResponse>("/api/v1/me", Ct))!.UserId;
        var takeover = await userAdmin.PostAsync($"/api/v1/users/{adminId}/password-reset", null, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, takeover.StatusCode);
        Assert.Contains("reset-exceeds-own-rights", await Problem(takeover), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_bootstrap_password_does_nothing_once_a_platform_admin_exists()
    {
        var host = await HostAsync();
        await host.CallerWithRoleAsync("existing-admin", "platform-admin");
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(host.Browser(), "admin", BootstrapPassword)).StatusCode);
        await using var db = host.Db();
        Assert.False(await db.Users.AnyAsync(u => u.Issuer == User.LocalIssuer, Ct));
    }

    [Fact]
    public async Task Without_local_accounts_their_endpoints_are_off()
    {
        Assert.Equal(new SignInOptions(true, false), await Host.Browser().GetFromJsonAsync<SignInOptions>("/bff/sign-in-options", Ct));
        var browser = Host.Browser();
        await ApiHost.AddAntiforgeryAsync(browser);
        var response = await browser.PostAsJsonAsync("/bff/local-login", new LocalSignInRequest("admin", "whatever-password"), Ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("local-accounts-disabled", await Problem(response), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_installation_without_an_identity_provider_runs_on_local_accounts_and_worker_keys()
    {
        var noIdp = new Dictionary<string, string> { ["Sentinel:Authentication:Authority"] = "" };
        var host = await HostAsync(noIdp);
        Assert.Equal(new SignInOptions(false, true), await host.Browser().GetFromJsonAsync<SignInOptions>("/bff/sign-in-options", Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await host.Browser().GetAsync("/bff/login", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.WithBearer(Idp.AccessToken(new IdpUser("x", "x"))).GetAsync("/api/v1/me", Ct)).StatusCode);

        var admin = await AdminAsync(host);
        // A personal token for the CLI works without an identity provider.
        var token = await (await admin.PostAsJsonAsync("/api/v1/me/tokens", new CreateTokenRequest("cli", ["workers.manage"], 7), Ct)).Content.ReadFromJsonAsync<CreatedToken>(Ct);
        Assert.Equal(HttpStatusCode.OK, (await host.WithBearer(token!.Token).GetAsync("/api/v1/worker-pools", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/worker-pools", new CreateWorkerPoolRequest("edge", "Edge", "dmz"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/worker-pools", new CreateWorkerPoolRequest("core", "Core", "core"), Ct)).StatusCode);
        var created = await admin.PostAsJsonAsync("/api/v1/worker-keys", new CreateWorkerKeyRequest("edge-workers", ["edge"]), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var key = (await created.Content.ReadFromJsonAsync<CreatedWorkerKey>(Ct))!;
        Assert.StartsWith("sntw_", key.Secret, StringComparison.Ordinal);
        var listed = Assert.Single((await admin.GetFromJsonAsync<List<WorkerKeyDto>>("/api/v1/worker-keys", Ct))!);
        Assert.Equal(["edge"], listed.Pools);

        var worker = host.WithBearer(key.Secret);
        var registered = await worker.PostAsJsonAsync("/internal/v1/workers/register", new RegisterWorkerRequest("edge", "edge-1", "1.0", null), Ct);
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var workerId = (await registered.Content.ReadFromJsonAsync<RegisteredWorker>(Ct))!.WorkerId;
        var otherPool = await worker.PostAsJsonAsync("/internal/v1/workers/register", new RegisterWorkerRequest("core", "edge-2", "1.0", null), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, otherPool.StatusCode);
        Assert.Contains("pool-not-allowed", await Problem(otherPool), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await worker.GetAsync("/api/v1/me", Ct)).StatusCode);   // a worker key is no person
        var forged = key.Secret[..^4] + "AAAA";
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await host.WithBearer(forged).PostAsJsonAsync("/internal/v1/workers/register", new RegisterWorkerRequest("edge", "x", "1.0", null), Ct)).StatusCode);
        var workers = await admin.GetFromJsonAsync<List<WorkerDto>>("/api/v1/workers", Ct);
        Assert.Equal("key:edge-workers", workers!.Single(w => w.Id == workerId).ClientId);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/worker-keys/{key.Key.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await worker.PostAsJsonAsync($"/internal/v1/workers/{workerId}/heartbeat", new WorkerHeartbeatRequest(0), Ct)).StatusCode);

        await using var db = host.Db();
        var stored = await db.WorkerKeys.SingleAsync(Ct);
        Assert.Equal(32, stored.KeyHash.Length);
        Assert.DoesNotContain(await db.AuditEvents.Select(e => e.Changes).ToListAsync(Ct), c => c != null && c.Contains(key.Secret[18..], StringComparison.Ordinal));
        Assert.Contains(await db.AuditEvents.Select(e => e.Action).ToListAsync(Ct), a => a == "worker-key.revoked");
    }

    [Fact]
    public async Task Without_an_identity_provider_local_accounts_are_required()
    {
        var settings = new Dictionary<string, string> { ["Sentinel:Authentication:Authority"] = "" };
        await using var host = new ApiHost(await Sql.CreateMigratedDatabaseAsync(Ct), Idp, settings);
        var error = Assert.Throws<InvalidOperationException>(() => host.CreateClient());
        Assert.Contains("enable local accounts", error.Message, StringComparison.Ordinal);
    }
}
