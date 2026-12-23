using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using McpSentinel.Application.Common;
using McpSentinel.Contracts.Iam;
using McpSentinel.Domain.Iam;

namespace McpSentinel.Application.Iam;

/// <summary>
/// Token string: <c>sntp_</c> (personal) or <c>sntc_</c> (CI), a 12-character lookup prefix (base32, stored), <c>_</c>, and a
/// 256-bit secret (base64url). Only the prefix and the SHA-256 of the whole string are stored (SECURITY §3, T9). The fixed
/// markers let secret scanners recognise leaked tokens.
/// </summary>
public static class ApiTokenFormat
{
    public const string PersonalMarker = "sntp_";
    public const string CiMarker = "sntc_";
    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz234567";
    private const int PrefixLength = 12;
    private const int SecretLength = 43;   // base64url of 32 bytes, no padding
    public const int Length = 5 + PrefixLength + 1 + SecretLength;

    public static (string Token, string Prefix, byte[] Hash) New(TokenKind kind)
    {
        var prefix = RandomNumberGenerator.GetString(Alphabet, PrefixLength);
        var secret = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var token = (kind == TokenKind.Personal ? PersonalMarker : CiMarker) + prefix + "_" + secret;
        return (token, prefix, Hash(token));
    }

    /// <summary>True for anything carrying a Sentinel token marker, valid or not (used to pick the authentication scheme).</summary>
    public static bool HasMarker(string value) =>
        value.StartsWith(PersonalMarker, StringComparison.Ordinal) || value.StartsWith(CiMarker, StringComparison.Ordinal);

    public static bool TryParse(string value, out TokenKind kind, out string prefix)
    {
        kind = default;
        prefix = "";
        if (value.Length != Length || value[5 + PrefixLength] != '_') return false;
        if (value.StartsWith(PersonalMarker, StringComparison.Ordinal)) kind = TokenKind.Personal;
        else if (value.StartsWith(CiMarker, StringComparison.Ordinal)) kind = TokenKind.Ci;
        else return false;

        var p = value.AsSpan(5, PrefixLength);
        if (p.ContainsAnyExcept(Alphabet)) return false;
        var s = value.AsSpan(5 + PrefixLength + 1);
        foreach (var c in s)
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return false;
        prefix = p.ToString();
        return true;
    }

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}

public sealed class TokenPolicy
{
    /// <summary>Every token expires (SECURITY T9); this caps the lifetime a user can ask for.</summary>
    public int MaxLifetimeDays { get; set; } = 90;
}

