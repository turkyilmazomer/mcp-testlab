using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Registry;

/// <summary>An MCP server under test, registered in a project. Its deployments are server environments.</summary>
public sealed class McpServer : VersionedAggregate
{
    private McpServer() { }

    public Guid ProjectId { get; private set; }
    public string Key { get; private set; } = "";
    public string Name { get; private set; } = "";
    public ConfigurationStatus Status { get; private set; }

    /// <summary>
    /// When a server with test history was deleted: it is gone from every list and its key is free, but the row stays so
    /// that runs, scenarios and release decisions that name it stay readable. A server without history is removed.
    /// </summary>
    public DateTime? DeletedUtc { get; private set; }

    public static McpServer Register(Guid projectId, string key, string name) => new()
    {
        ProjectId = projectId, Key = Guard.Key(key, "Server key"), Name = Guard.Text(name, "Server name", 200), Status = ConfigurationStatus.Active,
    };

    public void Rename(string name) => Name = Guard.Text(name, "Server name", 200);

    /// <summary>A new key, for a server nothing refers to yet (the caller checks that it has no test history).</summary>
    public void ChangeKey(string key) => Key = Guard.Key(key, "Server key");

    public void Archive() => Status = ConfigurationStatus.Archived;

    /// <summary>Archived and deleted: nothing can test it or change it any more.</summary>
    public void Delete(DateTime nowUtc)
    {
        Archive();
        DeletedUtc ??= Guard.Utc(nowUtc);
    }
}

public enum Transport { Stdio, StreamableHttp, LegacySse }

public enum DefaultToolAction { Allow, Stub, Block }

/// <summary>
/// How a server is reached in one project environment. Endpoint and auth configuration are JSON documents; auth holds
/// secret references only (SECURITY §6). Changing the endpoint host invalidates secret bindings (handled by the
/// application service, which owns the bindings).
/// </summary>
public sealed class ServerEnvironment : VersionedAggregate
{
    private ServerEnvironment() { }

    public Guid ServerId { get; private set; }
    public Guid ProjectEnvironmentId { get; private set; }
    public Transport Transport { get; private set; }
    public string EndpointConfig { get; private set; } = """{"$v":1}""";
    public string AuthConfig { get; private set; } = """{"$v":1}""";

    /// <summary>Worker pool that can reach this endpoint (execution schema, M4).</summary>
    public Guid? WorkerPoolId { get; private set; }

    public DataClassification DataClassification { get; private set; }
    public int MaxParallelItems { get; private set; }

    /// <summary>The pool whose network zone reaches this endpoint; executions are dispatched to it.</summary>
    public void AssignPool(Guid? poolId) => WorkerPoolId = poolId;
    public DefaultToolAction DefaultToolAction { get; private set; }

    /// <summary>The first credential-like field that holds something other than a <c>${secret:NAME}</c> reference, if any.</summary>
    internal static string? LiteralCredential(System.Text.Json.Nodes.JsonNode? node) => node switch
    {
        System.Text.Json.Nodes.JsonObject o => o.Select(kv =>
            AuthConfigRules.CredentialKeys.Contains(kv.Key.ToLowerInvariant()) && kv.Value is System.Text.Json.Nodes.JsonValue v
                && !(v.TryGetValue<string>(out var s) && AuthConfigRules.SecretReference().IsMatch(s))
                ? kv.Key
                : LiteralCredential(kv.Value)).FirstOrDefault(k => k is not null),
        System.Text.Json.Nodes.JsonArray a => a.Select(LiteralCredential).FirstOrDefault(k => k is not null),
        _ => null,
    };

    public static ServerEnvironment Create(Guid serverId, Guid projectEnvironmentId, Transport transport, string endpointConfig, string authConfig,
        DataClassification classification, DefaultToolAction defaultAction, int maxParallelItems = 4)
    {
        var environment = new ServerEnvironment { ServerId = serverId, ProjectEnvironmentId = projectEnvironmentId };
        environment.Reconfigure(transport, endpointConfig, authConfig, classification, defaultAction, maxParallelItems);
        return environment;
    }

