using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using McpSentinel.Application.Common;
using McpSentinel.Contracts.Executions;
using McpSentinel.Domain.Execution;

namespace McpSentinel.Application.Workers;

/// <summary>
/// Worker key string: <c>sntw_</c>, a 12-character lookup prefix (base32, stored), <c>_</c>, and a 256-bit secret
/// (base64url). Only the prefix and the SHA-256 of the whole string are stored; the marker lets secret scanners find
/// leaked keys (same shape as API tokens).
/// </summary>
public static class WorkerKeyFormat
{
    public const string Marker = "sntw_";
    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz234567";
    private const int PrefixLength = 12;
    public const int Length = 5 + PrefixLength + 1 + 43;

    public static (string Key, string Prefix, byte[] Hash) New()
    {
        var prefix = RandomNumberGenerator.GetString(Alphabet, PrefixLength);
        var key = Marker + prefix + "_" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        return (key, prefix, Hash(key));
    }

    public static bool HasMarker(string value) => value.StartsWith(Marker, StringComparison.Ordinal);

    public static bool TryParse(string value, out string prefix)
    {
        prefix = "";
        if (value.Length != Length || !HasMarker(value) || value[5 + PrefixLength] != '_') return false;
        var p = value.AsSpan(5, PrefixLength);
        if (p.ContainsAnyExcept(Alphabet)) return false;
        foreach (var c in value.AsSpan(5 + PrefixLength + 1))
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return false;
        prefix = p.ToString();
        return true;
    }

    public static byte[] Hash(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));
}

/// <summary>The worker a key authenticates: its client name (bound to registrations and jobs) and the pools it may serve.</summary>
public sealed record WorkerKeyIdentity(string ClientId, IReadOnlyList<string> Pools);

/// <summary>
/// Worker keys (SECURITY §3.2): workers authenticate with them when there is no identity provider for client credentials.
/// A Platform Admin issues a key for named pools; revoking it stops every worker using it at its next request.
/// </summary>
public sealed class WorkerKeyService(IWorkerStore store, IUnitOfWork unitOfWork, TimeProvider clock, Audit.AuditLog audit)
{
    /// <summary>Worker client names of keys: distinct from IdP client ids, so a key never acts as a configured client.</summary>
    public const string ClientPrefix = "key:";

    private static readonly TimeSpan LastUsedResolution = TimeSpan.FromMinutes(5);

    public async Task<CreatedWorkerKey> CreateAsync(Iam.Caller caller, CreateWorkerKeyRequest request, CancellationToken ct)
    {
        Iam.AccessEvaluator.RequireInteractive(caller);
        var name = Domain.Common.Guard.Key(request.Name ?? "", "Key name");
        if (await store.WorkerKeyNameExistsAsync(name, ct)) throw new ConflictException("worker-key-exists", $"A worker key named '{name}' already exists.");
        var (secret, prefix, hash) = WorkerKeyFormat.New();
        var key = WorkerKey.Create(name, prefix, hash, request.Pools ?? [], caller.UserId, clock.GetUtcNow().UtcDateTime);
        store.Add(key);
        await audit.RecordAsync("worker-key.created", "worker-key", key.Id.ToString(), null, new { key.Name, pools = key.PoolList, prefix }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return new CreatedWorkerKey(ToDto(key), secret);
    }

    public async Task<IReadOnlyList<WorkerKeyDto>> ListAsync(CancellationToken ct) => [.. (await store.ListWorkerKeysAsync(ct)).Select(ToDto)];

    public async Task RevokeAsync(Guid keyId, CancellationToken ct)
    {
        var key = await store.GetWorkerKeyAsync(keyId, ct) ?? throw new NotFoundException("worker-key-not-found", "No such worker key.");
        if (!key.IsUsable) return;
        key.Revoke(clock.GetUtcNow().UtcDateTime);
        await audit.RecordAsync("worker-key.revoked", "worker-key", key.Id.ToString(), null, new { key.Name }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>The worker a presented key stands for, or null (unknown, malformed, revoked). Constant-time hash comparison.</summary>
    public async Task<WorkerKeyIdentity?> AuthenticateAsync(string presented, CancellationToken ct)
    {
        if (!WorkerKeyFormat.TryParse(presented, out var prefix)) return null;
        var key = await store.FindWorkerKeyByPrefixAsync(prefix, ct);
        if (key is null || !key.IsUsable || !CryptographicOperations.FixedTimeEquals(key.KeyHash, WorkerKeyFormat.Hash(presented))) return null;
        var now = clock.GetUtcNow().UtcDateTime;
        if (key.LastUsedUtc is null || now - key.LastUsedUtc >= LastUsedResolution)
        {
            key.MarkUsed(now);
            await unitOfWork.SaveChangesAsync(ct);
        }

        return new WorkerKeyIdentity(ClientPrefix + key.Name, key.PoolList);
    }

    private static WorkerKeyDto ToDto(WorkerKey k) => new(k.Id, k.Name, k.KeyPrefix, k.PoolList, k.CreatedUtc, k.LastUsedUtc, k.RevokedUtc);
}
