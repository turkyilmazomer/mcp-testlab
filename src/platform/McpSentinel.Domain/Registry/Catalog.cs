using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Registry;

/// <summary>
/// An immutable, hashed set of tool definitions observed at discovery (DOMAIN-MODEL §3), deduplicated per server by its
/// content hash: the canonical hash of the raw definitions ordered by name, the same hash the engine reports.
/// </summary>
public sealed class ToolCatalogSnapshot : Entity
{
    private readonly List<SnapshotTool> _tools = [];

    private ToolCatalogSnapshot() { }

    public Guid ServerId { get; private set; }
    public byte[] ContentHash { get; private set; } = [];
    public string ProtocolEra { get; private set; } = "";
    public string? ProtocolVersion { get; private set; }

    /// <summary>serverInfo as reported (name, version) and the transport it was seen over.</summary>
    public string ServerInfo { get; private set; } = """{"$v":1}""";

    public int ToolCount { get; private set; }
    public DateTime CapturedUtc { get; private set; }
    public IReadOnlyList<SnapshotTool> Tools => _tools;

    public static ToolCatalogSnapshot Capture(Guid serverId, byte[] contentHash, string protocolEra, string? protocolVersion, string serverInfo,
        IEnumerable<(string Name, byte[] DefinitionHash)> tools, DateTime nowUtc)
    {
        if (contentHash.Length != 32) throw new DomainException("invalid-hash", "Content hashes are SHA-256.");
        var snapshot = new ToolCatalogSnapshot
        {
            Id = Guid.NewGuid(), ServerId = serverId, ContentHash = contentHash, ProtocolEra = Guard.Text(protocolEra, "Protocol era", 30),
            ProtocolVersion = protocolVersion is null ? null : Guard.Text(protocolVersion, "Protocol version", 30),
            ServerInfo = Guard.JsonDocument(serverInfo, "Server info"), CapturedUtc = Guard.Utc(nowUtc),
        };
        foreach (var (name, hash) in tools)
        {
            if (snapshot._tools.Any(t => t.ToolName == name)) throw new DomainException("duplicate-tool", $"Tool '{name}' appears twice in the catalog.");
            snapshot._tools.Add(new SnapshotTool(snapshot.Id, Guard.Text(name, "Tool name", 128), hash));
        }

        snapshot.ToolCount = snapshot._tools.Count;
        return snapshot;
    }
}

/// <summary>A tool of a snapshot: its name and the hash of its definition content.</summary>
public sealed class SnapshotTool
{
    private SnapshotTool() { }

    internal SnapshotTool(Guid snapshotId, string toolName, byte[] definitionHash)
    {
        SnapshotId = snapshotId;
        ToolName = toolName;
        DefinitionHash = definitionHash.Length == 32 ? definitionHash : throw new DomainException("invalid-hash", "Definition hashes are SHA-256.");
    }

    public Guid SnapshotId { get; private set; }
    public string ToolName { get; private set; } = "";
    public byte[] DefinitionHash { get; private set; } = [];
}

/// <summary>
/// One tool definition exactly as received (content-addressed: an unchanged tool is stored once across all snapshots).
/// The raw definition is kept whole, so the catalog hash can be recomputed from storage; name, title and description
/// are copied out for queries.
/// </summary>
public sealed class ToolDefinitionContent
{
    private ToolDefinitionContent() { }

    public byte[] DefinitionHash { get; private set; } = [];
    public string Name { get; private set; } = "";
    public string? Title { get; private set; }
    public string? Description { get; private set; }
    public string Definition { get; private set; } = "{}";

    public static ToolDefinitionContent Of(byte[] hash, string name, string? title, string? description, string definition) => new()
    {
        DefinitionHash = hash.Length == 32 ? hash : throw new DomainException("invalid-hash", "Definition hashes are SHA-256."),
        Name = Guard.Text(name, "Tool name", 128), Title = title, Description = description, Definition = Verbatim(definition),
    };

    /// <summary>Kept byte-for-byte as the hash was computed over it: no envelope, no reformatting.</summary>
    private static string Verbatim(string json)
    {
        try
        {
            return System.Text.Json.Nodes.JsonNode.Parse(json) is System.Text.Json.Nodes.JsonObject
                ? json
                : throw new DomainException("invalid-json", "A tool definition is a JSON object.");
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new DomainException("invalid-json", $"Tool definition is not valid JSON: {ex.Message}");
        }
    }
}

/// <summary>What changed between two snapshots of a server (EVALUATION-SPEC §11.4), computed by the engine's catalog diff.</summary>
public sealed class CatalogDiffRecord : Entity
{
    private CatalogDiffRecord() { }

