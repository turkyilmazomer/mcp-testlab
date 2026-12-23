using McpSentinel.Application.Common;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Iam;

namespace McpSentinel.Application.Iam;

/// <summary>Teams, users and role assignments. The Api has already checked the endpoint's permission.</summary>
public sealed class DirectoryService(IIamStore store, IUnitOfWork unitOfWork, AccessEvaluator access, TimeProvider clock, Audit.AuditLog audit)
{
    public const string ProjectOwnerRole = "project-owner";

    public async Task<IReadOnlyList<TeamDto>> ListTeamsAsync(CancellationToken ct)
    {
        var counts = await store.TeamMemberCountsAsync(ct);
        return [.. (await store.ListTeamsAsync(ct)).Select(t => new TeamDto(t.Key, t.Name, t.ExternalGroupId, counts.GetValueOrDefault(t.Id)))];
    }

    public async Task<TeamDto> CreateTeamAsync(CreateTeamRequest request, CancellationToken ct)
    {
        var team = Team.Create(request.Key, request.Name, request.ExternalGroupId);
        store.AddTeam(team);
        await audit.RecordAsync("team.created", "team", team.Key, null, new { team.Name, team.ExternalGroupId }, ct: ct);
        await SaveUniqueAsync("team-exists", $"Team '{request.Key}' already exists.", ct);
        return new TeamDto(team.Key, team.Name, team.ExternalGroupId, 0);
    }

