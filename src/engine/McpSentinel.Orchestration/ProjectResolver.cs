using System.Text.Json.Nodes;
using McpSentinel.Protocol;
using McpSentinel.Providers;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;
using McpSentinel.Scenarios.Yaml;

namespace McpSentinel.Orchestration;

/// <summary>Resolves <c>${secret:NAME}</c> references (docs/SCENARIO-FORMAT.md §14). Values live in memory only.</summary>
public interface ISecretResolver
{
    string Resolve(string name);
}

/// <summary>Local/CI mode: secrets come from environment variables <c>SENTINEL_SECRET_&lt;NAME&gt;</c> (e.g. CI secret variables).</summary>
public sealed class EnvironmentSecretResolver : ISecretResolver
{
    public bool Has(string name) => Environment.GetEnvironmentVariable("SENTINEL_SECRET_" + name) is not null;

    public string Resolve(string name) =>
        Environment.GetEnvironmentVariable("SENTINEL_SECRET_" + name)
        ?? throw new ConfigurationException($"Secret '{name}' is not available: set the environment variable SENTINEL_SECRET_{name}.");
}

/// <summary>A configuration problem (exit code 3), as opposed to a test failure or an infrastructure error.</summary>
public sealed class ConfigurationException(string message) : Exception(message);

/// <summary>A model configuration ready to use.</summary>
public sealed record ResolvedModel(string Key, IModelClient Client, ModelConfig Config);

/// <summary>Builds endpoints, model clients and agent profiles from a validated project (local mode).</summary>
public sealed class ProjectResolver(LoadedProject project, ISecretResolver secrets, Func<EgressPurpose, HttpMessageHandler>? httpHandlers = null)
{
    private readonly List<string> _resolvedSecrets = [];

    /// <summary>Masking policy for this run: project configuration plus every secret value resolved so far.</summary>
    public Evaluation.Masking.MaskingPolicy MaskingPolicy()
    {
        var config = project.Document.Masking;
        var detectors = config.Detectors.Select(Evaluation.Masking.MaskingPolicy.BuiltIn).ToList();
        foreach (var p in config.Patterns)
        {
            try
            {
                detectors.Add(new(p.Name, new System.Text.RegularExpressions.Regex(p.Regex,
                    System.Text.RegularExpressions.RegexOptions.NonBacktracking | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))));
            }
            catch (ArgumentException ex)
            {
                throw new ConfigurationException($"Masking pattern '{p.Name}' is not a valid (non-backtracking) regex: {ex.Message}");
            }
        }