    public Guid ServerId { get; private set; }
    public Guid FromSnapshotId { get; private set; }
    public Guid ToSnapshotId { get; private set; }

    /// <summary>JSON <c>{"$v":1,"changes":[{kind, tool, description}]}</c>.</summary>
    public string Changes { get; private set; } = "[]";

    public bool HasBreakingChanges { get; private set; }
    public DateTime CreatedUtc { get; private set; }

    public static CatalogDiffRecord Between(Guid serverId, Guid from, Guid to, string changes, bool breaking, DateTime nowUtc)
    {
        if (from == to) throw new DomainException("same-snapshot", "A diff compares two different snapshots.");
        return new CatalogDiffRecord
        {
            ServerId = serverId, FromSnapshotId = from, ToSnapshotId = to, Changes = Guard.JsonDocument(changes, "Changes"), HasBreakingChanges = breaking,
            CreatedUtc = Guard.Utc(nowUtc),
        };
    }
}

public enum ServerVersionSource { Ci, Discovered, Manual }

/// <summary>
/// A version label of a server tied to the catalog observed with it (DOMAIN-MODEL §3). The same label seen with another
/// catalog is <b>label drift</b>: the server changed without changing its version.
/// </summary>
public sealed class ServerVersion : Entity
{
    private ServerVersion() { }

    public Guid ServerId { get; private set; }
    public string Label { get; private set; } = "";
    public ServerVersionSource Source { get; private set; }
    public Guid SnapshotId { get; private set; }
    public DateTime FirstSeenUtc { get; private set; }
    public bool LabelDrift { get; private set; }

    public static ServerVersion Observe(Guid serverId, string label, ServerVersionSource source, Guid snapshotId, bool labelDrift, DateTime nowUtc) => new()
    {
        ServerId = serverId, Label = Guard.Text(label, "Version label", 100), Source = source, SnapshotId = snapshotId, LabelDrift = labelDrift,
        FirstSeenUtc = Guard.Utc(nowUtc),
    };
}

public enum DiscoveryStatus { Pending, Running, Completed, Failed }

/// <summary>
/// A request to discover one server environment on a worker of its pool (ARCHITECTURE §8: discovery as a worker job).
/// Completed with the snapshot it observed, or failed with the reason (connection refused by the egress policy, server
/// unreachable, worker lost). Doubles as the platform's "test connection".
/// </summary>
public sealed class Discovery : Entity
{
    private Discovery() { }

    public Guid ProjectId { get; private set; }
    public Guid ServerEnvironmentId { get; private set; }
    public Guid JobId { get; private set; }
    public DiscoveryStatus Status { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? CompletedUtc { get; private set; }
    public Guid? SnapshotId { get; private set; }
    public Guid? ServerVersionId { get; private set; }

    /// <summary>True when the snapshot differs from the server's previous one.</summary>
    public bool CatalogChanged { get; private set; }

    public string? Error { get; private set; }

    /// <summary>Conformance rule results and lint findings (masked JSON), for the developer lens.</summary>
    public string? Findings { get; private set; }

    public static Discovery Request(Guid projectId, Guid serverEnvironmentId, Guid jobId, Guid userId, DateTime nowUtc) => new()
    {
        ProjectId = projectId, ServerEnvironmentId = serverEnvironmentId, JobId = jobId, RequestedByUserId = userId, Status = DiscoveryStatus.Pending,
        CreatedUtc = Guard.Utc(nowUtc),
    };

    public void Start()
    {
        if (Status == DiscoveryStatus.Pending) Status = DiscoveryStatus.Running;
    }

    public bool IsFinished => Status is DiscoveryStatus.Completed or DiscoveryStatus.Failed;

    public void Complete(Guid snapshotId, Guid serverVersionId, bool catalogChanged, string? findings, DateTime nowUtc)
    {
        if (IsFinished) throw new DomainException("discovery-finished", "The discovery has already finished.");
        Status = DiscoveryStatus.Completed;
        SnapshotId = snapshotId;
        ServerVersionId = serverVersionId;
        CatalogChanged = catalogChanged;
        Findings = findings is null ? null : Guard.JsonDocument(findings, "Findings");
        CompletedUtc = Guard.Utc(nowUtc);
    }

    public void Fail(string error, DateTime nowUtc)
    {
        if (IsFinished) return;
        Status = DiscoveryStatus.Failed;
        Error = error.Length <= 2000 ? error : error[..2000];
        CompletedUtc = Guard.Utc(nowUtc);
    }
}