    /// <summary>
    /// Replaces the connection and policy settings. Returns true when the endpoint host changed, or the address went from
    /// https to http: the caller must then invalidate the environment's secret bindings (SECURITY §6), so a changed
    /// endpoint cannot receive old credentials.
    /// </summary>
    public bool Reconfigure(Transport transport, string endpointConfig, string authConfig, DataClassification classification, DefaultToolAction defaultAction,
        int maxParallelItems)
    {
        if (maxParallelItems is < 1 or > 64) throw new DomainException("invalid-parallelism", "Max parallel items must be 1–64.");
        var auth = Guard.JsonDocument(authConfig, "Auth configuration");
        if (LiteralCredential(System.Text.Json.Nodes.JsonNode.Parse(auth)) is { } key)
            throw new DomainException("literal-secret", $"Auth configuration field '{key}' must be a secret reference (${{secret:NAME}}), never a value.");
        var endpoint = Guard.JsonDocument(endpointConfig, "Endpoint configuration");
        var host = HostOf(transport, endpoint);

        var previousHost = Configured ? EndpointHost : "";
        // https → http on the same host is a different destination for a credential: it would travel in clear text.
        var downgraded = Configured && IsHttps(EndpointConfig) && !IsHttps(endpoint) && transport != Transport.Stdio;
        Transport = transport;
        EndpointConfig = endpoint;
        AuthConfig = auth;
        DataClassification = classification;
        DefaultToolAction = defaultAction;
        MaxParallelItems = maxParallelItems;
        return (previousHost.Length > 0 && previousHost != host) || downgraded;
    }

    private static bool IsHttps(string endpointConfig) =>
        System.Text.Json.Nodes.JsonNode.Parse(endpointConfig)?["url"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var url)
        && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    /// <summary>
    /// The host secrets are bound to: the URL host (lower case, with a non-default port) for HTTP transports, or
    /// <c>stdio:</c> plus the command for stdio servers (credentials go to that process's environment).
    /// </summary>
    public string EndpointHost => HostOf(Transport, EndpointConfig);

    /// <summary>The address a worker connects to; null for stdio servers.</summary>
    public string? Url => Transport == Transport.Stdio ? null
        : System.Text.Json.Nodes.JsonNode.Parse(EndpointConfig)?["url"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var url) ? url : null;

    private bool Configured => ServerId != Guid.Empty && EndpointConfig != """{"$v":1}""";

    internal static string HostOf(Transport transport, string endpointJson)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(endpointJson)!.AsObject();
        if (transport == Transport.Stdio)
        {
            var command = node["command"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(command)) throw new DomainException("command-required", "A stdio server needs a command.");
            return "stdio:" + command.Trim();
        }

        var url = node["url"]?.GetValue<string>();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            throw new DomainException("url-required", "An HTTP server needs an absolute http(s) URL.");
        if (!string.IsNullOrEmpty(uri.UserInfo)) throw new DomainException("literal-secret", "Credentials in the URL are not allowed; use the auth configuration.");
        return uri.IsDefaultPort ? uri.IdnHost.ToLowerInvariant() : $"{uri.IdnHost.ToLowerInvariant()}:{uri.Port}";
    }
}

internal static partial class AuthConfigRules
{
    public static readonly string[] CredentialKeys = ["token", "value", "password", "secret", "apikey", "api_key", "clientsecret", "client_secret", "credential"];

    [System.Text.RegularExpressions.GeneratedRegex(@"^\$\{secret:[A-Za-z0-9_]{1,128}\}$")]
    public static partial System.Text.RegularExpressions.Regex SecretReference();
}

/// <summary>
/// What a call to a tool does. External (2026-12-22): it reaches a real person or another system without changing this
/// server's data — sends an SMS, e-mail or notification, starts a payment, a sign-in or another process. It is treated
/// like Mutating wherever safety is decided: a test that would call it for real is a risk outside the test system.
/// </summary>
public enum ToolClassification { ReadOnly, Mutating, Destructive, Unknown, External }

public enum ToolAction { Allow, Stub, Block }

/// <summary>What the tool gateway does with one tool in one server environment; confirmed by a person (SECURITY §8).</summary>
public sealed class ToolPolicy : Entity
{
    private ToolPolicy() { }

    public Guid ServerEnvironmentId { get; private set; }
    public string ToolName { get; private set; } = "";
    public ToolClassification Classification { get; private set; }
    public ToolAction Action { get; private set; }
    public bool BlockInvalidArguments { get; private set; }
    public Guid? ConfirmedByUserId { get; private set; }
    public DateTime? ConfirmedUtc { get; private set; }

    /// <summary>What the server's annotations suggest (readOnlyHint, destructiveHint) — untrusted, shown to the person who classifies.</summary>
    public ToolClassification? SuggestedClassification { get; private set; }

    /// <summary>Why, in one sentence, when a model made the suggestion.</summary>
    public string? SuggestionReason { get; private set; }

    /// <summary>Who suggested: <c>annotations</c> (the server's own hints) or <c>model: provider model</c>.</summary>
    public string? SuggestionSource { get; private set; }

    public const string AnnotationSource = "annotations";

    /// <summary>
    /// A suggestion for the person who decides. It changes nothing a test run uses: classification, action and
    /// confirmation stay as they are.
    /// </summary>
    public void Suggest(ToolClassification classification, string? reason, string source)
    {
        if (classification == ToolClassification.Unknown) throw new DomainException("invalid-suggestion", "A suggestion names what the tool does.");
        SuggestedClassification = classification;
        SuggestionReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim() is var r && r.Length > 500 ? r[..500] : reason.Trim();
        SuggestionSource = Guard.Text(source, "Suggestion source", 200);
    }

