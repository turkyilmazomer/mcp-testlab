using System.Globalization;
using System.Text.Json.Nodes;
using McpSentinel.Scenarios.Diagnostics;
using McpSentinel.Scenarios.Json;
using McpSentinel.Scenarios.Yaml;

namespace McpSentinel.Scenarios.Datasets;

public sealed record DatasetManifestDocument
{
    public required string ApiVersion { get; init; }
    public required string Kind { get; init; }
    public required DatasetManifestMetadata Metadata { get; init; }
    public required IReadOnlyList<DatasetManifestEntry> Entries { get; init; }
}

public sealed record DatasetManifestMetadata
{
    public required string Dataset { get; init; }
    public required int Version { get; init; }
    public string? Label { get; init; }
    public required string ManifestHash { get; init; }
    public required DateTime PublishedAt { get; init; }
    public required DatasetManifestUser PublishedBy { get; init; }
}

public sealed record DatasetManifestUser
{
    public required Guid UserId { get; init; }
    public string? DisplayName { get; init; }
}

/// <param name="File">Relative to the manifest's directory: <c>scenarios/&lt;key&gt;.v&lt;version&gt;.yaml</c>.</param>
public sealed record DatasetManifestEntry(string Key, int Version, string ContentHash, string File);

public sealed record LoadedDatasetManifest(DatasetManifestDocument Document, string Source);

/// <summary>
/// Golden Dataset lock files (SCENARIO-FORMAT §12, DOMAIN-MODEL §6): <c>.sentinel/datasets/&lt;dataset&gt;/&lt;version&gt;/manifest.yaml</c>
/// next to the exact scenario versions it lists. The manifest hash is defined here once, for the platform (publish) and the
/// CLI (verification after pull, before a local run).
/// </summary>
public static class DatasetManifests
{
    public const string FileName = "manifest.yaml";

    /// <summary>
    /// SHA-256 of the RFC 8785 JSON array of <c>{"contentHash","key"}</c> objects sorted by scenario key (ordinal): the
    /// manifest names scenarios and their exact content, independent of database ids. <c>sha256:…</c>.
    /// </summary>
    public static string Hash(IEnumerable<(string Key, string ContentHash)> entries) =>
        JsonCanonicalizer.Hash(new JsonArray([.. entries.OrderBy(e => e.Key, StringComparer.Ordinal)
            .Select(e => (JsonNode)new JsonObject { ["key"] = e.Key, ["contentHash"] = e.ContentHash })]));

    /// <summary>Where an entry's scenario file lives, relative to the manifest (keys never contain a path separator).</summary>
    public static string EntryFile(string key, int version) => $"scenarios/{key}.v{version.ToString(CultureInfo.InvariantCulture)}.yaml";

    /// <summary>The directory of a pulled dataset version, relative to the project directory.</summary>
    public static string Directory(string dataset, int version) => Path.Combine(".sentinel", "datasets", dataset, version.ToString(CultureInfo.InvariantCulture));

    public static string Write(DatasetManifestDocument manifest)
    {
        var m = manifest.Metadata;
        var metadata = new JsonObject { ["dataset"] = m.Dataset, ["version"] = m.Version };
        if (m.Label is { } label) metadata["label"] = label;
        metadata["manifestHash"] = m.ManifestHash;
        metadata["publishedAt"] = m.PublishedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var by = new JsonObject { ["userId"] = m.PublishedBy.UserId.ToString("D") };
        if (m.PublishedBy.DisplayName is { } name) by["displayName"] = name;
        metadata["publishedBy"] = by;
        var document = new JsonObject
        {
            ["apiVersion"] = DocumentLoader.ApiVersion,
            ["kind"] = "DatasetManifest",
            ["metadata"] = metadata,
            ["entries"] = new JsonArray([.. manifest.Entries.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => (JsonNode)new JsonObject
            {
                ["key"] = e.Key, ["version"] = e.Version, ["contentHash"] = e.ContentHash, ["file"] = e.File,
            })]),
        };
        return YamlWriter.Write(document,
            $"Golden Dataset {m.Dataset} v{m.Version}{(m.Label is null ? "" : $" ({m.Label})")}: read-only lock file written by `sentinel sync pull --dataset`.\n" +
            "Every scenario file is checked against it before a local run; do not edit the files of this directory.");
    }

    /// <summary>
    /// Checks a pulled dataset version: the manifest hash recomputes from the entries, every entry's file loads with its
    /// key and exact content hash, and no other scenario file sits in the directory. Returns the scenarios in entry order.
    /// </summary>
    public static (IReadOnlyList<LoadedScenario> Scenarios, IReadOnlyList<ValidationIssue> Issues) Verify(LoadedDatasetManifest manifest)
    {
        var issues = new List<ValidationIssue>();
        var scenarios = new List<LoadedScenario>();
        var doc = manifest.Document;
        var directory = Path.GetDirectoryName(Path.GetFullPath(manifest.Source))!;

        foreach (var duplicate in doc.Entries.GroupBy(e => e.Key, StringComparer.Ordinal).Where(g => g.Count() > 1))
            issues.Add(Error("DSM001", $"Scenario '{duplicate.Key}' is listed more than once."));
        var recomputed = Hash(doc.Entries.Select(e => (e.Key, e.ContentHash)));
        if (recomputed != doc.Metadata.ManifestHash)
            issues.Add(Error("DSM002", $"The manifest hash does not match its entries ({recomputed}): the manifest was changed.", "/metadata/manifestHash"));

        var listed = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < doc.Entries.Count; i++)
        {
            var entry = doc.Entries[i];
            var pointer = $"/entries/{i}";
            if (entry.File != EntryFile(entry.Key, entry.Version))
            {
                issues.Add(Error("DSM003", $"Entry '{entry.Key}' must name the file '{EntryFile(entry.Key, entry.Version)}'.", pointer + "/file"));
                continue;
            }

            var path = Path.Combine(directory, entry.File);
            listed.Add(Path.GetFullPath(path));
            if (!File.Exists(path))
            {
                issues.Add(Error("DSM004", $"'{entry.File}' is missing.", pointer));
                continue;
            }

            var loaded = DocumentLoader.LoadScenarioFile(path);
            if (!loaded.Succeeded)
            {
                issues.Add(Error("DSM005", $"'{entry.File}' does not load: {string.Join("; ", loaded.Errors.Take(3).Select(e => $"{e.Code}: {e.Message}"))}", pointer));
                continue;
            }

            var scenario = loaded.Value!;
            if (scenario.Document.Metadata.Key != entry.Key)
                issues.Add(Error("DSM006", $"'{entry.File}' is scenario '{scenario.Document.Metadata.Key}', not '{entry.Key}'.", pointer));
            else if (scenario.ContentHash != entry.ContentHash)
                issues.Add(Error("DSM007", $"'{entry.File}' was changed: its content hash is {scenario.ContentHash}, the dataset's is {entry.ContentHash}.", pointer));
            else
                scenarios.Add(scenario);
        }

        foreach (var file in System.IO.Directory.EnumerateFiles(directory, "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)))
        {
            var full = Path.GetFullPath(file);
            if (full == Path.GetFullPath(manifest.Source) || listed.Contains(full)) continue;
            issues.Add(Error("DSM008", $"'{Path.GetRelativePath(directory, full)}' is not part of the dataset: remove it."));
        }

        return (issues.Count == 0 ? scenarios : [], issues);
    }

    private static ValidationIssue Error(string code, string message, string path = "") => new(code, IssueSeverity.Error, message, path);
}
