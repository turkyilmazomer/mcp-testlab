using McpSentinel.Domain.Iam;

namespace McpSentinel.Application.Iam;

/// <summary>A permission a user holds through a role assignment (direct or through a team); global when ProjectId is null.</summary>
public readonly record struct PermissionGrant(string Permission, Guid? ProjectId);

public sealed record ProjectRef(Guid Id, string Key);

public sealed record TeamMemberView(TeamMember Member, User User);

public sealed record RoleAssignmentView(RoleAssignment Assignment, string RoleKey, string? UserName, string? TeamKey);

public sealed record RoleView(Role Role, IReadOnlyList<string> Permissions);

/// <summary>Persistence port of the Identity &amp; Access module (implemented in Infrastructure). Saving goes through
/// <see cref="Common.IUnitOfWork"/>.</summary>
public interface IIamStore
{
    Task<User?> FindUserAsync(string issuer, string subject, CancellationToken ct);

    Task<User?> GetUserAsync(Guid userId, CancellationToken ct);

    /// <summary>Users whose name or e-mail contains <paramref name="search"/>, ordered by name.</summary>
    Task<IReadOnlyList<User>> SearchUsersAsync(string? search, int limit, CancellationToken ct);

    void AddUser(User user);

    /// <summary>The password of a local account (tracked); null for people from the identity provider.</summary>
    Task<LocalCredential?> FindCredentialAsync(Guid userId, CancellationToken ct);

    void AddCredential(LocalCredential credential);

    void AddToken(ApiToken token);

    Task<ApiToken?> FindTokenByPrefixAsync(string prefix, CancellationToken ct);

    Task<ApiToken?> GetTokenAsync(Guid tokenId, CancellationToken ct);

    Task<IReadOnlyList<ApiToken>> ListTokensAsync(TokenKind kind, Guid? ownerUserId, Guid? projectId, CancellationToken ct);

    /// <summary>All permissions of the user's role assignments, direct and through team membership.</summary>
    Task<IReadOnlyList<PermissionGrant>> GrantsOfUserAsync(Guid userId, CancellationToken ct);

    /// <summary>The permissions of a role as stored (roles are configurable; the seed is only the default).</summary>
    Task<IReadOnlyList<string>> PermissionsOfRoleAsync(string roleKey, CancellationToken ct);

    Task<IReadOnlyList<RoleView>> ListRolesAsync(CancellationToken ct);

    Task<Role?> FindRoleAsync(string roleKey, CancellationToken ct);

    Task<IReadOnlyList<Team>> ListTeamsAsync(CancellationToken ct);

    Task<IReadOnlyDictionary<Guid, int>> TeamMemberCountsAsync(CancellationToken ct);

    Task<Team?> FindTeamAsync(string teamKey, CancellationToken ct);

    Task<Team?> GetTeamAsync(Guid teamId, CancellationToken ct);

    /// <summary>Teams mapped to an IdP group (membership follows the group claim).</summary>
    Task<IReadOnlyList<Team>> MappedTeamsAsync(CancellationToken ct);

    void AddTeam(Team team);

    /// <summary>Keys of the projects a team owns (a team with projects is not deleted).</summary>
    Task<IReadOnlyList<string>> ProjectKeysOfTeamAsync(Guid teamId, CancellationToken ct);

    /// <summary>Marks a team, its memberships and its role assignments for deletion at the next save.</summary>
    Task RemoveTeamAsync(Team team, CancellationToken ct);

    Task<IReadOnlyList<TeamMemberView>> TeamMembersAsync(Guid teamId, CancellationToken ct);

    Task<IReadOnlyList<TeamMember>> MembershipsOfAsync(Guid userId, CancellationToken ct);

    Task<TeamMember?> FindMemberAsync(Guid teamId, Guid userId, CancellationToken ct);

    void AddMember(TeamMember member);

    void RemoveMember(TeamMember member);

    /// <summary>Global assignments when <paramref name="projectId"/> is null, else the project's.</summary>
    Task<IReadOnlyList<RoleAssignmentView>> ListAssignmentsAsync(Guid? projectId, CancellationToken ct);

    Task<RoleAssignment?> GetAssignmentAsync(Guid assignmentId, CancellationToken ct);

    /// <summary>Every role a team holds (global and per project): what membership in the team conveys.</summary>
    Task<IReadOnlyList<(RoleAssignment Assignment, string RoleKey, string? ProjectKey)>> AssignmentsOfTeamAsync(Guid teamId, CancellationToken ct);

    Task<int> CountAssignmentsAsync(Guid roleId, Guid? projectId, CancellationToken ct);

    void AddAssignment(RoleAssignment assignment);

    void RemoveAssignment(RoleAssignment assignment);
}

/// <summary>Read-only project lookup the IAM module needs (the Workspace module owns projects).</summary>
public interface IProjectDirectory
{
    Task<ProjectRef?> FindByKeyAsync(string projectKey, CancellationToken ct);

    /// <summary>Keys by id; a deleted project's too unless <paramref name="includeDeleted"/> is false (audit and tokens still name it).</summary>
    Task<IReadOnlyDictionary<Guid, string>> KeysAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct, bool includeDeleted = true);
}
