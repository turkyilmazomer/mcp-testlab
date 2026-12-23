using System.Text.Json.Nodes;
using McpSentinel.Tests.Shared;

namespace McpSentinel.Protocol.Tests;

public sealed class McpSessionTests
{
    private static readonly SessionOptions Options = new() { RequestTimeout = TimeSpan.FromSeconds(10), ConnectTimeout = TimeSpan.FromSeconds(30) };

    private static ServerEndpoint Stdio(string fixture, params string[] extra) =>
        new() { Transport = "stdio", Command = "dotnet", Args = [Fixtures.Dll(fixture), .. (extra.Length == 0 && fixture != Fixtures.Raw ? ["--stdio"] : extra)] };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(Fixtures.Modern, "modern", "2026-07-28", "server/discover")]
    [InlineData(Fixtures.Legacy, "legacy", "2025-11-25", "initialize")]
    public async Task Stdio_connects_in_the_servers_era_and_records_the_handshake(string fixture, string era, string version, string firstMethodSeen)
    {
        await using var session = await McpSessionFactory.ConnectAsync(Stdio(fixture), Options, cancellationToken: Ct);
        Assert.Equal(era, session.Server.Era);
        Assert.Equal(version, session.Server.ProtocolVersion);
        Assert.StartsWith("sentinel-fixture", session.Server.Name, StringComparison.Ordinal);
        Assert.Contains(session.Recording, r => r.Outgoing && r.Text.Contains($"\"method\":\"{firstMethodSeen}\"", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Fixtures.Modern, "modern")]
    [InlineData(Fixtures.Legacy, "legacy")]
    public async Task Streamable_http_connects_in_the_servers_era(string fixture, string era)
    {
        await using var server = await Fixtures.StartHttpAsync(fixture);
        await using var session = await McpSessionFactory.ConnectAsync(new ServerEndpoint { Transport = "streamable-http", Url = server.Url }, Options, cancellationToken: Ct);
        Assert.Equal(era, session.Server.Era);
        var discovery = await session.DiscoverToolsAsync(Ct);
        Assert.Contains(discovery.Tools, t => t["name"]!.GetValue<string>() == "get_stock");
    }

    [Fact]
    public async Task Deprecated_http_sse_transport_works_end_to_end()
    {
        // HTTP+SSE: GET /sse opens the event stream, which announces a per-session POST URL (spec 2024-11-05).
        await using var server = await Fixtures.StartHttpAsync(Fixtures.Legacy, "--legacy-sse");
        await using var session = await McpSessionFactory.ConnectAsync(
            new ServerEndpoint { Transport = "legacy-sse", Url = new Uri(server.Url + "/sse") }, Options, cancellationToken: Ct);
        Assert.Equal("legacy", session.Server.Era);
        Assert.Equal("legacy-sse", session.Server.Transport);
        var discovery = await session.DiscoverToolsAsync(Ct);
        Assert.Contains(discovery.Tools, t => t["name"]!.GetValue<string>() == "get_stock");
        var result = await session.CallToolAsync("get_stock", new JsonObject { ["sku"] = "AB-1234", ["warehouse"] = "IST" }, TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(18, result.Result!["structuredContent"]!["quantity"]!.GetValue<int>());
        Assert.Contains(session.Recording, r => r.Layer == "http" && r.Text.Contains("text/event-stream", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Http_exchanges_are_recorded_with_status_content_type_and_mcp_headers()
    {
        await using var server = await Fixtures.StartHttpAsync(Fixtures.Legacy);
        await using var session = await McpSessionFactory.ConnectAsync(new ServerEndpoint { Transport = "streamable-http", Url = server.Url }, Options, cancellationToken: Ct);
        var http = session.Recording.Where(r => r.Layer == "http").Select(r => JsonNode.Parse(r.Text)!).ToList();
        Assert.Contains(http, h => h["status"]!.GetValue<int>() == 200 && h["responseHeaders"]?["Mcp-Session-Id"] is not null);   // issued at initialize
        Assert.Contains(http, h => h["requestHeaders"]?["MCP-Protocol-Version"]?.ToString() == "2025-11-25");

        var raw = await session.RawHttpProbeAsync("t", "{\"jsonrpc\":", new Dictionary<string, string>(), Ct);
        Assert.NotNull(raw);
        Assert.NotNull(raw!.HttpStatus);
        await using var stdio = await McpSessionFactory.ConnectAsync(Stdio(Fixtures.Legacy), Options, cancellationToken: Ct);
        Assert.Null(await stdio.RawHttpProbeAsync("t", "{}", new Dictionary<string, string>(), Ct));
    }

    [Theory]
    [InlineData(Fixtures.Modern)]
    [InlineData(Fixtures.Legacy)]
    public async Task Discovery_and_calls_return_raw_wire_data(string fixture)
    {
        await using var session = await McpSessionFactory.ConnectAsync(Stdio(fixture), Options, cancellationToken: Ct);
        var discovery = await session.DiscoverToolsAsync(Ct);
        Assert.Null(discovery.Error);
        Assert.Equal(["add", "adjust_stock", "get_stock", "list_warehouses", "slow"], discovery.Tools.Select(t => t["name"]!.GetValue<string>()).Order());

        var result = await session.CallToolAsync("get_stock", new JsonObject { ["sku"] = "AB-1234", ["warehouse"] = "IST" }, TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(18, result.Result!["structuredContent"]!["quantity"]!.GetValue<int>());

        var unknown = await session.CallToolAsync("no_such_tool", [], TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(-32602, unknown.ErrorCode);

        var failing = await session.CallToolAsync("get_stock", new JsonObject { ["sku"] = "ZZ-0", ["warehouse"] = "IST" }, TimeSpan.FromSeconds(10), Ct);
        Assert.True(failing.Result!["isError"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Non_json_stdout_lines_are_recorded_even_though_the_sdk_ignores_them()
    {
        await using var session = await McpSessionFactory.ConnectAsync(Stdio(Fixtures.Modern, "--stdio", "--noisy-stdout"), Options, cancellationToken: Ct);
        await session.DiscoverToolsAsync(Ct);
        var noise = Assert.Single(session.Recording, r => r.Layer == "stdout-raw");
        Assert.Contains("INFO fixture starting", noise.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Fixtures.Modern)]
    [InlineData(Fixtures.Legacy)]
    public async Task Timeouts_cancel_the_work_on_the_server_over_stdio(string fixture)
    {
        await using var session = await McpSessionFactory.ConnectAsync(Stdio(fixture), Options, cancellationToken: Ct);
        var result = await session.CallToolAsync("slow", new JsonObject { ["ms"] = 3000 }, TimeSpan.FromMilliseconds(300), Ct);
        Assert.True(result.TimedOut);
        await WaitFor(() => session.Stderr.Any(l => l.Contains("FIXTURE slow:", StringComparison.Ordinal)));
        Assert.Contains(session.Stderr, l => l.Contains("FIXTURE slow: cancelled", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Fixtures.Modern)]
    [InlineData(Fixtures.Legacy)]   // spike S1: without Sentinel's explicit notifications/cancelled the legacy server keeps running
    public async Task Timeouts_cancel_the_work_on_the_server_over_http(string fixture)
    {
        await using var server = await Fixtures.StartHttpAsync(fixture);
        await using var session = await McpSessionFactory.ConnectAsync(new ServerEndpoint { Transport = "streamable-http", Url = server.Url }, Options, cancellationToken: Ct);
        var result = await session.CallToolAsync("slow", new JsonObject { ["ms"] = 3000 }, TimeSpan.FromMilliseconds(300), Ct);
        Assert.True(result.TimedOut);
        await WaitFor(() => server.Output.Any(l => l.Contains("FIXTURE slow:", StringComparison.Ordinal)));
        Assert.Contains(server.Output, l => l.Contains("FIXTURE slow: cancelled", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Probes_return_the_exact_wire_response()
    {
        await using var session = await McpSessionFactory.ConnectAsync(Stdio(Fixtures.Legacy), Options, cancellationToken: Ct);
        var probe = await session.ProbeAsync("unknown-method", "sentinel/probe-unknown-method", [], Ct);
        Assert.Equal(-32601, probe.Response!["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task Modern_http_unknown_method_404_still_yields_the_json_rpc_error()
    {
        await using var server = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var session = await McpSessionFactory.ConnectAsync(new ServerEndpoint { Transport = "streamable-http", Url = server.Url }, Options, cancellationToken: Ct);
        var probe = await session.ProbeAsync("unknown-method", "sentinel/probe-unknown-method", [], Ct);
        Assert.Equal(-32601, probe.Response!["error"]!["code"]!.GetValue<int>());
        Assert.Equal(404, probe.HttpStatus);
    }

    [Fact]
    public async Task Endless_pagination_is_stopped()
    {
        await using var session = await McpSessionFactory.ConnectAsync(Stdio(Fixtures.Raw, "--fault", "pagination-loop", "--page-size", "2"), Options, cancellationToken: Ct);
        var discovery = await session.DiscoverToolsAsync(Ct);
        Assert.True(discovery.Aborted);
        Assert.Contains("repeated", discovery.AbortReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pagination_collects_all_pages()
    {
        await using var session = await McpSessionFactory.ConnectAsync(Stdio(Fixtures.Raw, "--page-size", "2"), Options, cancellationToken: Ct);
        var discovery = await session.DiscoverToolsAsync(Ct);
        Assert.False(discovery.Aborted);
        Assert.Equal(6, discovery.Tools.Count);
        Assert.Equal(3, discovery.Pages);
    }

    [Fact]
    public async Task Responses_with_wrong_ids_time_out_and_stay_in_the_recording()
    {
        await using var session = await McpSessionFactory.ConnectAsync(Stdio(Fixtures.Raw, "--fault", "wrong-id"), Options with { RequestTimeout = TimeSpan.FromSeconds(2) }, cancellationToken: Ct);
        var discovery = await session.DiscoverToolsAsync(Ct);
        Assert.NotNull(discovery.Error);
        Assert.Contains(session.Recording, r => !r.Outgoing && r.Text.Contains("-wrong\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Child_process_does_not_inherit_sentinel_secrets()
    {
        Environment.SetEnvironmentVariable("SENTINEL_SECRET_TEST_LEAK", "do-not-leak");
        try
        {
            var endpoint = new ServerEndpoint
            {
                Transport = "stdio", Command = "/bin/sh",
                Args = ["-c", "env | grep -c SENTINEL_SECRET_TEST_LEAK >&2; exec dotnet \"$0\" --stdio", Fixtures.Dll(Fixtures.Legacy)],
            };
            if (!File.Exists("/bin/sh")) return; // non-POSIX agents
            await using var session = await McpSessionFactory.ConnectAsync(endpoint, Options, cancellationToken: Ct);
            await WaitFor(() => session.Stderr.Count > 0);
            Assert.Equal("0", session.Stderr[0].Trim());
        }
        finally
        {
            Environment.SetEnvironmentVariable("SENTINEL_SECRET_TEST_LEAK", null);
        }
    }

    [Fact]
    public async Task Failed_connections_keep_the_recording()
    {
        var ex = await Assert.ThrowsAsync<McpConnectException>(() =>
            McpSessionFactory.ConnectAsync(new ServerEndpoint { Transport = "stdio", Command = "dotnet", Args = [Fixtures.Dll(Fixtures.Raw), "--fault", "wrong-id"] },
                Options with { ConnectTimeout = TimeSpan.FromSeconds(1) }, cancellationToken: Ct).AsTask());
        Assert.NotNull(ex.Recording);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(100);
    }
}

file static class TaskExtensions
{
    public static Task<T> AsTask<T>(this Task<T> task) => task;
}
