using System.Globalization;
using McpSentinel.Fixtures.Library;
using ModelContextProtocol.Protocol;

// Fixture MCP server for a kind of server the inventory fixtures do not cover: a personal library account behind short-lived
// user tokens. Streamable HTTP, stateless, initialize-based (2025-11-25). Every person and number in it is made up.
//
//   McpSentinel.Fixtures.LibraryServer --http --port N [--token-header NAME] [--token-calls N] [--token-seconds N]
//                                 [--test-mode] [--slow-ms N] [--soft-refusal]
//
//   --token-header   header that carries the user token (default user_token); needed for tools/call only
//   --token-calls    a token stops working after N tool calls        (default: never)
//   --token-seconds  a token stops working after N seconds           (default: never)
//   --test-mode      the X-Test-User header runs a call as another person; without this option it is refused with 403
//   --soft-refusal   a refused token is answered with HTTP 200 and the JSON-RPC error alone, as some servers do
//   --slow-ms        how long get_summary_status waits for its "back end" (default 1000)
//
// For tests, outside MCP: POST /fixture/token?user=U1001 answers a new token as plain text (&calls=N: one that stops
// working after N tool calls, whatever --token-calls says; 0 is expired from the start); GET /fixture/state answers
// the counters of FixtureState as JSON.
if (!args.Contains("--http") || !int.TryParse(Option("--port"), out var port))
{
    Console.Error.WriteLine("usage: --http --port N [--token-header NAME] [--token-calls N] [--token-seconds N] [--test-mode] [--slow-ms N] [--soft-refusal]");
    return 2;
}

var state = new FixtureState
{
    TokenCalls = Number("--token-calls"),
    TokenLifetime = Number("--token-seconds") is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
    SlowDelay = TimeSpan.FromMilliseconds(Number("--slow-ms") ?? 1000),
};

var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.WebHost.UseUrls($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}");
builder.Services.AddSingleton(state).AddHttpContextAccessor();
builder.Services.AddMcpServer(o =>
{
    o.ServerInfo = new Implementation { Name = "sentinel-fixture-library", Version = "1.0.0" };
    o.ProtocolVersion = "2025-11-25";
    o.ServerInstructions = "Bu sunucu üyenin kendi kütüphane kayıtlarını okur ve çalışma odası ayırtır. İstenen günleri sormadan oda ayırtma.";
}).WithHttpTransport(o => o.Stateless = true).WithTools<LibraryTools>();

var app = builder.Build();
app.UseMiddleware<UserTokenMiddleware>(new UserTokenOptions(Option("--token-header") ?? "user_token", args.Contains("--test-mode"), args.Contains("--soft-refusal")));
app.MapPost("/fixture/token", (string user, int? calls) => state.IssueToken(user, calls) is { } token ? Results.Text(token) : Results.NotFound());
app.MapGet("/fixture/state", () => Results.Json(state.Snapshot()));
app.MapMcp("/mcp");
await app.RunAsync();
return 0;

string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
int? Number(string name) => int.TryParse(Option(name), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
