using System.Text;
using System.Text.Json.Nodes;
using Corvus.Text.Json;
using Corvus.Text.Json.RuntimeEvaluator;

namespace McpSentinel.Scenarios.Json;

/// <summary>One JSON Schema validation error.</summary>
/// <param name="InstancePath">JSON Pointer into the validated instance.</param>
/// <param name="SchemaPath">Location of the failing keyword in the schema.</param>
public sealed record SchemaError(string InstancePath, string SchemaPath, string Message);

/// <summary>Raised when a schema cannot be compiled (invalid schema, unresolvable reference, unsupported construct).</summary>
public sealed class SchemaCompilationException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// JSON Schema 2020-12 validation for schemas that may come from untrusted MCP servers (spike S4).
/// Uses Corvus' runtime evaluator directly — never the convenience facade, whose defaults resolve <c>$ref</c> over
/// HTTP and the file system and cache schemas process-wide by URI. Only in-memory documents can be referenced.
/// </summary>
public sealed class JsonSchemaValidator : IDisposable
{
    private static int s_counter;
    private readonly JsonSchemaEvaluator _evaluator;

    private JsonSchemaValidator(JsonSchemaEvaluator evaluator) => _evaluator = evaluator;

    /// <param name="schemaJson">The schema document.</param>
    /// <param name="baseUri">Base URI; defaults to a unique, unresolvable URI so different servers' schemas never collide.</param>
    /// <param name="documents">Additional in-memory documents that <c>$ref</c> may point to, keyed by absolute URI.</param>
    public static JsonSchemaValidator Compile(string schemaJson, string? baseUri = null, IReadOnlyDictionary<string, string>? documents = null)
    {
        var options = new JsonSchemaEvaluatorOptions
        {
            DefaultDialect = JsonSchemaDialect.Draft202012,
            AssertFormat = null,                       // 2020-12 default: format is an annotation
            BaseUri = baseUri ?? $"https://schemas.mcp-sentinel.invalid/anonymous/{Interlocked.Increment(ref s_counter)}/schema.json",
            CodeGeneration = JsonSchemaCodeGeneration.Disabled,
            RegexMatchTimeout = TimeSpan.FromSeconds(1),
            FallbackDocumentResolver = null,           // no file system, no network
            DocumentResolver = (string uri, out ReadOnlyMemory<byte> utf8) =>
            {
                var key = uri.Split('#')[0];
                if (documents is not null && documents.TryGetValue(key, out var text))
                {
                    utf8 = Encoding.UTF8.GetBytes(text);
                    return true;
                }

                utf8 = default;
                return false;
            },
        };

        try
        {
            return new JsonSchemaValidator(JsonSchemaEvaluator.Compile(Encoding.UTF8.GetBytes(schemaJson), options));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new SchemaCompilationException($"Schema could not be compiled: {ex.Message}", ex);
        }
    }

    private static readonly Lazy<JsonSchemaValidator> MetaSchema = new(() =>
        Compile("""{"$schema":"https://json-schema.org/draft/2020-12/schema","$ref":"https://json-schema.org/draft/2020-12/schema"}"""));

    /// <summary>
    /// Validates a schema document against the JSON Schema 2020-12 meta-schema (bundled with the evaluator — no
    /// network). Used for PROTO-TL-002: tool input/output schemas published by a server must be valid schemas.
    /// </summary>
    public static IReadOnlyList<SchemaError> ValidateSchemaDocument(JsonNode? schema) => MetaSchema.Value.Validate(schema);

    public bool IsValid(JsonNode? instance) => Validate(instance).Count == 0;

    /// <summary>Validates and returns the failing leaf results (empty when valid).</summary>
    public IReadOnlyList<SchemaError> Validate(JsonNode? instance)
    {
        var json = instance?.ToJsonString() ?? "null";
        using var collector = JsonSchemaResultsCollector.Create(JsonSchemaResultsLevel.Detailed, 32);
        var valid = _evaluator.Evaluate(json, collector);
        if (valid) return [];

        var errors = new List<SchemaError>();
        foreach (var r in collector.EnumerateResults())
        {
            if (r.IsMatch) continue;
            errors.Add(new SchemaError(r.GetDocumentEvaluationLocationText(), r.GetSchemaEvaluationLocationText(), r.GetMessageText()));
        }

        if (errors.Count == 0) errors.Add(new SchemaError("", "", "Instance does not match the schema."));
        return errors;
    }

    public void Dispose() => _evaluator.Dispose();
}
