using McpSentinel.Application.Common;
using McpSentinel.Contracts.Iam;
using McpSentinel.Domain.Iam;

namespace McpSentinel.Application.Iam;

/// <summary>
/// The identity the IdP asserted, after the Api validated the token and mapped the configured claims.
/// <paramref name="Groups"/> is null when group mapping is not configured; then team memberships are left alone.
/// </summary>
public sealed record ExternalIdentity(string Issuer, string Subject, string? DisplayName, string? Email, IReadOnlyCollection<string>? Groups = null);

/// <summary>
/// First administrator of a new installation (no break-glass account, SECURITY §3): the user with this IdP subject gets
/// Platform Admin at sign-in while no Platform Admin exists. Once one exists, the setting has no effect.
/// </summary>
public sealed class BootstrapOptions
{
    public string? PlatformAdminSubject { get; set; }

    /// <summary>
    /// First administrator without an identity provider (local accounts, SECURITY §3.1): while no Platform Admin exists,
    /// signing in with this user name and password creates the account and makes it Platform Admin; the password must be
    /// changed at that first sign-in. Both come from the environment, never from a file in the repository.
    /// </summary>
    public string? LocalAdminUserName { get; set; }

    public string? LocalAdminPassword { get; set; }
}

/// <summary>
/// Just-in-time provisioning (SECURITY §3): a user is identified by (issuer, subject) and created on first sign-in.
/// Disabled users cannot sign in. Built-in local accounts are signed in by <see cref="LocalAccountService"/>.
/// </summary>
public sealed class UserSignIn(IIamStore store, IUnitOfWork unitOfWork, TimeProvider clock, Audit.AuditLog audit, BootstrapOptions bootstrap)
{
    /// <summary>Bearer requests refresh the profile at most this often, so a busy CLI does not write on every call.</summary>
    private static readonly TimeSpan BearerRefresh = TimeSpan.FromHours(1);

