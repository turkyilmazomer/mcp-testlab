using System.Security.Cryptography;
using System.Text;
using McpSentinel.Scenarios.Datasets;
using McpSentinel.Scenarios.Sync;

namespace McpSentinel.Scenarios.Tests;

/// <summary>The sync rules and file formats shared by the CLI and the platform (USER-WORKFLOWS §5, SCENARIO-FORMAT §12–13, §16).</summary>
public sealed class SyncFilesTests
{
    private const string Authored = """
        # Owned by the inventory team.
        apiVersion: sentinel/v1
        kind: Scenario
        metadata:
          key: demo.stock
          title: Stock lookup   # shown in reports
          category: functional
          type: functional
        spec:
          server: inventory
          steps:
            - id: s1
              call: get_stock
              arguments: { sku: "A-1" }
              assertions:
                - { id: ok, type: execution-succeeded }
        # trailing note
        """;

    private static readonly Guid Id = Guid.Parse("0193f4c2-1111-7000-8000-000000000001");
    private static readonly string H1 = "sha256:" + new string('1', 64);
    private static readonly string H2 = "sha256:" + new string('2', 64);
    private static readonly string H3 = "sha256:" + new string('3', 64);

    private static LoadedScenario Load(string yaml)
    {
        var r = DocumentLoader.LoadScenario(yaml, "test");
        Assert.True(r.Succeeded, string.Join("\n", r.Issues));
        return r.Value!;
    }

    private static PlatformBlock Block(int version, string state, string hash, PlatformApproval? approval = null) =>
        new(Id, version, state, version > 1 ? version - 1 : null, hash, "manual", approval);

    [Fact]
    public void The_platform_block_is_typed_read_and_never_part_of_the_content()
    {
        var approval = new PlatformApproval(new PlatformUser(Guid.Parse("3f2a0000-0000-4000-8000-000000000002"), "QA Lead"), new DateTime(2027, 1, 10, 14, 3, 0, DateTimeKind.Utc), H2);
        var block = Block(4, "approved", H2, approval);
        var withBlock = ScenarioFiles.ReplacePlatformBlock(Authored, block)!;
        var loaded = Load(withBlock);
        Assert.Equal(Load(Authored).ContentHash, loaded.ContentHash);
        Assert.Equal(block, loaded.Platform);
        Assert.Null(Load(Authored).Platform);

        // Generation provenance (M5.5) goes through the file unchanged too; a deterministic draft names no model.
        var generated = Block(1, "draft", H1) with { Origin = "generated" };
        foreach (var g in new[] { new PlatformGenerator("openai-compatible", "drafter-1", "scenario-gen@1"), new PlatformGenerator(null, null, "scenario-gen@1") })
        {
            var withProvenance = generated with { GenerationRequestId = Guid.Parse("0193f4b9-0000-7000-8000-000000000003"), Generator = g };
            Assert.Equal(withProvenance, Load(ScenarioFiles.ReplacePlatformBlock(Authored, withProvenance)!).Platform);
        }

        // The schema fixes the block's shape: malformed blocks are errors, not silently ignored.
        foreach (var bad in new[]
                 {
                     "platform: { version: 1, state: draft, contentHash: " + H1 + " }",                                   // no scenarioId
                     $"platform: {{ scenarioId: {Id}, version: 1, state: draft, contentHash: sha256:abc }}",              // not a hash
                     $"platform: {{ scenarioId: {Id}, version: 1, state: approved-ish, contentHash: {H1} }}",            // unknown state
                     $"platform: {{ scenarioId: {Id}, version: 1, state: draft, contentHash: {H1}, approvedBy: me }}", // unknown field
                 })
        {
            var r = DocumentLoader.LoadScenario(Authored + "\n" + bad + "\n", "bad");
            Assert.False(r.Succeeded, bad);
            Assert.Contains(r.Errors, e => e.Code == "SCHEMA" && e.Path.StartsWith("/platform", StringComparison.Ordinal));
        }
    }

