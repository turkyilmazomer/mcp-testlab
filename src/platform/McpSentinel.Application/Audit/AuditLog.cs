using System.Text.Json;
using McpSentinel.Application.Iam;
using McpSentinel.Domain.Audit;

namespace McpSentinel.Application.Audit;

/// <summary>Who an audit event is attributed to.</summary>
public sealed record AuditActor(ActorType Type, string Id, string Display, Guid? OnBehalfOfUserId = null)
{
    public static AuditActor Anonymous { get; } = new(ActorType.System, "anonymous", "Anonymous");
}

/// <summary>The request the audit log runs in (implemented by the Api from the HTTP context).</summary>
public interface IAuditContext
{
    /// <summary>The authenticated caller, or null (sign-in callbacks, anonymous requests, background work).</summary>
    Caller? Caller { get; }

    string? CorrelationId { get; }

    string? SourceAddress { get; }
}

public sealed record AuditFilter(string? ActorId, Guid? ProjectId, string? EntityType, string? EntityId, string? Action, DateTime? FromUtc, DateTime? ToUtc);

public interface IAuditStore
{
    /// <summary>Adds an event to the current unit of work: it is chained and stored with the change it describes.</summary>
    void Add(AuditEvent auditEvent);

    Task<IReadOnlyList<AuditEvent>> QueryAsync(AuditFilter filter, long? beforeSequence, int limit, CancellationToken ct);

    /// <summary>All events in chain order, streamed.</summary>
    IAsyncEnumerable<AuditEvent> ChainAsync(CancellationToken ct);
}

/// <summary>
/// Records audit events (SECURITY §9) in the same transaction as the change: if the change is not stored, neither is
/// its audit event, and the other way round. Never pass secret values or token secrets in <c>changes</c>.
/// </summary>
public sealed class AuditLog(IAuditStore store, IAuditContext context, IIamStore iam, TimeProvider clock)
{
    /// <summary>Operational telemetry (ADR-014): counts only — action and outcome, never actors, entities or changes.</summary>
    public const string MeterName = "McpSentinel.Audit";

    private static readonly System.Diagnostics.Metrics.Meter Meter = new(MeterName);
    private static readonly System.Diagnostics.Metrics.Counter<long> Events =
        Meter.CreateCounter<long>("sentinel.audit.events", "{event}", "Audit events recorded, by action and outcome (sign-ins, denials, changes).");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task RecordAsync(string action, string entityType, string? entityId, Guid? projectId, object? changes = null,
        AuditOutcome outcome = AuditOutcome.Success, AuditActor? actor = null, CancellationToken ct = default)
    {
        actor ??= await ActorOfAsync(context.Caller, ct);
        store.Add(AuditEvent.Record(clock.GetUtcNow().UtcDateTime, actor.Type, actor.Id, actor.Display, action, entityType, entityId, projectId, outcome,
            changes is null ? null : JsonSerializer.Serialize(changes, Json), context.CorrelationId, context.SourceAddress, actor.OnBehalfOfUserId));
        // Counted when recorded; a unit of work that then fails to commit still counts (an attempt, e.g. a denial).
        Events.Add(1, new KeyValuePair<string, object?>("action", action), new KeyValuePair<string, object?>("outcome", outcome.ToString().ToLowerInvariant()));
    }

    public async Task<AuditActor> ActorOfAsync(Caller? caller, CancellationToken ct)
    {
        if (caller is null) return AuditActor.Anonymous;
        var name = (await iam.GetUserAsync(caller.UserId, ct))?.DisplayName ?? caller.UserId.ToString();
        return caller.Kind switch
        {
            CallerKind.Session or CallerKind.Bearer => new AuditActor(ActorType.User, caller.UserId.ToString(), name),
            _ => new AuditActor(ActorType.Token, caller.TokenId!.Value.ToString(), $"{name} ({caller.AuthenticatedBy})", caller.UserId),
        };
    }

    public static AuditActor UserActor(Domain.Iam.User user) => new(ActorType.User, user.Id.ToString(), user.DisplayName);
}
