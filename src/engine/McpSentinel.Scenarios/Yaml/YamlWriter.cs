using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using McpSentinel.Scenarios.Json;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace McpSentinel.Scenarios.Yaml;

/// <summary>
/// Writes a JSON document as readable YAML (generated scenarios). Strings are quoted whenever a plain scalar could be
/// read back as something else ("18", "true", "null", "1e3", ": x"), and every output is re-read with
/// <see cref="SafeYamlLoader"/> and compared canonically: a file the engine would read differently is never written.
/// </summary>
public static partial class YamlWriter
{
    public static string Write(JsonNode document, string? headerComment = null)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        if (headerComment is not null)
            foreach (var line in headerComment.Split('\n')) writer.WriteLine("# " + line.TrimEnd());
        var emitter = new Emitter(writer, new EmitterSettings().WithBestIndent(2).WithBestWidth(120));
        emitter.Emit(new StreamStart());
        emitter.Emit(new DocumentStart(null, null, isImplicit: true));
        Emit(emitter, document);
        emitter.Emit(new DocumentEnd(isImplicit: true));
        emitter.Emit(new StreamEnd());
        var yaml = writer.ToString();

        var back = SafeYamlLoader.Load(yaml);
        if (!back.Succeeded || back.Document is null || JsonCanonicalizer.Canonicalize(back.Document) != JsonCanonicalizer.Canonicalize(document))
            throw new InvalidOperationException("YAML output does not read back to the same document: " + string.Join("; ", back.Issues));
        return yaml;
    }

    private static void Emit(IEmitter e, JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                e.Emit(new MappingStart(null, null, isImplicit: true, MappingStyle.Block));
                foreach (var (key, value) in o)
                {
                    EmitString(e, key);
                    Emit(e, value);
                }

                e.Emit(new MappingEnd());
                break;
            case JsonArray a:
                // Short arrays of scalars read best inline: tags: [generated, inventory]
                var flow = a.Count <= 8 && a.All(x => x is JsonValue v && v.GetValueKind() != JsonValueKind.String || x is JsonValue s && s.GetValue<string>().Length < 40);
                e.Emit(new SequenceStart(null, null, isImplicit: true, flow ? SequenceStyle.Flow : SequenceStyle.Block));
                foreach (var item in a) Emit(e, item);
                e.Emit(new SequenceEnd());
                break;
            case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                EmitString(e, v.GetValue<string>());
                break;
            case JsonValue v:
                e.Emit(new Scalar(null, null, v.ToJsonString(), ScalarStyle.Plain, isPlainImplicit: true, isQuotedImplicit: false));
                break;
            default:
                e.Emit(new Scalar(null, null, "null", ScalarStyle.Plain, isPlainImplicit: true, isQuotedImplicit: false));
                break;
        }
    }

    private static void EmitString(IEmitter e, string s)
    {
        var style = s.Contains('\n', StringComparison.Ordinal) ? ScalarStyle.Literal
            : SafePlain().IsMatch(s) && !Reserved.Contains(s.ToLowerInvariant()) ? ScalarStyle.Plain
            : ScalarStyle.DoubleQuoted;
        e.Emit(new Scalar(null, null, s, style, isPlainImplicit: style == ScalarStyle.Plain, isQuotedImplicit: style != ScalarStyle.Plain));
    }

    private static readonly HashSet<string> Reserved = ["true", "false", "null", "yes", "no", "on", "off", "y", "n", "~", ".inf", ".nan"];

    /// <summary>Starts with a letter, no characters with YAML meaning, not number-like.</summary>
    [GeneratedRegex(@"^[A-Za-z]([A-Za-z0-9_./ -]*[A-Za-z0-9_./-])?$")]
    private static partial Regex SafePlain();
}
