using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace McpSentinel.Evaluation.Masking;

/// <summary>A pattern detector: a named regex, optionally with a checksum validator to cut false positives.</summary>
public sealed record MaskingDetector(string Name, Regex Pattern, Func<string, bool>? Validator = null);

/// <summary>
/// What to mask (docs/SECURITY.md §10, ADR-020). Always on: known secret values and values under sensitive keys.
/// Opt-in: named detectors and project-defined patterns — patterns are configuration, never hard-coded business rules.
/// </summary>
public sealed record MaskingPolicy
{
    public static readonly IReadOnlyList<string> DefaultSensitiveKeys =
        ["authorization", "password", "passwd", "secret", "token", "apikey", "api_key", "api-key", "cookie", "credential", "private_key", "privatekey"];

    /// <summary>Secret values resolved for this run (from <c>${secret:…}</c> references).</summary>
    public IReadOnlyList<string> SecretValues { get; init; } = [];

    /// <summary>Case-insensitive fragments; a JSON property whose name contains one has its value masked.</summary>
    public IReadOnlyList<string> SensitiveKeys { get; init; } = DefaultSensitiveKeys;

    public IReadOnlyList<MaskingDetector> Detectors { get; init; } = [];

    /// <summary>Values shorter than this, found under sensitive keys, are masked in place but not searched for elsewhere (avoids masking e.g. "IST" everywhere).</summary>
    public int MinPropagatedLength { get; init; } = 4;

    /// <summary>Identifies the rule set in reports (docs/DOMAIN-MODEL.md §7: part of the manifest).</summary>
    public string RuleSetId => $"keys[{SensitiveKeys.Count}]+detectors[{string.Join(",", Detectors.Select(d => d.Name))}]+secrets";

    /// <summary>Built-in detectors that a project can enable by name.</summary>
    public static MaskingDetector BuiltIn(string name) => name switch
    {
        "email" => new("email", EmailRegex()),
        "payment-card" => new("payment-card", CardRegex(), v => Luhn(Regex.Replace(v, "[ -]", ""))),
        "tr-national-id" => new("tr-national-id", TrNationalIdRegex(), TrNationalIdChecksum),
        "iban" => new("iban", IbanRegex()),
        "phone" => new("phone", PhoneRegex(), v => v.Count(char.IsAsciiDigit) is >= 10 and <= 15 && !IsoDateRegex().IsMatch(v)),
        _ => throw new ArgumentException($"Unknown built-in masking detector '{name}' (available: email, payment-card, tr-national-id, iban, phone).", nameof(name)),
    };

    private static Regex EmailRegex() => new(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    private static Regex CardRegex() => new(@"\b(?:\d[ -]?){13,19}\b", RegexOptions.NonBacktracking);

    private static Regex TrNationalIdRegex() => new(@"\b[1-9][0-9]{10}\b", RegexOptions.NonBacktracking);

    private static Regex IbanRegex() => new(@"\b[A-Z]{2}[0-9]{2}(?:[ ]?[A-Z0-9]{4}){3,7}(?:[ ]?[A-Z0-9]{1,4})?\b", RegexOptions.NonBacktracking);

    /// <summary>A date is digits and dashes too: "2026-12-28", or with the hour behind it.</summary>
    private static Regex IsoDateRegex() => new(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}( |$)", RegexOptions.NonBacktracking);

    private static Regex PhoneRegex() => new(@"\+?\b[0-9][0-9 ()-]{8,}[0-9]\b", RegexOptions.NonBacktracking);   // no lookarounds: this engine refuses them

    private static bool Luhn(string digits)
    {
        if (digits.Length is < 13 or > 19 || !digits.All(char.IsAsciiDigit)) return false;
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[digits.Length - 1 - i] - '0';
            if (i % 2 == 1) { d *= 2; if (d > 9) d -= 9; }
            sum += d;
        }

        return sum % 10 == 0;
    }

    /// <summary>Checksum of the 11-digit national identification number (public algorithm; reduces false positives).</summary>
    private static bool TrNationalIdChecksum(string v)
    {
        if (v.Length != 11 || v[0] == '0' || !v.All(char.IsAsciiDigit)) return false;
        var d = v.Select(c => c - '0').ToArray();
        var odd = d[0] + d[2] + d[4] + d[6] + d[8];
        var even = d[1] + d[3] + d[5] + d[7];
        return ((odd * 7 - even) % 10 + 10) % 10 == d[9] && d.Take(10).Sum() % 10 == d[10];
    }
}

