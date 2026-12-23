using McpSentinel.Domain.Common;

namespace McpSentinel.Application.Common;

/// <summary>The transaction boundary of a use case (one DbContext per request, ADR-002).</summary>
public interface IUnitOfWork
{
    /// <summary>Throws <see cref="DuplicateKeyException"/> on a unique-key conflict and <see cref="ConcurrencyConflictException"/>
    /// when a versioned row changed since it was read.</summary>
    Task SaveChangesAsync(CancellationToken ct);

    /// <summary>Forgets unsaved changes (used before retrying after a lost race).</summary>
    void DiscardChanges();

    /// <summary>Optimistic concurrency: the save fails unless the row still has this rowversion (the client's If-Match).</summary>
    void ExpectVersion(VersionedAggregate entity, byte[] rowVersion);
}

public static class Versions
{
    /// <summary>Strong ETag of a rowversion.</summary>
    public static string ETag(byte[] rowVersion) => "\"" + Convert.ToHexString(rowVersion) + "\"";

    /// <summary>Parses an If-Match value produced by <see cref="ETag"/>; null when absent, error when malformed.</summary>
    public static byte[]? FromIfMatch(string? ifMatch)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return null;
        var value = ifMatch.Trim();
        if (value.StartsWith("W/", StringComparison.Ordinal)) throw new PreconditionFailedException("Weak ETags are not accepted for updates.");
        try
        {
            return Convert.FromHexString(value.Trim('"'));
        }
        catch (FormatException)
        {
            throw new PreconditionFailedException("If-Match is not an ETag of this resource.");
        }
    }

    /// <summary>
    /// If-None-Match (RFC 9110 §13.1.2, weak comparison): true when any listed tag, or <c>*</c>, matches
    /// <paramref name="etag"/> — the client's copy is current.
    /// </summary>
    public static bool NoneMatchHits(string? ifNoneMatch, string etag) =>
        !string.IsNullOrWhiteSpace(ifNoneMatch) && ifNoneMatch.Split(',').Select(t => t.Trim()).Any(t =>
            t == "*" || (t.StartsWith("W/", StringComparison.Ordinal) ? t[2..] : t) == etag);

    public static byte[] Required(byte[]? expected) =>
        expected ?? throw new PreconditionRequiredException("Send If-Match with the ETag you read; updates without it are refused.");
}