    public async Task<User> SignInAsync(ExternalIdentity identity, bool interactive, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var name = string.IsNullOrWhiteSpace(identity.DisplayName) ? identity.Subject : identity.DisplayName;
            var user = await store.FindUserAsync(identity.Issuer, identity.Subject, ct);
            var isNew = user is null;
            if (user is null)
            {
                user = User.FromIdentityProvider(identity.Issuer, identity.Subject, name, identity.Email, now);
                user.RecordLogin(name, identity.Email, now);
                store.AddUser(user);
            }
            else if (user.Status == UserStatus.Disabled)
            {
                unitOfWork.DiscardChanges();
                await audit.RecordAsync("auth.sign-in", "user", user.Id.ToString(), null, new { method = interactive ? "session" : "bearer", reason = "user-disabled" },
                    Domain.Audit.AuditOutcome.Denied, Audit.AuditLog.UserActor(user), ct);
                await unitOfWork.SaveChangesAsync(ct);
                throw new AccessDeniedException("user-disabled", "This user is disabled in MCP TestLab.");
            }
            else if (interactive || user.LastLoginUtc is null || now - user.LastLoginUtc >= BearerRefresh)
            {
                user.RecordLogin(name, identity.Email, now);
            }
            else
            {
                return user;
            }

            if (identity.Groups is not null) await SyncGroupTeamsAsync(user, identity.Groups, ct);
            await BootstrapPlatformAdminAsync(user, identity, now, ct);
            if (isNew) await audit.RecordAsync("user.provisioned", "user", user.Id.ToString(), null, new { user.Issuer, user.Subject }, actor: Audit.AuditLog.UserActor(user), ct: ct);
            if (interactive) await audit.RecordAsync("auth.sign-in", "user", user.Id.ToString(), null, new { method = "session" }, actor: Audit.AuditLog.UserActor(user), ct: ct);

            try
            {
                await unitOfWork.SaveChangesAsync(ct);
                return user;
            }
            catch (DuplicateKeyException) when (attempt == 0)
            {
                // A parallel first request created the same user: forget our insert and read theirs.
                unitOfWork.DiscardChanges();
            }
        }
    }

    /// <summary>
    /// Membership of teams mapped to an IdP group follows the group claim (SECURITY §3 group mapping): added when the
    /// group is present, removed when it is absent. Teams without a mapping are managed in Sentinel only.
    /// </summary>
    private async Task SyncGroupTeamsAsync(User user, IReadOnlyCollection<string> groups, CancellationToken ct)
    {
        var mapped = await store.MappedTeamsAsync(ct);
        if (mapped.Count == 0) return;
        var memberOf = (await store.MembershipsOfAsync(user.Id, ct)).ToDictionary(m => m.TeamId);
        List<string> added = [], removed = [];
        foreach (var team in mapped)
        {
            var inGroup = groups.Contains(team.ExternalGroupId!, StringComparer.Ordinal);
            if (inGroup && !memberOf.ContainsKey(team.Id))
            {
                store.AddMember(TeamMember.Create(team.Id, user.Id));
                added.Add(team.Key);
            }
            else if (!inGroup && memberOf.TryGetValue(team.Id, out var membership))
            {
                store.RemoveMember(membership);
                removed.Add(team.Key);
            }
        }

        if (added.Count + removed.Count > 0)
            await audit.RecordAsync("team.membership-synced", "user", user.Id.ToString(), null, new { added, removed }, actor: Audit.AuditLog.UserActor(user), ct: ct);
    }

    private async Task BootstrapPlatformAdminAsync(User user, ExternalIdentity identity, DateTime now, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(bootstrap.PlatformAdminSubject) || !string.Equals(identity.Subject, bootstrap.PlatformAdminSubject, StringComparison.Ordinal)) return;
        var role = await store.FindRoleAsync("platform-admin", ct);
        if (role is null || await store.CountAssignmentsAsync(role.Id, null, ct) > 0) return;
        var assignment = RoleAssignment.Grant(role, user.Id, null, null, user.Id, now);
        store.AddAssignment(assignment);
        await audit.RecordAsync("role.granted", "role-assignment", assignment.Id.ToString(), null, new { role = role.Key, user.Id, reason = "bootstrap" },
            actor: new Audit.AuditActor(Domain.Audit.ActorType.System, "bootstrap", "Bootstrap (first Platform Admin)"), ct: ct);
    }

    /// <summary>Used on every session request: a user disabled after sign-in loses the session at once.</summary>
    public async Task<bool> IsActiveAsync(Guid userId, CancellationToken ct) =>
        await store.GetUserAsync(userId, ct) is { Status: UserStatus.Active };

    /// <summary>
    /// Active, and for a local account the session carries the stamp of the current password: a password change or reset
    /// ends every session issued before it (SECURITY §3.1).
    /// </summary>
    public async Task<bool> IsSessionValidAsync(Guid userId, long? passwordStamp, CancellationToken ct)
    {
        var user = await store.GetUserAsync(userId, ct);
        if (user is not { Status: UserStatus.Active }) return false;
        if (!user.IsLocal) return true;
        var credential = await store.FindCredentialAsync(userId, ct);
        return credential is not null && passwordStamp == credential.ChangedUtc.Ticks;
    }
}

public sealed class IamQueries(IIamStore store, IProjectDirectory projects, AccessEvaluator access)
{
    public async Task<MeResponse> MeAsync(Caller caller, CancellationToken ct)
    {
        var user = await store.GetUserAsync(caller.UserId, ct) ?? throw new NotFoundException("user-not-found", "The user no longer exists.");
        var permissions = await access.PermissionsOfAsync(caller, ct);
        var keys = await projects.KeysAsync([.. permissions.ByProject.Keys], ct, includeDeleted: false);   // a deleted project is not offered
        return new MeResponse(
            user.Id, user.DisplayName, user.Email, caller.AuthenticatedBy,
            [.. permissions.Global.Order(StringComparer.Ordinal)],
            [.. permissions.ByProject
                .Where(kv => kv.Value.Count > 0 && keys.ContainsKey(kv.Key))
                .Select(kv => new ProjectPermissions(keys[kv.Key], [.. kv.Value.Order(StringComparer.Ordinal)]))
                .OrderBy(p => p.ProjectKey, StringComparer.Ordinal)],
            user.IsLocal);
    }
}
