using System.Security.Cryptography;
using System.Text;
using McpSentinel.Application.Common;
using McpSentinel.Contracts.Iam;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Iam;

namespace McpSentinel.Application.Iam;

/// <summary>Built-in local accounts (section <c>Sentinel:Authentication:LocalAccounts</c>, SECURITY §3.1).</summary>
public sealed class LocalAccountOptions
{
    public const string Section = "Sentinel:Authentication:LocalAccounts";

    /// <summary>Off by default: an installation with an identity provider needs no passwords in Sentinel.</summary>
    public bool Enabled { get; set; }

    /// <summary>Wrong passwords in a row before the account locks.</summary>
    public int MaxFailedAttempts { get; set; } = 5;

    public int LockoutMinutes { get; set; } = 15;

    public int MinPasswordLength { get; set; } = 12;

    public IEnumerable<string> Problems()
    {
        if (MaxFailedAttempts is < 3 or > 20) yield return "MaxFailedAttempts must be 3–20.";
        if (LockoutMinutes is < 1 or > 1440) yield return "LockoutMinutes must be 1–1440.";
        if (MinPasswordLength is < 12 or > 64) yield return "MinPasswordLength must be 12–64.";
    }
}

/// <summary>
/// Password hashing (SECURITY §3.1): PBKDF2-HMAC-SHA512 with a 16-byte random salt and 210,000 iterations (OWASP
/// password storage guidance), stored as <c>pbkdf2-sha512$iterations$salt$hash</c> so the cost can be raised later;
/// a hash with fewer iterations is replaced at the next successful sign-in. Comparison is constant-time.
/// </summary>
public static class PasswordHashing
{
    private const string Scheme = "pbkdf2-sha512";
    public const int Iterations = 210_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    /// <summary>Verified when the user name is unknown, so a wrong name costs as much time as a wrong password.</summary>
    private static readonly Lazy<string> Decoy = new(() => Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))));

    public static string Hash(string password) => Hash(password, RandomNumberGenerator.GetBytes(SaltBytes), Iterations);

    private static string Hash(string password, byte[] salt, int iterations)
    {
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA512, HashBytes);
        return $"{Scheme}${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string stored, string password, out bool needsRehash)
    {
        needsRehash = false;
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != Scheme || !int.TryParse(parts[1], out var iterations) || iterations < 1) return false;
        byte[] salt, expected;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA512, expected.Length);
        var ok = CryptographicOperations.FixedTimeEquals(actual, expected);
        needsRehash = ok && iterations < Iterations;
        return ok;
    }

    public static void VerifyDecoy(string password) => Verify(Decoy.Value, password, out _);

    /// <summary>A temporary password: 20 characters from an alphabet without look-alikes (about 115 bits).</summary>
    public static string Temporary() => RandomNumberGenerator.GetString("abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789", 20);
}

