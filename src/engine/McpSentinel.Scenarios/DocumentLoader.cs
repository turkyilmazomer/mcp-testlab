using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using McpSentinel.Scenarios.Diagnostics;
using McpSentinel.Scenarios.Json;
using McpSentinel.Scenarios.Model;
using McpSentinel.Scenarios.Validation;
using McpSentinel.Scenarios.Yaml;

namespace McpSentinel.Scenarios;

/// <summary>A scenario that passed syntax, schema and static semantic validation.</summary>
/// <param name="Normalized">Defaults applied, <c>platform</c> removed — the content that is hashed.</param>
/// <param name="ContentHash"><c>sha256:</c> over the RFC 8785 canonical form of <paramref name="Normalized"/>.</param>
public sealed record LoadedScenario(ScenarioDocument Document, JsonObject Normalized, string ContentHash, string Source)
{
    /// <summary>The file's <c>platform</c> block (SCENARIO-FORMAT §13), if any: not content, never trusted, only a sync base.</summary>
    public Sync.PlatformBlock? Platform { get; init; }
}

public sealed record LoadedProject(ProjectDocument Document, string Source, string BaseDirectory);

public sealed record LoadResult<T>(T? Value, IReadOnlyList<ValidationIssue> Issues) where T : class
{
    public bool Succeeded => Value is not null && !Issues.Any(i => i.Severity == IssueSeverity.Error);
    public IEnumerable<ValidationIssue> Errors => Issues.Where(i => i.Severity == IssueSeverity.Error);
}

/// <summary>
/// The only way scenario and project files enter the engine: safe YAML → JSON Schema (sentinel/v1) → semantic rules →
/// normalization → hash. Used identically by the CLI, workers and (later) the platform.
/// </summary>
public static class DocumentLoader
{
    public const string ApiVersion = "sentinel/v1";

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    private static readonly Lazy<(JsonSchemaValidator Validator, JsonNode Schema)> ScenarioSchema = new(() => LoadSchema("scenario.schema.json"));
    private static readonly Lazy<(JsonSchemaValidator Validator, JsonNode Schema)> ProjectSchema = new(() => LoadSchema("project.schema.json"));
    private static readonly Lazy<(JsonSchemaValidator Validator, JsonNode Schema)> RubricSchema = new(() => LoadSchema("judge-rubric.schema.json"));
    private static readonly Lazy<(JsonSchemaValidator Validator, JsonNode Schema)> GateSchema = new(() => LoadSchema("quality-gate-policy.schema.json"));
    private static readonly Lazy<(JsonSchemaValidator Validator, JsonNode Schema)> ManifestSchema = new(() => LoadSchema("dataset-manifest.schema.json"));
    private static readonly Lazy<(JsonSchemaValidator Validator, JsonNode Schema)> OverrideSchema = new(() => LoadSchema("catalog-override.schema.json"));

