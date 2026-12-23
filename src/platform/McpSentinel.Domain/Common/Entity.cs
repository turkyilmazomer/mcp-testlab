using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace McpSentinel.Domain.Common;

/// <summary>An aggregate or entity with a client-generated <see cref="Guid"/> key (DATABASE-DESIGN §3).</summary>
public abstract class Entity
{
    public Guid Id { get; protected set; }
}

/// <summary>Editable aggregates carry a rowversion for optimistic concurrency (ETag in the API).</summary>
public abstract class VersionedAggregate : Entity
{
    public byte[] RowVersion { get; protected set; } = [];
}

/// <summary>A broken invariant: the request is invalid (HTTP 400/409/422 at the API), never an infrastructure fault.</summary>
public sealed class DomainException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public static partial class Guard
{
    /// <summary>Stable keys: lowercase letters, digits, '.', '_', '-'; 3–128 characters (scenario-format key rule).</summary>
    public static string Key(string value, string what)
    {
        if (string.IsNullOrWhiteSpace(value) || !KeyPattern().IsMatch(value))
            throw new DomainException("invalid-key", $"{what} must be 3–128 characters of a-z, 0-9, '.', '_' or '-', starting with a letter or digit.");
        return value;
    }

    /// <summary>Local account names: 3–64 characters of a-z, 0-9, '.', '_', '-', '@', compared case-insensitively (stored lower case).</summary>
    public static string UserName(string value)
    {
        var name = (value ?? "").Trim().ToLowerInvariant();
        if (!UserNamePattern().IsMatch(name))
            throw new DomainException("invalid-user-name", "A user name is 3–64 characters of a-z, 0-9, '.', '_', '-' or '@', starting with a letter or digit.");
        return name;
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9._@-]{2,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex UserNamePattern();

    public static string Text(string value, string what, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new DomainException("required", $"{what} is required.");
        var trimmed = value.Trim();
        if (trimmed.Length > max) throw new DomainException("too-long", $"{what} must be at most {max} characters.");
        return trimmed;
    }

    /// <summary>JSON documents are stored as text: they must parse as an object and carry a shape version (DATABASE-DESIGN §6.2).</summary>
    public static string JsonDocument(string json, string what)
    {
        JsonObject? o;
        try { o = JsonNode.Parse(json) as JsonObject; }
        catch (System.Text.Json.JsonException ex) { throw new DomainException("invalid-json", $"{what} is not valid JSON: {ex.Message}"); }
        if (o is null) throw new DomainException("invalid-json", $"{what} must be a JSON object.");
        if (o["$v"] is null) o["$v"] = 1;
        return o.ToJsonString();
    }

    /// <summary>
    /// UTC, truncated to milliseconds: the stored precision (<c>datetime2(3)</c>, DATABASE-DESIGN §3), so an entity reads
    /// back exactly as it was created.
    /// </summary>
    public static DateTime Utc(DateTime value) =>
        value.Kind == DateTimeKind.Utc
            ? new DateTime(value.Ticks - value.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc)
            : throw new DomainException("not-utc", "Timestamps must be UTC.");

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{2,127}$")]
    private static partial Regex KeyPattern();
}

/// <summary>Data classification levels (SECURITY §7; proposal; align with the operating organization's scheme, OQ-05). Ordered: higher = more sensitive.</summary>
public enum DataClassification { Public, Internal, Confidential, Restricted }

/// <summary>Lifecycle of configuration aggregates: no generic soft delete (DATABASE-DESIGN §3).</summary>
public enum ConfigurationStatus { Active, Archived }