/// <summary>
/// Masks sensitive data in JSON documents (run reports, traces). Two passes: (1) collect sensitive values from content
/// regions, (2) replace them everywhere in the masked regions — so an assertion message quoting a password is masked too.
/// Placeholders carry a keyed hash: equal values stay equal within a run, but cannot be compared across runs.
/// </summary>
public sealed class Masker
{
    private readonly MaskingPolicy _policy;
    private readonly byte[] _key;
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);   // value → kind

    public Masker(MaskingPolicy policy, byte[]? key = null)
    {
        _policy = policy;
        _key = key ?? RandomNumberGenerator.GetBytes(32);
        foreach (var secret in policy.SecretValues.Where(s => !string.IsNullOrEmpty(s)))
        {
            Collect(secret, "secret");
            Collect(Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)), "secret");
            Collect(Uri.EscapeDataString(secret), "secret");
        }
    }

    public int MaskedValues => _values.Count;

    /// <summary>Phase 1: learn sensitive values present in a content node (sensitive keys + detectors).</summary>
    public void Learn(JsonNode? content)
    {
        switch (content)
        {
            case JsonObject o:
                foreach (var (key, value) in o)
                {
                    // Scalars only, mirroring Mask: an object under a sensitive key is structure (e.g. the JSON Schema
                    // of a "password" property), and learning its leaves would mask words like "string" everywhere.
                    if (IsSensitiveKey(key) && value is JsonValue) CollectLeafValues(value, "key:" + key.ToLowerInvariant());
                    Learn(value);
                }

                break;
            case JsonArray a:
                foreach (var item in a) Learn(item);
                break;
            case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                var s = v.GetValue<string>();
                LearnText(s);
                if (LooksLikeJson(s) && TryParse(s) is { } embedded) Learn(embedded);
                break;
        }
    }

    /// <summary>Phase 2: returns a masked copy of a content node.</summary>
    public JsonNode? Mask(JsonNode? content) => content switch
    {
        JsonObject o => new JsonObject(o.Select(kv => KeyValuePair.Create(kv.Key,
            IsSensitiveKey(kv.Key) && kv.Value is JsonValue ? Placeholder(kv.Value.ToString(), "key:" + kv.Key.ToLowerInvariant()) : Mask(kv.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Mask)]),
        JsonValue v when v.GetValueKind() == JsonValueKind.String => JsonValue.Create(MaskText(v.GetValue<string>())),
        _ => content?.DeepClone(),
    };

    /// <summary>Masks free text, including JSON embedded in text (e.g. recorded protocol messages).</summary>
    public string MaskText(string text)
    {
        if (LooksLikeJson(text) && TryParse(text) is { } json) return Mask(json)!.ToJsonString();
        foreach (var (value, kind) in _values.OrderByDescending(v => v.Key.Length))
        {
            if (text.Contains(value, StringComparison.Ordinal)) text = text.Replace(value, Placeholder(value, kind).ToString(), StringComparison.Ordinal);
        }

        foreach (var d in _policy.Detectors)
        {
            text = d.Pattern.Replace(text, m => d.Validator is null || d.Validator(m.Value) ? Placeholder(m.Value, d.Name).ToString() : m.Value);
        }

        return text;
    }

    private void LearnText(string text)
    {
        foreach (var d in _policy.Detectors)
            foreach (Match m in d.Pattern.Matches(text))
                if (d.Validator is null || d.Validator(m.Value)) Collect(m.Value, d.Name);
    }

    private void CollectLeafValues(JsonNode? node, string kind)
    {
        if (node is not JsonValue v || v.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number)) return;
        var s = v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : v.ToJsonString();
        if (s.Length >= _policy.MinPropagatedLength) Collect(s, kind);
    }

    private void Collect(string value, string kind) => _values.TryAdd(value, kind);

    private bool IsSensitiveKey(string key)
    {
        var k = key.ToLowerInvariant();
        return _policy.SensitiveKeys.Any(f => k.Contains(f, StringComparison.Ordinal));
    }

    private JsonValue Placeholder(string value, string kind)
    {
        var hash = Convert.ToHexStringLower(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(value)))[..8];
        return JsonValue.Create(string.Create(CultureInfo.InvariantCulture, $"[masked:{kind}:{hash}]"));
    }

    private static bool LooksLikeJson(string s) => s.Length > 1 && (s[0] == '{' || s[0] == '[');

    private static JsonNode? TryParse(string s)
    {
        try { return JsonNode.Parse(s); }
        catch (JsonException) { return null; }
    }
}