    /// <summary>The JSON Schema text of a document kind, for editors (VS Code, dashboard) and documentation.</summary>
    public static string GetSchemaText(string fileName)
    {
        using var stream = typeof(DocumentLoader).Assembly.GetManifestResourceStream($"schemas/sentinel-v1/{fileName}")
            ?? throw new InvalidOperationException($"Embedded schema '{fileName}' not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static LoadResult<LoadedScenario> LoadScenario(string yaml, string source)
    {
        var (doc, issues, map) = Parse(yaml, "Scenario", ScenarioSchema.Value);
        if (doc is null) return new(null, issues);

        issues.AddRange(SemanticValidator.ValidateScenario(doc).Select(map.Locate));
        if (issues.Any(i => i.Severity == IssueSeverity.Error)) return new(null, issues);

        var normalized = ScenarioNormalizer.Normalize(doc);
        var typed = normalized.Deserialize<ScenarioDocument>(JsonOptions)
            ?? throw new InvalidOperationException("Schema-valid scenario could not be materialized.");
        return new(new LoadedScenario(typed, normalized, JsonCanonicalizer.Hash(normalized), source)
        {
            Platform = Sync.PlatformBlock.Read(doc["platform"] as JsonObject),
        }, issues);
    }

    public static LoadResult<LoadedProject> LoadProject(string yaml, string source)
    {
        var (doc, issues, map) = Parse(yaml, "Project", ProjectSchema.Value);
        if (doc is null) return new(null, issues);

        var typed = doc.Deserialize<ProjectDocument>(JsonOptions)
            ?? throw new InvalidOperationException("Schema-valid project could not be materialized.");
        issues.AddRange(ProjectValidator.Validate(typed).Select(map.Locate));
        if (issues.Any(i => i.Severity == IssueSeverity.Error)) return new(null, issues);

        var baseDir = Path.GetDirectoryName(Path.GetFullPath(source)) ?? Directory.GetCurrentDirectory();
        return new(new LoadedProject(typed, source, baseDir), issues);
    }

    public static LoadResult<QualityGatePolicyDocument> LoadQualityGatePolicy(string yaml, string source)
    {
        var (doc, issues, map) = Parse(yaml, "QualityGatePolicy", GateSchema.Value);
        if (doc is null) return new(null, issues);

        var typed = doc.Deserialize<QualityGatePolicyDocument>(JsonOptions)
            ?? throw new InvalidOperationException("Schema-valid quality gate policy could not be materialized.");
        issues.AddRange(QualityGateValidator.Validate(typed).Select(map.Locate));
        return issues.Any(i => i.Severity == IssueSeverity.Error) ? new(null, issues) : new(typed, issues);
    }

    public static LoadResult<LoadedRubric> LoadJudgeRubric(string yaml, string source)
    {
        var (doc, issues, _) = Parse(yaml, "JudgeRubric", RubricSchema.Value);
        if (doc is null) return new(null, issues);
        var typed = doc.Deserialize<JudgeRubricDocument>(JsonOptions)
            ?? throw new InvalidOperationException("Schema-valid rubric could not be materialized.");
        return new(new LoadedRubric(typed, JsonCanonicalizer.Hash(doc), source), issues);
    }

    /// <summary>The hash is over what the model sees (server and tools), not over the file's key or title.</summary>
    public static LoadResult<LoadedCatalogOverride> LoadCatalogOverride(string yaml, string source)
    {
        var (doc, issues, _) = Parse(yaml, "CatalogOverride", OverrideSchema.Value);
        if (doc is null) return new(null, issues);
        var typed = doc.Deserialize<CatalogOverrideDocument>(JsonOptions)
            ?? throw new InvalidOperationException("Schema-valid catalog override could not be materialized.");
        return new(new LoadedCatalogOverride(typed, JsonCanonicalizer.Hash(doc["spec"]), source), issues);
    }

    /// <summary>A pulled Golden Dataset lock file (SCENARIO-FORMAT §12); <see cref="Datasets.DatasetManifests.Verify"/> checks its files.</summary>
    public static LoadResult<Datasets.LoadedDatasetManifest> LoadDatasetManifest(string yaml, string source)
    {
        var (doc, issues, _) = Parse(yaml, "DatasetManifest", ManifestSchema.Value);
        if (doc is null) return new(null, issues);
        var typed = doc.Deserialize<Datasets.DatasetManifestDocument>(JsonOptions)
            ?? throw new InvalidOperationException("Schema-valid dataset manifest could not be materialized.");
        return new(new Datasets.LoadedDatasetManifest(typed, source), issues);
    }

    public static LoadResult<Datasets.LoadedDatasetManifest> LoadDatasetManifestFile(string path) => LoadDatasetManifest(File.ReadAllText(path), path);

    public static LoadResult<LoadedCatalogOverride> LoadCatalogOverrideFile(string path) => LoadCatalogOverride(File.ReadAllText(path), path);

    public static LoadResult<LoadedRubric> LoadJudgeRubricFile(string path) => LoadJudgeRubric(File.ReadAllText(path), path);

    public static LoadResult<QualityGatePolicyDocument> LoadQualityGatePolicyFile(string path) => LoadQualityGatePolicy(File.ReadAllText(path), path);

    public static LoadResult<LoadedScenario> LoadScenarioFile(string path) => LoadScenario(File.ReadAllText(path), path);

    public static LoadResult<LoadedProject> LoadProjectFile(string path) => LoadProject(File.ReadAllText(path), path);

    /// <summary>Peeks at the <c>kind</c> of a YAML document without validating it (for `sentinel validate`).</summary>
    public static string? DetectKind(string yaml) =>
        SafeYamlLoader.Load(yaml).Document is JsonObject o && o["kind"] is JsonValue v && v.TryGetValue<string>(out var k) ? k : null;

    private static (JsonObject? Doc, List<ValidationIssue> Issues, SourceMap Map) Parse(string yaml, string kind, (JsonSchemaValidator Validator, JsonNode Schema) schema)
    {
        var yamlResult = SafeYamlLoader.Load(yaml);
        var issues = new List<ValidationIssue>(yamlResult.Issues);
        if (!yamlResult.Succeeded) return (null, issues, yamlResult.SourceMap);

        if (yamlResult.Document is not JsonObject doc)
        {
            issues.Add(new("DOC-NOT-OBJECT", IssueSeverity.Error, "The document must be a YAML mapping."));
            return (null, issues, yamlResult.SourceMap);
        }

        if (doc["apiVersion"]?.ToString() is { } api && api != ApiVersion)
        {
            issues.Add(new("API-VERSION", IssueSeverity.Error, $"Unsupported apiVersion '{api}' (this engine supports '{ApiVersion}').", "/apiVersion"));
            return (null, issues, yamlResult.SourceMap);
        }

        if (doc["kind"]?.ToString() is { } k && k != kind)
        {
            issues.Add(new("KIND", IssueSeverity.Error, $"Expected kind '{kind}', found '{k}'.", "/kind"));
            return (null, issues, yamlResult.SourceMap);
        }

        var schemaErrors = SchemaIssues(schema.Validator.Validate(doc), schema.Schema, doc);
        if (schemaErrors.Count > 0)
        {
            issues.AddRange(schemaErrors.Select(yamlResult.SourceMap.Locate));
            return (null, issues, yamlResult.SourceMap);
        }

        return (doc, issues, yamlResult.SourceMap);
    }

    private static List<ValidationIssue> SchemaIssues(IReadOnlyList<SchemaError> errors, JsonNode schema, JsonNode instance) =>
        [.. SchemaErrorFormatter.Format(errors, schema, instance).Select(e => new ValidationIssue("SCHEMA", IssueSeverity.Error, e.Message, e.InstancePath))];

    private static (JsonSchemaValidator, JsonNode) LoadSchema(string fileName)
    {
        var text = GetSchemaText(fileName);
        var node = JsonNode.Parse(text)!;
        return (JsonSchemaValidator.Compile(text, node["$id"]!.GetValue<string>()), node);
    }
}

/// <summary>Cross-reference rules for project files (keys unique, defaults resolvable, secrets only by reference).</summary>
public static class ProjectValidator
{
    private static readonly string[] SensitiveEnvFragments = ["TOKEN", "PASSWORD", "PASSWD", "SECRET", "APIKEY", "API_KEY", "CREDENTIAL"];

    public static IReadOnlyList<ValidationIssue> Validate(ProjectDocument project)
    {
        var issues = new List<ValidationIssue>();
        Unique(project.Servers.Select(s => s.Key), "server", "/servers", issues);
        Unique(project.Models.Select(m => m.Key), "model", "/models", issues);
        Unique(project.AgentProfiles.Select(p => p.Key), "agent profile", "/agentProfiles", issues);

        for (var s = 0; s < project.Servers.Count; s++)
        {
            foreach (var (envName, env) in project.Servers[s].Environments)
            {
                var where = $"/servers/{s}/environments/{envName}";
                NotTheSecretItself(env.Auth?.Token, $"{where}/auth/token", issues);
                NotTheSecretItself(env.Auth?.Value, $"{where}/auth/value", issues);
                NotTheSecretItself(env.Auth?.RefreshToken, $"{where}/auth/refreshToken", issues);
                Headers(env, where, issues);
                if (env is { IsProductionLike: true, AllowLiveTools.Count: > 0 })
                    issues.Add(new("PRJ008", IssueSeverity.Error, "A production-like environment only calls tools the server annotates read-only: remove allowLiveTools, or test the writing tools in another environment.", $"{where}/allowLiveTools"));
                foreach (var (name, value) in env.Env)
                {
                    NotTheSecretItself(value, $"{where}/env/{name}", issues);
                    var upper = name.ToUpperInvariant();
                    if (SensitiveEnvFragments.Any(f => upper.Contains(f, StringComparison.Ordinal)) && !SecretReference.IsReference(value))
                        issues.Add(new("PRJ003", IssueSeverity.Error, $"Environment variable '{name}' looks sensitive; use a ${{secret:NAME}} reference instead of a literal value.", $"/servers/{s}/environments/{envName}/env/{name}"));
                }
            }
        }

        foreach (var (name, source) in project.Secrets)
            if (source.Exec.Args.Append(source.Exec.Command).Any(a => a.Contains("${secret:", StringComparison.Ordinal)))
                issues.Add(new("PRJ009", IssueSeverity.Error, "A secret's command cannot use another secret: command lines are shown before they run.", $"/secrets/{name}/exec"));

        for (var m = 0; m < project.Models.Count; m++) NotTheSecretItself(project.Models[m].ApiKey, $"/models/{m}/apiKey", issues);

        var envs = project.Servers.SelectMany(s => s.Environments.Keys).ToHashSet(StringComparer.Ordinal);
        if (project.Defaults.Environment is { } e && !envs.Contains(e))
            issues.Add(new("PRJ002", IssueSeverity.Error, $"Default environment '{e}' is not defined by any server.", "/defaults/environment"));
        var models = project.Models.Select(m => m.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var m in project.Defaults.Models.Where(m => !models.Contains(m)))
            issues.Add(new("PRJ002", IssueSeverity.Error, $"Default model '{m}' is not defined.", "/defaults/models"));
        if (project.Generator is { } generator && !models.Contains(generator.Model))
            issues.Add(new("PRJ002", IssueSeverity.Error, $"Generator model '{generator.Model}' is not defined.", "/generator/model"));
        if (project.Judge is { } judge && !models.Contains(judge.Model))
            issues.Add(new("PRJ002", IssueSeverity.Error, $"Judge model '{judge.Model}' is not defined.", "/judge/model"));
        if (project.Defaults.AgentProfile is { } p && project.AgentProfiles.All(x => x.Key != p))
            issues.Add(new("PRJ002", IssueSeverity.Error, $"Default agent profile '{p}' is not defined.", "/defaults/agentProfile"));
        return issues;
    }

    /// <summary>Set by the transport itself: a second value would break the protocol rather than add to it.</summary>
    private static readonly string[] ProtocolHeaders =
        ["Accept", "Connection", "Content-Length", "Content-Type", "Host", "Last-Event-ID", "MCP-Protocol-Version", "Mcp-Method", "Mcp-Name", "Mcp-Session-Id", "Transfer-Encoding"];

    private static void Headers(ServerEnvironmentConfig env, string where, List<ValidationIssue> issues)
    {
        var fromAuth = env.Auth?.Type switch { "bearer" or "oauth" => "Authorization", "header" => env.Auth.Header, _ => null };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in env.Headers)
        {
            var pointer = $"{where}/headers/{name}";
            NotTheSecretItself(value, pointer, issues);
            if (string.Equals(name, fromAuth, StringComparison.OrdinalIgnoreCase))
                issues.Add(new("PRJ005", IssueSeverity.Error, $"Header '{name}' is already set by 'auth'; give it in one place only.", pointer));
            if (!seen.Add(name))
                issues.Add(new("PRJ005", IssueSeverity.Error, $"Header '{name}' is given twice; header names ignore upper and lower case.", pointer));
            if (ProtocolHeaders.Contains(name, StringComparer.OrdinalIgnoreCase))
                issues.Add(new("PRJ006", IssueSeverity.Error, $"Header '{name}' belongs to the protocol and is set by Sentinel.", pointer));
            if (SecretReference.IsReference(value)) continue;
            if (value.Contains("${secret:", StringComparison.Ordinal))
                issues.Add(new("PRJ007", IssueSeverity.Error, "A header value is either a literal or exactly one ${secret:NAME}; put the whole value into the secret.", pointer));
            else if (SensitiveEnvFragments.Concat(["AUTHORIZATION", "COOKIE"]).Any(f => name.Replace('-', '_').Contains(f, StringComparison.OrdinalIgnoreCase)))
                issues.Add(new("PRJ003", IssueSeverity.Error, $"Header '{name}' looks sensitive; use a ${{secret:NAME}} reference instead of a literal value.", pointer));
        }
    }

    /// <summary>
    /// A reference names where a secret comes from; a token pasted into it is in the file after all, and a later "secret
    /// … is not available" would print it. Said without repeating the text (found in real use, 2026-12-20).
    /// </summary>
    private static void NotTheSecretItself(string? value, string pointer, List<ValidationIssue> issues)
    {
        if (SecretReference.IsReference(value) && SecretReference.LooksLikeAValue(SecretReference.NameOf(value!)))
            issues.Add(new("PRJ004", IssueSeverity.Error,
                "The text inside ${secret:…} looks like the secret itself. A reference only names it, for example ${secret:AI_GATEWAY_TOKEN}: "
                + "the value is then read from the environment variable SENTINEL_SECRET_AI_GATEWAY_TOKEN. Remove the value from this file.", pointer));
    }

    private static void Unique(IEnumerable<string> keys, string what, string pointer, List<ValidationIssue> issues)
    {
        foreach (var dup in keys.GroupBy(k => k, StringComparer.Ordinal).Where(g => g.Count() > 1))
            issues.Add(new("PRJ001", IssueSeverity.Error, $"Duplicate {what} key '{dup.Key}'.", pointer));
    }
}

/// <summary><c>${secret:NAME}</c> references (docs/SCENARIO-FORMAT.md §14). Values are never stored in files.</summary>
public static class SecretReference
{
    private const string Prefix = "${secret:";