        return new Evaluation.Masking.MaskingPolicy
        {
            SecretValues = [.. _resolvedSecrets],
            SensitiveKeys = [.. Evaluation.Masking.MaskingPolicy.DefaultSensitiveKeys, .. config.SensitiveKeys.Select(k => k.ToLowerInvariant())],
            Detectors = detectors,
        };
    }

    public const string DefaultSystemPrompt =
        "You are a helpful assistant. You can use the provided tools to answer the user's request. Use a tool when it is needed; answer directly when it is not.";

    public ProjectDocument Project => project.Document;

    public string ResolveEnvironmentName(string? requested, ScenarioDocument? scenario)
    {
        var env = requested ?? scenario?.Spec.Environment ?? project.Document.Defaults.Environment;
        return env ?? throw new ConfigurationException("No environment selected: pass --env or set defaults.environment in sentinel.yaml.");
    }

    public (ServerEndpoint Endpoint, ServerEnvironmentConfig Config) ResolveServer(string serverKey, string environment)
    {
        var server = project.Document.Servers.FirstOrDefault(s => s.Key == serverKey)
            ?? throw new ConfigurationException($"Server '{serverKey}' is not defined in {project.Source}.");
        if (!server.Environments.TryGetValue(environment, out var env))
            throw new ConfigurationException($"Server '{serverKey}' has no environment '{environment}' (available: {string.Join(", ", server.Environments.Keys)}).");

        var headers = Headers(env);
        var endpoint = new ServerEndpoint
        {
            Transport = env.Transport,
            Command = env.Command,
            Args = env.Args,
            WorkingDirectory = env.WorkingDirectory is null ? project.BaseDirectory : Path.GetFullPath(env.WorkingDirectory, project.BaseDirectory),
            Environment = env.Env.ToDictionary(kv => kv.Key, kv => SecretReference.IsReference(kv.Value) ? Secret(kv.Value) : kv.Value),
            Url = env.Url is null ? null : new Uri(env.Url),
            Headers = headers,
            Credentials = Renewable(serverKey, environment, env, headers),
            CredentialErrorCodes = env.CredentialErrorCodes,
        };
        return (endpoint, env);
    }

    private Dictionary<string, string> Headers(ServerEnvironmentConfig env)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        switch (env.Auth?.Type)
        {
            case "bearer":
                headers["Authorization"] = "Bearer " + Secret(env.Auth.Token);
                break;
            case "header":
                headers[env.Auth.Header ?? throw new ConfigurationException("auth type 'header' needs 'header'.")] = Secret(env.Auth.Value);
                break;
        }

        foreach (var (name, value) in env.Headers) headers[name] = SecretReference.IsReference(value) ? Secret(value) : value;
        return headers;
    }

    /// <summary>For headers whose secret can be fetched again: how the session gets new ones when the server refuses them.</summary>
    private EndpointCredentials? Renewable(string serverKey, string environment, ServerEnvironmentConfig env, IReadOnlyDictionary<string, string> headers)
    {
        if (secrets is not IRenewableSecrets renewable) return null;
        var names = env.Headers.Values.Append(env.Auth?.Token).Append(env.Auth?.Value)
            .Where(SecretReference.IsReference).Select(v => SecretReference.NameOf(v!)).Where(renewable.CanRenew).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0) return null;
        return new EndpointCredentials(headers, _ =>
        {
            try
            {
                foreach (var name in names) renewable.Renew(name);
                Warnings.Add($"{serverKey} ({environment}) refused its credentials during the run; they were fetched again ({string.Join(", ", names)}).");
                return Task.FromResult<IReadOnlyDictionary<string, string>?>(Headers(env));
            }
            catch (ConfigurationException ex)
            {
                Warnings.Add($"{serverKey} ({environment}) refused its credentials, and they could not be fetched again: {ex.Message}");
                return Task.FromResult<IReadOnlyDictionary<string, string>?>(null);
            }
        });
    }

    /// <summary>Where this machine's OAuth sign-ins are kept (local mode); null: only <c>auth.refreshToken</c> secrets.</summary>
    public OAuth.IOAuthCredentialStore? OAuthCredentials { get; init; }

    /// <summary>Central mode: the platform's token broker for credentials held in secrets (ADR-022, M9.2).</summary>
    public OAuth.IOAuthTokenBroker? OAuthBroker { get; init; }

    /// <summary>Called when a refresh token from a secret was rotated by the server: the stored secret is spent.</summary>
    public Action<string, OAuth.OAuthCredential>? OnRotatedSecretCredential { get; init; }

    /// <summary>
    /// <see cref="ResolveServer"/> plus delegated OAuth (ADR-022): for <c>auth.type: oauth</c> an access token is obtained
    /// with the stored refresh token (sign-in of <c>sentinel auth login</c> on this machine, or an <c>auth.refreshToken</c>
    /// secret), a rotated refresh token is kept, and both tokens join the masking policy.
    /// </summary>
    public async Task<(ServerEndpoint Endpoint, ServerEnvironmentConfig Config)> ResolveServerAsync(string serverKey, string environment, CancellationToken ct)
    {
        var (endpoint, env) = ResolveServer(serverKey, environment);
        if (env.Auth?.Type != "oauth") return (endpoint, env);
        var url = endpoint.Url ?? throw new ConfigurationException("auth type 'oauth' needs an HTTP server url.");
        var resource = url.ToString();
        if (OAuthBroker is { } broker && env.Auth.RefreshToken is { } brokered)
        {
            // Central mode: the credential never comes here unless this worker was granted the one refresh in flight.
            var name = SecretReference.NameOf(brokered);
            var token = await broker.AccessTokenAsync(name, async (credential, token) =>
            {
                if (!string.Equals(credential.Resource.TrimEnd('/'), resource.TrimEnd('/'), StringComparison.Ordinal))
                    throw new ConfigurationException($"The OAuth credential in '{name}' is for {credential.Resource}, not {resource}: a token is bound to its server (RFC 8707).");
                _resolvedSecrets.Add(credential.RefreshToken);
                using var client = new OAuth.DelegatedOAuthClient(httpHandlers?.Invoke(EgressPurpose.Mcp));
                var grant = await client.RefreshAsync(credential, token).ConfigureAwait(false);
                _resolvedSecrets.Add(grant.Credential.RefreshToken);
                return grant;
            }, ct).ConfigureAwait(false);
            _resolvedSecrets.Add(token);
            var brokeredHeaders = new Dictionary<string, string>(endpoint.Headers, StringComparer.OrdinalIgnoreCase) { ["Authorization"] = "Bearer " + token };
            return (endpoint with { Headers = brokeredHeaders }, env);
        }

        OAuth.OAuthCredential credential;
        var fromSecret = env.Auth.RefreshToken is not null;
        if (env.Auth.RefreshToken is { } reference)
        {
            credential = OAuth.OAuthCredentialJson.TryParse(Secret(reference)) ?? throw new ConfigurationException(
                $"The secret {reference} must hold the credential that `sentinel auth export --server {serverKey}` prints (JSON), not a bare token.");
        }
        else
        {
            var store = OAuthCredentials ?? throw new ConfigurationException($"Server '{serverKey}' uses OAuth but no sign-in store is available here.");
            credential = await store.GetAsync(resource, ct).ConfigureAwait(false) ?? throw new ConfigurationException(
                $"No sign-in for {resource}: run `sentinel auth login --server {serverKey} --env {environment}` first.");
        }

        if (!string.Equals(credential.Resource.TrimEnd('/'), resource.TrimEnd('/'), StringComparison.Ordinal))
            throw new ConfigurationException($"The OAuth credential is for {credential.Resource}, not {resource}: a token is bound to its server (RFC 8707).");
        _resolvedSecrets.Add(credential.RefreshToken);
        OAuth.AccessGrant grant;
        using (var oauth = new OAuth.DelegatedOAuthClient(httpHandlers?.Invoke(EgressPurpose.Mcp)))
        {
            try
            {
                grant = await oauth.RefreshAsync(credential, ct).ConfigureAwait(false);
            }
            catch (OAuth.OAuthException ex) when (ex.Error is "invalid_grant" or "invalid_client" or "unauthorized_client")
            {
                throw new ConfigurationException($"The sign-in for {resource} is no longer valid ({ex.Message}): run `sentinel auth login --server {serverKey}` again.");
            }
        }

        _resolvedSecrets.Add(grant.AccessToken);
        _resolvedSecrets.Add(grant.Credential.RefreshToken);
        if (grant.Rotated)
        {
            if (!fromSecret) await OAuthCredentials!.SaveAsync(grant.Credential, ct).ConfigureAwait(false);
            else OnRotatedSecretCredential?.Invoke(serverKey, grant.Credential);
        }

        var headers = new Dictionary<string, string>(endpoint.Headers, StringComparer.OrdinalIgnoreCase) { ["Authorization"] = "Bearer " + grant.AccessToken };
        return (endpoint with { Headers = headers }, env);
    }

    /// <param name="key">Model key in sentinel.yaml.</param>
    /// <param name="callTimeout">
    /// The run's limit for one model call. The adapter's own limit must not be shorter, or a longer setting would do nothing.
    /// </param>
    public ResolvedModel ResolveModel(string key, TimeSpan? callTimeout = null)
    {
        TimeSpan AtLeast(TimeSpan own) => callTimeout is { } t && t > own ? t : own;
        var config = project.Document.Models.FirstOrDefault(m => m.Key == key)
            ?? throw new ConfigurationException($"Model '{key}' is not defined in {project.Source}.");
        var verified = LoadVerifiedCapabilities(config);
        ProviderEndpoint Endpoint(Uri defaultUrl) => new()
        {
            BaseUrl = config.Endpoint is { } e ? new Uri(e) : defaultUrl,
            Model = config.Model,
            ApiKey = config.ApiKey is null ? null : Secret(config.ApiKey),
            Capabilities = verified,
            Timeout = AtLeast(TimeSpan.FromSeconds(120)),
        };

        // Central mode: model traffic goes through the egress policy (purpose llm) like MCP traffic (purpose mcp).
        HttpMessageHandler? Handler() => httpHandlers?.Invoke(EgressPurpose.Llm);
        IModelClient client = config.Provider switch
        {
            "openai" => new OpenAiClient(Endpoint(OpenAiClient.DefaultBaseUrl), Handler()),
            "anthropic" => new AnthropicClient(Endpoint(AnthropicClient.DefaultBaseUrl), config.ApiVersion, Handler()),
            "gemini" => new GeminiClient(Endpoint(GeminiClient.DefaultBaseUrl), Handler()),
            // A local model reads a long prompt slowly (about five minutes for 30k tokens on a laptop-class machine):
            // two minutes would end a test generation before its first answer. A run's own model-call timeout still applies.
            "ollama" => new OllamaClient(Endpoint(OllamaClient.DefaultBaseUrl) with { Timeout = AtLeast(TimeSpan.FromMinutes(10)) }, Handler()),
            "openai-compatible" => new OpenAiCompatibleClient(new OpenAiCompatibleOptions
            {
                Endpoint = new Uri(config.Endpoint!),
                Model = config.Model,
                ApiKey = config.ApiKey is null ? null : Secret(config.ApiKey),
                Capabilities = verified,
                MergeSystemIntoUser = config.Parameters.MergeSystemIntoUser ?? false,
                Timeout = AtLeast(TimeSpan.FromSeconds(120)),
            }, Handler()),
            "scripted" => new ScriptedModelClient(LoadScript(config.Script!), config.Model, verified),
            _ => throw new ConfigurationException($"Provider '{config.Provider}' is not supported by this engine."),
        };
        return new ResolvedModel(key, client, config);
    }

    /// <summary>
    /// Where <c>sentinel probe</c> stores verified capabilities: next to sentinel.yaml, keyed by model key. They are used
    /// only while the model configuration is unchanged (same hash) — a changed endpoint or model name invalidates them.
    /// </summary>
    public string CapabilityFile(string modelKey) => Path.Combine(project.BaseDirectory, ".sentinel", "capabilities", modelKey + ".json");

    /// <summary>Hash of a model configuration as declared (secret references, never values).</summary>
    public static string ModelConfigHash(ModelConfig config) =>
        Scenarios.Json.JsonCanonicalizer.Hash(System.Text.Json.JsonSerializer.SerializeToNode(config, ReportJson.Options));

    /// <summary>Warnings about stored probe results that could not be used (e.g. stale), for the CLI to show.</summary>
    public List<string> Warnings { get; } = [];

    /// <summary>False for the probe itself: it must start from the adapter's own defaults, not from earlier results.</summary>
    public bool UseStoredCapabilities { get; init; } = true;

    private ModelCapabilities? LoadVerifiedCapabilities(ModelConfig config)
    {
        if (!UseStoredCapabilities) return null;
        var path = CapabilityFile(config.Key);
        if (!File.Exists(path)) return null;
        try
        {
            var stored = System.Text.Json.JsonSerializer.Deserialize<StoredProbe>(File.ReadAllText(path), ReportJson.Options);
            if (stored?.ConfigHash != ModelConfigHash(config))
            {
                Warnings.Add($"Probe results for model '{config.Key}' are stale (model configuration changed): adapter defaults used — re-run `sentinel probe --model {config.Key}`.");
                return null;
            }

            return stored.Report.Capabilities;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException)
        {
            Warnings.Add($"Probe results {path} are unreadable ({ex.Message}): adapter defaults used.");
            return null;
        }
    }

    public AgentProfileConfig ResolveProfile(string? key)
    {
        key ??= project.Document.Defaults.AgentProfile;
        if (key is null) return new AgentProfileConfig { Key = "default", SystemPrompt = DefaultSystemPrompt };
        return project.Document.AgentProfiles.FirstOrDefault(p => p.Key == key)
            ?? throw new ConfigurationException($"Agent profile '{key}' is not defined in {project.Source}.");
    }

    private string Secret(string? reference)
    {
        if (reference is null || !SecretReference.IsReference(reference)) throw new ConfigurationException("Credentials must be ${secret:NAME} references.");
        var value = secrets.Resolve(SecretReference.NameOf(reference));
        lock (_resolvedSecrets) _resolvedSecrets.Add(value);
        return value;
    }

    private JsonObject LoadScript(string relativePath)
    {
        var path = Path.GetFullPath(relativePath, project.BaseDirectory);
        if (!File.Exists(path)) throw new ConfigurationException($"Scripted model file not found: {path}");
        var result = SafeYamlLoader.Load(File.ReadAllText(path));
        if (!result.Succeeded || result.Document is not JsonObject script)
            throw new ConfigurationException($"Invalid scripted model file {path}: {string.Join("; ", result.Issues)}");
        return script;
    }
}

/// <summary>A probe report as stored by <c>sentinel probe</c>, with the hash of the configuration it was run for.</summary>
public sealed record StoredProbe(string ConfigHash, ProbeReport Report);