    /// <summary>
    /// A tool seen by discovery for the first time (DOMAIN-MODEL §3): classification <c>unknown</c>, the environment's
    /// default action, invalid arguments blocked, not confirmed; the annotations only fill the suggestion.
    /// </summary>
    public static ToolPolicy Discovered(Guid serverEnvironmentId, string toolName, DefaultToolAction defaultAction, ToolClassification? suggestion) => new()
    {
        ServerEnvironmentId = serverEnvironmentId, ToolName = Guard.Text(toolName, "Tool name", 128), Classification = ToolClassification.Unknown,
        Action = defaultAction switch { DefaultToolAction.Allow => ToolAction.Allow, DefaultToolAction.Stub => ToolAction.Stub, _ => ToolAction.Block },
        BlockInvalidArguments = true, SuggestedClassification = suggestion, SuggestionSource = suggestion is null ? null : AnnotationSource,
    };

    /// <summary>
    /// MCP annotation semantics: readOnlyHint true → read-only; otherwise (readOnlyHint defaults to false) destructiveHint
    /// true → destructive, an explicit destructiveHint false or readOnlyHint false → mutating; no hints → no suggestion.
    /// </summary>
    public static ToolClassification? Suggest(System.Text.Json.Nodes.JsonObject? annotations)
    {
        static bool? Flag(System.Text.Json.Nodes.JsonNode? n) =>
            n is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
        if (annotations is null) return null;
        if (Flag(annotations["readOnlyHint"]) == true) return ToolClassification.ReadOnly;
        if (Flag(annotations["destructiveHint"]) == true) return ToolClassification.Destructive;
        if (Flag(annotations["destructiveHint"]) == false || Flag(annotations["readOnlyHint"]) == false) return ToolClassification.Mutating;
        return null;
    }

    public static ToolPolicy Define(Guid serverEnvironmentId, string toolName, ToolClassification classification, ToolAction action, bool blockInvalidArguments) => new()
    {
        ServerEnvironmentId = serverEnvironmentId, ToolName = Guard.Text(toolName, "Tool name", 128), Classification = classification,
        Action = action, BlockInvalidArguments = blockInvalidArguments,
    };

    /// <summary>
    /// The server changed what the tool takes or declares about itself: the decision a person made was about another
    /// tool. It is open again — unknown, unconfirmed, the environment's default action — until someone looks at it.
    /// </summary>
    public void Reopen(DefaultToolAction defaultAction, ToolClassification? suggestion)
    {
        Classification = ToolClassification.Unknown;
        Action = defaultAction switch { DefaultToolAction.Allow => ToolAction.Allow, DefaultToolAction.Stub => ToolAction.Stub, _ => ToolAction.Block };
        SuggestedClassification = suggestion;
        SuggestionReason = null;
        SuggestionSource = suggestion is null ? null : AnnotationSource;
        ConfirmedByUserId = null;
        ConfirmedUtc = null;
    }

    /// <summary>A person sets the policy; the server's annotations are only a suggestion (DOMAIN-MODEL §3).</summary>
    public void Change(ToolClassification classification, ToolAction action, bool blockInvalidArguments, Guid userId, DateTime nowUtc)
    {
        Classification = classification;
        Action = action;
        BlockInvalidArguments = blockInvalidArguments;
        Confirm(userId, nowUtc);
    }

    public void Confirm(Guid userId, DateTime nowUtc)
    {
        ConfirmedByUserId = userId;
        ConfirmedUtc = Guard.Utc(nowUtc);
    }
}

public enum SecretBindingTarget { ServerEnvironment, ModelProvider }

/// <summary>Binds a stored secret to a target and the host it may be sent to; a host change invalidates it (SECURITY §6).</summary>
public sealed class SecretBinding : Entity
{
    private SecretBinding() { }

    public string SecretName { get; private set; } = "";
    public SecretBindingTarget TargetType { get; private set; }
    public Guid TargetId { get; private set; }
    public string BoundHost { get; private set; } = "";
    public Guid BoundByUserId { get; private set; }
    public DateTime BoundUtc { get; private set; }
    public DateTime? InvalidatedUtc { get; private set; }

    public static SecretBinding Bind(string secretName, SecretBindingTarget targetType, Guid targetId, string host, Guid userId, DateTime nowUtc) => new()
    {
        SecretName = Ops.Secret.ValidName(secretName), TargetType = targetType, TargetId = targetId,
        BoundHost = Guard.Text(host, "Bound host", 253).ToLowerInvariant(), BoundByUserId = userId, BoundUtc = Guard.Utc(nowUtc),
    };

    public void Invalidate(DateTime nowUtc) => InvalidatedUtc ??= Guard.Utc(nowUtc);
}
