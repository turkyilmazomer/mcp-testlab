using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Application.Executions;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Workers;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Execution;
using McpSentinel.Domain.Registry;
using McpSentinel.Evaluation.Regression;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios.Json;

namespace McpSentinel.Application.Registry;

/// <summary>
/// Discovery as a worker job (ARCHITECTURE §8, DOMAIN-MODEL §3): a person asks for it, a worker of the environment's
/// pool connects through the egress policy and lists the tools, and the platform records what it saw — a deduplicated
/// catalog snapshot, the diff from the environment's previous one, the server version (with label drift), and an
/// unconfirmed policy for every new tool. The catalog hash is recomputed here, never taken from the worker.
/// </summary>
public sealed class DiscoveryService(
    ICatalogStore catalog, IRegistryStore registry, IExecutionStore executions, ServerRegistryService servers, ProjectService projects, ExecutionLimits limits,
    IUnitOfWork unitOfWork, TimeProvider clock, Audit.AuditLog audit)
{
    public async Task<DiscoveryDto> RequestAsync(Caller caller, ProjectRef project, string serverKey, string environmentKey, CancellationToken ct)
    {
        var (p, server, environment) = await servers.RequireServerEnvironmentAsync(project, serverKey, environmentKey, active: true, ct);
        // ADR-009: central workers never start processes; stdio servers are discovered with the CLI.
        if (environment.Transport == Transport.Stdio)
            throw new RequestValidationException("stdio-not-central", $"'{serverKey}/{environmentKey}' uses stdio, which only runs locally with the CLI (ADR-009).");
        var pool = await servers.PoolOfAsync(environment, $"the discovery of '{serverKey}/{environmentKey}'", ct);

        var now = clock.GetUtcNow().UtcDateTime;
        var job = Job.ForDiscovery(p.Id, pool.Id, limits.MaxAttempts, now);   // tools/list and probes only: safe to run again
        executions.Add(job);
        var discovery = Discovery.Request(p.Id, environment.Id, job.Id, caller.UserId, now);
        catalog.Add(discovery);
        await audit.RecordAsync("discovery.requested", "server-environment", $"{serverKey}/{environmentKey}", p.Id, new { discovery = discovery.Id }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return await ToDtoAsync(discovery, server.Key, environmentKey, ct);
    }

    public async Task<DiscoveryDto> GetAsync(ProjectRef project, Guid discoveryId, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var discovery = await catalog.GetDiscoveryAsync(p.Id, discoveryId, ct) ?? throw new NotFoundException("discovery-not-found", "No such discovery.");
        var environment = (await registry.GetServerEnvironmentAsync(discovery.ServerEnvironmentId, ct))!;
        var server = (await registry.ListServersAsync(p.Id, ct)).Single(s => s.Id == environment.ServerId);
        return await ToDtoAsync(discovery, server.Key, p.Environments.Single(e => e.Id == environment.ProjectEnvironmentId).Key, ct);
    }

    public async Task<IReadOnlyList<DiscoveryDto>> ListAsync(ProjectRef project, string serverKey, int? limit, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var server = await servers.RequireServerAsync(p, serverKey, ct);
        var environments = (await registry.ServerEnvironmentsAsync(server.Id, ct))
            .ToDictionary(e => e.Id, e => p.Environments.Single(pe => pe.Id == e.ProjectEnvironmentId).Key);
        var result = new List<DiscoveryDto>();
        foreach (var d in await catalog.ListDiscoveriesAsync(server.Id, Math.Clamp(limit ?? 20, 1, 100), ct))
            result.Add(await ToDtoAsync(d, server.Key, environments[d.ServerEnvironmentId], ct));
        return result;
    }

    public async Task<IReadOnlyList<ServerVersionDto>> VersionsAsync(ProjectRef project, string serverKey, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var server = await servers.RequireServerAsync(p, serverKey, ct);
        var result = new List<ServerVersionDto>();
        foreach (var v in (await catalog.VersionsAsync(server.Id, ct)).OrderByDescending(v => v.FirstSeenUtc))
        {
            var snapshot = (await catalog.GetSnapshotAsync(v.SnapshotId, ct))!;
            result.Add(new ServerVersionDto(v.Label, ApiEnum.Format(v.Source), snapshot.Id, Hex(snapshot.ContentHash), snapshot.ToolCount, v.FirstSeenUtc, v.LabelDrift));
        }

        return result;
    }

    public async Task<CatalogSnapshotDto> SnapshotAsync(ProjectRef project, string serverKey, Guid snapshotId, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var server = await servers.RequireServerAsync(p, serverKey, ct);
        var snapshot = await catalog.GetSnapshotAsync(snapshotId, ct);
        if (snapshot is null || snapshot.ServerId != server.Id) throw new NotFoundException("snapshot-not-found", "No such catalog snapshot of this server.");
        var definitions = (await catalog.DefinitionsAsync([.. snapshot.Tools.Select(t => t.DefinitionHash)], ct)).ToDictionary(d => Hex(d.DefinitionHash));
        var tools = snapshot.Tools.OrderBy(t => t.ToolName, StringComparer.Ordinal).Select(t => JsonNode.Parse(definitions[Hex(t.DefinitionHash)].Definition)!.AsObject()).ToList();
        var diff = await catalog.DiffIntoAsync(snapshot.Id, ct);
        var changes = diff is null
            ? []
            : JsonNode.Parse(diff.Changes)!["changes"]!.AsArray().Select(c => new CatalogChangeDto(c!["kind"]!.GetValue<string>(), c["tool"]!.GetValue<string>(),
                c["description"]!.GetValue<string>())).ToList();
        return new CatalogSnapshotDto(Summary(snapshot), tools, diff?.FromSnapshotId, changes);
    }

    /// <summary>
    /// The worker's result (lease checked by the caller). A refused or failed connection fails the discovery; otherwise the
    /// catalog is stored and the discovery completes. Not saved here: the caller saves with the job's completion.
    /// </summary>
    internal async Task RecordAsync(Discovery discovery, ServerEnvironment environment, DiscoveryResultRequest result, Audit.AuditActor actor, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (result.Error is not null || result.Server is null)
        {
            discovery.Fail(result.Error ?? "The worker reported no server information.", now);
            await audit.RecordAsync("discovery.failed", "discovery", discovery.Id.ToString(), discovery.ProjectId, new { error = discovery.Error }, actor: actor, ct: ct);
            return;
        }

        var definitions = result.Tools.Select(raw => (Name: raw["name"]?.ToString() ?? "", Raw: raw, Hash: Bytes(JsonCanonicalizer.Hash(raw)))).ToList();
        if (definitions.Any(d => d.Name.Length == 0) || definitions.Select(d => d.Name).Distinct(StringComparer.Ordinal).Count() != definitions.Count)
        {
            // A catalog with unnamed or duplicate tools cannot be keyed by name; the conformance findings say what is wrong.
            discovery.Fail("The server's tool catalog has unnamed or duplicate tools (see the conformance findings).", now);
            return;
        }

        // The engine's catalog hash: canonical raw definitions ordered by name (ScenarioRunner.Discover).
        var contentHash = Bytes(JsonCanonicalizer.Hash(new JsonArray([.. definitions.OrderBy(d => d.Name, StringComparer.Ordinal).Select(d => (JsonNode)d.Raw.DeepClone())])));
        var snapshot = await catalog.FindSnapshotAsync(environment.ServerId, contentHash, ct);
        if (snapshot is null)
        {
            var stored = (await catalog.DefinitionsAsync([.. definitions.Select(d => d.Hash)], ct)).Select(d => Hex(d.DefinitionHash)).ToHashSet(StringComparer.Ordinal);
            foreach (var d in definitions.Where(d => stored.Add(Hex(d.Hash))))
                catalog.Add(ToolDefinitionContent.Of(d.Hash, d.Name, d.Raw["title"]?.ToString(), d.Raw["description"]?.ToString(), d.Raw.ToJsonString()));
            var info = new JsonObject { ["name"] = result.Server.Name, ["version"] = result.Server.Version, ["transport"] = result.Server.Transport };
            snapshot = ToolCatalogSnapshot.Capture(environment.ServerId, contentHash, result.Server.Era, result.Server.ProtocolVersion, info.ToJsonString(),
                definitions.Select(d => (d.Name, d.Hash)), now);
            catalog.Add(snapshot);
        }

        // What changed since this environment's previous discovery.
        var previous = await catalog.PreviousSnapshotAsync(environment.Id, discovery.CreatedUtc, ct);
        var changed = previous is { } prev && prev != snapshot.Id;
        var breaking = false;
        if (changed && await catalog.FindDiffAsync(previous!.Value, snapshot.Id, ct) is null)
        {
            var before = await ToolDefinitionsAsync((await catalog.GetSnapshotAsync(previous.Value, ct))!, ct);
            var after = definitions.Select(d => Engine(d.Raw)).ToList();
            var changes = CatalogDiff.Compare(before, after);
            breaking = changes.Any(c => c.Kind == CatalogChangeKind.Breaking);
            var json = new JsonObject
            {
                ["changes"] = new JsonArray([.. changes.Select(c => (JsonNode)new JsonObject
                {
                    ["kind"] = System.Text.Json.JsonNamingPolicy.KebabCaseLower.ConvertName(c.Kind.ToString()), ["tool"] = c.Tool, ["description"] = c.Description,
                })]),
            };
            catalog.Add(CatalogDiffRecord.Between(environment.ServerId, previous.Value, snapshot.Id, json.ToJsonString(), breaking, now));
        }

        // The version seen with this catalog: serverInfo.version, or the short catalog hash when the server reports none.
        var label = string.IsNullOrWhiteSpace(result.Server.Version) ? "catalog-" + Convert.ToHexStringLower(contentHash)[..12] : result.Server.Version.Trim();
        var versions = await catalog.VersionsAsync(environment.ServerId, ct);
        var version = versions.FirstOrDefault(v => v.Label == label && v.SnapshotId == snapshot.Id);
        if (version is null)
        {
            version = ServerVersion.Observe(environment.ServerId, label, ServerVersionSource.Discovered, snapshot.Id,
                labelDrift: versions.Any(v => v.Label == label && v.SnapshotId != snapshot.Id), now);
            catalog.Add(version);
        }

        // New tools start unknown and unconfirmed with the environment's default action; annotations are a suggestion only.
        var known = (await registry.ToolPoliciesAsync(environment.Id, ct)).Select(t => t.ToolName).ToHashSet(StringComparer.Ordinal);
        var added = definitions.Where(d => !known.Contains(d.Name)).ToList();
        foreach (var d in added)
            registry.AddToolPolicy(ToolPolicy.Discovered(environment.Id, d.Name, environment.DefaultToolAction, ToolPolicy.Suggest(d.Raw["annotations"] as JsonObject)));

        // A confirmed decision does not carry over to a tool whose input schema or annotations changed (the name alone says
        // nothing: "get_record" may delete now). Descriptions and metadata change with every release and are left out.
        var reopened = new List<string>();
        if (changed)
        {
            static string Contract(ToolDefinition t) =>
                JsonCanonicalizer.Canonicalize(new JsonObject { ["inputSchema"] = t.InputSchema?.DeepClone(), ["annotations"] = t.Annotations?.DeepClone() });
            var before = (await ToolDefinitionsAsync((await catalog.GetSnapshotAsync(previous!.Value, ct))!, ct)).ToDictionary(t => t.Name, Contract, StringComparer.Ordinal);
            foreach (var d in definitions)
            {
                if (!before.TryGetValue(d.Name, out var old) || old == Contract(Engine(d.Raw))) continue;
                if (await registry.FindToolPolicyAsync(environment.Id, d.Name, ct) is not { ConfirmedUtc: not null } policy) continue;
                policy.Reopen(environment.DefaultToolAction, ToolPolicy.Suggest(d.Raw["annotations"] as JsonObject));
                reopened.Add(d.Name);
            }
        }

        // It answered just now: a run need not wait for the next check.
        if (environment.Url is { } url)
        {
            if ((await registry.ServerChecksAsync([environment.Id], ct)).GetValueOrDefault(environment.Id) is { } check) check.Record(url, null, now);
            else registry.AddServerCheck(ServerCheck.First(environment.Id, url, null, now));
        }

        discovery.Complete(snapshot.Id, version.Id, changed, result.Findings?.ToJsonString(), now);
        await audit.RecordAsync("discovery.completed", "discovery", discovery.Id.ToString(), discovery.ProjectId, new
        {
            catalogHash = Hex(contentHash), tools = definitions.Count, version = label, version.LabelDrift, catalogChanged = changed, breaking, policiesReopened = reopened,
            newTools = added.Select(d => d.Name),
        }, actor: actor, ct: ct);
    }

    private async Task<List<ToolDefinition>> ToolDefinitionsAsync(ToolCatalogSnapshot snapshot, CancellationToken ct) =>
        [.. (await catalog.DefinitionsAsync([.. snapshot.Tools.Select(t => t.DefinitionHash)], ct)).Select(d => Engine(JsonNode.Parse(d.Definition)!.AsObject()))];

    /// <summary>The engine's view of a raw definition, as ScenarioRunner builds it.</summary>
    private static ToolDefinition Engine(JsonObject raw) => new()
    {
        Name = raw["name"]?.ToString() ?? "",
        Title = raw["title"]?.ToString(),
        Description = raw["description"]?.ToString(),
        InputSchema = raw["inputSchema"]?.DeepClone(),
        OutputSchema = raw["outputSchema"]?.DeepClone(),
        Annotations = raw["annotations"]?.DeepClone() as JsonObject,
        Raw = raw,
    };

    private async Task<DiscoveryDto> ToDtoAsync(Discovery d, string serverKey, string environmentKey, CancellationToken ct)
    {
        var snapshot = d.SnapshotId is { } s ? await catalog.GetSnapshotAsync(s, ct) : null;
        var version = d.ServerVersionId is { } v ? await catalog.GetVersionAsync(v, ct) : null;
        return new DiscoveryDto(d.Id, serverKey, environmentKey, ApiEnum.Format(d.Status), d.CreatedUtc, d.CompletedUtc, d.Error,
            snapshot is null ? null : Summary(snapshot), version?.Label, version?.LabelDrift ?? false, d.CatalogChanged,
            d.Findings is null ? null : JsonNode.Parse(d.Findings)!.AsObject());
    }

    internal static CatalogSnapshotSummaryDto Summary(ToolCatalogSnapshot s)
    {
        var info = JsonNode.Parse(s.ServerInfo)!;
        return new CatalogSnapshotSummaryDto(s.Id, Hex(s.ContentHash), s.ToolCount, s.ProtocolEra, s.ProtocolVersion, info["name"]?.GetValue<string>(),
            info["version"]?.GetValue<string>(), s.CapturedUtc);
    }

    private static byte[] Bytes(string sha256) => Convert.FromHexString(sha256["sha256:".Length..]);

    private static string Hex(byte[] hash) => "sha256:" + Convert.ToHexStringLower(hash);
}
