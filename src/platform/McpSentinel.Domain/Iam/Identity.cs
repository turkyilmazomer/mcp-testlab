using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Iam;

public enum UserStatus { Active, Disabled }

/// <summary>A person or service account known through the identity provider (issuer + subject), never a local password.</summary>
public sealed class User : Entity
{
    private User() { }

    public string Issuer { get; private set; } = "";
    public string Subject { get; private set; } = "";
    public string DisplayName { get; private set; } = "";
    public string? Email { get; private set; }
    public UserStatus Status { get; private set; }
    public bool IsServiceAccount { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? LastLoginUtc { get; private set; }

    /// <summary>Issuer of built-in local accounts (no identity provider): the subject is the user name.</summary>
    public const string LocalIssuer = "urn:mcp-sentinel:local";

    public bool IsLocal => Issuer == LocalIssuer;

    /// <summary>A built-in account: signs in with a user name and password held by Sentinel (SECURITY §3.1).</summary>
    public static User Local(string userName, string displayName, string? email, DateTime nowUtc) =>
        FromIdentityProvider(LocalIssuer, Guard.UserName(userName), displayName, email, nowUtc);

    public static User FromIdentityProvider(string issuer, string subject, string displayName, string? email, DateTime nowUtc, bool serviceAccount = false) => new()
    {
        Issuer = Guard.Text(issuer, "Issuer", 512),
        Subject = Guard.Text(subject, "Subject", 256),
        DisplayName = Guard.Text(displayName, "Display name", 200),
        Email = email?.Trim(),
        Status = UserStatus.Active,
        IsServiceAccount = serviceAccount,
        CreatedUtc = Guard.Utc(nowUtc),
    };

    public void RecordLogin(string displayName, string? email, DateTime nowUtc)
    {
        if (Status == UserStatus.Disabled) throw new DomainException("user-disabled", "The user is disabled.");
        DisplayName = Guard.Text(displayName, "Display name", 200);
        Email = email?.Trim();
        LastLoginUtc = Guard.Utc(nowUtc);
    }

    /// <summary>Local accounts only: an identity provider's user gets the name from there at every sign-in.</summary>
    public void Rename(string displayName)
    {
        if (!IsLocal) throw new DomainException("not-a-local-account", "The identity provider holds this account's name.");
        DisplayName = Guard.Text(displayName, "Display name", 200);
    }

    public void Disable() => Status = UserStatus.Disabled;

    public void Enable() => Status = UserStatus.Active;
}

public sealed class Team : Entity
{
    private Team() { }

    public string Key { get; private set; } = "";
    public string Name { get; private set; } = "";

    /// <summary>IdP group mapped to this team (membership follows the group claim).</summary>
    public string? ExternalGroupId { get; private set; }

    public static Team Create(string key, string name, string? externalGroupId = null) => new()
    {
        Key = Guard.Key(key, "Team key"), Name = Guard.Text(name, "Team name", 200), ExternalGroupId = GroupId(externalGroupId),
    };

    public void Update(string name, string? externalGroupId)
    {
        Name = Guard.Text(name, "Team name", 200);
        ExternalGroupId = GroupId(externalGroupId);
    }

    private static string? GroupId(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Guard.Text(value, "External group id", 256);
}

public enum TeamMembershipRole { Member, Maintainer }

public sealed class TeamMember
{
    private TeamMember() { }

    public Guid TeamId { get; private set; }
    public Guid UserId { get; private set; }
    public TeamMembershipRole MembershipRole { get; private set; }

    public static TeamMember Create(Guid teamId, Guid userId, TeamMembershipRole role = TeamMembershipRole.Member) =>
        new() { TeamId = teamId, UserId = userId, MembershipRole = role };

    public void ChangeRole(TeamMembershipRole role) => MembershipRole = role;
}

public enum TokenKind { Personal, Ci }

/// <summary>
/// A PAT or project-scoped CI token (SECURITY §3). Only a prefix (lookup) and a SHA-256 hash of the secret are stored;
/// the secret is shown once at creation. Every token expires.
/// </summary>
public sealed class ApiToken : Entity
{
    private ApiToken() { }

    public TokenKind Kind { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public Guid? ProjectId { get; private set; }
    public string Name { get; private set; } = "";
    public string TokenPrefix { get; private set; } = "";
    public byte[] TokenHash { get; private set; } = [];

    /// <summary>JSON array of permission keys the token is limited to (never more than its owner holds).</summary>
    public string Scopes { get; private set; } = "[]";

    public DateTime CreatedUtc { get; private set; }
    public DateTime ExpiresUtc { get; private set; }
    public DateTime? RevokedUtc { get; private set; }
    public DateTime? LastUsedUtc { get; private set; }

    public static ApiToken Create(TokenKind kind, Guid ownerUserId, Guid? projectId, string name, string prefix, byte[] hash, IEnumerable<string> scopes,
        DateTime nowUtc, DateTime expiresUtc)
    {
        if (kind == TokenKind.Ci && projectId is null) throw new DomainException("ci-token-needs-project", "A CI token is scoped to one project.");
        if (prefix.Length != 12) throw new DomainException("invalid-prefix", "Token prefixes are 12 characters.");
        if (hash.Length != 32) throw new DomainException("invalid-hash", "Token hashes are SHA-256.");
        if (expiresUtc <= nowUtc) throw new DomainException("expired", "A token must expire in the future.");
        return new ApiToken
        {
            Kind = kind, OwnerUserId = ownerUserId, ProjectId = projectId, Name = Guard.Text(name, "Token name", 200),
            TokenPrefix = prefix, TokenHash = hash, Scopes = System.Text.Json.JsonSerializer.Serialize(scopes.Distinct().Order(StringComparer.Ordinal)),
            CreatedUtc = Guard.Utc(nowUtc), ExpiresUtc = Guard.Utc(expiresUtc),
        };
    }

    public bool IsUsable(DateTime nowUtc) => RevokedUtc is null && ExpiresUtc > nowUtc;

    public void Revoke(DateTime nowUtc) => RevokedUtc ??= Guard.Utc(nowUtc);

    public void MarkUsed(DateTime nowUtc) => LastUsedUtc = Guard.Utc(nowUtc);
}
