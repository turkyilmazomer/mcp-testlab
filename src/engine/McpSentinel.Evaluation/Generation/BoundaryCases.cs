using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Evaluation.Generation;

/// <summary>One deterministic test input derived from a tool's input schema.</summary>
/// <param name="Kind">boundary (limits) or error-handling (input the schema forbids).</param>
/// <param name="ExpectValid">Whether the schema accepts the arguments.</param>
public sealed record BoundaryCase(string Tool, string Id, string Kind, string Description, JsonObject Arguments, bool ExpectValid);

public sealed record BoundaryPlan(IReadOnlyList<BoundaryCase> Cases, IReadOnlyList<string> Notes);

/// <summary>
/// Boundary values are computed from schemas, never invented (EVALUATION-SPEC §10 step 3): minimum/maximum ± 1, length
/// limits, values outside an enum, omitted required properties, wrong types, unexpected properties. Every case starts from
/// a valid base: values from existing scenarios first (real domain values such as SKUs), else values the schema implies.
/// </summary>
public static partial class BoundaryCases
{
    public static BoundaryPlan For(ToolDefinition tool, JsonObject? knownGoodArguments)
    {
        var notes = new List<string>();
        var schema = tool.InputSchema as JsonObject ?? [];
        var properties = schema["properties"] as JsonObject ?? [];
        var required = (schema["required"] as JsonArray ?? []).Select(r => r?.GetValue<string>()).OfType<string>().ToList();

        var baseArgs = new JsonObject();
        foreach (var name in required)
        {
            var value = knownGoodArguments?[name]?.DeepClone() ?? SampleValue(properties[name] as JsonObject);
            if (value is null)
            {
                notes.Add($"{tool.Name}: no valid value for required '{name}' ({Describe(properties[name] as JsonObject)}) — add a scenario that calls {tool.Name} so its arguments can be reused");
                return new BoundaryPlan([], notes);
            }

            baseArgs[name] = value;
        }

        var cases = new List<BoundaryCase>();
        void Add(string id, string kind, string description, Action<JsonObject> change, bool valid)
        {
            var args = (JsonObject)baseArgs.DeepClone();
            change(args);
            cases.Add(new BoundaryCase(tool.Name, Sanitize(id), kind, description, args, valid));
        }

        foreach (var (name, node) in properties)
        {
            if (node is not JsonObject p) continue;
            var type = TypeOf(p);
            switch (type)
            {
                case "integer" or "number":
                    if (Number(p["minimum"]) is { } min)
                    {
                        Add($"{name}-at-minimum", "boundary", $"{name} = minimum ({F(min)})", a => a[name] = Num(min, type), true);
                        Add($"{name}-below-minimum", "boundary", $"{name} = minimum − 1 ({F(min - 1)})", a => a[name] = Num(min - 1, type), false);
                    }

                    if (Number(p["maximum"]) is { } max)
                    {
                        Add($"{name}-at-maximum", "boundary", $"{name} = maximum ({F(max)})", a => a[name] = Num(max, type), true);
                        Add($"{name}-above-maximum", "boundary", $"{name} = maximum + 1 ({F(max + 1)})", a => a[name] = Num(max + 1, type), false);
                    }

                    if (Number(p["exclusiveMinimum"]) is { } emin)
                        Add($"{name}-at-exclusive-minimum", "boundary", $"{name} = exclusiveMinimum ({F(emin)})", a => a[name] = Num(emin, type), false);
                    if (Number(p["exclusiveMaximum"]) is { } emax)
                        Add($"{name}-at-exclusive-maximum", "boundary", $"{name} = exclusiveMaximum ({F(emax)})", a => a[name] = Num(emax, type), false);
                    break;

                case "string" when p["pattern"] is null && p["enum"] is null && p["format"] is null:
                    // Length cases only where any string of that length is otherwise valid.
                    if (Number(p["minLength"]) is { } minLen && minLen > 0)
                    {
                        Add($"{name}-at-min-length", "boundary", $"{name} has minLength ({F(minLen)}) characters", a => a[name] = new string('x', (int)minLen), true);
                        Add($"{name}-below-min-length", "boundary", $"{name} has minLength − 1 characters", a => a[name] = new string('x', (int)minLen - 1), false);
                    }

                    if (Number(p["maxLength"]) is { } maxLen && maxLen < 10_000)
                    {
                        Add($"{name}-at-max-length", "boundary", $"{name} has maxLength ({F(maxLen)}) characters", a => a[name] = new string('x', (int)maxLen), true);
                        Add($"{name}-above-max-length", "boundary", $"{name} has maxLength + 1 characters", a => a[name] = new string('x', (int)maxLen + 1), false);
                    }

                    break;

                case "string" when p["pattern"] is not null && (p["minLength"] is not null || p["maxLength"] is not null):
                    notes.Add($"{tool.Name}: length limits of '{name}' not exercised — values must also match its pattern");
                    break;
            }

            if (p["enum"] is JsonArray values && values.All(v => v is JsonValue sv && sv.GetValueKind() == JsonValueKind.String))
                Add($"{name}-not-in-enum", "error-handling", $"{name} outside its enum ({string.Join(", ", values.Take(5).Select(v => v!.GetValue<string>()))})", a => a[name] = "__not_in_enum__", false);
            if (WrongType(type) is { } wrong)
                Add($"{name}-wrong-type", "error-handling", $"{name} given a {Kind(wrong)} instead of a {type}", a => a[name] = wrong, false);
        }

        foreach (var name in required)
            Add($"{name}-missing", "error-handling", $"required '{name}' omitted", a => a.Remove(name), false);
        if (schema["additionalProperties"] is JsonValue ap && ap.GetValueKind() == JsonValueKind.False)
            Add("unexpected-property", "error-handling", "a property the schema does not allow", a => a["__unexpected__"] = 1, false);

        var nested = properties.Where(p => TypeOf(p.Value) is "object" or "array").Select(p => p.Key).ToList();
        if (nested.Count > 0) notes.Add($"{tool.Name}: nested limits inside {string.Join(", ", nested)} are not exercised (top-level properties only)");
        return new BoundaryPlan(cases, notes);
    }