    public static TheoryData<string, string?, string?, SyncState, SyncAction> Cases => new()
    {
        // local hash, base (version:state:hash), remote current (version:state:hash) → state, push action
        { H1, null, null, SyncState.New, SyncAction.Create },
        { H1, null, "1:draft:" + H1, SyncState.Unlinked, SyncAction.Link },
        { H1, null, "1:approved:" + H2, SyncState.Conflict, SyncAction.None },
        { H1, "1:draft:" + H1, null, SyncState.Mismatch, SyncAction.None },
        { H1, "1:draft:" + H1, "1:draft:" + H1, SyncState.UpToDate, SyncAction.None },
        { H1, "1:draft:" + H1, "1:approved:" + H1, SyncState.Behind, SyncAction.None },           // decided meanwhile, same content
        { H1, "1:approved:" + H1, "2:draft:" + H2, SyncState.Behind, SyncAction.None },
        { H1, "1:draft:" + H1, "1:draft:" + H2, SyncState.Behind, SyncAction.None },              // someone edited the draft; mine is unchanged
        { H3, "1:draft:" + H1, "1:draft:" + H1, SyncState.Modified, SyncAction.UpdateDraft },
        { H3, "2:approved:" + H1, "2:approved:" + H1, SyncState.Modified, SyncAction.Revise },
        { H3, "2:rejected:" + H1, "2:rejected:" + H1, SyncState.Modified, SyncAction.Revise },
        { H3, "1:draft:" + H1, "1:in-review:" + H1, SyncState.InReview, SyncAction.None },
        { H3, "1:draft:" + H1, "1:draft:" + H2, SyncState.Conflict, SyncAction.None },            // both edited the draft
        { H3, "1:approved:" + H1, "2:draft:" + H2, SyncState.Conflict, SyncAction.None },         // a newer version exists
        { H3, "3:draft:" + H1, "2:draft:" + H1, SyncState.Mismatch, SyncAction.None },            // claims a version the platform does not have
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Sync_decisions_follow_the_table(string local, string? baseSpec, string? remoteSpec, SyncState state, SyncAction action)
    {
        var block = baseSpec is null ? null : Parse(baseSpec) is var (n, s, h) ? Block(n, s, h) : null;
        var remote = remoteSpec is null ? null : Parse(remoteSpec) is var (rn, rs, rh) ? new RemoteScenario(Id, false, new RemoteVersion(rn, rs, rh)) : null;
        var decision = SyncClassifier.Decide(local, block, remote);
        Assert.Equal((state, action), (decision.State, decision.Push));
        Assert.False(string.IsNullOrWhiteSpace(decision.Reason));

        static (int, string, string) Parse(string spec) => spec.Split(':', 3) is var p ? (int.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture), p[1], p[2]) : default;
    }

    [Fact]
    public void Another_scenario_or_a_deprecated_one_is_never_changed_by_a_push()
    {
        var other = new RemoteScenario(Guid.NewGuid(), false, new RemoteVersion(1, "draft", H1));
        Assert.Equal(SyncState.Mismatch, SyncClassifier.Decide(H1, Block(1, "draft", H1), other).State);
        var deprecated = new RemoteScenario(Id, true, new RemoteVersion(1, "approved", H1));
        Assert.Equal((SyncState.Deprecated, SyncAction.None), (SyncClassifier.Decide(H3, Block(1, "approved", H1), deprecated) is var d ? (d.State, d.Push) : default));
        Assert.Equal(SyncState.UpToDate, SyncClassifier.Decide(H1, Block(1, "approved", H1), deprecated).State);   // reading is fine
    }

    [Fact]
    public void Only_the_platform_block_changes_in_a_file_a_person_wrote()
    {
        var first = ScenarioFiles.ReplacePlatformBlock(Authored, Block(1, "draft", H1))!;
        Assert.StartsWith(Authored, first, StringComparison.Ordinal);              // appended, everything else untouched
        Assert.Contains("# shown in reports", first, StringComparison.Ordinal);

        var second = ScenarioFiles.ReplacePlatformBlock(first, Block(2, "approved", H2))!;
        Assert.Equal(Authored + second[Authored.Length..], second);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(second, "^platform:", System.Text.RegularExpressions.RegexOptions.Multiline));
        Assert.Equal(Block(2, "approved", H2), Load(second).Platform);

