using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Iam;

/// <summary>
/// The password of a built-in local account (SECURITY §3.1): a salted, slow hash — never the password — and the
/// lockout state. <see cref="ChangedUtc"/> is the session stamp: a password change or reset ends every older session.
/// </summary>
public sealed class LocalCredential : Entity
{
    private LocalCredential() { }

    public Guid UserId { get; private set; }
    public string PasswordHash { get; private set; } = "";
    public DateTime ChangedUtc { get; private set; }

    /// <summary>Set by an administrator's reset and at bootstrap: the next sign-in must choose a new password.</summary>
    public bool MustChange { get; private set; }

    public int FailedAttempts { get; private set; }
    public DateTime? LockedUntilUtc { get; private set; }

    public static LocalCredential Create(Guid userId, string passwordHash, bool mustChange, DateTime nowUtc) => new()
    {
        UserId = userId, PasswordHash = Guard.Text(passwordHash, "Password hash", 200), MustChange = mustChange, ChangedUtc = Guard.Utc(nowUtc),
    };

    public void SetPassword(string passwordHash, bool mustChange, DateTime nowUtc)
    {
        PasswordHash = Guard.Text(passwordHash, "Password hash", 200);
        MustChange = mustChange;
        // Strictly later than the previous stamp, so sessions issued in the same millisecond still end.
        var now = Guard.Utc(nowUtc);
        ChangedUtc = now > ChangedUtc ? now : ChangedUtc.AddMilliseconds(1);
        FailedAttempts = 0;
        LockedUntilUtc = null;
    }

    /// <summary>A stronger hash of the same password (parameters raised since it was stored); not a password change.</summary>
    public void Rehash(string passwordHash) => PasswordHash = Guard.Text(passwordHash, "Password hash", 200);

    public bool IsLocked(DateTime nowUtc) => LockedUntilUtc is { } until && until > nowUtc;

    /// <summary>A wrong password: after <paramref name="maxAttempts"/> in a row the account locks for <paramref name="lockout"/>.</summary>
    public void RecordFailure(DateTime nowUtc, int maxAttempts, TimeSpan lockout)
    {
        if (IsLocked(nowUtc)) return;
        FailedAttempts++;
        if (FailedAttempts < maxAttempts) return;
        LockedUntilUtc = Guard.Utc(nowUtc) + lockout;
        FailedAttempts = 0;
    }

    public void RecordSuccess()
    {
        FailedAttempts = 0;
        LockedUntilUtc = null;
    }

    public void Unlock()
    {
        FailedAttempts = 0;
        LockedUntilUtc = null;
    }
}
