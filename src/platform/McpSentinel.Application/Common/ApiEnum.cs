using System.Text.Json;
using McpSentinel.Domain.Models;

namespace McpSentinel.Application.Common;

/// <summary>
/// Enumerations cross the API as kebab-case strings (e.g. <c>streamable-http</c>, <c>read-only</c>). Where the mechanical
/// spelling differs from the established one (sentinel.yaml uses <c>openai</c>, not <c>open-ai</c>), the name is explicit.
/// </summary>
public static class ApiEnum
{
    private static readonly Dictionary<Enum, string> Names = new()
    {
        [ProviderType.OpenAi] = "openai",
        [ProviderType.OpenAiCompatible] = "openai-compatible",
    };

    public static string Format<T>(T value) where T : struct, Enum =>
        Names.TryGetValue(value, out var name) ? name : JsonNamingPolicy.KebabCaseLower.ConvertName(value.ToString());

    public static T Parse<T>(string? value, string field) where T : struct, Enum
    {
        foreach (var candidate in Enum.GetValues<T>())
            if (string.Equals(Format(candidate), value, StringComparison.Ordinal)) return candidate;
        throw new RequestValidationException("invalid-" + JsonNamingPolicy.KebabCaseLower.ConvertName(field),
            $"{field} must be one of: {string.Join(", ", Enum.GetValues<T>().Select(Format))}.");
    }
}
