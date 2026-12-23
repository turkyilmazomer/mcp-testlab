using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Protocol;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Orchestration;

/// <summary>Which tools a run may call in one server environment, and which it blocks.</summary>
public sealed record LiveToolAccess(string Server, string Environment, bool ProductionLike)
{
    public IReadOnlyList<string> Live { get; init; } = [];
    public IReadOnlyList<string> Blocked { get; init; } = [];

    /// <summary>Names in <c>allowLiveTools</c> that the server does not have (a typing mistake allows nothing, silently).</summary>
    public IReadOnlyList<string> Unknown { get; init; } = [];

    /// <summary>Why the tools could not be listed.</summary>
    public string? Error { get; init; }
}

/// <summary>
/// The local rule for calling a real server (no platform tool policies, SECURITY §11): only tools the server annotates
/// <c>readOnlyHint: true</c>, and those the environment names in <c>allowLiveTools</c>. A tool without annotations counts as
/// one that writes. The rule is asked only when a call is about to leave: stubs and recordings never reach a server.
/// </summary>
public static class LiveTools
{
    /// <summary>Why the tool may not be called, or null when it may.</summary>
    public static string? Refusal(ServerEnvironmentConfig environment, IReadOnlyList<ToolDefinition> catalog, string tool)
    {
        if (!environment.IsProductionLike && environment.AllowLiveTools.Contains(tool, StringComparer.Ordinal)) return null;
        var definition = catalog.FirstOrDefault(t => t.Name == tool);
        if (definition?.Annotations?["readOnlyHint"] is JsonValue v && v.GetValueKind() == JsonValueKind.True) return null;
        return definition is null ? "the server has no such tool"
            : environment.IsProductionLike ? "not annotated read-only, in a production-like environment"
            : "not annotated read-only, and not in this environment's allowLiveTools";
    }

    public static async Task<LiveToolAccess> AccessAsync(string server, string name, ServerEndpoint endpoint, ServerEnvironmentConfig environment, SessionOptions options, CancellationToken ct)
    {
        var access = new LiveToolAccess(server, name, environment.IsProductionLike);
        try
        {
            await using var session = await McpSessionFactory.ConnectAsync(endpoint, options, cancellationToken: ct).ConfigureAwait(false);
            var discovery = await session.DiscoverToolsAsync(ct).ConfigureAwait(false);
            if (discovery.Error is { } error) return access with { Error = error };
            var catalog = discovery.Tools.Select(ToolDefinition.FromRaw).ToList();
            var names = catalog.Select(t => t.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            return access with
            {
                Live = [.. names.Where(t => Refusal(environment, catalog, t) is null)],
                Blocked = [.. names.Where(t => Refusal(environment, catalog, t) is not null)],
                Unknown = [.. environment.AllowLiveTools.Except(names, StringComparer.Ordinal)],
            };
        }
        catch (Exception ex) when (ex is McpConnectException or System.ComponentModel.Win32Exception or IOException or InvalidOperationException or ArgumentException)
        {
            return access with { Error = ex.Message };   // the scenarios will run into the same problem and report it properly
        }
    }
}