        // A block in the middle, with comments around it, in flow style, with CRLF line ends.
        var middle = Authored.Replace("spec:", $"platform: {{ scenarioId: {Id}, version: 1, state: draft, contentHash: {H1} }}  # pulled\n# keep me\nspec:", StringComparison.Ordinal)
            .ReplaceLineEndings("\r\n");
        var replaced = ScenarioFiles.ReplacePlatformBlock(middle, Block(3, "draft", H3))!;
        Assert.Contains("# keep me\r\nspec:", replaced, StringComparison.Ordinal);
        Assert.DoesNotMatch("(?<!\r)\n", replaced);                                // line ends stay CRLF
        Assert.Equal(Load(middle).ContentHash, Load(replaced).ContentHash);
        Assert.Equal(Block(3, "draft", H3), Load(replaced).Platform);
        // Again, now that the block in the middle is in block style: the comment after it still stays.
        var again = ScenarioFiles.ReplacePlatformBlock(replaced, Block(4, "approved", H3))!;
        Assert.Contains("# keep me\r\nspec:", again, StringComparison.Ordinal);
        Assert.Equal(Block(4, "approved", H3), Load(again).Platform);

        // An edit that would change the content is never returned: here the block holds an anchor the content uses.
        var anchored = Authored.Replace("metadata:", $"platform: {{ scenarioId: {Id}, version: 1, state: draft, contentHash: &h {H1} }}\nmetadata:\n  description: *h", StringComparison.Ordinal);
        Assert.Equal(H1, Load(anchored).Document.Metadata.Description);
        Assert.Null(ScenarioFiles.ReplacePlatformBlock(anchored, Block(2, "draft", H2)));
        // …and one that still loads but would mean something else: the alias falls back to an earlier anchor of the same name.
        var shadowed = Authored.Replace("title: Stock lookup", "title: &h Stock lookup", StringComparison.Ordinal)
            .Replace("spec:", $"platform: {{ scenarioId: {Id}, version: 1, state: draft, contentHash: &h {H1} }}\nspec:", StringComparison.Ordinal)
            .Replace("arguments: { sku: \"A-1\" }", "arguments: { sku: *h }", StringComparison.Ordinal);
        Assert.Equal(H1, Load(shadowed).Document.Spec.Steps[0].Arguments["sku"]!.GetValue<string>());
        Assert.Null(ScenarioFiles.ReplacePlatformBlock(shadowed, Block(2, "draft", H2)));

