using McpSentinel.Api;

var builder = WebApplication.CreateBuilder(args);
builder.AddSentinelApi();
var app = builder.Build();
app.UseSentinelApi();
app.Run();

/// <summary>Entry point; public so integration tests can host the Api (WebApplicationFactory).</summary>
public partial class Program;
