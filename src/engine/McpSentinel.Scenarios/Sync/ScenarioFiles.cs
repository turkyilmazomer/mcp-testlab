using System.Text.Json.Nodes;
using McpSentinel.Scenarios.Json;
using McpSentinel.Scenarios.Yaml;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace McpSentinel.Scenarios.Sync;

/// <summary>
/// Scenario files as the platform exchanges them (SCENARIO-FORMAT §13, §16): deterministic YAML of the stored content with
/// the platform block, and in-place updates of only the platform block of a file a person wrote.
/// </summary>
public static class ScenarioFiles
{
    /// <summary>The default file name of a scenario key (keys are <c>[a-z0-9._-]</c> and never start with a dot).</summary>
    public static string FileName(string key) => key + ".yaml";

    /// <summary>
    /// Deterministic YAML of a stored (normalized) scenario and its platform block: the same content always gives the same
    /// text, so repeated pull/push cycles produce no spurious diffs. The file loads back to the same content hash.
    /// </summary>
    public static string Write(JsonObject normalized, PlatformBlock block)
    {
        var document = normalized.DeepClone().AsObject();
        document.Remove("platform");
        document["platform"] = block.ToJson();
        var key = normalized["metadata"]?["key"]?.GetValue<string>() ?? "?";
        var guidance = block.State switch
        {
            "draft" => "A draft: edit this file and run `sentinel sync push` to update it.",
            "in-review" => "In review: it cannot change until it is decided.",
            _ => $"Read-only: {block.State} versions never change. Pushing an edited copy starts a new draft; approval is not carried over.",
        };
        return YamlWriter.Write(document, $"{key} v{block.Version} ({block.State}), exported by MCP TestLab.\n{guidance}\nThe platform block is written by the platform: do not edit it.");
    }

    /// <summary>
    /// Replaces (or appends) only the top-level <c>platform</c> block of <paramref name="yaml"/>, keeping everything else —
    /// comments, formatting, key order — as the person wrote it. Null when that cannot be done safely (a flow-style or
    /// multi-document file, or a result that would not read back to the same content with exactly this block).
    /// </summary>
    public static string? ReplacePlatformBlock(string yaml, PlatformBlock block)
    {
        var original = SafeYamlLoader.Load(yaml);
        if (!original.Succeeded || original.Document is not JsonObject before) return null;
        var newline = yaml.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var blockText = YamlWriter.Write(new JsonObject { ["platform"] = block.ToJson() }).ReplaceLineEndings(newline);

        (int Start, int End)? range;
        try
        {
            range = Range(yaml);
        }
        catch (YamlException)
        {
            return null;
        }

        if (range is not { } r) return null;
        var (start, end) = r;
        var edited = start < 0
            ? yaml + (yaml.Length == 0 || yaml.EndsWith('\n') ? "" : newline) + blockText
            : yaml[..start] + blockText + yaml[end..];
        var after = SafeYamlLoader.Load(edited);
        if (!after.Succeeded || after.Document is not JsonObject result) return null;
        var expected = before.DeepClone().AsObject();
        expected.Remove("platform");
        var actual = result.DeepClone().AsObject();
        var written = actual["platform"]?.DeepClone();
        actual.Remove("platform");
        return JsonCanonicalizer.Canonicalize(expected) == JsonCanonicalizer.Canonicalize(actual)
               && JsonCanonicalizer.Canonicalize(written) == JsonCanonicalizer.Canonicalize(block.ToJson())
            ? edited
            : null;
    }

    /// <summary>
    /// The text range of the top-level <c>platform</c> entry: from the start of its key's line to the end of the line its
    /// value ends on (comments after it are kept). (-1, -1) when there is none; null when the file is not a single block mapping.
    /// </summary>
    private static (int Start, int End)? Range(string yaml)
    {
        var parser = new Parser(new StringReader(yaml));
        parser.Consume<StreamStart>();
        parser.Consume<DocumentStart>();
        if (!parser.TryConsume<MappingStart>(out var root) || root.Style == MappingStyle.Flow) return null;
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var key = parser.Consume<Scalar>();
            if (key.Value != "platform")
            {
                parser.SkipThisAndNestedEvents();
                continue;
            }

            var start = (int)key.Start.Index;
            while (start > 0 && yaml[start - 1] != '\n') start--;
            var end = ValueEnd(parser);
            var newline = yaml.IndexOf('\n', end);
            return (start, newline < 0 ? yaml.Length : newline + 1);
        }

        parser.Consume<DocumentEnd>();
        return parser.Accept<DocumentStart>(out _) ? null : (-1, -1);
    }

    /// <summary>
    /// Where a value's text ends: after its last scalar or flow-collection end. Block collections end where the next
    /// token starts (possibly after comment lines), which is not part of the value.
    /// </summary>
    private static int ValueEnd(IParser parser)
    {
        var end = 0;
        var depth = 0;
        var flow = new Stack<bool>();
        do
        {
            var e = parser.Consume<ParsingEvent>();
            switch (e)
            {
                case Scalar or AnchorAlias:
                    end = Math.Max(end, (int)e.End.Index);
                    break;
                case MappingStart m:
                    flow.Push(m.Style == MappingStyle.Flow);
                    depth++;
                    break;
                case SequenceStart s:
                    flow.Push(s.Style == SequenceStyle.Flow);
                    depth++;
                    break;
                case MappingEnd or SequenceEnd:
                    if (flow.Pop()) end = Math.Max(end, (int)e.End.Index);
                    depth--;
                    break;
            }
        }
        while (depth > 0);

        return end;
    }
}