        // A JSON-style document cannot be edited in place: the caller rewrites it from its content instead.
        var json = System.Text.Json.JsonSerializer.Serialize(Load(Authored).Normalized);
        Assert.Null(ScenarioFiles.ReplacePlatformBlock(json, Block(1, "draft", H1)));
    }

    [Fact]
    public void Exported_files_are_deterministic_and_load_back_to_the_stored_hash()
    {
        var stored = Load(Authored);
        var block = Block(5, "approved", stored.ContentHash,
            new PlatformApproval(new PlatformUser(Guid.Parse("3f2a0000-0000-4000-8000-000000000002"), "QA \"Lead\": 1"), new DateTime(2027, 1, 10, 14, 3, 0, DateTimeKind.Utc), stored.ContentHash));
        var yaml = ScenarioFiles.Write(stored.Normalized, block);
        Assert.Equal(yaml, ScenarioFiles.Write(Load(yaml).Normalized, block));      // pull → push → pull: no spurious diff
        Assert.Equal(stored.ContentHash, Load(yaml).ContentHash);
        Assert.Equal(block, Load(yaml).Platform);
        Assert.StartsWith("# demo.stock v5 (approved), exported by MCP TestLab.", yaml, StringComparison.Ordinal);
        Assert.Contains("Read-only", yaml, StringComparison.Ordinal);
    }

    [Fact]
    public void A_pulled_dataset_verifies_and_every_change_to_it_is_found()
    {
        var dir = Directory.CreateTempSubdirectory("sentinel-dataset-").FullName;
        try
        {
            var a = Load(Authored);
            var b = Load(Authored.Replace("demo.stock", "demo.stock-two", StringComparison.Ordinal));
            Directory.CreateDirectory(Path.Combine(dir, "scenarios"));
            var entries = new[] { (a, 3), (b, 1) }.Select(x => new DatasetManifestEntry(x.Item1.Document.Metadata.Key, x.Item2, x.Item1.ContentHash,
                DatasetManifests.EntryFile(x.Item1.Document.Metadata.Key, x.Item2))).ToList();
            foreach (var (s, v) in new[] { (a, 3), (b, 1) })
                File.WriteAllText(Path.Combine(dir, DatasetManifests.EntryFile(s.Document.Metadata.Key, v)), ScenarioFiles.Write(s.Normalized, Block(v, "approved", s.ContentHash)));
            var hash = DatasetManifests.Hash(entries.Select(e => (e.Key, e.ContentHash)));
            var manifestPath = Path.Combine(dir, DatasetManifests.FileName);
            File.WriteAllText(manifestPath, DatasetManifests.Write(new DatasetManifestDocument
            {
                ApiVersion = "sentinel/v1", Kind = "DatasetManifest",
                Metadata = new DatasetManifestMetadata
                {
                    Dataset = "gold", Version = 2, Label = "2027-Q1", ManifestHash = hash, PublishedAt = new DateTime(2027, 1, 14, 9, 12, 0, DateTimeKind.Utc),
                    PublishedBy = new DatasetManifestUser { UserId = Guid.NewGuid(), DisplayName = "QA Lead" },
                },
                Entries = entries,
            }));

            // The manifest hash, computed independently: SHA-256 of the RFC 8785 array sorted by key.
            var canonical = $"[{{\"contentHash\":\"{a.ContentHash}\",\"key\":\"demo.stock\"}},{{\"contentHash\":\"{b.ContentHash}\",\"key\":\"demo.stock-two\"}}]";
            Assert.Equal("sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))), hash);

            var (scenarios, issues) = Verify(manifestPath);
            Assert.Empty(issues);
            Assert.Equal(["demo.stock", "demo.stock-two"], scenarios.Select(s => s.Document.Metadata.Key));

            // An edited scenario, an extra file, an edited manifest: each is reported and nothing is returned to run.
            var scenarioFile = Path.Combine(dir, entries[0].File);
            var original = File.ReadAllText(scenarioFile);
            File.WriteAllText(scenarioFile, original.Replace("title: Stock lookup", "title: Stock lookup (edited)", StringComparison.Ordinal));
            Assert.Equal(["DSM007"], Codes(Verify(manifestPath)));
            File.WriteAllText(scenarioFile, original);
            File.WriteAllText(Path.Combine(dir, "scenarios", "extra.yaml"), Authored);
            Assert.Equal(["DSM008"], Codes(Verify(manifestPath)));
            File.Delete(Path.Combine(dir, "scenarios", "extra.yaml"));
            var manifestText = File.ReadAllText(manifestPath);
            File.WriteAllText(manifestPath, manifestText.Replace("version: 3", "version: 4", StringComparison.Ordinal).Replace(".v3.yaml", ".v4.yaml", StringComparison.Ordinal));
            Assert.Contains("DSM004", Codes(Verify(manifestPath)));
            File.WriteAllText(manifestPath, manifestText.Replace(b.ContentHash, a.ContentHash, StringComparison.Ordinal));
            Assert.Contains("DSM002", Codes(Verify(manifestPath)));

            // A path outside the dataset directory is a schema error before any file is read.
            var escaped = DocumentLoader.LoadDatasetManifest(manifestText.Replace("file: scenarios/demo.stock.v3.yaml", "file: ../../outside.yaml", StringComparison.Ordinal), "m");
            Assert.False(escaped.Succeeded);
            Assert.Empty(Verify(manifestPath, manifestText).Issues);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        static (IReadOnlyList<LoadedScenario> Scenarios, IReadOnlyList<Diagnostics.ValidationIssue> Issues) Verify(string path, string? text = null)
        {
            if (text is not null) File.WriteAllText(path, text);
            var loaded = DocumentLoader.LoadDatasetManifestFile(path);
            Assert.True(loaded.Succeeded, string.Join("\n", loaded.Issues));
            return DatasetManifests.Verify(loaded.Value!);
        }

        static List<string> Codes((IReadOnlyList<LoadedScenario> Scenarios, IReadOnlyList<Diagnostics.ValidationIssue> Issues) r)
        {
            Assert.Empty(r.Scenarios);
            return [.. r.Issues.Select(i => i.Code).Distinct()];
        }
    }
}
