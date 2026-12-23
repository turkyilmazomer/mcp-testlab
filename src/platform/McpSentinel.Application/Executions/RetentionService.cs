using System.Text;
using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Domain.Audit;
using Microsoft.Extensions.Logging;

namespace McpSentinel.Application.Executions;

/// <summary>Retention periods (DATABASE-DESIGN §9; OQ-09: values need legal/compliance confirmation). Section <c>Sentinel:Retention</c>.</summary>
public sealed class RetentionOptions
{
    public const string Section = "Sentinel:Retention";

    public bool Enabled { get; set; } = true;

    /// <summary>Raw protocol messages inside the item evidence are removed after this; the rest of the trace stays.</summary>
    public int RawArtifactDays { get; set; } = 30;

    /// <summary>Trace detail — the item evidence (trace, evaluation) and the assertion results — is deleted after this.</summary>
    public int TraceDetailDays { get; set; } = 90;

    public int BatchSize { get; set; } = 5000;

    /// <summary>At most this many batches per kind and round, so one round never holds the database for long.</summary>
    public int MaxBatchesPerRound { get; set; } = 20;

    /// <summary>Minimum time between rounds.</summary>
    public int IntervalMinutes { get; set; } = 60;

    public IEnumerable<string> Problems()
    {
        if (RawArtifactDays < 1) yield return "RawArtifactDays must be at least 1.";
        if (TraceDetailDays < RawArtifactDays) yield return "TraceDetailDays must not be shorter than RawArtifactDays.";
        if (BatchSize is < 100 or > 50_000) yield return "BatchSize must be 100–50,000.";
        if (MaxBatchesPerRound is < 1 or > 1000) yield return "MaxBatchesPerRound must be 1–1000.";
        if (IntervalMinutes < 1) yield return "IntervalMinutes must be at least 1.";
    }
}

/// <summary>What one round did.</summary>
public sealed record RetentionRound(int RawMessagesRemoved, int EvidenceDeleted, int AssertionResultsDeleted)
{
    public static readonly RetentionRound None = new(0, 0, 0);

    public bool Any => RawMessagesRemoved + EvidenceDeleted + AssertionResultsDeleted > 0;
}

/// <summary>
/// The retention purge (DATABASE-DESIGN §9, NFR-12), in two stages and small batches: after <c>RawArtifactDays</c> the raw
/// protocol messages are removed from the item evidence (the evidence says so); after <c>TraceDetailDays</c> the evidence
/// and the assertion results are deleted. Executions held as evidence — referenced by an active baseline or a release
/// assessment, or under a legal hold — keep everything. Summaries (executions, items, scenario results, metrics, gates,
/// comparisons) stay. Each round that changed anything writes an audit event with the counts.
/// </summary>
public sealed class RetentionService(IRetentionStore store, IUnitOfWork unitOfWork, TimeProvider clock, RetentionOptions options, RetentionSchedule schedule,
    Audit.AuditLog audit, ILogger<RetentionService> logger)
{
    private static readonly Audit.AuditActor Actor = new(ActorType.System, "retention", "Retention");

    /// <summary>Runs a round when the interval has passed (or <paramref name="force"/>).</summary>
    public async Task<RetentionRound> RunOnceAsync(CancellationToken ct, bool force = false)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (!options.Enabled || (!force && now - schedule.LastRunUtc < TimeSpan.FromMinutes(options.IntervalMinutes))) return RetentionRound.None;
        schedule.LastRunUtc = now;
        var held = await store.HeldExecutionsAsync(ct);
        var raw = await BatchesAsync(async b =>
        {
            var batch = await store.RawEvidenceAsync(now.AddDays(-options.RawArtifactDays), held, b, ct);
            foreach (var artifact in batch) artifact.RemoveRaw(WithoutRaw(artifact, options.RawArtifactDays), now);
            await unitOfWork.SaveChangesAsync(ct);
            return batch.Count;
        });
        var evidence = await BatchesAsync(b => store.PurgeArtifactsAsync(now.AddDays(-options.TraceDetailDays), held, b, ct));
        var assertions = await BatchesAsync(b => store.PurgeAssertionResultsAsync(now.AddDays(-options.TraceDetailDays), held, b, ct));
        var round = new RetentionRound(raw, evidence, assertions);
        if (round.Any)
        {
            await audit.RecordAsync("retention.purged", "retention", null, null, new
            {
                rawMessagesRemoved = raw, evidenceDeleted = evidence, assertionResultsDeleted = assertions, options.RawArtifactDays, options.TraceDetailDays,
                heldExecutions = held.Count,
            }, actor: Actor, ct: ct);
            await unitOfWork.SaveChangesAsync(ct);
            logger.LogInformation("Retention: raw messages removed from {Raw} item(s), {Evidence} evidence artifact(s) and {Assertions} assertion result(s) deleted; {Held} execution(s) held",
                raw, evidence, assertions, held.Count);
        }

        return round;
    }

    /// <summary>The evidence JSON without raw messages and with a note, or null when it carried none (nothing to rewrite).</summary>
    internal static byte[]? WithoutRaw(Domain.Execution.ExecutionArtifact artifact, int days)
    {
        var evidence = JsonNode.Parse(artifact.Decompress()) as JsonObject;
        if (evidence?["trace"] is not JsonObject trace || trace["messages"] is not JsonArray { Count: > 0 } messages) return null;
        trace["messages"] = new JsonArray();
        evidence["capture"] = new JsonObject
        {
            ["rawMessages"] = false, ["droppedMessages"] = messages.Count, ["reason"] = $"Raw protocol messages removed by retention after {days} days.",
        };
        return Encoding.UTF8.GetBytes(evidence.ToJsonString());
    }

    private async Task<int> BatchesAsync(Func<int, Task<int>> batch)
    {
        var total = 0;
        for (var i = 0; i < options.MaxBatchesPerRound; i++)
        {
            var done = await batch(options.BatchSize);
            total += done;
            if (done < options.BatchSize) break;
        }

        return total;
    }
}

/// <summary>When the last round ran (one per process: the service itself lives per round).</summary>
public sealed class RetentionSchedule
{
    public DateTime LastRunUtc { get; set; } = DateTime.MinValue;
}
