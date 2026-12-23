using System.Text.Json.Nodes;

namespace McpSentinel.Contracts.Audit;

public sealed record AuditEventDto(
    long Sequence,
    DateTime OccurredUtc,
    string ActorType,
    string ActorId,
    string ActorDisplay,
    Guid? OnBehalfOfUserId,
    string Action,
    string EntityType,
    string? EntityId,
    string? ProjectKey,
    string Outcome,
    string? CorrelationId,
    string? SourceAddress,
    JsonObject? Changes,
    string Hash);

/// <summary>Newest first. Pass <paramref name="NextBefore"/> as <c>before</c> for the next page; null at the end.</summary>
public sealed record AuditPage(IReadOnlyList<AuditEventDto> Items, long? NextBefore);

/// <summary>
/// Result of walking the whole chain. <paramref name="FirstSequence"/> above 1 means older events were purged by
/// retention; the chain is then verified from the oldest kept event. Export <paramref name="HeadHash"/> regularly
/// (e.g. to the SIEM): only an anchor outside the database detects a rewrite of the whole chain.
/// </summary>
public sealed record ChainVerificationDto(bool Valid, long EventsChecked, long? FirstSequence, long? LastSequence, string? HeadHash,
    long? BrokenAtSequence, string? Problem);
