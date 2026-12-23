using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Contracts.Audit;
using McpSentinel.Domain.Audit;

namespace McpSentinel.Application.Audit;

public sealed class AuditQueries(IAuditStore store, IProjectDirectory projects)
{
    public async Task<AuditPage> SearchAsync(string? actorId, string? projectKey, string? entityType, string? entityId, string? action, DateTime? fromUtc,
        DateTime? toUtc, long? before, int? limit, CancellationToken ct)
    {
        Guid? projectId = null;
        if (projectKey is not null)
            projectId = (await projects.FindByKeyAsync(projectKey, ct) ?? throw new NotFoundException("project-not-found", $"No project '{projectKey}'.")).Id;
        var size = Math.Clamp(limit ?? 100, 1, 500);
        var events = await store.QueryAsync(new AuditFilter(actorId, projectId, entityType, entityId, action, fromUtc, toUtc), before, size + 1, ct);
        var page = events.Take(size).ToList();
        var keys = await projects.KeysAsync([.. page.Where(e => e.ProjectId is not null).Select(e => e.ProjectId!.Value).Distinct()], ct);
        return new AuditPage([.. page.Select(e => ToDto(e, e.ProjectId is { } p ? keys.GetValueOrDefault(p) : null))],
            events.Count > size ? page[^1].ChainSequence : null);
    }

    /// <summary>Walks the chain in order: every hash must match its event and link to the previous one, without gaps.</summary>
    public async Task<ChainVerificationDto> VerifyAsync(CancellationToken ct)
    {
        AuditEvent? previous = null;
        long count = 0;
        long? first = null;
        await foreach (var e in store.ChainAsync(ct))
        {
            first ??= e.ChainSequence;
            count++;
            if (!e.Verifies(previous))
            {
                var problem = previous is not null && e.ChainSequence != previous.ChainSequence + 1
                    ? $"Events {previous.ChainSequence + 1}–{e.ChainSequence - 1} are missing."
                    : "The event's hash does not match its content or does not link to the previous event.";
                return new ChainVerificationDto(false, count, first, e.ChainSequence, null, e.ChainSequence, problem);
            }

            previous = e;
        }

        return new ChainVerificationDto(true, count, first, previous?.ChainSequence, previous?.Hash is null ? null : Convert.ToHexStringLower(previous.Hash), null, null);
    }

    private static AuditEventDto ToDto(AuditEvent e, string? projectKey) => new(
        e.ChainSequence, e.OccurredUtc, ApiEnum.Format(e.ActorType), e.ActorId, e.ActorDisplay, e.OnBehalfOfUserId, e.Action, e.EntityType, e.EntityId,
        projectKey, ApiEnum.Format(e.Outcome), e.CorrelationId, e.SourceAddress,
        e.Changes is null ? null : Strip(JsonNode.Parse(e.Changes)!.AsObject()), Convert.ToHexStringLower(e.Hash ?? []));

    private static JsonObject Strip(JsonObject o)
    {
        o.Remove("$v");
        return o;
    }
}
