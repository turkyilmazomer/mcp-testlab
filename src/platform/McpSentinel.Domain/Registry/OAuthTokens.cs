using McpSentinel.Domain.Common;
using McpSentinel.Domain.Ops;

namespace McpSentinel.Domain.Registry;

/// <summary>
/// The platform's single-flight token broker state for one delegated OAuth credential (ADR-022, M9.2): a server
/// environment's <c>auth.refreshToken</c> secret. At most one refresh is in flight (a short grant to one worker); the
/// access token it returns is cached (encrypted) until shortly before it expires; a refusal of the sign-in is remembered
/// until a person uploads a new credential (a new secret version). The refresh token itself stays in the secret.
/// </summary>
public sealed class OAuthTokenState : VersionedAggregate
{
    /// <summary>An access token is handed out only with at least this much life left.</summary>
    public static readonly TimeSpan MinimumRemaining = TimeSpan.FromSeconds(60);

    private OAuthTokenState() { }

    public Guid ServerEnvironmentId { get; private set; }
    public string SecretName { get; private set; } = "";

    /// <summary>The secret version this state belongs to; a newer version (a new sign-in) starts over.</summary>
    public int SecretVersion { get; private set; }

    public byte[]? AccessTokenCiphertext { get; private set; }
    public DateTime? AccessTokenExpiresUtc { get; private set; }
    public Guid? GrantId { get; private set; }
    public DateTime? GrantUntilUtc { get; private set; }
    public string? InvalidReason { get; private set; }
    public DateTime? LastRefreshedUtc { get; private set; }

    public static OAuthTokenState Create(Guid serverEnvironmentId, string secretName, int secretVersion) => new()
    {
        Id = Guid.NewGuid(), ServerEnvironmentId = serverEnvironmentId, SecretName = Secret.ValidName(secretName), SecretVersion = secretVersion,
    };

    /// <summary>A person uploaded a new credential: forget the old access token, grant and refusal.</summary>
    public void Track(int secretVersion)
    {
        if (secretVersion == SecretVersion) return;
        SecretVersion = secretVersion;
        (AccessTokenCiphertext, AccessTokenExpiresUtc, GrantId, GrantUntilUtc, InvalidReason) = (null, null, null, null, null);
    }

    public bool HasAccessToken(DateTime nowUtc) => AccessTokenCiphertext is not null && AccessTokenExpiresUtc - nowUtc >= MinimumRemaining;

    public bool RefreshInFlight(DateTime nowUtc) => GrantId is not null && GrantUntilUtc > nowUtc;

    /// <summary>The one worker allowed to refresh now, for <paramref name="lifetime"/>.</summary>
    public Guid Grant(DateTime nowUtc, TimeSpan lifetime)
    {
        if (InvalidReason is not null) throw new DomainException("oauth-sign-in-invalid", "The sign-in is no longer valid.");
        if (RefreshInFlight(nowUtc)) throw new DomainException("token-refresh-in-progress", "Another worker is refreshing the token.");
        GrantId = Guid.NewGuid();
        GrantUntilUtc = Guard.Utc(nowUtc) + lifetime;
        return GrantId.Value;
    }

    public bool Holds(Guid grantId) => GrantId == grantId;

    public void Refreshed(Guid grantId, byte[]? accessTokenCiphertext, DateTime? expiresUtc, int secretVersion, DateTime nowUtc)
    {
        if (!Holds(grantId)) throw new DomainException("oauth-grant-stale", "This refresh grant is no longer current.");
        (AccessTokenCiphertext, AccessTokenExpiresUtc) = (accessTokenCiphertext, expiresUtc);
        (GrantId, GrantUntilUtc, SecretVersion, LastRefreshedUtc) = (null, null, secretVersion, Guard.Utc(nowUtc));
    }

    public void Invalidate(Guid grantId, string reason)
    {
        if (!Holds(grantId)) throw new DomainException("oauth-grant-stale", "This refresh grant is no longer current.");
        InvalidReason = Guard.Text(reason, "Reason", 200);
        (AccessTokenCiphertext, AccessTokenExpiresUtc, GrantId, GrantUntilUtc) = (null, null, null, null);
    }
}
