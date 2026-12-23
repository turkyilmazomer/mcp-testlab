using System.Security.Cryptography;
using System.Text;
using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Iam;

public enum PermissionScope { Global, Project }

public sealed class Permission
{
    private Permission() { }

    public Guid Id { get; private set; }
    public string Key { get; private set; } = "";
    public PermissionScope Scope { get; private set; }

    internal static Permission System(string key, PermissionScope scope) => new() { Id = PermissionCatalog.StableId("permission:" + key), Key = key, Scope = scope };
}

public sealed class Role
{
    private Role() { }

    public Guid Id { get; private set; }
    public string Key { get; private set; } = "";
    public string Name { get; private set; } = "";
    public PermissionScope Scope { get; private set; }
    public bool IsSystem { get; private set; }

    internal static Role System(string key, string name, PermissionScope scope) => new() { Id = PermissionCatalog.StableId("role:" + key), Key = key, Name = name, Scope = scope, IsSystem = true };
}

public sealed class RolePermission
{
    private RolePermission() { }

    public Guid RoleId { get; private set; }
    public Guid PermissionId { get; private set; }

    internal static RolePermission Of(Role role, Permission permission) => new() { RoleId = role.Id, PermissionId = permission.Id };
}

/// <summary>A role given to a user or a team (exactly one), globally or for one project (matching the role's scope).</summary>
public sealed class RoleAssignment : Entity
{
    private RoleAssignment() { }

    public Guid RoleId { get; private set; }
    public Guid? UserId { get; private set; }
    public Guid? TeamId { get; private set; }
    public Guid? ProjectId { get; private set; }
    public Guid GrantedByUserId { get; private set; }
    public DateTime GrantedUtc { get; private set; }

    public static RoleAssignment Grant(Role role, Guid? userId, Guid? teamId, Guid? projectId, Guid grantedBy, DateTime nowUtc)
    {
        if ((userId is null) == (teamId is null)) throw new DomainException("one-principal", "A role is assigned to exactly one user or team.");
        if (role.Scope == PermissionScope.Project && projectId is null) throw new DomainException("scope-mismatch", $"Role '{role.Key}' is a project role: name the project.");
        if (role.Scope == PermissionScope.Global && projectId is not null) throw new DomainException("scope-mismatch", $"Role '{role.Key}' is a global role: it has no project.");
        return new RoleAssignment { RoleId = role.Id, UserId = userId, TeamId = teamId, ProjectId = projectId, GrantedByUserId = grantedBy, GrantedUtc = Guard.Utc(nowUtc) };
    }
}

/// <summary>
/// The default permission model (SECURITY §4). One source of truth: the first migration seeds it, the authorization
/// layer evaluates against the database, and the permission-matrix tests compare the two.
/// </summary>
public static class PermissionCatalog
{
    public static readonly string[] GlobalPermissions =
        ["platform.admin", "users.manage", "teams.manage", "providers.manage", "workers.manage", "network.manage", "settings.manage", "audit.read", "retention.manage"];

    public static readonly string[] ProjectPermissions =
    [
        "project.read", "project.manage", "members.manage", "servers.read", "servers.manage", "secrets.bind", "toolpolicy.manage", "discovery.run",
        "scenarios.read", "scenarios.edit", "scenarios.generate", "scenarios.submit", "scenarios.approve", "scenarios.deprecate", "datasets.manage",
        "datasets.publish", "executions.run", "executions.run-live-mutating", "executions.cancel", "results.read", "results.read-raw", "results.triage",
        "baselines.promote", "gates.manage", "release.assess", "judge.calibrate", "export.data",
    ];

    private static readonly string[] Read = ["project.read", "servers.read", "scenarios.read", "results.read"];
    private static readonly string[] Author = ["scenarios.edit", "scenarios.generate", "scenarios.submit"];
    private static readonly string[] Run = ["executions.run", "executions.cancel"];
    private static readonly string[] Analyse = ["results.triage", "judge.calibrate"];

    /// <summary>Role key → (name, scope, permissions). The SECURITY §4.2 matrix, row by row.</summary>
    public static readonly IReadOnlyDictionary<string, (string Name, PermissionScope Scope, string[] Permissions)> Roles =
        new Dictionary<string, (string, PermissionScope, string[])>(StringComparer.Ordinal)
        {
            ["viewer"] = ("Viewer", PermissionScope.Project, Read),
            ["developer"] = ("Developer", PermissionScope.Project, [.. Read, "results.read-raw", "discovery.run", "servers.manage", .. Author, .. Run, .. Analyse, "export.data"]),
            ["tester"] = ("Tester", PermissionScope.Project, [.. Read, .. Author, "scenarios.approve", "datasets.manage", .. Run, .. Analyse, "export.data"]),
            ["qa-lead"] = ("QA Lead", PermissionScope.Project,
                [.. Read, "results.read-raw", .. Author, "scenarios.approve", "scenarios.deprecate", "datasets.manage", "datasets.publish", .. Run, .. Analyse,
                 "baselines.promote", "gates.manage", "release.assess", "export.data"]),
            ["project-owner"] = ("Project Owner", PermissionScope.Project, ProjectPermissions),
            ["ci-service"] = ("CI Service", PermissionScope.Project, [.. Read, "executions.run", "export.data"]),
            ["platform-admin"] = ("Platform Admin", PermissionScope.Global, GlobalPermissions),
            ["auditor"] = ("Auditor", PermissionScope.Global, ["audit.read"]),
        };

    public static IReadOnlyList<Permission> SeedPermissions() =>
        [.. GlobalPermissions.Select(p => Permission.System(p, PermissionScope.Global)), .. ProjectPermissions.Select(p => Permission.System(p, PermissionScope.Project))];

    public static IReadOnlyList<Role> SeedRoles() => [.. Roles.Select(r => Role.System(r.Key, r.Value.Name, r.Value.Scope))];

    public static IReadOnlyList<RolePermission> SeedRolePermissions()
    {
        var permissions = SeedPermissions().ToDictionary(p => p.Key, StringComparer.Ordinal);
        return [.. SeedRoles().SelectMany(role => Roles[role.Key].Permissions.Distinct().Select(p => RolePermission.Of(role, permissions[p])))];
    }

    /// <summary>Deterministic ids for seeded rows (name-based, so every database gets the same ids).</summary>
    public static Guid StableId(string name)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("mcp-sentinel/" + name));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x50);   // version 5 layout
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);   // RFC 4122 variant
        return new Guid(hash.AsSpan(0, 16));
    }
}
