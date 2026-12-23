using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using McpSentinel.Scenarios.Diagnostics;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace McpSentinel.Scenarios.Yaml;

/// <summary>Resource limits for untrusted YAML (docs/SCENARIO-FORMAT.md §15, spike S4).</summary>
public sealed record YamlLimits
{
    public int MaxBytes { get; init; } = 1024 * 1024;

    /// <summary>Maximum nesting depth. Enforced while parsing, so deep-nesting inputs are cut off early (S4: the parser is quadratic).</summary>
    public int MaxDepth { get; init; } = 64;

    /// <summary>Maximum number of JSON nodes produced, including nodes produced by expanding aliases (defeats alias bombs).</summary>
    public int MaxNodes { get; init; } = 200_000;

    public static YamlLimits Default { get; } = new();
}

/// <summary>Result of loading YAML: the JSON data model plus positions for diagnostics.</summary>
public sealed record YamlLoadResult(JsonNode? Document, IReadOnlyList<ValidationIssue> Issues, SourceMap SourceMap)
{
    public bool Succeeded => Document is not null && Issues.All(i => i.Severity != IssueSeverity.Error);
}

/// <summary>
/// Converts untrusted YAML 1.2 into the JSON data model using only YamlDotNet's parser event stream — no object
/// deserialization, no type activation. Rejects custom tags, merge keys, duplicate keys, non-scalar keys and multiple
/// documents; resolves plain scalars with the YAML 1.2 core schema (so <c>no</c> stays the string "no").
/// </summary>
public static partial class SafeYamlLoader
{
    public static YamlLoadResult Load(string text, YamlLimits? limits = null)
    {
        limits ??= YamlLimits.Default;
        var issues = new List<ValidationIssue>();
        var map = new SourceMap();

        if (Encoding.UTF8.GetByteCount(text) > limits.MaxBytes)
        {
            issues.Add(new("YAML-SIZE", IssueSeverity.Error, $"Document exceeds the size limit of {limits.MaxBytes} bytes."));
            return new(null, issues, map);
        }

        var reader = new Reader(new Parser(new StringReader(text)), limits, map);
        try
        {
            // Round-trip through JSON so every value is JsonElement-backed, exactly like parsed JSON. Consumers can then
            // use GetValue<int>/<double>/... uniformly (CLR-backed long values would reject GetValue<int>).
            var doc = reader.ReadStream();
            return new(doc is null ? null : JsonNode.Parse(doc.ToJsonString()), issues, map);
        }
        catch (YamlRejectedException ex)
        {
            issues.Add(new(ex.Code, IssueSeverity.Error, ex.Message, ex.Pointer, ex.Line, ex.Column));
        }
        catch (YamlException ex)
        {
            issues.Add(new("YAML-SYNTAX", IssueSeverity.Error, ex.Message.Split('\n')[0], "", (int)ex.Start.Line, (int)ex.Start.Column));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or OverflowException)
        {
            // YamlDotNet throws non-YamlException types for some malformed input; untrusted input must never crash the loader.
            var mark = reader.LastMark;
            issues.Add(new("YAML-SYNTAX", IssueSeverity.Error, $"Malformed YAML near this position: {ex.Message}", "", (int)mark.Line, (int)mark.Column));
        }

        return new(null, issues, map);
    }

    private sealed class YamlRejectedException(string code, string message, string pointer, Mark mark)
        : Exception(message)
    {
        public string Code { get; } = code;
        public string Pointer { get; } = pointer;
        public int Line { get; } = (int)mark.Line;
        public int Column { get; } = (int)mark.Column;
    }

    private sealed class Reader(IParser parser, YamlLimits limits, SourceMap map)
    {
        private readonly Dictionary<string, JsonNode?> _anchors = new(StringComparer.Ordinal);
        private int _nodes;

        /// <summary>Start of the last event read — best available position when the parser fails unexpectedly.</summary>
        public Mark LastMark { get; private set; } = Mark.Empty;

        public JsonNode? ReadStream()
        {
            parser.Consume<StreamStart>();
            if (parser.TryConsume<StreamEnd>(out _)) return null; // empty file
            parser.Consume<DocumentStart>();
            var root = ReadNode("", 1);
            parser.Consume<DocumentEnd>();
            if (!parser.TryConsume<StreamEnd>(out _))
            {
                throw new YamlRejectedException("YAML-MULTIDOC", "Only one YAML document per file is allowed.", "", parser.Current!.Start);
            }

            return root;
        }