/// <summary>Personal access tokens and project CI tokens: issue, list, revoke, authenticate.</summary>
public sealed class ApiTokenService(IIamStore store, IUnitOfWork unitOfWork, IProjectDirectory projects, AccessEvaluator access, TimeProvider clock, TokenPolicy policy,
    Audit.AuditLog audit)
{
    /// <summary>Last-used time is written at most this often per token, so authentication is not a write per request.</summary>
    private static readonly TimeSpan LastUsedResolution = TimeSpan.FromMinutes(5);

    public const string CiManagePermission = "project.manage";

    public async Task<CreatedToken> CreatePersonalAsync(Caller caller, CreateTokenRequest request, CancellationToken ct)
    {
        AccessEvaluator.RequireInteractive(caller);
        if (request.Scopes is not { Count: > 0 })
            throw new RequestValidationException("scopes-required", "Name the permissions the token may use.");
        var scopes = KnownScopes(request.Scopes);
        var held = await access.PermissionsOfAsync(caller, ct);
        var notHeld = scopes.Where(s => !held.HoldsAnywhere(s)).ToList();
        if (notHeld.Count > 0)
            throw new RequestValidationException("scope-not-held", $"You do not hold: {string.Join(", ", notHeld)}.");

        return await IssueAsync(TokenKind.Personal, caller.UserId, null, request, scopes, ct);
    }

    public async Task<CreatedToken> CreateCiAsync(Caller caller, string projectKey, CreateTokenRequest request, CancellationToken ct)
    {
        AccessEvaluator.RequireInteractive(caller);
        var project = await RequireProjectAsync(projectKey, ct);
        await access.RequireAsync(caller, CiManagePermission, project.Id, ct);

        var ciRole = (await store.PermissionsOfRoleAsync(AccessEvaluator.CiServiceRole, ct)).ToHashSet(StringComparer.Ordinal);
        var scopes = request.Scopes is { Count: > 0 } ? KnownScopes(request.Scopes) : [.. ciRole.Order(StringComparer.Ordinal)];
        var beyond = scopes.Where(s => !ciRole.Contains(s)).ToList();
        if (beyond.Count > 0)
            throw new RequestValidationException("scope-not-allowed", $"CI tokens are limited to the CI Service role; not allowed: {string.Join(", ", beyond)}.");

        return await IssueAsync(TokenKind.Ci, caller.UserId, project.Id, request, scopes, ct);
    }

    public async Task<IReadOnlyList<TokenSummary>> ListPersonalAsync(Caller caller, CancellationToken ct)
    {
        AccessEvaluator.RequireInteractive(caller);
        return await SummariesAsync(await store.ListTokensAsync(TokenKind.Personal, caller.UserId, null, ct), ct);
    }

    public async Task<IReadOnlyList<TokenSummary>> ListCiAsync(Caller caller, string projectKey, CancellationToken ct)
    {
        AccessEvaluator.RequireInteractive(caller);
        var project = await RequireProjectAsync(projectKey, ct);
        await access.RequireAsync(caller, CiManagePermission, project.Id, ct);
        return await SummariesAsync(await store.ListTokensAsync(TokenKind.Ci, null, project.Id, ct), ct);
    }

    public async Task RevokePersonalAsync(Caller caller, Guid tokenId, CancellationToken ct)
    {
        AccessEvaluator.RequireInteractive(caller);
        var token = await store.GetTokenAsync(tokenId, ct);
        if (token is null || token.Kind != TokenKind.Personal || token.OwnerUserId != caller.UserId)
            throw new NotFoundException("token-not-found", "No such token.");
        token.Revoke(Now());
        await audit.RecordAsync("token.revoked", "api-token", token.Id.ToString(), null, new { kind = "personal", token.Name, token.TokenPrefix }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    public async Task RevokeCiAsync(Caller caller, string projectKey, Guid tokenId, CancellationToken ct)
    {
        AccessEvaluator.RequireInteractive(caller);
        var project = await RequireProjectAsync(projectKey, ct);
        await access.RequireAsync(caller, CiManagePermission, project.Id, ct);
        var token = await store.GetTokenAsync(tokenId, ct);
        if (token is null || token.Kind != TokenKind.Ci || token.ProjectId != project.Id)
            throw new NotFoundException("token-not-found", "No such token.");
        token.Revoke(Now());
        await audit.RecordAsync("token.revoked", "api-token", token.Id.ToString(), project.Id, new { kind = "ci", token.Name, token.TokenPrefix }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Resolves a presented token to a caller, or null. Unknown prefix, wrong secret, wrong marker, expired, revoked and a
    /// disabled owner are indistinguishable to the client.
    /// </summary>
    public async Task<Caller?> AuthenticateAsync(string presented, CancellationToken ct)
    {
        if (!ApiTokenFormat.TryParse(presented, out var kind, out var prefix)) return null;
        var token = await store.FindTokenByPrefixAsync(prefix, ct);
        if (token is null || !CryptographicOperations.FixedTimeEquals(token.TokenHash, ApiTokenFormat.Hash(presented)) || token.Kind != kind) return null;

        var now = Now();
        if (!token.IsUsable(now)) return null;
        if (await store.GetUserAsync(token.OwnerUserId, ct) is not { Status: UserStatus.Active }) return null;

        if (token.LastUsedUtc is null || now - token.LastUsedUtc >= LastUsedResolution)
        {
            token.MarkUsed(now);
            await unitOfWork.SaveChangesAsync(ct);
        }

        return new Caller(token.OwnerUserId, kind == TokenKind.Personal ? CallerKind.PersonalToken : CallerKind.CiToken,
            token.Id, ScopesOf(token).ToHashSet(StringComparer.Ordinal), token.ProjectId);
    }

    private async Task<CreatedToken> IssueAsync(TokenKind kind, Guid owner, Guid? projectId, CreateTokenRequest request, string[] scopes, CancellationToken ct)
    {
        if (request.ExpiresInDays < 1 || request.ExpiresInDays > policy.MaxLifetimeDays)
            throw new RequestValidationException("invalid-expiry", $"Tokens expire after 1 to {policy.MaxLifetimeDays} days.");
        if (string.IsNullOrWhiteSpace(request.Name))
            throw new RequestValidationException("name-required", "Give the token a name.");

        var now = Now();
        var (secret, prefix, hash) = ApiTokenFormat.New(kind);
        var token = ApiToken.Create(kind, owner, projectId, request.Name, prefix, hash, scopes, now, now.AddDays(request.ExpiresInDays));
        store.AddToken(token);
        // The token secret is never audited; the prefix identifies the token.
        await audit.RecordAsync("token.created", "api-token", token.Id.ToString(), projectId,
            new { kind = kind == TokenKind.Personal ? "personal" : "ci", token.Name, token.TokenPrefix, scopes, token.ExpiresUtc }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return new CreatedToken(token.Id, secret, prefix, token.ExpiresUtc, scopes);
    }

    private async Task<IReadOnlyList<TokenSummary>> SummariesAsync(IReadOnlyList<ApiToken> tokens, CancellationToken ct)
    {
        var keys = await projects.KeysAsync([.. tokens.Where(t => t.ProjectId is not null).Select(t => t.ProjectId!.Value).Distinct()], ct);
        return [.. tokens.Select(t => new TokenSummary(
            t.Id, t.Kind == TokenKind.Personal ? "personal" : "ci", t.Name, t.TokenPrefix,
            t.ProjectId is { } p ? keys.GetValueOrDefault(p) : null, ScopesOf(t), t.CreatedUtc, t.ExpiresUtc, t.LastUsedUtc, t.RevokedUtc))];
    }

    private async Task<ProjectRef> RequireProjectAsync(string projectKey, CancellationToken ct) =>
        await projects.FindByKeyAsync(projectKey, ct) ?? throw new NotFoundException("project-not-found", $"No project '{projectKey}'.");

    private static string[] KnownScopes(IReadOnlyList<string> requested)
    {
        var unknown = requested.Where(s => !AccessEvaluator.AllPermissionKeys.Contains(s)).ToList();
        if (unknown.Count > 0) throw new RequestValidationException("unknown-scope", $"Unknown permissions: {string.Join(", ", unknown)}.");
        return [.. requested.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    private static string[] ScopesOf(ApiToken token) => JsonSerializer.Deserialize<string[]>(token.Scopes) ?? [];

    private DateTime Now() => clock.GetUtcNow().UtcDateTime;
}
