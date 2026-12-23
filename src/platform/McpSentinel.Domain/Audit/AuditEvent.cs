using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Audit;

public enum ActorType { User, Token, Worker, System }

public enum AuditOutcome { Success, Denied, Failed }

/// <summary>
/// Who did what (DATABASE-DESIGN §7). Append-only: the application login may insert and read, never update or delete.
/// Events form a hash chain in <see cref="ChainSequence"/> order: each <see cref="Hash"/> covers the event's content and
/// <see cref="PrevHash"/>, so a changed, removed or inserted event breaks the chain.
/// </summary>
public sealed class AuditEvent
{
    private AuditEvent() { }

    public long Id { get; private set; }
    public DateTime OccurredUtc { get; private set; }
    public ActorType ActorType { get; private set; }
    public string ActorId { get; private set; } = "";
    public string ActorDisplay { get; private set; } = "";
    public Guid? OnBehalfOfUserId { get; private set; }
    public string Action { get; private set; } = "";
    public string EntityType { get; private set; } = "";
    public string? EntityId { get; private set; }
    public Guid? ProjectId { get; private set; }
    public AuditOutcome Outcome { get; private set; }
    public string? CorrelationId { get; private set; }
    public string? SourceAddress { get; private set; }

    /// <summary>JSON, masked: never secret values.</summary>
    public string? Changes { get; private set; }

    /// <summary>Position in the chain (1, 2, 3 …), assigned with the hash under the chain lock.</summary>
    public long ChainSequence { get; private set; }

    public byte[]? PrevHash { get; private set; }
    public byte[]? Hash { get; private set; }

    public static AuditEvent Record(DateTime nowUtc, ActorType actorType, string actorId, string actorDisplay, string action, string entityType, string? entityId,
        Guid? projectId, AuditOutcome outcome, string? changes = null, string? correlationId = null, string? sourceAddress = null, Guid? onBehalfOfUserId = null) => new()
    {
        OccurredUtc = Guard.Utc(nowUtc), ActorType = actorType, ActorId = Guard.Text(actorId, "Actor id", 256), ActorDisplay = Cap(actorDisplay, 200),
        OnBehalfOfUserId = onBehalfOfUserId,
        Action = Guard.Text(action, "Action", 100), EntityType = Guard.Text(entityType, "Entity type", 100), EntityId = entityId,
        ProjectId = projectId, Outcome = outcome, Changes = changes is null ? null : Guard.JsonDocument(changes, "Audit changes"),
        CorrelationId = Cap(correlationId, 64), SourceAddress = Cap(sourceAddress, 64),
    };

    /// <summary>Recording must never fail on length: context values are capped to their columns.</summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    private static string? Cap(string? value, int max) => value is null || value.Length <= max ? value : value[..max];

    /// <summary>
    /// Places the event in the chain. Allowed until the event is stored (a retried transaction seals again).
    /// </summary>
    public void Seal(long sequence, byte[]? previousHash)
    {
        if (Id != 0) throw new DomainException("already-chained", "A stored audit event cannot be re-chained.");
        if (sequence < 1) throw new DomainException("invalid-sequence", "Chain sequences start at 1.");
        ChainSequence = sequence;
        PrevHash = previousHash;
        Hash = ComputeHash();
    }

    /// <summary>SHA-256 over a versioned, unambiguous (JSON array) encoding of every recorded field and the previous hash.</summary>
    public byte[] ComputeHash()
    {
        var fields = System.Text.Json.JsonSerializer.Serialize(new object?[]
        {
            "mcp-sentinel/audit/v1", ChainSequence, PrevHash is null ? null : Convert.ToHexString(PrevHash),
            OccurredUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture),
            ActorType.ToString(), ActorId, ActorDisplay, OnBehalfOfUserId?.ToString("D"), Action, EntityType, EntityId, ProjectId?.ToString("D"),
            Outcome.ToString(), CorrelationId, SourceAddress, Changes,
        });
        return System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(fields));
    }

    /// <summary>
    /// True when the stored hash matches the content and, if <paramref name="previous"/> is given, the event directly
    /// follows it in the chain. The first event checked has no predecessor (the genesis event, or the oldest kept one
    /// after a retention purge).
    /// </summary>
    public bool Verifies(AuditEvent? previous)
    {
        if (Hash is null || !Hash.AsSpan().SequenceEqual(ComputeHash())) return false;
        if (previous is null) return ChainSequence != 1 || PrevHash is null;
        return ChainSequence == previous.ChainSequence + 1
               && PrevHash is not null && previous.Hash is not null && PrevHash.AsSpan().SequenceEqual(previous.Hash);
    }
}
