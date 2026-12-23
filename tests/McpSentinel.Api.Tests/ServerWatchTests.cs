using System.Net;
using System.Net.Sockets;
using McpSentinel.Worker;

namespace McpSentinel.Api.Tests;

/// <summary>What a worker's look at a server's address says: any answer is "up", no answer or an empty gateway "down".</summary>
public sealed class ServerWatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Answers(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request, cancellationToken);
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(401, true)]    // wants a sign-in: it is there
    [InlineData(404, true)]    // it answers; whether the path is right is the discovery's question
    [InlineData(405, true)]    // what most MCP servers say to HEAD
    [InlineData(500, true)]
    [InlineData(502, false)]
    [InlineData(503, false)]
    [InlineData(504, false)]
    public async Task Any_answer_but_an_empty_gateway_means_the_server_is_up(int status, bool up)
    {
        using var http = new HttpClient(new Answers((request, _) =>
        {
            Assert.Equal(HttpMethod.Head, request.Method);
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status));
        }));
        Assert.Equal(up, await ServerWatch.CheckAsync(http, "https://stock.test/mcp", Ct) is null);
    }

    [Fact]
    public async Task No_answer_says_why()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();   // nobody listens there now
        using var http = new HttpClient();
        Assert.False(string.IsNullOrWhiteSpace(await ServerWatch.CheckAsync(http, $"http://127.0.0.1:{port}/mcp", Ct)));
    }
}
