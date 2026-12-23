using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace McpSentinel.Evaluation.Json;

/// <summary>Comparison options of docs/EVALUATION-SPEC.md §7.1.</summary>
public sealed record CompareOptions
{
    public bool IgnoreCase { get; init; }

    /// <summary>"invariant" (default) or a culture name such as "tr-TR" (dotted/dotless I).</summary>
    public string Culture { get; init; } = "invariant";

    /// <summary>Compare as if Turkish letters had no marks (ç ğ ı İ ö ş ü); casing is then the invariant culture's.</summary>
    public bool FoldTurkish { get; init; }

    public bool Trim { get; init; }
    public double NumericTolerance { get; init; }
    public bool Subset { get; init; }
    public bool UnorderedArrays { get; init; }

    public static CompareOptions Default { get; } = new();

    public static CompareOptions From(JsonNode? node)
    {
        if (node is not JsonObject o) return Default;
        return new CompareOptions
        {
            IgnoreCase = o["ignoreCase"]?.GetValue<bool>() ?? false,
            Culture = o["culture"]?.GetValue<string>() ?? "invariant",
            FoldTurkish = o["foldTurkish"]?.GetValue<bool>() ?? false,
            Trim = o["trim"]?.GetValue<bool>() ?? false,
            NumericTolerance = o["numericTolerance"]?.GetValue<double>() ?? 0,
            Subset = o["subset"]?.GetValue<bool>() ?? false,
            UnorderedArrays = o["unorderedArrays"]?.GetValue<bool>() ?? false,
        };
    }

    internal CultureInfo CultureInfo => FoldTurkish || Culture == "invariant" ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo(Culture);
}

/// <summary>JSON semantic comparison: key order ignored, numbers by value, configurable string and array semantics.</summary>
public static class JsonComparer
{
    public static bool AreEqual(JsonNode? expected, JsonNode? actual, CompareOptions? options = null)
    {
        options ??= CompareOptions.Default;
        switch (expected)
        {
            case null:
                return actual is null || (actual is JsonValue nv && nv.GetValueKind() == JsonValueKind.Null);
            case JsonObject eo:
                if (actual is not JsonObject ao) return false;
                if (!options.Subset && eo.Count != ao.Count) return false;
                foreach (var (key, value) in eo)
                {
                    if (!ao.TryGetPropertyValue(key, out var av)) return false;
                    if (!AreEqual(value, av, options)) return false;
                }

                return true;
            case JsonArray ea:
                if (actual is not JsonArray aa) return false;
                if (!options.Subset && ea.Count != aa.Count) return false;
                if (options.UnorderedArrays || options.Subset) return MultisetContains(aa, ea, options);
                for (var i = 0; i < ea.Count; i++)
                    if (!AreEqual(ea[i], aa[i], options)) return false;
                return true;
            case JsonValue ev:
                return actual is JsonValue av2 && ValuesEqual(ev, av2, options);
            default:
                return false;
        }
    }

    /// <summary>String contains substring, array contains an equal element, object contains a deep subset.</summary>
    public static bool Contains(JsonNode? container, JsonNode? expected, CompareOptions? options = null)
    {
        options ??= CompareOptions.Default;
        switch (container)
        {
            case JsonValue cv when cv.GetValueKind() == JsonValueKind.String && expected is JsonValue ev && ev.GetValueKind() == JsonValueKind.String:
                return StringContains(cv.GetValue<string>(), ev.GetValue<string>(), options);
            case JsonArray ca:
                return ca.Any(item => AreEqual(expected, item, options) || (expected is JsonObject && AreEqual(expected, item, options with { Subset = true })));
            case JsonObject:
                return AreEqual(expected, container, options with { Subset = true });
            default:
                return AreEqual(expected, container, options);
        }
    }

    public static bool StringContains(string haystack, string needle, CompareOptions options)
    {
        if (options.Trim) { haystack = haystack.Trim(); needle = needle.Trim(); }
        if (options.FoldTurkish) { haystack = TextRules.Fold(haystack); needle = TextRules.Fold(needle); }
        var compare = options.CultureInfo.CompareInfo;
        return compare.IndexOf(haystack, needle, options.IgnoreCase ? CompareOptions_IgnoreCase : System.Globalization.CompareOptions.Ordinal) >= 0;
    }

    private const System.Globalization.CompareOptions CompareOptions_IgnoreCase = System.Globalization.CompareOptions.IgnoreCase;

    private static bool MultisetContains(JsonArray actual, JsonArray expected, CompareOptions options)
    {
        var used = new bool[actual.Count];
        foreach (var e in expected)
        {
            var found = false;
            for (var i = 0; i < actual.Count; i++)
            {
                if (used[i] || !AreEqual(e, actual[i], options)) continue;
                used[i] = true;
                found = true;
                break;
            }

            if (!found) return false;
        }

        return true;
    }

    private static bool ValuesEqual(JsonValue expected, JsonValue actual, CompareOptions options)
    {
        var ek = expected.GetValueKind();
        var ak = actual.GetValueKind();
        if (ek == JsonValueKind.Number && ak == JsonValueKind.Number)
        {
            var e = double.Parse(expected.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
            var a = double.Parse(actual.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
            return Math.Abs(e - a) <= options.NumericTolerance || e.Equals(a);
        }

        if (ek == JsonValueKind.String && ak == JsonValueKind.String)
        {
            var e = expected.GetValue<string>();
            var a = actual.GetValue<string>();
            if (options.Trim) { e = e.Trim(); a = a.Trim(); }
            if (options.FoldTurkish) { e = TextRules.Fold(e); a = TextRules.Fold(a); }
            return options.IgnoreCase
                ? string.Compare(e, a, options.CultureInfo, System.Globalization.CompareOptions.IgnoreCase) == 0
                : string.Equals(e, a, StringComparison.Ordinal);
        }

        // true/false/null
        return ek == ak && (ek is JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null);
    }
}

/// <summary>Argument matchers used by stubs and sequence assertions: equals | in | matches | exists | subset (+ ignoreCase).</summary>
public static class Matcher
{
    public static bool Matches(JsonObject matcher, JsonNode? value, bool present)
    {
        var options = new CompareOptions { IgnoreCase = matcher["ignoreCase"]?.GetValue<bool>() ?? false };
        if (matcher["exists"] is JsonValue ex && ex.GetValue<bool>() != present) return false;
        if (matcher.ContainsKey("equals") && (!present || !JsonComparer.AreEqual(matcher["equals"], value, options))) return false;
        if (matcher["in"] is JsonArray options2 && (!present || !options2.Any(o => JsonComparer.AreEqual(o, value, options)))) return false;
        if (matcher["matches"] is JsonValue pattern)
        {
            if (!present || value is not JsonValue sv || sv.GetValueKind() != JsonValueKind.String) return false;
            var regexOptions = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | (options.IgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
            if (!Regex.IsMatch(sv.GetValue<string>(), pattern.GetValue<string>(), regexOptions, TimeSpan.FromSeconds(1))) return false;
        }

        if (matcher["subset"] is JsonObject subset && (!present || !JsonComparer.AreEqual(subset, value, options with { Subset = true }))) return false;
        return true;
    }

    /// <summary>All argument matchers hold for the given arguments object.</summary>
    public static bool MatchesArguments(IReadOnlyDictionary<string, JsonObject>? matchers, JsonObject arguments)
    {
        if (matchers is null) return true;
        foreach (var (name, matcher) in matchers)
        {
            var present = arguments.TryGetPropertyValue(name, out var value);
            if (!Matches(matcher, value, present)) return false;
        }

        return true;
    }
}
