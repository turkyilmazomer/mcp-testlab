using System.Globalization;
using System.Text.Json.Nodes;

namespace McpSentinel.Scenarios.Sync;

public sealed record PlatformUser(Guid UserId, string? DisplayName);

public sealed record PlatformApproval(PlatformUser ApprovedBy, DateTime ApprovedAt, string ApprovedContentHash);

/// <summary>What generated a version (SCENARIO-FORMAT §13): the model's provider and identity (none for deterministic drafts) and the template.</summary>
public sealed record PlatformGenerator(string? Provider, string? Model, string Template);

/// <summary>
/// The <c>platform</c> block of a scenario file (SCENARIO-FORMAT §13): which platform version the file was pulled or
/// pushed as. Excluded from the content hash and never trusted — on push it only names the base the user edited, and
/// the platform checks every claim (hash, state, approval) against its records.
/// </summary>
/// <param name="State">draft | in-review | approved | rejected | superseded.</param>
/// <param name="Origin">generated | manual | imported | cloned.</param>
public sealed record PlatformBlock(Guid ScenarioId, int Version, string State, int? BasedOnVersion, string ContentHash, string? Origin, PlatformApproval? Approval)
{
    /// <summary>For generated versions: the platform's generation request (its provenance record).</summary>
    public Guid? GenerationRequestId { get; init; }

    public PlatformGenerator? Generator { get; init; }

    /// <summary>The block of a schema-valid document (the scenario schema fixes its shape), or null when it has none.</summary>
    public static PlatformBlock? Read(JsonObject? block)
    {
        if (block is null) return null;
        var approval = block["approval"] is JsonObject a
            ? new PlatformApproval(
                new PlatformUser(Guid.Parse(a["approvedBy"]!["userId"]!.GetValue<string>()), a["approvedBy"]!["displayName"]?.GetValue<string>()),
                DateTime.Parse(a["approvedAt"]!.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal),
                a["approvedContentHash"]!.GetValue<string>())
            : null;
        var origin = block["origin"] as JsonObject;
        var generator = origin?["generator"] as JsonObject;
        return new PlatformBlock(Guid.Parse(block["scenarioId"]!.GetValue<string>()), block["version"]!.GetValue<int>(), block["state"]!.GetValue<string>(),
            block["basedOnVersion"]?.GetValue<int>(), block["contentHash"]!.GetValue<string>(), origin?["kind"]?.GetValue<string>(), approval)
        {
            GenerationRequestId = origin?["generationRequestId"] is JsonValue id ? Guid.Parse(id.GetValue<string>()) : null,
            Generator = generator is null
                ? null
                : new PlatformGenerator(generator["provider"]?.GetValue<string>(), generator["model"]?.GetValue<string>(), generator["template"]!.GetValue<string>()),
        };
    }

    /// <summary>The block as written into files, in a fixed key order; absent values are left out.</summary>
    public JsonObject ToJson()
    {
        var o = new JsonObject
        {
            ["scenarioId"] = ScenarioId.ToString("D"),
            ["version"] = Version,
            ["state"] = State,
        };
        if (BasedOnVersion is { } b) o["basedOnVersion"] = b;
        o["contentHash"] = ContentHash;
        if (Origin is { } origin)
        {
            var originJson = new JsonObject { ["kind"] = origin };
            if (GenerationRequestId is { } requestId) originJson["generationRequestId"] = requestId.ToString("D");
            if (Generator is { } g)
            {
                var generator = new JsonObject();
                if (g.Provider is { } provider) generator["provider"] = provider;
                if (g.Model is { } model) generator["model"] = model;
                generator["template"] = g.Template;
                originJson["generator"] = generator;
            }

            o["origin"] = originJson;
        }
        if (Approval is { } a)
        {
            var by = new JsonObject { ["userId"] = a.ApprovedBy.UserId.ToString("D") };
            if (a.ApprovedBy.DisplayName is { } name) by["displayName"] = name;
            o["approval"] = new JsonObject
            {
                ["approvedBy"] = by,
                ["approvedAt"] = a.ApprovedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture),
                ["approvedContentHash"] = a.ApprovedContentHash,
            };
        }

        return o;
    }
}
