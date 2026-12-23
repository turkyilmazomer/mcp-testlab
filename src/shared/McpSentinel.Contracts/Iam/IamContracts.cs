namespace McpSentinel.Contracts.Iam;

/// <summary>How the caller authenticated: <c>session</c> (dashboard cookie), <c>bearer</c> (IdP access token),
/// <c>personal-token</c> or <c>ci-token</c>.</summary>
public sealed record MeResponse(
    Guid UserId,
    string DisplayName,
    string? Email,
    string AuthenticatedBy,
    IReadOnlyList<string> GlobalPermissions,
    IReadOnlyList<ProjectPermissions> Projects,
    bool LocalAccount = false);

/// <summary>How people may sign in to this installation (shown on the sign-in page, before anyone is signed in).</summary>
public sealed record SignInOptions(bool Oidc, bool LocalAccounts);

/// <summary>
/// What this installation tells its dashboard about itself. <paramref name="ExampleServerUrl"/>: the address of the
/// example MCP server that came with the installation (the development stack, the one-machine package), as its workers
/// reach it; null where there is none, and the Getting-started page then says so instead of offering an example that
/// waits for a server nobody started. <paramref name="FourEyes"/>: whether a second person must approve what someone
/// wrote or last edited (Sentinel:Scenarios:FourEyes); where it is off — an installation one person uses — the dashboard
/// offers that person one "Approve" instead of sending the test to a colleague who is not there.
/// </summary>
public sealed record InstallationInfo(string? ExampleServerUrl, bool FourEyes);

/// <summary>
/// Sign-in with a built-in local account. <paramref name="NewPassword"/> is required when the password must be changed
/// (after an administrator's reset or at bootstrap): the answer is then 409 <c>password-change-required</c> without it.
/// </summary>
public sealed record LocalSignInRequest(string UserName, string Password, string? NewPassword = null);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <summary>A local account's own name, as others see it.</summary>
public sealed record ChangeProfileRequest(string DisplayName);

public sealed record CreateLocalUserRequest(string UserName, string DisplayName, string? Email);

/// <summary>The only response that contains a temporary password; it must be changed at the first sign-in.</summary>
public sealed record TemporaryPassword(Guid UserId, string UserName, string Password);

public sealed record ProjectPermissions(string ProjectKey, IReadOnlyList<string> Permissions);

/// <summary>Request for a personal or CI token. <paramref name="Scopes"/> are permission keys; a CI token without scopes
/// gets the CI Service role's permissions.</summary>
public sealed record CreateTokenRequest(string Name, IReadOnlyList<string>? Scopes, int ExpiresInDays);

/// <summary>The only response that contains the token secret. It is not stored and cannot be shown again.</summary>
public sealed record CreatedToken(Guid Id, string Token, string Prefix, DateTime ExpiresUtc, IReadOnlyList<string> Scopes);

public sealed record TokenSummary(
    Guid Id,
    string Kind,
    string Name,
    string Prefix,
    string? ProjectKey,
    IReadOnlyList<string> Scopes,
    DateTime CreatedUtc,
    DateTime ExpiresUtc,
    DateTime? LastUsedUtc,
    DateTime? RevokedUtc);

public sealed record AntiforgeryToken(string HeaderName, string RequestToken);
