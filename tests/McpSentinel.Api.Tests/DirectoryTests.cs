using System.Net;
using System.Net.Http.Json;
using McpSentinel.Contracts.Iam;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Iam;
using McpSentinel.Infrastructure.Tests;
using Microsoft.EntityFrameworkCore;
using static McpSentinel.Api.Tests.ApiTokenTests;

namespace McpSentinel.Api.Tests;

/// <summary>Teams, IdP group mapping, role assignments and separation of duties (SECURITY §3–4).</summary>
public sealed class DirectoryTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private SqlServerFixture Sql { get; } = sql;

    [Fact]
    public async Task Nobody_puts_themself_into_a_team_whose_roles_they_do_not_hold_and_a_team_that_is_a_projects_only_owner_stays()
    {
        var project = await Host.ProjectAsync("stock");
        var (admin, adminUser) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        var (owner, ownerUser) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        var colleague = await Host.UserAsync(new IdpUser("c1", "Cem"));
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest("owners", "Owners", null), Ct)).StatusCode);
        var granted = await owner.PostAsJsonAsync("/api/v1/projects/stock/members", new GrantRoleRequest("project-owner", null, "owners"), Ct);
        Assert.True(granted.IsSuccessStatusCode, await granted.Content.ReadAsStringAsync(Ct));

        // A Platform Admin has no project access (SECURITY §4.2). Joining the team would give the admin Project Owner in "stock".
        await AssertProblemAsync(admin.PutAsJsonAsync($"/api/v1/teams/owners/members/{adminUser.Id}", new SetTeamMemberRequest("member"), Ct), 403, "role-exceeds-own");
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/v1/projects/stock/servers", Ct)).StatusCode);
        // Staffing the team with someone else stays possible, and the audit says which roles came with the membership.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/v1/teams/owners/members/{colleague.Id}", new SetTeamMemberRequest("member"), Ct)).StatusCode);
        await using (var db = Host.Db())
            Assert.Contains("project-owner@stock", (await db.AuditEvents.SingleAsync(e => e.Action == "team.member-set", Ct)).Changes, StringComparison.Ordinal);

        // The team becomes the project's only owner: deleting it would leave the project without one.
        var assignments = await owner.GetFromJsonAsync<List<RoleAssignmentDto>>("/api/v1/projects/stock/members", Ct);
        var own = assignments!.Single(a => a.UserId == ownerUser.Id && a.Role == "project-owner");
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/projects/stock/members/{own.Id}", Ct)).StatusCode);
        var refused = await admin.DeleteAsync("/api/v1/teams/owners", Ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var problem = await refused.Content.ReadAsStringAsync(Ct);
        Assert.Contains("last-owner", problem, StringComparison.Ordinal);
        Assert.Contains("(stock)", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_team_without_projects_is_deleted_and_one_with_projects_says_which()
    {
        var project = await Host.ProjectAsync("stock");   // owned by team-stock
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        var (owner, _) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        var member = await Host.UserAsync(new IdpUser("m1", "Mert"));
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest("spare", "Spare", null), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/v1/teams/spare/members/{member.Id}", new SetTeamMemberRequest("member"), Ct)).StatusCode);

        // A team that owns a project: the answer names the project and how to free the team.
        var refused = await admin.DeleteAsync("/api/v1/teams/team-stock", Ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var problem = await refused.Content.ReadAsStringAsync(Ct);
        Assert.Contains("team-has-projects", problem, StringComparison.Ordinal);
        Assert.Contains("(stock)", problem, StringComparison.Ordinal);

        // The project owner hands the project to another team; then the old team can go.
        var etag = (await owner.GetAsync("/api/v1/projects/stock", Ct)).Headers.ETag!.Tag;
        var move = new HttpRequestMessage(HttpMethod.Put, "/api/v1/projects/stock") { Content = JsonContent.Create(new UpdateProjectRequest("Project stock", "internal", "spare")) };
        move.Headers.IfMatch.ParseAdd(etag);
        var moved = await owner.SendAsync(move, Ct);
        Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync(Ct));
        Assert.Equal("spare", (await moved.Content.ReadFromJsonAsync<ProjectDto>(Ct))!.TeamKey);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/v1/teams/team-stock", Ct)).StatusCode);
        Assert.DoesNotContain((await admin.GetFromJsonAsync<List<TeamDto>>("/api/v1/teams", Ct))!, t => t.Key == "team-stock");
        await AssertProblemAsync(admin.DeleteAsync("/api/v1/teams/team-stock", Ct), 404, "team-not-found");

        // A team with members and no projects: members go with it, the deletion is audited.
        await AssertProblemAsync(admin.DeleteAsync("/api/v1/teams/spare", Ct), 409, "team-has-projects");
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest("empty", "Empty", null), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/v1/teams/empty/members/{member.Id}", new SetTeamMemberRequest("member"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/v1/teams/empty", Ct)).StatusCode);
        await using var db = Host.Db();
        Assert.Equal(1, await db.TeamMembers.CountAsync(Ct));   // only the spare team's member is left
        Assert.Equal(2, await db.AuditEvents.CountAsync(e => e.Action == "team.deleted", Ct));
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.DeleteAsync("/api/v1/teams/spare", Ct)).StatusCode);   // teams.manage only
    }

    [Fact]
    public async Task Admins_manage_teams_and_members()
    {
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        var member = await Host.UserAsync(new IdpUser("m1", "Mert"));

        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest("inventory-team", "Inventory", null), Ct)).StatusCode);
        await AssertProblemAsync(admin.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest("inventory-team", "Again", null), Ct), 409, "team-exists");
        await AssertProblemAsync(admin.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest("Bad Key", "x", null), Ct), 400, "invalid-key");

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsJsonAsync($"/api/v1/teams/inventory-team/members/{member.Id}", new SetTeamMemberRequest("maintainer"), Ct)).StatusCode);
        var members = await admin.GetFromJsonAsync<List<TeamMemberDto>>("/api/v1/teams/inventory-team/members", Ct);
        Assert.Equal(("Mert", "maintainer"), (Assert.Single(members!).DisplayName, members![0].Role));
        await AssertProblemAsync(admin.PutAsJsonAsync($"/api/v1/teams/inventory-team/members/{member.Id}", new SetTeamMemberRequest("boss"), Ct), 400, "invalid-role");

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/teams/inventory-team/members/{member.Id}", Ct)).StatusCode);
        Assert.Empty((await admin.GetFromJsonAsync<List<TeamMemberDto>>("/api/v1/teams/inventory-team/members", Ct))!);

        // Mapped teams follow the IdP; manual membership changes are refused.
        await admin.PutAsJsonAsync("/api/v1/teams/inventory-team", new UpdateTeamRequest("Inventory", "grp-inventory"), Ct);
        await AssertProblemAsync(admin.PutAsJsonAsync($"/api/v1/teams/inventory-team/members/{member.Id}", new SetTeamMemberRequest("member"), Ct), 409, "team-is-mapped");
    }

    [Fact]
    public async Task Team_membership_follows_the_idp_group_claim_when_configured()
    {
        await using var host = new ApiHost(await Sql.CreateMigratedDatabaseAsync(Ct), Idp,
            new Dictionary<string, string> { ["Sentinel:Authentication:GroupsClaim"] = "groups" });
        var project = await host.ProjectAsync("inventory");
        var granter = await host.UserAsync(new IdpUser("granter", "Granter"));
        await using (var db = host.Db())
        {
            var team = Team.Create("stock-testers", "Stock testers", "grp-stock");
            db.Teams.Add(team);
            await db.SaveChangesAsync(Ct);
            db.RoleAssignments.Add(RoleAssignment.Grant(await db.Roles.SingleAsync(r => r.Key == "tester", Ct), null, team.Id, project.Id, granter.Id, DateTime.UtcNow));
            await db.SaveChangesAsync(Ct);
        }

        // In the group: the team's project role applies.
        var browser = await host.SignedInBrowserAsync(new IdpUser("gizem", "Gizem", Groups: ["grp-stock", "grp-other"]));
        var me = await browser.GetFromJsonAsync<MeResponse>("/api/v1/me", Ct);
        Assert.Contains("scenarios.approve", Assert.Single(me!.Projects).Permissions);

        // Removed from the group at the IdP: the next sign-in removes the membership.
        var again = await host.SignedInBrowserAsync(new IdpUser("gizem", "Gizem", Groups: ["grp-other"]));
        Assert.Empty((await again.GetFromJsonAsync<MeResponse>("/api/v1/me", Ct))!.Projects);
    }

    [Fact]
    public async Task Without_a_groups_claim_setting_memberships_are_left_alone()
    {
        var project = await Host.ProjectAsync("inventory");
        var user = await Host.UserAsync(new IdpUser("hakan", "Hakan"));
        await using (var db = Host.Db())
        {
            var team = Team.Create("mapped", "Mapped", "grp-x");
            db.Teams.Add(team);
            await db.SaveChangesAsync(Ct);
            db.TeamMembers.Add(TeamMember.Create(team.Id, user.Id));
            db.RoleAssignments.Add(RoleAssignment.Grant(await db.Roles.SingleAsync(r => r.Key == "viewer", Ct), null, team.Id, project.Id, user.Id, DateTime.UtcNow));
            await db.SaveChangesAsync(Ct);
        }

        var browser = await Host.SignedInBrowserAsync(new IdpUser("hakan", "Hakan", Groups: []));
        Assert.Single((await browser.GetFromJsonAsync<MeResponse>("/api/v1/me", Ct))!.Projects);
    }

    [Fact]
    public async Task Project_owners_grant_project_roles_and_keep_at_least_one_owner()
    {
        var project = await Host.ProjectAsync("inventory");
        var (owner, ownerUser) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        var dev = await Host.UserAsync(new IdpUser("dev", "Deniz"));

        var created = await owner.PostAsJsonAsync("/api/v1/projects/inventory/members", new GrantRoleRequest("developer", dev.Id, null), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        await AssertProblemAsync(owner.PostAsJsonAsync("/api/v1/projects/inventory/members", new GrantRoleRequest("developer", dev.Id, null), Ct), 409, "already-assigned");
        await AssertProblemAsync(owner.PostAsJsonAsync("/api/v1/projects/inventory/members", new GrantRoleRequest("platform-admin", dev.Id, null), Ct), 400, "role-scope");
        await AssertProblemAsync(owner.PostAsJsonAsync("/api/v1/projects/inventory/members", new GrantRoleRequest("developer", dev.Id, "team-inventory"), Ct), 400, "one-principal");

        var members = await owner.GetFromJsonAsync<List<RoleAssignmentDto>>("/api/v1/projects/inventory/members", Ct);
        Assert.Equal(["developer", "project-owner"], members!.Select(m => m.Role).Order(StringComparer.Ordinal));

        var ownerAssignment = members!.Single(m => m.Role == "project-owner");
        await AssertProblemAsync(owner.DeleteAsync($"/api/v1/projects/inventory/members/{ownerAssignment.Id}", Ct), 409, "last-owner");

        await owner.PostAsJsonAsync("/api/v1/projects/inventory/members", new GrantRoleRequest("project-owner", dev.Id, null), Ct);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/projects/inventory/members/{ownerAssignment.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/projects/inventory/members", Ct)).StatusCode);   // lost own access at once
        Assert.Equal(ownerUser.Id, ownerAssignment.UserId);
    }

    [Fact]
    public async Task Nobody_grants_or_revokes_a_role_stronger_than_their_own()
    {
        // A custom project role with only members.manage (+ read): it may grant viewer, not developer.
        var project = await Host.ProjectAsync("inventory");
        await using (var db = Host.Db())
        {
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO iam.Roles (Id, [Key], Name, Scope, IsSystem) VALUES ('5e5e5e5e-0000-4000-8000-000000000001', 'membership-admin', 'Membership admin', 'Project', 0);
                INSERT INTO iam.RolePermissions (RoleId, PermissionId)
                  SELECT '5e5e5e5e-0000-4000-8000-000000000001', Id FROM iam.Permissions WHERE [Key] IN ('members.manage','project.read','servers.read','scenarios.read','results.read');
                """, Ct);
        }

        var (admin, _) = await Host.CallerWithRoleAsync("membership-admin-user", "membership-admin", project);
        var target = await Host.UserAsync(new IdpUser("target", "Target"));

        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/projects/inventory/members", new GrantRoleRequest("viewer", target.Id, null), Ct)).StatusCode);
        await AssertProblemAsync(admin.PostAsJsonAsync("/api/v1/projects/inventory/members", new GrantRoleRequest("developer", target.Id, null), Ct), 403, "role-exceeds-own");

        // Nor revoke one: an owner's assignment stays.
        var (_, ownerUser) = await Host.CallerWithRoleAsync("owner2", "project-owner", project);
        var ownerAssignment = (await admin.GetFromJsonAsync<List<RoleAssignmentDto>>("/api/v1/projects/inventory/members", Ct))!.Single(m => m.UserId == ownerUser.Id);
        await AssertProblemAsync(admin.DeleteAsync($"/api/v1/projects/inventory/members/{ownerAssignment.Id}", Ct), 403, "role-exceeds-own");
    }

    [Fact]
    public async Task A_project_owner_finds_active_people_and_teams_to_add_without_user_administration()
    {
        var project = await Host.ProjectAsync("inventory");
        var (owner, _) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        var (viewer, _) = await Host.CallerWithRoleAsync("viewer", "viewer", project);
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        var ayse = await Host.UserAsync(new IdpUser("ayse", "Ayşe Yılmaz"));
        var ahmet = await Host.UserAsync(new IdpUser("ahmet", "Ahmet Kaya"));
        await admin.PostAsync($"/api/v1/users/{ahmet.Id}/disable", null, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/users?search=A", Ct)).StatusCode);   // no user administration
        var candidates = await owner.GetFromJsonAsync<MemberCandidatesDto>("/api/v1/projects/inventory/member-candidates?search=y", Ct);   // Ayşe Yılmaz; Ahmet Kaya is disabled
        Assert.Equal([ayse.Id], candidates!.Users.Select(u => u.Id));   // the disabled one is not offered
        Assert.Contains("team-inventory", candidates.Teams);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/v1/projects/inventory/member-candidates?search=A", Ct)).StatusCode);
    }

    [Fact]
    public async Task Global_roles_are_granted_globally_and_admins_can_disable_users()
    {
        var (admin, adminUser) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        var person = new IdpUser("ayse", "Ayşe");
        var ayse = await Host.UserAsync(person);

        var grant = await admin.PostAsJsonAsync("/api/v1/role-assignments", new GrantRoleRequest("auditor", ayse.Id, null), Ct);
        Assert.Equal(HttpStatusCode.Created, grant.StatusCode);
        await AssertProblemAsync(admin.PostAsJsonAsync("/api/v1/role-assignments", new GrantRoleRequest("viewer", ayse.Id, null), Ct), 400, "role-scope");
        var me = await Host.WithBearer(Idp.AccessToken(person)).GetFromJsonAsync<MeResponse>("/api/v1/me", Ct);
        Assert.Equal(["audit.read"], me!.GlobalPermissions);

        var found = await admin.GetFromJsonAsync<List<UserDto>>("/api/v1/users?search=Ay", Ct);
        Assert.Equal(ayse.Id, Assert.Single(found!).Id);

        Assert.Equal("disabled", (await (await admin.PostAsync($"/api/v1/users/{ayse.Id}/disable", null, Ct)).Content.ReadFromJsonAsync<UserDto>(Ct))!.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Host.WithBearer(Idp.AccessToken(person)).GetAsync("/api/v1/me", Ct)).StatusCode);
        await admin.PostAsync($"/api/v1/users/{ayse.Id}/enable", null, Ct);
        Assert.Equal(HttpStatusCode.OK, (await Host.WithBearer(Idp.AccessToken(person)).GetAsync("/api/v1/me", Ct)).StatusCode);

        await AssertProblemAsync(admin.PostAsync($"/api/v1/users/{adminUser.Id}/disable", null, Ct), 409, "cannot-disable-self");

        var roles = await admin.GetFromJsonAsync<List<RoleDto>>("/api/v1/roles", Ct);
        Assert.Equal(PermissionCatalog.Roles.Keys.Order(StringComparer.Ordinal), roles!.Select(r => r.Key).Order(StringComparer.Ordinal));
    }
}

/// <summary>The first Platform Admin of a new installation (no break-glass account).</summary>
public sealed class BootstrapTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private SqlServerFixture Sql { get; } = sql;

    [Fact]
    public async Task The_configured_subject_becomes_platform_admin_only_while_none_exists()
    {
        await using var host = new ApiHost(await Sql.CreateMigratedDatabaseAsync(Ct), Idp,
            new Dictionary<string, string> { ["Sentinel:Bootstrap:PlatformAdminSubject"] = "first-admin" });

        var other = await host.WithBearer(Idp.AccessToken(new IdpUser("someone", "Someone"))).GetFromJsonAsync<MeResponse>("/api/v1/me", Ct);
        Assert.Empty(other!.GlobalPermissions);

        var admin = await host.WithBearer(Idp.AccessToken(new IdpUser("first-admin", "First"))).GetFromJsonAsync<MeResponse>("/api/v1/me", Ct);
        Assert.Contains("platform.admin", admin!.GlobalPermissions);

        await using (var db = host.Db())
        {
            var role = await db.Roles.SingleAsync(r => r.Key == "platform-admin", Ct);
            Assert.Equal(1, await db.RoleAssignments.CountAsync(a => a.RoleId == role.Id, Ct));
            var granted = await db.AuditEvents.SingleAsync(e => e.Action == "role.granted", Ct);
            Assert.Equal(("bootstrap", Domain.Audit.ActorType.System), (granted.ActorId, granted.ActorType));
        }

        // Once an admin exists, the setting grants nothing more (also not after the first admin loses the role).
        await using (var db = host.Db())
        {
            db.RoleAssignments.RemoveRange(db.RoleAssignments);
            var role = await db.Roles.SingleAsync(r => r.Key == "platform-admin", Ct);
            var someone = await db.Users.SingleAsync(u => u.Subject == "someone", Ct);
            db.RoleAssignments.Add(RoleAssignment.Grant(role, someone.Id, null, null, someone.Id, DateTime.UtcNow));
            await db.SaveChangesAsync(Ct);
        }

        // A dashboard sign-in always runs the bootstrap check (a bearer call within the hour would skip the profile refresh).
        var browser = await host.SignedInBrowserAsync(new IdpUser("first-admin", "First"));
        Assert.Empty((await browser.GetFromJsonAsync<MeResponse>("/api/v1/me", Ct))!.GlobalPermissions);
    }
}
