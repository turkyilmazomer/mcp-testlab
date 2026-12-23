using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using McpSentinel.Cli.Remote;
using McpSentinel.Orchestration;

namespace McpSentinel.Cli.Reporting;

/// <summary>
/// The published JSON Schemas (2020-12) of the machine-readable reports (ARCHITECTURE §13: "JSON, versioned schema"),
/// exported from the very types and serializer options that write the reports, so a schema cannot drift from its report.
/// The files live in <c>schemas/reports/</c>; a test compares them with this export.
/// </summary>
public static class ReportSchemas
{
    public const string CentralRunReportFile = "central-run-report.v1.schema.json";
    public const string RunReportFile = "run-report.v1.schema.json";

    /// <summary><c>run --remote --wait --report json:</c> and <c>report export</c>: <c>kind: CentralRunReport</c>, version 1.</summary>
    public static string CentralRunReport() =>
        Export(typeof(CentralRunReportDocument), CentralReports.JsonOptions, CentralRunReportFile, "MCP TestLab central run report (version 1)");

    /// <summary>A local run's <c>report.json</c> (<c>schemaVersion: sentinel-run-report/v1</c>).</summary>
    public static string RunReport() =>
        Export(typeof(RunReport), ReportJson.Options, RunReportFile, "MCP TestLab run report (sentinel-run-report/v1)");

    /// <summary>
    /// With <c>WhenWritingNull</c> a null value is not written at all: a property whose schema allows null is then not
    /// required (the exporter lists constructor parameters as required).
    /// </summary>
    private static void RelaxNullable(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                if (o["required"] is JsonArray required && o["properties"] is JsonObject properties)
                {
                    foreach (var name in required.Select(r => r!.GetValue<string>()).ToList())
                        if (AllowsNull(properties[name]))
                            required.Remove(required.First(r => r!.GetValue<string>() == name));
                    if (required.Count == 0) o.Remove("required");
                }

                foreach (var (_, child) in o.ToList()) RelaxNullable(child);
                break;
            case JsonArray a:
                foreach (var child in a.ToList()) RelaxNullable(child);
                break;
        }
    }

    private static bool AllowsNull(JsonNode? schema) => schema switch
    {
        JsonObject o when o["type"] is JsonValue v => v.GetValue<string>() == "null",
        JsonObject o when o["type"] is JsonArray types => types.Any(t => t?.GetValue<string>() == "null"),
        JsonObject o when o["anyOf"] is JsonArray any => any.Any(AllowsNull),
        JsonObject o when o["oneOf"] is JsonArray one => one.Any(AllowsNull),
        _ => false,
    };

    private static string Export(Type type, JsonSerializerOptions options, string file, string title)
    {
        var resolved = new JsonSerializerOptions(options) { TypeInfoResolver = options.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver() };
        var schema = JsonSchemaExporter.GetJsonSchemaAsNode(resolved, type).AsObject();
        if (options.DefaultIgnoreCondition == System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull) RelaxNullable(schema);
        var document = new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["$id"] = $"https://schemas.mcp-sentinel.invalid/reports/{file}",
            ["title"] = title,
        };
        foreach (var (key, value) in schema.ToList())
        {
            schema.Remove(key);
            document[key] = value;
        }

        return document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }
}
