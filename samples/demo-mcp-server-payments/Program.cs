using System.Globalization;
using System.Text.Json;
using McpSentinel.Samples.Payments;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

// Demonstration MCP server: the payments back office of an online shop, as a support assistant would reach it.
// Streamable HTTP without sign-in. Every person, payment and number in it is made up, and nothing is ever changed.
//
//   McpSentinel.Samples.PaymentsServer --port N [--bind ADDRESS]      (default address 127.0.0.1; endpoint /mcp)
if (!int.TryParse(Option("--port"), NumberStyles.None, CultureInfo.InvariantCulture, out var port))
{
    Console.Error.WriteLine("usage: --port N [--bind ADDRESS]");
    return 2;
}

var json = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
var builder = WebApplication.CreateBuilder();
builder.WebHost.UseUrls($"http://{Option("--bind") ?? "127.0.0.1"}:{port.ToString(CultureInfo.InvariantCulture)}");
builder.Services.AddMcpServer(o => o.ServerInfo = new Implementation { Name = "payments-demo", Version = "1.0.0" })
    .WithHttpTransport(o => o.Stateless = true)
    .WithTools<PaymentTools>(json);

var app = builder.Build();
app.MapMcp("/mcp");
await app.RunAsync();
return 0;

string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