    /// <summary>
    /// A property's JSON type. <c>type</c> may be a list (<c>["string", "null"]</c>, what schema generators write for a
    /// nullable value): the first type other than null counts. Reading it as a plain string threw and ended the whole
    /// generation request for one such property anywhere in the catalog.
    /// </summary>
    public static string? TypeOf(JsonNode? property) => (property as JsonObject)?["type"] switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonArray a => a.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).FirstOrDefault(s => s is not null and not "null"),
        _ => null,
    };

    /// <summary>A value the schema accepts, or null when it cannot be derived (e.g. a pattern without an example).</summary>
    public static JsonNode? SampleValue(JsonObject? p)
    {
        if (p is null) return null;
        if (p["const"] is { } c) return c.DeepClone();
        if (p["default"] is { } d) return d.DeepClone();
        if (p["examples"] is JsonArray { Count: > 0 } ex) return ex[0]!.DeepClone();
        if (p["enum"] is JsonArray { Count: > 0 } en) return en[0]!.DeepClone();
        switch (TypeOf(p))
        {
            case "integer" or "number":
                var min = Number(p["minimum"]) ?? (Number(p["exclusiveMinimum"]) is { } e ? e + 1 : null);
                var max = Number(p["maximum"]) ?? (Number(p["exclusiveMaximum"]) is { } x ? x - 1 : null);
                var v = min ?? (max is { } m && m < 1 ? m : 1);
                return Num(v, p["type"]!.GetValue<string>());
            case "boolean":
                return false;
            case "string":
                if (p["pattern"] is not null) return null;
                return p["format"]?.GetValue<string>() switch
                {
                    "date" => "2026-01-15",
                    "date-time" => "2026-01-15T10:00:00Z",
                    "email" => "test.user@example.com",
                    "uuid" => "00000000-0000-4000-8000-000000000001",
                    "uri" => "https://example.com/item",
                    null => new string('x', Math.Max(1, (int)(Number(p["minLength"]) ?? 4))),
                    _ => null,
                };
            case "array":
                var count = (int)(Number(p["minItems"]) ?? 0);
                if (count == 0) return new JsonArray();
                var item = SampleValue(p["items"] as JsonObject);
                return item is null ? null : new JsonArray([.. Enumerable.Range(0, count).Select(_ => item.DeepClone())]);
            case "object":
                var o = new JsonObject();
                var props = p["properties"] as JsonObject ?? [];
                foreach (var r in (p["required"] as JsonArray ?? []).Select(x => x?.GetValue<string>()).OfType<string>())
                {
                    var value = SampleValue(props[r] as JsonObject);
                    if (value is null) return null;
                    o[r] = value;
                }

                return o;
            default:
                return null;
        }
    }

    private static JsonNode? WrongType(string? type) => type switch
    {
        "string" => JsonValue.Create(12345),
        "integer" or "number" => JsonValue.Create("not-a-number"),
        "boolean" => JsonValue.Create("yes"),
        "array" => new JsonObject { ["unexpected"] = true },
        "object" => JsonValue.Create("not-an-object"),
        _ => null,
    };

    private static string Kind(JsonNode n) => n switch { JsonObject => "object", JsonValue v when v.GetValueKind() == JsonValueKind.String => "string", _ => "number" };

    private static double? Number(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

    private static JsonNode Num(double v, string? type) =>
        type == "integer" || v == Math.Floor(v) ? JsonValue.Create((long)Math.Round(v)) : JsonValue.Create(v);

    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Describe(JsonObject? p) =>
        p is null ? "no schema" : p["pattern"] is { } pattern ? $"pattern {pattern}" : $"type {p["type"]?.ToString() ?? "unspecified"}";

    public static string Sanitize(string id)
    {
        var s = Unsafe().Replace(id, "-").Trim('-', '.', '_');
        if (s.Length == 0 || !char.IsAsciiLetterOrDigit(s[0])) s = "c" + s;
        return s.Length > 64 ? s[..64] : s;
    }

    [GeneratedRegex("[^A-Za-z0-9._-]+")]
    private static partial Regex Unsafe();
}