    public async Task<TeamDto> UpdateTeamAsync(string teamKey, UpdateTeamRequest request, CancellationToken ct)
    {
        var team = await RequireTeamAsync(teamKey, ct);
        team.Update(request.Name, request.ExternalGroupId);
        await audit.RecordAsync("team.updated", "team", team.Key, null, new { team.Name, team.ExternalGroupId }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return new TeamDto(team.Key, team.Name, team.ExternalGroupId, (await store.TeamMembersAsync(team.Id, ct)).Count);
    }

    /// <summary>
    /// Deletes a team that owns no project, with its memberships and role assignments (the role history stays in the
    /// temporal table and the audit). A team with projects answers 409 team-has-projects naming them: delete them or give them to another team first.
    /// </summary>
    public async Task DeleteTeamAsync(string teamKey, CancellationToken ct)
    {
        var team = await RequireTeamAsync(teamKey, ct);
        var projects = await store.ProjectKeysOfTeamAsync(team.Id, ct);
        if (projects.Count > 0)
            throw new ConflictException("team-has-projects",
                $"Team '{team.Key}' owns {projects.Count} project(s) ({string.Join(", ", projects.Take(10))}): delete them or give them to another team first (project → Settings).");
        // Its role assignments go with it: a project it does not own may have this team as its only Project Owner.
        foreach (var held in await store.AssignmentsOfTeamAsync(team.Id, ct))
            if (held.RoleKey == ProjectOwnerRole && held.Assignment.ProjectId is { } projectId && await store.CountAssignmentsAsync(held.Assignment.RoleId, projectId, ct) <= 1)
                throw new ConflictException("last-owner",
                    $"Team '{team.Key}' is the only Project Owner of a project ({held.ProjectKey}): make someone else an owner there first. A project keeps at least one Project Owner.");
        var members = (await store.TeamMembersAsync(team.Id, ct)).Count;
        await store.RemoveTeamAsync(team, ct);
        await audit.RecordAsync("team.deleted", "team", team.Key, null, new { team.Name, members }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<TeamMemberDto>> ListTeamMembersAsync(string teamKey, CancellationToken ct)
    {
        var team = await RequireTeamAsync(teamKey, ct);
        return [.. (await store.TeamMembersAsync(team.Id, ct)).Select(m =>
            new TeamMemberDto(m.User.Id, m.User.DisplayName, m.User.Email, ApiEnum.Format(m.Member.MembershipRole)))];
    }

    /// <summary>
    /// A member of a team has every role the team holds, in every project. So putting oneself into a team is granting
    /// oneself those roles: it needs the same as a grant — holding every permission of each role in its scope (SECURITY
    /// §4.2: a Platform Admin gets project access only through an explicit assignment by someone who has it). Adding
    /// another person stays possible with teams.manage (otherwise nobody could staff a team that works in projects the
    /// administrators are rightly not part of); the audit event names the roles the membership conveys.
    /// </summary>
    public async Task SetTeamMemberAsync(Caller caller, string teamKey, Guid userId, SetTeamMemberRequest request, CancellationToken ct)
    {
        var team = await RequireTeamAsync(teamKey, ct);
        RequireUnmapped(team);
        var role = ApiEnum.Parse<TeamMembershipRole>(request.Role, "Role");
        _ = await store.GetUserAsync(userId, ct) ?? throw new NotFoundException("user-not-found", "No such user.");
        var member = await store.FindMemberAsync(team.Id, userId, ct);
        var conveyed = await store.AssignmentsOfTeamAsync(team.Id, ct);
        if (member is null && userId == caller.UserId)
            foreach (var held in conveyed)
                await RequireHoldsRoleAsync(caller, held.RoleKey, held.Assignment.ProjectId, ct);
        if (member is null) store.AddMember(TeamMember.Create(team.Id, userId, role));
        else member.ChangeRole(role);
        await audit.RecordAsync("team.member-set", "team", team.Key, null,
            new { userId, role = request.Role, rolesConveyed = conveyed.Select(c => c.ProjectKey is null ? c.RoleKey : $"{c.RoleKey}@{c.ProjectKey}").Order(StringComparer.Ordinal) }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    public async Task RemoveTeamMemberAsync(string teamKey, Guid userId, CancellationToken ct)
    {
        var team = await RequireTeamAsync(teamKey, ct);
        RequireUnmapped(team);
        var member = await store.FindMemberAsync(team.Id, userId, ct) ?? throw new NotFoundException("member-not-found", "The user is not a member of this team.");
        store.RemoveMember(member);
        await audit.RecordAsync("team.member-removed", "team", team.Key, null, new { userId }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>
    /// For a project's member management (members.manage): active people matching <paramref name="search"/> — name and
    /// e-mail only, at most 20 — and the team keys. Deliberately less than the user administration's search.
    /// </summary>
    public async Task<MemberCandidatesDto> MemberCandidatesAsync(string? search, CancellationToken ct) =>
        new([.. (await store.SearchUsersAsync(search, 20, ct)).Where(u => u.Status == UserStatus.Active).Select(u => new MemberCandidate(u.Id, u.DisplayName, u.Email))],
            [.. (await store.ListTeamsAsync(ct)).Select(t => t.Key).Order(StringComparer.Ordinal)]);

    public async Task<IReadOnlyList<UserDto>> SearchUsersAsync(string? search, int? limit, CancellationToken ct) =>
        [.. (await store.SearchUsersAsync(search, Math.Clamp(limit ?? 50, 1, 200), ct)).Select(ToDto)];

    /// <summary>Disabling takes effect on the user's next request (sessions, IdP tokens and API tokens).</summary>
    public async Task<UserDto> SetUserEnabledAsync(Caller caller, Guid userId, bool enabled, CancellationToken ct)
    {
        if (!enabled && userId == caller.UserId) throw new ConflictException("cannot-disable-self", "You cannot disable yourself.");
        var user = await store.GetUserAsync(userId, ct) ?? throw new NotFoundException("user-not-found", "No such user.");
        if (enabled) user.Enable();
        else user.Disable();
        await audit.RecordAsync(enabled ? "user.enabled" : "user.disabled", "user", user.Id.ToString(), null, new { user.DisplayName }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return ToDto(user);
    }

    public async Task<IReadOnlyList<RoleDto>> ListRolesAsync(CancellationToken ct) =>
        [.. (await store.ListRolesAsync(ct)).Select(r => new RoleDto(r.Role.Key, r.Role.Name, ApiEnum.Format(r.Role.Scope), [.. r.Permissions.Order(StringComparer.Ordinal)]))];

    public async Task<IReadOnlyList<RoleAssignmentDto>> ListAssignmentsAsync(ProjectRef? project, CancellationToken ct) =>
        [.. (await store.ListAssignmentsAsync(project?.Id, ct)).Select(v => ToDto(v, project?.Key))];

    /// <summary>
    /// Grants a role globally (<paramref name="project"/> null) or in a project. Separation of duties (SECURITY §4): the
    /// caller must hold every permission of the role in that scope — nobody grants more than they have.
    /// </summary>
    public async Task<RoleAssignmentDto> GrantAsync(Caller caller, ProjectRef? project, GrantRoleRequest request, CancellationToken ct)
    {
        var role = await store.FindRoleAsync(request.Role, ct) ?? throw new RequestValidationException("unknown-role", $"No role '{request.Role}'.");
        var expectedScope = project is null ? PermissionScope.Global : PermissionScope.Project;
        if (role.Scope != expectedScope)
            throw new RequestValidationException("role-scope", $"'{role.Key}' is a {ApiEnum.Format(role.Scope)} role; grant it {(role.Scope == PermissionScope.Global ? "globally" : "in a project")}.");
        await RequireHoldsRoleAsync(caller, role, project?.Id, ct);

        if ((request.UserId is null) == (request.TeamKey is null))
            throw new RequestValidationException("one-principal", "Name exactly one of userId and teamKey.");
        Guid? teamId = null;
        string? userName = null;
        if (request.UserId is { } userId)
            userName = (await store.GetUserAsync(userId, ct) ?? throw new NotFoundException("user-not-found", "No such user.")).DisplayName;
        else
            teamId = (await RequireTeamAsync(request.TeamKey!, ct)).Id;

        var assignment = RoleAssignment.Grant(role, request.UserId, teamId, project?.Id, caller.UserId, clock.GetUtcNow().UtcDateTime);
        store.AddAssignment(assignment);
        await audit.RecordAsync("role.granted", "role-assignment", assignment.Id.ToString(), project?.Id,
            new { role = role.Key, request.UserId, request.TeamKey }, ct: ct);
        await SaveUniqueAsync("already-assigned", "This role is already assigned to that principal here.", ct);
        return ToDto(new RoleAssignmentView(assignment, role.Key, userName, request.TeamKey), project?.Key);
    }

    /// <summary>Revoking needs the same strength as granting, and a project keeps at least one Project Owner.</summary>
    public async Task RevokeAsync(Caller caller, ProjectRef? project, Guid assignmentId, CancellationToken ct)
    {
        var assignment = await store.GetAssignmentAsync(assignmentId, ct);
        if (assignment is null || assignment.ProjectId != project?.Id)
            throw new NotFoundException("assignment-not-found", "No such role assignment here.");
        var role = (await store.ListRolesAsync(ct)).Single(r => r.Role.Id == assignment.RoleId).Role;
        await RequireHoldsRoleAsync(caller, role, project?.Id, ct);
        if (project is not null && role.Key == ProjectOwnerRole && await store.CountAssignmentsAsync(role.Id, project.Id, ct) <= 1)
            throw new ConflictException("last-owner", "A project keeps at least one Project Owner.");
        store.RemoveAssignment(assignment);
        await audit.RecordAsync("role.revoked", "role-assignment", assignment.Id.ToString(), project?.Id,
            new { role = role.Key, assignment.UserId, assignment.TeamId }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    private Task RequireHoldsRoleAsync(Caller caller, Role role, Guid? projectId, CancellationToken ct) => RequireHoldsRoleAsync(caller, role.Key, projectId, ct);

    private async Task RequireHoldsRoleAsync(Caller caller, string roleKey, Guid? projectId, CancellationToken ct)
    {
        var held = await access.PermissionsOfAsync(caller, ct);
        var missing = (await store.PermissionsOfRoleAsync(roleKey, ct)).Where(p => !held.Has(p, projectId)).Order(StringComparer.Ordinal).ToList();
        if (missing.Count > 0)
            throw new AccessDeniedException("role-exceeds-own", $"You can only grant or revoke roles whose permissions you hold here; missing: {string.Join(", ", missing)}.");
    }

    private async Task<Team> RequireTeamAsync(string teamKey, CancellationToken ct) =>
        await store.FindTeamAsync(teamKey, ct) ?? throw new NotFoundException("team-not-found", $"No team '{teamKey}'.");

    private static void RequireUnmapped(Team team)
    {
        if (team.ExternalGroupId is not null)
            throw new ConflictException("team-is-mapped", $"Membership of '{team.Key}' follows IdP group '{team.ExternalGroupId}'; change it in the IdP.");
    }

    private async Task SaveUniqueAsync(string code, string message, CancellationToken ct)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException(code, message);
        }
    }

    internal static UserDto ToDto(User u) => new(u.Id, u.DisplayName, u.Email, ApiEnum.Format(u.Status), u.LastLoginUtc, u.IsLocal ? u.Subject : null);

    private static RoleAssignmentDto ToDto(RoleAssignmentView v, string? projectKey) =>
        new(v.Assignment.Id, v.RoleKey, projectKey, v.Assignment.UserId, v.UserName, v.TeamKey, v.Assignment.GrantedUtc);
}
