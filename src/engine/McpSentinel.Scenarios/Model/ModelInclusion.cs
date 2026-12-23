using System.Text.RegularExpressions;

namespace McpSentinel.Scenarios.Model;

/// <summary>
/// Whether a scenario's <c>evaluation.models.include</c> names a model. On the platform a model is known by its
/// configuration version (<c>key.vN</c>) while scenarios name the key: both forms match. Shared by the engine (which
/// items a run has) and the platform (which items an execution gets), so they cannot disagree.
/// </summary>
public static partial class ModelInclusion
{
    public static bool Includes(IReadOnlyList<string> include, string model) =>
        include.Contains(model) || (Versioned().Match(model) is { Success: true } m && include.Contains(m.Groups[1].Value));

    [GeneratedRegex(@"^(.+)\.v\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex Versioned();
}