    public static bool IsReference(string? value) =>
        value is not null && value.StartsWith(Prefix, StringComparison.Ordinal) && value.EndsWith('}') && value.Length > Prefix.Length + 1;

    /// <summary>
    /// A name people give is short or has words in it; a key or token is long and random. Long, without '_', and either
    /// all hexadecimal or a mix of many letters and digits is taken for a value.
    /// </summary>
    public static bool LooksLikeAValue(string name)
    {
        if (name.Length < 32 || name.Contains('_', StringComparison.Ordinal)) return false;
        var digits = name.Count(char.IsAsciiDigit);
        return name.All(char.IsAsciiHexDigit) || (digits >= 6 && name.Length - digits >= 6);
    }

    public static string NameOf(string reference) =>
        IsReference(reference) ? reference[Prefix.Length..^1] : throw new ArgumentException($"'{reference}' is not a secret reference.", nameof(reference));
}

/// <summary>Rules the gate schema cannot express: value ranges per metric kind, unique rule ids.</summary>
public static class QualityGateValidator
{
    public static readonly IReadOnlySet<string> RatioMetrics = new HashSet<string>(StringComparer.Ordinal)
    {
        "toolSelectionAccuracy", "argumentAccuracy", "argumentSchemaCompliance", "executionSuccessRate", "outputCorrectness",
        "multiStepSuccess", "scenarioPassRate", "blockingScenarioPassRate", "erroredRate",
    };

