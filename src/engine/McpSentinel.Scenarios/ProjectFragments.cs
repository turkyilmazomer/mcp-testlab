using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using McpSentinel.Scenarios.Json;

namespace McpSentinel.Scenarios;

/// <summary>
/// Validates parts of a <c>kind: Project</c> document (a server environment, model parameters, an agent profile) against
/// the same schema the YAML format uses, so the platform registry and <c>sentinel.yaml</c> cannot drift apart.
/// </summary>
public static class ProjectFragments
{
    private const string ProjectSchemaId = "https://mcp-sentinel.invalid/schemas/sentinel-v1/project.schema.json";

    /// <summary>A server environment: transport plus url/auth or command/args/env (project.schema.json <c>$defs/environment</c>).</summary>
    public const string Environment = "/$defs/environment";

    /// <summary>Model parameters (temperature, seed, maxTokens, reasoning).</summary>
    public const string ModelParameters = "/$defs/model/properties/parameters";

    /// <summary>An agent profile (key, systemPrompt, toolChoice, parallelToolCalls, limits).</summary>
    public const string AgentProfile = "/$defs/agentProfile";

    private static readonly ConcurrentDictionary<string, JsonSchemaValidator> Validators = new();

    public static IReadOnlyList<SchemaError> Validate(string pointer, JsonNode? instance) =>
        Validators.GetOrAdd(pointer, p => JsonSchemaValidator.Compile(
            new JsonObject { ["$schema"] = "https://json-schema.org/draft/2020-12/schema", ["$ref"] = ProjectSchemaId + "#" + p }.ToJsonString(),
            documents: new Dictionary<string, string> { [ProjectSchemaId] = DocumentLoader.GetSchemaText("project.schema.json") }))
        .Validate(instance);
}
