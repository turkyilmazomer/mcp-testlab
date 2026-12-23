using System.Text.Json;
using System.Text.Json.Serialization;

namespace McpSentinel.Evaluation;

/// <summary>
/// The JSON form of evaluations (item evaluations, traces, run reports): one definition for the worker that writes the
/// evidence, the CLI that writes reports and the platform that reads them back (regression, gates).
/// </summary>
public static class EvaluationJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };
}
