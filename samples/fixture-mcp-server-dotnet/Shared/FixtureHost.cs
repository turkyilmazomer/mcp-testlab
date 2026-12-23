using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace McpSentinel.Fixtures;

/// <summary>
/// Hosts the fixture tools over stdio or Streamable HTTP.
/// <code>
///   --stdio [--noisy-stdout]
///   --http --port N [--bind ADDRESS] [--legacy-sse]
/// </code>
/// <c>--bind</c>: listen address, default 127.0.0.1 (0.0.0.0 in a container, so other containers can reach it).
/// <c>--legacy-sse</c> also maps the deprecated HTTP+SSE endpoints (<c>/mcp/sse</c> + <c>/mcp/message</c>).
/// <c>--noisy-stdout</c> writes a non-JSON line to stdout before serving (violates the stdio transport rules).
/// <c>--oauth</c> (HTTP) requires a delegated OAuth 2.1 access token and serves the authorization server too (FixtureOAuth).
/// <c>--instructions TEXT</c>: the server's instructions for the model (default: none).
/// <c>--catalog-v2</c> (HTTP) also serves the tools of <see cref="FixtureToolsV2"/> under the same server version.
/// </summary>
public static class FixtureHost
{
    public static async Task<int> RunAsync(string[] args, string name, string version)
    {
        var info = new Implementation { Name = name, Version = version };
        // The same catalog with a behaviour change: get_stock reports one more than it should (regression tests).
        FixtureTools.StockDrift = args.Contains("--stock-drift") ? 1 : 0;

        var textIndex = Array.IndexOf(args, "--instructions");
        var instructions = textIndex >= 0 && textIndex + 1 < args.Length ? args[textIndex + 1] : null;

        if (args.Contains("--stdio"))
        {
            if (args.Contains("--noisy-stdout"))
            {
                Console.Out.WriteLine("INFO fixture starting (a log line on stdout violates the stdio transport rules)");
            }

            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
            builder.Services.AddMcpServer(o => { o.ServerInfo = info; o.ServerInstructions = instructions; }).WithStdioServerTransport().WithTools<FixtureTools>();
            await builder.Build().RunAsync();
            return 0;
        }

        var portIndex = Array.IndexOf(args, "--port");
        if (!args.Contains("--http") || portIndex < 0 || portIndex + 1 >= args.Length || !int.TryParse(args[portIndex + 1], out var port))
        {
            Console.Error.WriteLine("usage: --stdio [--noisy-stdout] | --http --port N");
            return 2;
        }

        var web = WebApplication.CreateBuilder();
        web.Logging.ClearProviders();
        web.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        var bindIndex = Array.IndexOf(args, "--bind");
        var bind = bindIndex >= 0 && bindIndex + 1 < args.Length && System.Net.IPAddress.TryParse(args[bindIndex + 1], out var address) ? address.ToString() : "127.0.0.1";
        web.WebHost.UseUrls($"http://{bind}:{port}");
        var legacySse = args.Contains("--legacy-sse");
        // The deprecated transport is exactly what this fixture exists to serve (legacy-sse tests); test-only, local clients.
#pragma warning disable MCP9004
        var server = web.Services.AddMcpServer(o => { o.ServerInfo = info; o.ServerInstructions = instructions; }).WithHttpTransport(o => o.EnableLegacySse = legacySse).WithTools<FixtureTools>();
        if (args.Contains("--catalog-v2")) server.WithTools<FixtureToolsV2>();
#pragma warning restore MCP9004
        var app = web.Build();
        if (args.Contains("--oauth")) FixtureOAuth.Map(app);   // ADR-022: delegated OAuth like servers that act for a person
        app.MapMcp("/mcp");
        await app.RunAsync();
        return 0;
    }
}