/// <summary>
/// Sign-in, password change and administration of built-in local accounts (SECURITY §3.1). Every failure answers the
/// same 401 <c>sign-in-failed</c> — unknown name, wrong password, locked or disabled account look alike to the caller —
/// and the real reason goes to the audit log.
/// </summary>
public sealed class LocalAccountService(IIamStore store, IUnitOfWork unitOfWork, TimeProvider clock, Audit.AuditLog audit, LocalAccountOptions options,
    BootstrapOptions bootstrap, AccessEvaluator access)
{
    private const string Failed = "sign-in-failed";
    private const string FailedMessage = "Wrong user name or password, or the account is locked for a while.";

    public async Task<User> SignInAsync(LocalSignInRequest request, CancellationToken ct)
    {
        RequireEnabled();
        string name;
        try
        {
            name = Domain.Common.Guard.UserName(request.UserName);
        }
        catch (Domain.Common.DomainException)
        {
            PasswordHashing.VerifyDecoy(request.Password ?? "");
            await FailAsync(null, request.UserName, "invalid-user-name", ct);
            throw new AuthenticationFailedException(Failed, FailedMessage);
        }

        var now = Now();
        var user = await store.FindUserAsync(User.LocalIssuer, name, ct) ?? await BootstrapAsync(name, request.Password ?? "", now, ct);
        var credential = user is null ? null : await store.FindCredentialAsync(user.Id, ct);
        if (user is null || credential is null)
        {
            PasswordHashing.VerifyDecoy(request.Password ?? "");
            await FailAsync(user, name, "unknown-user", ct);
            throw new AuthenticationFailedException(Failed, FailedMessage);
        }

        if (credential.IsLocked(now))
        {
            PasswordHashing.VerifyDecoy(request.Password ?? "");
            await FailAsync(user, name, "locked", ct);
            throw new AuthenticationFailedException(Failed, FailedMessage);
        }

        if (!PasswordHashing.Verify(credential.PasswordHash, request.Password ?? "", out var rehash))
        {
            credential.RecordFailure(now, options.MaxFailedAttempts, TimeSpan.FromMinutes(options.LockoutMinutes));
            await FailAsync(user, name, credential.IsLocked(now) ? "wrong-password-locked" : "wrong-password", ct, keepChanges: true);
            throw new AuthenticationFailedException(Failed, FailedMessage);
        }

        if (user.Status == UserStatus.Disabled)
        {
            await FailAsync(user, name, "user-disabled", ct);
            throw new AuthenticationFailedException(Failed, FailedMessage);
        }

        if (credential.MustChange)
        {
            if (string.IsNullOrEmpty(request.NewPassword))
            {
                credential.RecordSuccess();
                await unitOfWork.SaveChangesAsync(ct);
                throw new ConflictException("password-change-required", "Choose a new password to finish signing in.");
            }

            CheckPolicy(request.NewPassword, name);
            if (request.NewPassword == request.Password) throw new RequestValidationException("password-unchanged", "The new password must differ from the current one.");
            credential.SetPassword(PasswordHashing.Hash(request.NewPassword), mustChange: false, now);
            await audit.RecordAsync("user.password-changed", "user", user.Id.ToString(), null, new { reason = "first-sign-in" }, actor: Audit.AuditLog.UserActor(user), ct: ct);
        }
        else
        {
            credential.RecordSuccess();
            if (rehash) credential.Rehash(PasswordHashing.Hash(request.Password!));
        }

        user.RecordLogin(user.DisplayName, user.Email, now);
        await audit.RecordAsync("auth.sign-in", "user", user.Id.ToString(), null, new { method = "local" }, actor: Audit.AuditLog.UserActor(user), ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return user;
    }

    /// <summary>The session stamp of a local account (its password's last change); null for other users.</summary>
    public async Task<DateTime?> SessionStampAsync(Guid userId, CancellationToken ct) => (await store.FindCredentialAsync(userId, ct))?.ChangedUtc;

    /// <summary>Changes one's own password; every other session of the account ends (the caller gets a new one).</summary>
    public async Task<User> ChangePasswordAsync(Caller caller, ChangePasswordRequest request, CancellationToken ct)
    {
        RequireEnabled();
        AccessEvaluator.RequireInteractive(caller);
        var user = await store.GetUserAsync(caller.UserId, ct) ?? throw new NotFoundException("user-not-found", "The user no longer exists.");
        var credential = (user.IsLocal ? await store.FindCredentialAsync(user.Id, ct) : null)
                         ?? throw new ConflictException("not-a-local-account", "This account signs in through the identity provider; change the password there.");
        if (!PasswordHashing.Verify(credential.PasswordHash, request.CurrentPassword ?? "", out _))
        {
            credential.RecordFailure(Now(), options.MaxFailedAttempts, TimeSpan.FromMinutes(options.LockoutMinutes));
            await audit.RecordAsync("user.password-changed", "user", user.Id.ToString(), null, new { reason = "wrong-current-password" }, Domain.Audit.AuditOutcome.Failed, ct: ct);
            await unitOfWork.SaveChangesAsync(ct);
            throw new RequestValidationException("wrong-current-password", "The current password is wrong.");
        }

        CheckPolicy(request.NewPassword, user.Subject);
        if (request.NewPassword == request.CurrentPassword) throw new RequestValidationException("password-unchanged", "The new password must differ from the current one.");
        credential.SetPassword(PasswordHashing.Hash(request.NewPassword), mustChange: false, Now());
        await audit.RecordAsync("user.password-changed", "user", user.Id.ToString(), null, new { reason = "self" }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return user;
    }

    /// <summary>Changes one's own name. The user name (what one signs in with) stays.</summary>
    public async Task<User> ChangeProfileAsync(Caller caller, ChangeProfileRequest request, CancellationToken ct)
    {
        RequireEnabled();
        AccessEvaluator.RequireInteractive(caller);
        var user = await store.GetUserAsync(caller.UserId, ct) ?? throw new NotFoundException("user-not-found", "The user no longer exists.");
        if (!user.IsLocal) throw new ConflictException("not-a-local-account", "This account signs in through the identity provider; change the name there.");
        var before = user.DisplayName;
        user.Rename(request.DisplayName);
        await audit.RecordAsync("user.renamed", "user", user.Id.ToString(), null, new { from = before, to = user.DisplayName }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return user;
    }

    /// <summary>An administrator creates a local account; the temporary password is shown once and must be changed.</summary>
    public async Task<TemporaryPassword> CreateAsync(Caller caller, CreateLocalUserRequest request, CancellationToken ct)
    {
        RequireEnabled();
        var name = Domain.Common.Guard.UserName(request.UserName);
        if (await store.FindUserAsync(User.LocalIssuer, name, ct) is not null)
            throw new ConflictException("user-name-taken", $"A local account '{name}' already exists.");
        var now = Now();
        var user = User.Local(name, request.DisplayName, string.IsNullOrWhiteSpace(request.Email) ? null : request.Email, now);
        store.AddUser(user);
        var password = PasswordHashing.Temporary();
        store.AddCredential(LocalCredential.Create(user.Id, PasswordHashing.Hash(password), mustChange: true, now));
        await audit.RecordAsync("user.created", "user", user.Id.ToString(), null, new { userName = name, user.DisplayName, method = "local" }, ct: ct);
        await SaveAsync(ct);
        return new TemporaryPassword(user.Id, name, password);
    }

    /// <summary>Sets a new temporary password, unlocks the account and ends its sessions.</summary>
    public async Task<TemporaryPassword> ResetPasswordAsync(Caller caller, Guid userId, CancellationToken ct)
    {
        RequireEnabled();
        if (userId == caller.UserId) throw new ConflictException("cannot-reset-self", "Change your own password on the account page.");
        var user = await store.GetUserAsync(userId, ct) ?? throw new NotFoundException("user-not-found", "No such user.");
        var credential = (user.IsLocal ? await store.FindCredentialAsync(user.Id, ct) : null)
                         ?? throw new ConflictException("not-a-local-account", "This person signs in through the identity provider.");
        // Separation of duties: resetting a Platform Admin's password is taking over that account, so only a caller who
        // holds every permission the target holds globally may do it.
        var target = await access.PermissionsOfAsync(new Caller(user.Id, CallerKind.Session, null, null), ct);
        var mine = await access.PermissionsOfAsync(caller, ct);
        if (target.Global.Except(mine.Global).Any())
            throw new AccessDeniedException("reset-exceeds-own-rights", "You cannot reset the password of someone with rights you do not hold.");
        var password = PasswordHashing.Temporary();
        credential.SetPassword(PasswordHashing.Hash(password), mustChange: true, Now());
        await audit.RecordAsync("user.password-reset", "user", user.Id.ToString(), null, new { userName = user.Subject }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return new TemporaryPassword(user.Id, user.Subject, password);
    }

    private async Task<User?> BootstrapAsync(string name, string password, DateTime now, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(bootstrap.LocalAdminUserName) || string.IsNullOrEmpty(bootstrap.LocalAdminPassword)) return null;
        if (!string.Equals(name, bootstrap.LocalAdminUserName.Trim().ToLowerInvariant(), StringComparison.Ordinal)) return null;
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes(bootstrap.LocalAdminPassword))) return null;
        var role = await store.FindRoleAsync("platform-admin", ct);
        if (role is null || await store.CountAssignmentsAsync(role.Id, null, ct) > 0) return null;

        var user = User.Local(name, "Administrator", null, now);
        store.AddUser(user);
        store.AddCredential(LocalCredential.Create(user.Id, PasswordHashing.Hash(password), mustChange: true, now));
        var assignment = RoleAssignment.Grant(role, user.Id, null, null, user.Id, now);
        store.AddAssignment(assignment);
        var system = new Audit.AuditActor(Domain.Audit.ActorType.System, "bootstrap", "Bootstrap (first Platform Admin)");
        await audit.RecordAsync("user.created", "user", user.Id.ToString(), null, new { userName = name, method = "local", reason = "bootstrap" }, actor: system, ct: ct);
        await audit.RecordAsync("role.granted", "role-assignment", assignment.Id.ToString(), null, new { role = role.Key, user.Id, reason = "bootstrap" }, actor: system, ct: ct);
        await SaveAsync(ct);
        return user;
    }

    private async Task FailAsync(User? user, string name, string reason, CancellationToken ct, bool keepChanges = false)
    {
        if (!keepChanges) unitOfWork.DiscardChanges();
        await audit.RecordAsync("auth.sign-in", "user", user?.Id.ToString(), null, new { method = "local", userName = Trim(name), reason }, Domain.Audit.AuditOutcome.Failed,
            user is null ? Audit.AuditActor.Anonymous : Audit.AuditLog.UserActor(user), ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    private static string Trim(string? value) => value is null ? "" : value.Length > 64 ? value[..64] : value;

    private void CheckPolicy(string? password, string userName)
    {
        if (string.IsNullOrEmpty(password) || password.Length < options.MinPasswordLength)
            throw new RequestValidationException("weak-password", $"A password has at least {options.MinPasswordLength} characters.");
        if (password.Length > 128) throw new RequestValidationException("weak-password", "A password has at most 128 characters.");
        if (password.Contains(userName, StringComparison.OrdinalIgnoreCase))
            throw new RequestValidationException("weak-password", "A password must not contain the user name.");
        if (password.Distinct().Count() < 4) throw new RequestValidationException("weak-password", "A password must not repeat a few characters.");
    }

    private void RequireEnabled()
    {
        if (!options.Enabled) throw new NotFoundException("local-accounts-disabled", "Local accounts are not enabled on this installation.");
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException)
        {
            throw new ConflictException("user-name-taken", "A local account with this name already exists.");
        }
    }

    private DateTime Now() => clock.GetUtcNow().UtcDateTime;
}