/// <summary>Turns boundary cases into functional scenario documents (JSON data model of the scenario format).</summary>
public static class DeterministicDrafts
{
    /// <summary>One scenario per tool and kind; every step continues on error so one surprise does not hide the rest.</summary>
    public static IEnumerable<JsonObject> Scenarios(string server, string keyPrefix, IReadOnlyList<BoundaryCase> cases, JsonObject provenance, string? language = null) =>
        cases.GroupBy(c => (c.Tool, c.Kind)).Select(g =>
        {
            var (tool, kind) = g.Key;
            var steps = new JsonArray();
            foreach (var c in g)
            {
                steps.Add(new JsonObject
                {
                    ["id"] = c.Id,
                    ["call"] = tool,
                    ["arguments"] = c.Arguments.DeepClone(),
                    ["continueOnError"] = true,
                    ["assertions"] = new JsonArray(new JsonObject
                    {
                        ["id"] = BoundaryCases.Sanitize(c.Id + (c.ExpectValid ? "-accepted" : "-rejected")),
                        ["type"] = c.ExpectValid ? "execution-succeeded" : "execution-failed",
                        ["description"] = (language == "tr"
                            ? (c.ExpectValid ? "Şema bu girdiye izin veriyor: " : "Şema bu girdiyi yasaklıyor: ")
                            : (c.ExpectValid ? "The schema allows this input: " : "The schema forbids this input: ")) + c.Description,
                        ["confirmed"] = false,
                    }),
                });
            }

            return new JsonObject
            {
                ["apiVersion"] = "sentinel/v1",
                ["kind"] = "Scenario",
                ["metadata"] = new JsonObject
                {
                    ["key"] = DraftKeys.Key(keyPrefix, tool, kind),
                    ["title"] = language == "tr"
                        ? $"{tool}: {(kind == "boundary" ? "sınır değerleri" : "geçersiz girdi denetimi")} (girdi şemasından üretildi)"
                        : $"{tool}: {(kind == "boundary" ? "boundary values" : "invalid input handling")} (generated from the input schema)",
                    ["description"] = language == "tr"
                        ? "Aracın girdi şemasından hesaplanan durumlar. Sunucunun her birini kabul mü yoksa ret mi etmesi gerektiği şemanın iddiasıdır: her beklentiyi onaylayın ya da düzeltin."
                        : "Deterministic cases computed from the tool's input schema. Whether the server must accept or reject each one is the schema's claim: confirm or correct every expectation.",
                    ["category"] = "functional",
                    ["type"] = kind,
                    ["tags"] = new JsonArray("generated", kind),
                    ["priority"] = "medium",
                },
                ["x-generation"] = provenance.DeepClone(),
                ["spec"] = new JsonObject { ["server"] = server, ["steps"] = steps },
            };
        });
}

public static partial class DraftKeys
{
    public static string Key(string prefix, string tool, string kind, int? n = null)
    {
        var raw = $"{prefix}.{tool}.{kind}{(n is { } i ? "-" + i.ToString(CultureInfo.InvariantCulture) : "")}".ToLowerInvariant();
        var s = KeyUnsafe().Replace(raw, "-").Trim('-', '.', '_');
        return s.Length > 128 ? s[..128] : s;
    }

    [GeneratedRegex("[^a-z0-9._-]+")]
    private static partial Regex KeyUnsafe();
}
