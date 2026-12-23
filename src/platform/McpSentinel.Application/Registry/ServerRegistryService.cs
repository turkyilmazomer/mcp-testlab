using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Common;
using McpSentinel.Domain.Registry;
using McpSentinel.Domain.Workspace;
using McpSentinel.Scenarios;

namespace McpSentinel.Application.Registry;

/// <summary>MCP servers, their environments and tool policies (DOMAIN-MODEL §3).</summary>
public sealed class ServerRegistryService(IRegistryStore store, ProjectService projects, IUnitOfWork unitOfWork, TimeProvider clock, Audit.AuditLog audit,
    Executions.IExecutionStore pools)
{
    public async Task<IReadOnlyList<ServerDto>> ListAsync(ProjectRef project, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var poolKeys = await PoolKeysAsync(ct);
        var result = new List<ServerDto>();
        foreach (var server in (await store.ListServersAsync(p.Id, ct)).OrderBy(s => s.Key, StringComparer.Ordinal))
            result.Add(await ToDtoAsync(p, server, poolKeys, ct));
        return result;
    }

    private async Task<IReadOnlyDictionary<Guid, string>> PoolKeysAsync(CancellationToken ct) =>
        (await pools.ListPoolsAsync(ct)).ToDictionary(p => p.Id, p => p.Key);

    public async Task<ServerDto> RegisterAsync(ProjectRef project, RegisterServerRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var server = McpServer.Register(p.Id, request.Key, request.Name);
        store.AddServer(server);
        await audit.RecordAsync("server.registered", "mcp-server", server.Key, p.Id, new { server.Name }, ct: ct);
        await SaveAsync("server-exists", $"Server '{request.Key}' already exists in this project.", ct);
        return ToDto(p, server, [], new Dictionary<Guid, string>());
    }

    public async Task<ServerDto> GetAsync(ProjectRef project, string serverKey, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var server = await RequireServerAsync(p, serverKey, ct);
        return await ToDtoAsync(p, server, await PoolKeysAsync(ct), ct);
    }

    public async Task<ServerDto> UpdateAsync(ProjectRef project, string serverKey, UpdateServerRequest request, byte[]? expectedVersion, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var server = await RequireServerAsync(p, serverKey, ct);
        unitOfWork.ExpectVersion(server, Versions.Required(expectedVersion));
        RequireActive(server);
        server.Rename(request.Name);
        var previousKey = server.Key;
        if (request.Key is { } newKey && newKey != server.Key)
        {
            // Scenarios, suites, datasets and results name the server by its key: only an unused server may change it.
            if ((await store.ServerUsageAsync(server.Id, ct)).HasHistory)
                throw new ConflictException("server-in-use", $"Server '{server.Key}' already has test history, so its key cannot change; only its name can.");
            server.ChangeKey(newKey);
            if (await store.FindServerAsync(p.Id, server.Key, ct) is { } other && other.Id != server.Id)
                throw new ConflictException("server-exists", $"A server with the key '{server.Key}' already exists.");
        }

        await audit.RecordAsync("server.updated", "mcp-server", server.Key, p.Id, new { server.Name, previousKey = previousKey == server.Key ? null : previousKey }, ct: ct);
        await SaveVersionedAsync("server", ct);
        return await ToDtoAsync(p, server, await PoolKeysAsync(ct), ct);
    }

    public async Task<ServerDto> ArchiveAsync(ProjectRef project, string serverKey, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var server = await RequireServerAsync(p, serverKey, ct);
        server.Archive();
        await audit.RecordAsync("server.archived", "mcp-server", server.Key, p.Id, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return await ToDtoAsync(p, server, await PoolKeysAsync(ct), ct);
    }

    /// <summary>
    /// Deletes a server and everything that names it: its connections, tool policies, secret bindings, discoveries and catalog, its tests, suites and
    /// datasets, its runs with every result, its AI requests and release decisions. The audit log keeps the deletion; the
    /// secrets themselves stay. Refused while a run, discovery, sign-in or AI request of it is still going.
    /// </summary>
    public async Task DeleteAsync(ProjectRef project, string serverKey, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var server = await RequireServerAsync(p, serverKey, ct);
        var usage = await store.ServerUsageAsync(server.Id, ct);
        if (usage.RunningDiscoveries > 0)
            throw new ConflictException("discovery-running", $"A discovery of '{server.Key}' is still running; delete the server when it has finished.");
        if (usage.RunningSignIns > 0)
            throw new ConflictException("sign-in-running", $"A sign-in to '{server.Key}' is being prepared or finished by a worker; delete the server when it is done (at most a few minutes).");
        if (usage.RunningExecutions > 0)
            throw new ConflictException("executions-running", $"A test run of '{server.Key}' has not finished; delete the server when it has finished or been cancelled.");
        if (usage.RunningGenerations > 0)
            throw new ConflictException("generation-running", $"An AI request for '{server.Key}' is still running; delete the server when it has finished.");
        // Everything that names the server goes with it: its runs, results, tests,
        // suites, datasets and discoveries. Only the audit log keeps that it existed.
        store.RemoveServer(server);

        await audit.RecordAsync("server.deleted", "mcp-server", server.Key, p.Id, new { server.Key, server.Name, deletedRuns = usage.Executions, deletedTests = usage.Scenarios }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Creates or replaces how a server is reached in one project environment. The connection uses the
    /// <c>sentinel.yaml</c> shape and schema; credentials only as secret references. Replacing needs If-Match. A changed
    /// endpoint host invalidates the environment's secret bindings (SECURITY §6): re-binding needs <c>secrets.bind</c>.
    /// </summary>
    public async Task<ServerEnvironmentDto> PutEnvironmentAsync(ProjectRef project, string serverKey, string environmentKey, PutServerEnvironmentRequest request,
        byte[]? expectedVersion, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var server = await RequireServerAsync(p, serverKey, ct);
        RequireActive(server);
        var environment = RequireEnvironment(p, environmentKey);
        var (transport, endpoint, auth) = ParseConnection(request.Connection, OAuthSecretName(serverKey, environmentKey));
        var classification = ApiEnum.Parse<DataClassification>(request.DataClassification, "DataClassification");
        // SECURITY §11: a tool nobody has classified is blocked by default in every
        // environment; an owner may choose `allow` for a non-production environment, never for a production-like one.
        var defaultAction = request.DefaultToolAction is null
            ? DefaultToolAction.Block
            : ApiEnum.Parse<DefaultToolAction>(request.DefaultToolAction, "DefaultToolAction");
        if (environment.IsProductionLike && defaultAction == DefaultToolAction.Allow)
            throw new RequestValidationException("default-allow-in-production",
                "A production-like environment cannot allow unclassified tools; classify each tool instead (SECURITY §11).");
        var parallel = request.MaxParallelItems ?? 4;
        Domain.Execution.WorkerPool? pool = null;
        if (request.WorkerPool is { } poolKey)
            pool = await pools.FindPoolAsync(poolKey, ct) ?? throw new RequestValidationException("unknown-worker-pool", $"No worker pool '{poolKey}'.");

        var existing = await store.FindServerEnvironmentAsync(server.Id, environment.Id, ct);
        if (existing is null)
        {
            existing = ServerEnvironment.Create(server.Id, environment.Id, transport, endpoint, auth, classification, defaultAction, parallel);
            existing.AssignPool(pool?.Id);
            store.AddServerEnvironment(existing);
            await audit.RecordAsync("server-environment.created", "server-environment", $"{server.Key}/{environment.Key}", p.Id, Summary(existing, 0), ct: ct);
            await SaveAsync("server-environment-exists", "This server environment was just created by someone else; reload.", ct);
        }
        else
        {
            unitOfWork.ExpectVersion(existing, Versions.Required(expectedVersion));
            var previousHost = existing.EndpointHost;
            if (pool is not null) existing.AssignPool(pool.Id);   // omitted: the pool stays as it was
            var invalidated = 0;
            if (existing.Reconfigure(transport, endpoint, auth, classification, defaultAction, parallel))
            {
                var now = clock.GetUtcNow().UtcDateTime;
                foreach (var binding in await store.SecretBindingsAsync(SecretBindingTarget.ServerEnvironment, existing.Id, activeOnly: true, ct))
                {
                    binding.Invalidate(now);
                    invalidated++;
                }
            }

            await audit.RecordAsync("server-environment.updated", "server-environment", $"{server.Key}/{environment.Key}", p.Id,
                new { previousHost, change = Summary(existing, invalidated) }, ct: ct);

            await SaveVersionedAsync("server environment", ct);
        }

        return ToDto(p, environment, existing, await PoolKeysAsync(ct));
    }

    public async Task<IReadOnlyList<ToolPolicyDto>> ListToolPoliciesAsync(ProjectRef project, string serverKey, string environmentKey, CancellationToken ct)
    {
        var (_, _, serverEnvironment) = await RequireServerEnvironmentAsync(project, serverKey, environmentKey, active: false, ct);
        return [.. (await store.ToolPoliciesAsync(serverEnvironment.Id, ct)).OrderBy(t => t.ToolName, StringComparer.Ordinal).Select(ToDto)];
    }

    /// <summary>A person classifies a tool and decides what the gateway does with it; the decision records who and when.</summary>
    public async Task<ToolPolicyDto> PutToolPolicyAsync(Caller caller, ProjectRef project, string serverKey, string environmentKey, string toolName,
        PutToolPolicyRequest request, CancellationToken ct)
    {
        var (p, _, serverEnvironment) = await RequireServerEnvironmentAsync(project, serverKey, environmentKey, active: true, ct);
        var classification = ApiEnum.Parse<ToolClassification>(request.Classification, "Classification");
        var action = ApiEnum.Parse<ToolAction>(request.Action, "Action");
        // In a production-like environment a tool runs live only after a person said what it does: "allow" for a tool
        // that is still unclassified would let a possibly destructive tool be called by anyone who may run tests.
        if (classification == ToolClassification.Unknown && action == ToolAction.Allow && RequireEnvironment(p, environmentKey).IsProductionLike)
            throw new RequestValidationException("classify-before-allow",
                $"'{environmentKey}' is a production-like environment: say what '{toolName}' does (read-only, mutating or destructive) before allowing it in tests.");
        var now = clock.GetUtcNow().UtcDateTime;
        var policy = await store.FindToolPolicyAsync(serverEnvironment.Id, toolName, ct);
        if (policy is null)
        {
            policy = ToolPolicy.Define(serverEnvironment.Id, toolName, classification, action, request.BlockInvalidArguments);
            policy.Confirm(caller.UserId, now);
            store.AddToolPolicy(policy);
        }
        else
        {
            policy.Change(classification, action, request.BlockInvalidArguments, caller.UserId, now);
        }

        await audit.RecordAsync("tool-policy.set", "tool-policy", $"{serverKey}/{environmentKey}/{toolName}", project.Id,
            new { request.Classification, request.Action, request.BlockInvalidArguments }, ct: ct);
        await SaveAsync("tool-policy-exists", "This tool policy was just created by someone else; reload.", ct);
        return ToDto(policy);
    }

    public async Task<IReadOnlyList<SecretBindingDto>> ListSecretBindingsAsync(ProjectRef project, string serverKey, string environmentKey, CancellationToken ct)
    {
        var (_, _, serverEnvironment) = await RequireServerEnvironmentAsync(project, serverKey, environmentKey, active: false, ct);
        return [.. (await store.SecretBindingsAsync(SecretBindingTarget.ServerEnvironment, serverEnvironment.Id, activeOnly: false, ct))
            .OrderBy(b => b.SecretName, StringComparer.Ordinal).ThenByDescending(b => b.BoundUtc)
            .Select(b => new SecretBindingDto(b.SecretName, b.BoundHost, b.BoundByUserId, b.BoundUtc, b.InvalidatedUtc))];
    }

    /// <summary>Validates against project.schema.json <c>$defs/environment</c> and splits into endpoint and auth documents.</summary>
    /// <summary>
    /// The worker pool that runs work for <paramref name="environment"/>. An environment saved without one (the dashboard
    /// shows "any worker") uses the only enabled pool when there is exactly one, and keeps it; with several, a person must
    /// choose, and the message names them. Saved by the caller's unit of work.
    /// </summary>
    public Task<Domain.Execution.WorkerPool> PoolOfAsync(ServerEnvironment environment, string what, CancellationToken ct) => PoolOfAsync(pools, environment, what, ct);

    public static async Task<Domain.Execution.WorkerPool> PoolOfAsync(Executions.IExecutionStore pools, ServerEnvironment environment, string what, CancellationToken ct)
    {
        if (environment.WorkerPoolId is { } poolId)
            return await pools.GetPoolAsync(poolId, ct) is { Enabled: true } assigned ? assigned
                : throw new RequestValidationException("worker-pool-disabled", "The environment's worker pool is disabled.");
        var enabled = (await pools.ListPoolsAsync(ct)).Where(p => p.Enabled).ToList();
        if (enabled.Count == 1)
        {
            environment.AssignPool(enabled[0].Id);
            return enabled[0];
        }

        throw new RequestValidationException("no-worker-pool", enabled.Count == 0
            ? $"No worker pool exists yet, so nothing can run {what}: an administrator creates one under Administration → Workers."
            : $"Choose which worker pool runs {what} (Edit connection → Worker pool): {string.Join(", ", enabled.Select(p => p.Key))}.");
    }

    /// <summary>
    /// The secret an OAuth environment's credential goes into when the connection names none: the dashboard's
    /// "Sign in to the server" stores the sign-in there (OAUTH_SERVER_ENVIRONMENT, upper case).
    /// </summary>
    public static string OAuthSecretName(string serverKey, string environmentKey)
    {
        // Readable, and unique per server and environment: "my-server"/"dev" and "my_server"/"dev" (or "a"/"b-c" and
        // "a-b"/"c") would otherwise share one name, and signing in to one would replace the other's credential.
        var readable = System.Text.RegularExpressions.Regex.Replace($"OAUTH_{serverKey}_{environmentKey}".ToUpperInvariant(), "[^A-Z0-9_]", "_");
        var tag = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{serverKey}/{environmentKey}")))[..6];
        return (readable.Length > 57 ? readable[..57] : readable) + "_" + tag;
    }

    internal static (Transport Transport, string Endpoint, string Auth) ParseConnection(JsonObject? connection, string? defaultOAuthSecret = null)
    {
        if (connection is null) throw new RequestValidationException("invalid-connection", "The connection is required.");
        if (connection.ContainsKey("isProductionLike"))
            throw new RequestValidationException("invalid-connection", "Production-likeness belongs to the project environment, not to the server connection.");
        var errors = ProjectFragments.Validate(ProjectFragments.Environment, connection);
        if (errors.Count > 0)
            throw new RequestValidationException("invalid-connection",
                "The connection does not match the sentinel.yaml environment schema: " + string.Join("; ", errors.Take(5).Select(e => $"{e.InstancePath} {e.Message}".Trim())));

        // ADR-022 (M9.2): centrally, the delegated credential lives in a bound secret that only the token broker reads;
        // there is no person's machine to keep a sign-in on. Without a name, the dashboard's sign-in fills the default one.
        if (connection["auth"]?["type"]?.GetValue<string>() == "oauth" && connection["auth"]?["refreshToken"] is null)
        {
            if (defaultOAuthSecret is null)
                throw new RequestValidationException("oauth-refresh-token-required",
                    "Central runs need the credential in a secret: auth.refreshToken: ${secret:NAME}, holding the JSON from `sentinel auth export`, bound to this environment.");
            connection = connection.DeepClone().AsObject();
            connection["auth"]!["refreshToken"] = $"${{secret:{defaultOAuthSecret}}}";
        }
        var transport = ApiEnum.Parse<Transport>(connection["transport"]!.GetValue<string>(), "Transport");
        var endpoint = new JsonObject();
        foreach (var (name, value) in connection)
            if (name is not ("transport" or "auth")) endpoint[name] = value?.DeepClone();
        var auth = connection["auth"]?.DeepClone().AsObject() ?? new JsonObject();
        return (transport, endpoint.ToJsonString(), auth.ToJsonString());
    }

    /// <summary>What is audited about a server environment: no full connection (stdio environment variables may hold data).</summary>
    private static object Summary(ServerEnvironment e, int invalidatedBindings) => new
    {
        transport = ApiEnum.Format(e.Transport), e.EndpointHost, e.WorkerPoolId, dataClassification = ApiEnum.Format(e.DataClassification),
        defaultToolAction = ApiEnum.Format(e.DefaultToolAction), e.MaxParallelItems, invalidatedBindings,
    };

    internal async Task<(Project Project, McpServer Server, ServerEnvironment ServerEnvironment)> RequireServerEnvironmentAsync(
        ProjectRef project, string serverKey, string environmentKey, bool active, CancellationToken ct)
    {
        var p = active ? await projects.RequireActiveAsync(project, ct) : await projects.RequireAsync(project, ct);
        var server = await RequireServerAsync(p, serverKey, ct);
        if (active) RequireActive(server);
        var environment = RequireEnvironment(p, environmentKey);
        var serverEnvironment = await store.FindServerEnvironmentAsync(server.Id, environment.Id, ct)
            ?? throw new NotFoundException("server-environment-not-found", $"Server '{serverKey}' has no '{environmentKey}' environment.");
        return (p, server, serverEnvironment);
    }

    internal async Task<McpServer> RequireServerAsync(Project project, string serverKey, CancellationToken ct) =>
        await store.FindServerAsync(project.Id, serverKey, ct) ?? throw new NotFoundException("server-not-found", $"No server '{serverKey}'.");

    private static ProjectEnvironment RequireEnvironment(Project project, string environmentKey) =>
        project.Environments.SingleOrDefault(e => e.Key == environmentKey)
        ?? throw new NotFoundException("environment-not-found", $"Project '{project.Key}' has no environment '{environmentKey}'.");

    private static void RequireActive(McpServer server)
    {
        if (server.Status != ConfigurationStatus.Active) throw new ConflictException("server-archived", $"Server '{server.Key}' is archived and read-only.");
    }

    private async Task SaveAsync(string duplicateCode, string duplicateMessage, CancellationToken ct)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException(duplicateCode, duplicateMessage);
        }
    }

    private async Task SaveVersionedAsync(string what, CancellationToken ct)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (ConcurrencyConflictException)
        {
            throw new PreconditionFailedException($"The {what} changed since you read it; reload and retry.");
        }
    }

    private async Task<ServerDto> ToDtoAsync(Project project, McpServer server, IReadOnlyDictionary<Guid, string> poolKeys, CancellationToken ct)
    {
        var environments = await store.ServerEnvironmentsAsync(server.Id, ct);
        return ToDto(project, server, environments, poolKeys, await store.ServerChecksAsync([.. environments.Select(e => e.Id)], ct), clock.GetUtcNow().UtcDateTime);
    }

    /// <summary>Whether the environment's address answers, from its last check.</summary>
    private static ServerHealthDto Health(ServerEnvironment e, ServerCheck? check, DateTime now) => check?.State(e.Url, now) switch
    {
        true => new ServerHealthDto("up", check.CheckedUtc, check.SinceUtc),
        false => new ServerHealthDto("down", check.CheckedUtc, check.SinceUtc, check.Error),
        null => new ServerHealthDto("unknown"),
    };

    private static ServerDto ToDto(Project project, McpServer server, IReadOnlyList<ServerEnvironment> environments, IReadOnlyDictionary<Guid, string> poolKeys,
        IReadOnlyDictionary<Guid, ServerCheck>? checks = null, DateTime now = default)
    {
        var byId = project.Environments.ToDictionary(e => e.Id);
        return new ServerDto(server.Key, server.Name, ApiEnum.Format(server.Status),
            [.. environments.Select(e => ToDto(project, byId[e.ProjectEnvironmentId], e, poolKeys) with { Health = Health(e, checks?.GetValueOrDefault(e.Id), now) }).OrderBy(e => e.Environment, StringComparer.Ordinal)],
            Versions.ETag(server.RowVersion));
    }

    private static ServerEnvironmentDto ToDto(Project project, ProjectEnvironment environment, ServerEnvironment e, IReadOnlyDictionary<Guid, string> poolKeys)
    {
        var connection = Connection(e);
        return new ServerEnvironmentDto(environment.Key, environment.IsProductionLike, ApiEnum.Format(e.Transport), connection,
            ApiEnum.Format(e.DataClassification), ApiEnum.Format(DataClassificationPolicy.Effective(project.DataClassification, e.DataClassification)),
            ApiEnum.Format(e.DefaultToolAction), e.MaxParallelItems, e.EndpointHost, Versions.ETag(e.RowVersion),
            e.WorkerPoolId is { } pool ? poolKeys.GetValueOrDefault(pool) : null);
    }

    /// <summary>The connection in the sentinel.yaml environment shape (credentials as secret references only).</summary>
    public static JsonObject Connection(ServerEnvironment e)
    {
        var connection = new JsonObject { ["transport"] = ApiEnum.Format(e.Transport) };
        foreach (var (name, value) in JsonNode.Parse(e.EndpointConfig)!.AsObject())
            if (name != "$v") connection[name] = value?.DeepClone();
        var auth = JsonNode.Parse(e.AuthConfig)!.AsObject();
        auth.Remove("$v");
        if (auth.Count > 0) connection["auth"] = auth;
        return connection;
    }

    private static ToolPolicyDto ToDto(ToolPolicy t) =>
        new(t.ToolName, ApiEnum.Format(t.Classification), ApiEnum.Format(t.Action), t.BlockInvalidArguments, t.ConfirmedByUserId, t.ConfirmedUtc,
            t.SuggestedClassification is { } c ? ApiEnum.Format(c) : null, t.SuggestionReason, t.SuggestionSource);
}
