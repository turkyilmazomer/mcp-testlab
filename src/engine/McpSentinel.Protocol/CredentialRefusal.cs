using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace McpSentinel.Protocol;

/// <summary>
/// Tells "the server refused who we are" from every other failure. It is read from the wire: HTTP 401 or 403, whatever
/// the body says, or a JSON-RPC error code the environment names (a server may answer HTTP 200).
/// </summary>
internal static class CredentialRefusal
{
    /// <summary>What the server answered, e.g. <c>HTTP 401, error -32001: …</c>; null when the credentials were not the problem.</summary>
    public static string? Find(IEnumerable<ProtocolRecord> records, IReadOnlyList<int> codes, JsonObject? answer = null, bool onlyPost = false)
    {
        int? status = null;
        foreach (var record in records.Where(r => !r.Outgoing))
        {
            var json = Parse(record.Text);
            if (record.Layer == "http" && json?["status"]?.GetValue<int>() is 401 or 403)
            {
                // During a session the client may also open a GET stream of its own; its refusal is not the request's.
                if (!onlyPost || json!["method"]?.ToString() == "POST") status = json!["status"]!.GetValue<int>();
            }
            else if (record.Layer != "http" && Code(json) is { } c && codes.Contains(c)) answer ??= json;
        }

        var code = Code(answer);
        if (status is null && (code is null || !codes.Contains(code.Value))) return null;
        var parts = new List<string>();
        if (status is { } s) parts.Add($"HTTP {s.ToString(CultureInfo.InvariantCulture)}");
        if (code is { } n) parts.Add($"error {n.ToString(CultureInfo.InvariantCulture)}: {answer!["error"]!["message"]}");
        return string.Join(", ", parts);
    }

    private static int? Code(JsonObject? message) =>
        message?["error"] is JsonObject e && e["code"] is JsonValue v && v.TryGetValue<int>(out var code) ? code : null;

    private static JsonObject? Parse(string text)
    {
        try { return JsonNode.Parse(text) as JsonObject; }
        catch (JsonException) { return null; }
    }
}