        private JsonNode? ReadNode(string pointer, int depth)
        {
            var evt = parser.Current ?? throw new YamlRejectedException("YAML-SYNTAX", "Unexpected end of document.", pointer, Mark.Empty);
            if (depth > limits.MaxDepth)
            {
                throw new YamlRejectedException("YAML-DEPTH-LIMIT", $"Nesting deeper than {limits.MaxDepth} levels.", pointer, evt.Start);
            }

            map.Record(pointer, (int)evt.Start.Line, (int)evt.Start.Column);
            LastMark = evt.Start;

            switch (evt)
            {
                case AnchorAlias alias:
                    parser.MoveNext();
                    if (!_anchors.TryGetValue(alias.Value.Value, out var target))
                    {
                        throw new YamlRejectedException("YAML-SYNTAX", $"Unknown alias '*{alias.Value.Value}'.", pointer, alias.Start);
                    }

                    var copy = target?.DeepClone();
                    Count(copy, pointer, alias.Start);
                    return copy;

                case Scalar scalar:
                    RejectTag(scalar.Tag, pointer, scalar.Start);
                    parser.MoveNext();
                    var value = ResolveScalar(scalar, pointer);
                    Count(1, pointer, scalar.Start);
                    Remember(scalar.Anchor, value);
                    return value;

                case SequenceStart seq:
                    RejectTag(seq.Tag, pointer, seq.Start);
                    parser.MoveNext();
                    Count(1, pointer, seq.Start);
                    var array = new JsonArray();
                    var index = 0;
                    while (!parser.TryConsume<SequenceEnd>(out _))
                    {
                        array.Add(ReadNode($"{pointer}/{index++}", depth + 1));
                    }

                    Remember(seq.Anchor, array);
                    return array;

                case MappingStart mapStart:
                    RejectTag(mapStart.Tag, pointer, mapStart.Start);
                    parser.MoveNext();
                    Count(1, pointer, mapStart.Start);
                    var obj = new JsonObject();
                    while (!parser.TryConsume<MappingEnd>(out _))
                    {
                        if (parser.Current is not Scalar keyEvent)
                        {
                            throw new YamlRejectedException("YAML-KEY", "Mapping keys must be plain scalars.", pointer, parser.Current!.Start);
                        }

                        RejectTag(keyEvent.Tag, pointer, keyEvent.Start);
                        parser.MoveNext();
                        var key = keyEvent.Value;
                        var childPointer = $"{pointer}/{EscapePointer(key)}";
                        if (key == "<<" && keyEvent.Style == ScalarStyle.Plain)
                        {
                            throw new YamlRejectedException("YAML-MERGE-KEY", "Merge keys ('<<') are not supported.", childPointer, keyEvent.Start);
                        }

                        if (obj.ContainsKey(key))
                        {
                            throw new YamlRejectedException("YAML-DUPLICATE-KEY", $"Duplicate key '{key}'.", childPointer, keyEvent.Start);
                        }

                        map.Record(childPointer, (int)keyEvent.Start.Line, (int)keyEvent.Start.Column);
                        obj[key] = ReadNode(childPointer, depth + 1);
                    }

                    Remember(mapStart.Anchor, obj);
                    return obj;

                default:
                    throw new YamlRejectedException("YAML-SYNTAX", $"Unexpected YAML event {evt.GetType().Name}.", pointer, evt.Start);
            }
        }

        private void Remember(AnchorName anchor, JsonNode? node)
        {
            if (!anchor.IsEmpty) _anchors[anchor.Value] = node;
        }

        private void Count(JsonNode? node, string pointer, Mark mark) => Count(CountNodes(node), pointer, mark);

        private void Count(int n, string pointer, Mark mark)
        {
            _nodes += n;
            if (_nodes > limits.MaxNodes)
            {
                throw new YamlRejectedException("YAML-NODE-LIMIT", $"Document expands to more than {limits.MaxNodes} nodes (alias expansion included).", pointer, mark);
            }
        }

        private static int CountNodes(JsonNode? node) => node switch
        {
            JsonObject o => 1 + o.Sum(kv => CountNodes(kv.Value)),
            JsonArray a => 1 + a.Sum(CountNodes),
            _ => 1,
        };

        private static void RejectTag(TagName tag, string pointer, Mark mark)
        {
            if (!tag.IsEmpty && !tag.IsNonSpecific)
            {
                throw new YamlRejectedException("YAML-TAG", $"Explicit YAML tags are not allowed ('{tag.Value}').", pointer, mark);
            }
        }

        private static JsonNode? ResolveScalar(Scalar scalar, string pointer)
        {
            var v = scalar.Value;
            if (scalar.Style != ScalarStyle.Plain) return JsonValue.Create(v);

            // YAML 1.2 core schema
            if (v is "" or "~" or "null" or "Null" or "NULL") return null;
            if (v is "true" or "True" or "TRUE") return JsonValue.Create(true);
            if (v is "false" or "False" or "FALSE") return JsonValue.Create(false);
            if (IntRegex().IsMatch(v))
            {
                // Integers beyond Int64 stay exact as raw JSON numbers (decimal would overflow above ~7.9e28).
                return long.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)
                    ? JsonValue.Create(l)
                    : JsonNode.Parse(v.TrimStart('+'));
            }

            if (v.StartsWith("0x", StringComparison.Ordinal) && HexRegex().IsMatch(v))
                return JsonValue.Create(Convert.ToInt64(v[2..], 16));
            if (v.StartsWith("0o", StringComparison.Ordinal) && OctRegex().IsMatch(v))
                return JsonValue.Create(Convert.ToInt64(v[2..], 8));
            if (FloatRegex().IsMatch(v))
            {
                return JsonValue.Create(double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture));
            }

            if (SpecialFloatRegex().IsMatch(v))
            {
                throw new YamlRejectedException("YAML-NUMBER", $"'{v}' (infinity/NaN) cannot be represented in JSON.", pointer, scalar.Start);
            }

            return JsonValue.Create(v);
        }

        private static string EscapePointer(string key) => key.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"^[-+]?[0-9]+$")]
    private static partial Regex IntRegex();

    [GeneratedRegex(@"^0x[0-9a-fA-F]+$")]
    private static partial Regex HexRegex();

    [GeneratedRegex(@"^0o[0-7]+$")]
    private static partial Regex OctRegex();

    [GeneratedRegex(@"^[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?$")]
    private static partial Regex FloatRegex();

    [GeneratedRegex(@"^[-+]?\.(inf|Inf|INF)$|^\.(nan|NaN|NAN)$")]
    private static partial Regex SpecialFloatRegex();
}
