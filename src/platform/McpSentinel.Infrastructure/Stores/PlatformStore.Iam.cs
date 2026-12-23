using McpSentinel.Application.Iam;
using McpSentinel.Domain.Iam;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : IIamStore, IProjectDirectory
{
    public Task<User?> FindUserAsync(string issuer, string subject, CancellationToken ct) =>
        db.Users.SingleOrDefaultAsync(u => u.Issuer == issuer && u.Subject == subject, ct);

    public Task<User?> GetUserAsync(Guid userId, CancellationToken ct) => db.Users.SingleOrDefaultAsync(u => u.Id == userId, ct);

    public async Task<IReadOnlyList<User>> SearchUsersAsync(string? search, int limit, CancellationToken ct)
    {
        var query = db.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            query = query.Where(u => u.DisplayName.Contains(s) || (u.Email != null && u.Email.Contains(s)));
        }

        return await query.OrderBy(u => u.DisplayName).ThenBy(u => u.Id).Take(limit).ToListAsync(ct);
    }

    public void AddUser(User user) => db.Users.Add(user);

    public Task<LocalCredential?> FindCredentialAsync(Guid userId, CancellationToken ct) => db.LocalCredentials.SingleOrDefaultAsync(c => c.UserId == userId, ct);

    public void AddCredential(LocalCredential credential) => db.LocalCredentials.Add(credential);

    public void AddToken(ApiToken token) => db.ApiTokens.Add(token);

    public Task<ApiToken?> FindTokenByPrefixAsync(string prefix, CancellationToken ct) =>
        db.ApiTokens.SingleOrDefaultAsync(t => t.TokenPrefix == prefix, ct);

    public Task<ApiToken?> GetTokenAsync(Guid tokenId, CancellationToken ct) => db.ApiTokens.SingleOrDefaultAsync(t => t.Id == tokenId, ct);

    public async Task<IReadOnlyList<ApiToken>> ListTokensAsync(TokenKind kind, Guid? ownerUserId, Guid? projectId, CancellationToken ct)
    {
        var query = db.ApiTokens.AsNoTracking().Where(t => t.Kind == kind);
        if (ownerUserId is { } owner) query = query.Where(t => t.OwnerUserId == owner);
        if (projectId is { } project) query = query.Where(t => t.ProjectId == project);
        return await query.OrderByDescending(t => t.CreatedUtc).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<PermissionGrant>> GrantsOfUserAsync(Guid userId, CancellationToken ct)
    {
        var teams = db.TeamMembers.Where(m => m.UserId == userId).Select(m => m.TeamId);
        var grants = await (
            from a in db.RoleAssignments
            where a.UserId == userId || (a.TeamId != null && teams.Contains(a.TeamId.Value))
            join rp in db.RolePermissions on a.RoleId equals rp.RoleId
            join p in db.Permissions on rp.PermissionId equals p.Id
            select new { p.Key, a.ProjectId }).Distinct().ToListAsync(ct);
        return [.. grants.Select(g => new PermissionGrant(g.Key, g.ProjectId))];
    }

    public async Task<IReadOnlyList<string>> PermissionsOfRoleAsync(string roleKey, CancellationToken ct) =>
        await (from r in db.Roles
               where r.Key == roleKey
               join rp in db.RolePermissions on r.Id equals rp.RoleId
               join p in db.Permissions on rp.PermissionId equals p.Id
               select p.Key).ToListAsync(ct);

    public async Task<IReadOnlyList<RoleView>> ListRolesAsync(CancellationToken ct)
    {
        var roles = await db.Roles.AsNoTracking().OrderBy(r => r.Key).ToListAsync(ct);
        var pairs = await (from rp in db.RolePermissions join p in db.Permissions on rp.PermissionId equals p.Id select new { rp.RoleId, p.Key }).ToListAsync(ct);
        return [.. roles.Select(r => new RoleView(r, [.. pairs.Where(x => x.RoleId == r.Id).Select(x => x.Key)]))];
    }

    public Task<Role?> FindRoleAsync(string roleKey, CancellationToken ct) => db.Roles.SingleOrDefaultAsync(r => r.Key == roleKey, ct);

    public async Task<IReadOnlyList<Team>> ListTeamsAsync(CancellationToken ct) => await db.Teams.AsNoTracking().OrderBy(t => t.Key).ToListAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, int>> TeamMemberCountsAsync(CancellationToken ct) =>
        await db.TeamMembers.GroupBy(m => m.TeamId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);

    public Task<Team?> FindTeamAsync(string teamKey, CancellationToken ct) => db.Teams.SingleOrDefaultAsync(t => t.Key == teamKey, ct);

    public Task<Team?> GetTeamAsync(Guid teamId, CancellationToken ct) => db.Teams.SingleOrDefaultAsync(t => t.Id == teamId, ct);

    public async Task<IReadOnlyList<Team>> MappedTeamsAsync(CancellationToken ct) =>
        await db.Teams.AsNoTracking().Where(t => t.ExternalGroupId != null).ToListAsync(ct);

    public void AddTeam(Team team) => db.Teams.Add(team);

    public async Task<IReadOnlyList<string>> ProjectKeysOfTeamAsync(Guid teamId, CancellationToken ct) =>
        await db.Projects.Where(p => p.TeamId == teamId).OrderBy(p => p.Key).Select(p => p.Key).ToListAsync(ct);

    public async Task RemoveTeamAsync(Team team, CancellationToken ct)
    {
        db.TeamMembers.RemoveRange(await db.TeamMembers.Where(m => m.TeamId == team.Id).ToListAsync(ct));
        db.RoleAssignments.RemoveRange(await db.RoleAssignments.Where(a => a.TeamId == team.Id).ToListAsync(ct));   // temporal: history kept
        db.Teams.Remove(team);
    }

    public async Task<IReadOnlyList<TeamMemberView>> TeamMembersAsync(Guid teamId, CancellationToken ct) =>
        await (from m in db.TeamMembers.AsNoTracking()
               where m.TeamId == teamId
               join u in db.Users.AsNoTracking() on m.UserId equals u.Id
               orderby u.DisplayName
               select new TeamMemberView(m, u)).ToListAsync(ct);

    public async Task<IReadOnlyList<TeamMember>> MembershipsOfAsync(Guid userId, CancellationToken ct) =>
        await db.TeamMembers.Where(m => m.UserId == userId).ToListAsync(ct);

    public Task<TeamMember?> FindMemberAsync(Guid teamId, Guid userId, CancellationToken ct) =>
        db.TeamMembers.SingleOrDefaultAsync(m => m.TeamId == teamId && m.UserId == userId, ct);

    public void AddMember(TeamMember member) => db.TeamMembers.Add(member);

    public void RemoveMember(TeamMember member) => db.TeamMembers.Remove(member);

    public async Task<IReadOnlyList<RoleAssignmentView>> ListAssignmentsAsync(Guid? projectId, CancellationToken ct) =>
        await (from a in db.RoleAssignments.AsNoTracking()
               where a.ProjectId == projectId
               join r in db.Roles on a.RoleId equals r.Id
               join u in db.Users on a.UserId equals (Guid?)u.Id into users
               from u in users.DefaultIfEmpty()
               join t in db.Teams on a.TeamId equals (Guid?)t.Id into teams
               from t in teams.DefaultIfEmpty()
               orderby r.Key, a.GrantedUtc
               select new RoleAssignmentView(a, r.Key, u == null ? null : u.DisplayName, t == null ? null : t.Key)).ToListAsync(ct);

    public async Task<IReadOnlyList<(RoleAssignment Assignment, string RoleKey, string? ProjectKey)>> AssignmentsOfTeamAsync(Guid teamId, CancellationToken ct)
    {
        var rows = await (from a in db.RoleAssignments.AsNoTracking()
                          where a.TeamId == teamId
                          join r in db.Roles on a.RoleId equals r.Id
                          join p in db.Projects on a.ProjectId equals (Guid?)p.Id into projects
                          from p in projects.DefaultIfEmpty()
                          orderby r.Key
                          select new { Assignment = a, RoleKey = r.Key, ProjectKey = p == null ? null : p.Key }).ToListAsync(ct);
        return [.. rows.Select(r => (r.Assignment, r.RoleKey, r.ProjectKey))];
    }

    public Task<RoleAssignment?> GetAssignmentAsync(Guid assignmentId, CancellationToken ct) =>
        db.RoleAssignments.SingleOrDefaultAsync(a => a.Id == assignmentId, ct);

    public Task<int> CountAssignmentsAsync(Guid roleId, Guid? projectId, CancellationToken ct) =>
        db.RoleAssignments.CountAsync(a => a.RoleId == roleId && a.ProjectId == projectId, ct);

    public void AddAssignment(RoleAssignment assignment) => db.RoleAssignments.Add(assignment);

    public void RemoveAssignment(RoleAssignment assignment) => db.RoleAssignments.Remove(assignment);

    public async Task<ProjectRef?> FindByKeyAsync(string projectKey, CancellationToken ct) =>
        await db.Projects.AsNoTracking().Where(p => p.Key == projectKey && p.DeletedUtc == null).Select(p => new ProjectRef(p.Id, p.Key)).SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, string>> KeysAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct, bool includeDeleted = true) =>
        projectIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Projects.AsNoTracking().Where(p => projectIds.Contains(p.Id) && (includeDeleted || p.DeletedUtc == null)).ToDictionaryAsync(p => p.Id, p => p.Key, ct);
}
