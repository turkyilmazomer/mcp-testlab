using System.Text.Json.Nodes;

namespace McpSentinel.Tests.Shared;

/// <summary>The library fixture (samples/fixture-mcp-server-library) with what tests need besides MCP: tokens and the counters.</summary>
internal sealed class LibraryServer(HttpFixture fixture) : IAsyncDisposable
{
    private readonly HttpClient _http = new();

    public Uri Url => fixture.Url;

    public static async Task<LibraryServer> StartAsync(params string[] options) => new(await Fixtures.StartHttpAsync(Fixtures.Library, options));

    public Uri TokenUrl(string user) => new(Url, $"/fixture/token?user={user}");

    public async Task<string> TokenAsync(string user)
    {
        using var answer = await _http.PostAsync(TokenUrl(user), null);
        return await answer.EnsureSuccessStatusCode().Content.ReadAsStringAsync();
    }

    public async Task<JsonNode> StateAsync() => JsonNode.Parse(await _http.GetStringAsync(new Uri(Url, "/fixture/state")))!;

    /// <summary>How many calls of a tool that changes data have reached the server.</summary>
    public async Task<int> WritesAsync() => (await StateAsync())["writes"]!.GetValue<int>();

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await fixture.DisposeAsync();
    }
}