    public static IReadOnlyList<ValidationIssue> Validate(QualityGatePolicyDocument policy)
    {
        var issues = new List<ValidationIssue>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < policy.Spec.Rules.Count; i++)
        {
            var rule = policy.Spec.Rules[i];
            var at = $"/spec/rules/{i}";
            if (rule.Id is { } id && !ids.Add(id))
                issues.Add(new("GATE-DUPLICATE-ID", IssueSeverity.Error, $"Rule id '{id}' is used more than once.", at + "/id"));
            if (RatioMetrics.Contains(rule.Metric) && rule.Value is < 0 or > 1)
                issues.Add(new("GATE-RATIO-RANGE", IssueSeverity.Error, $"'{rule.Metric}' is a ratio: value must be between 0 and 1 (got {rule.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}).", at + "/value"));
            if (!RatioMetrics.Contains(rule.Metric) && rule.Value < 0)
                issues.Add(new("GATE-NEGATIVE", IssueSeverity.Error, $"'{rule.Metric}' cannot be negative.", at + "/value"));
            if (rule.Metric == "erroredRate" && rule.Op is ">=" or ">")
                issues.Add(new("GATE-ERRORED-RATE-OP", IssueSeverity.Error, "erroredRate is a reliability limit: use <= or <.", at + "/op"));
        }

        return issues;
    }
}
