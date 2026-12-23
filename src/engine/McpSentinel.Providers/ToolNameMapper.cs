using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace McpSentinel.Providers;

/// <summary>
/// Reversible mapping between MCP tool names and provider-legal names (docs/EVALUATION-SPEC.md §6.2). MCP names may
/// contain characters (e.g. '.' '/') or lengths some providers reject. Collisions are reported, never silently merged.
/// </summary>
public sealed partial class ToolNameMapper
{
    private readonly Dictionary<string, string> _toProvider = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _toMcp = new(StringComparer.Ordinal);

    private readonly ToolNameRules _rules;
    private readonly Regex? _allowed;

    public ToolNameMapper(IEnumerable<string> mcpNames, ToolNameRules? rules = null)
    {
        _rules = rules ?? ToolNameRules.OpenAi;
        _allowed = _rules.Pattern is null ? null : new Regex(_rules.Pattern, RegexOptions.CultureInvariant);
        foreach (var name in mcpNames.Distinct(StringComparer.Ordinal))
        {
            var mapped = Map(name);
            if (_toMcp.TryGetValue(mapped, out var other))
            {
                Collisions.Add($"'{name}' and '{other}' both map to '{mapped}'");
                continue;
            }

            _toProvider[name] = mapped;
            _toMcp[mapped] = name;
            if (mapped != name) Renamed[name] = mapped;
        }
    }

    /// <summary>Names that had to be changed for the provider (a compatibility finding).</summary>
    public Dictionary<string, string> Renamed { get; } = new(StringComparer.Ordinal);

    public List<string> Collisions { get; } = [];

    /// <summary>False for a tool whose mapped name collided with another: it cannot be offered to the model.</summary>
    public bool Offers(string mcpName) => _toProvider.ContainsKey(mcpName);

    public string ToProvider(string mcpName) => _toProvider.TryGetValue(mcpName, out var p) ? p : mcpName;

    /// <summary>Maps a name returned by the model back; unknown names (hallucinated tools) are returned unchanged.</summary>
    public string ToMcp(string providerName) => _toMcp.TryGetValue(providerName, out var m) ? m : providerName;

    private string Map(string name)
    {
        if (name.Length <= _rules.MaxLength && (_allowed is null || _allowed.IsMatch(name))) return name;
        var cleaned = Invalid().Replace(name, "_");
        if (cleaned.Length == 0 || !(char.IsAsciiLetter(cleaned[0]) || cleaned[0] == '_')) cleaned = "t_" + cleaned;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..8];
        var room = Math.Min(_rules.MaxLength, 128) - hash.Length - 1;
        return (cleaned.Length > room ? cleaned[..room] : cleaned) + "_" + hash;
    }

    [GeneratedRegex("[^a-zA-Z0-9_-]")]
    private static partial Regex Invalid();
}
