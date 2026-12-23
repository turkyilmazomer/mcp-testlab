using McpSentinel.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);
var options = builder.Configuration.GetSection(WorkerOptions.Section).Get<WorkerOptions>() ?? new WorkerOptions();
var problems = new List<string>();
if (!Uri.TryCreate(options.ApiUrl, UriKind.Absolute, out var api)) problems.Add("ApiUrl must be an absolute URL.");
if (string.IsNullOrWhiteSpace(options.Pool)) problems.Add("Pool is required.");
var useKey = !string.IsNullOrWhiteSpace(options.WorkerKey);
if (useKey && !options.WorkerKey.StartsWith("sntw_", StringComparison.Ordinal)) problems.Add("WorkerKey must be a worker key (sntw_…) from Administration → Workers.");
if (!useKey && !Uri.TryCreate(options.Authority, UriKind.Absolute, out _)) problems.Add("Authority must be an absolute URL (or set WorkerKey).");
if (!useKey && string.IsNullOrWhiteSpace(options.ClientSecret)) problems.Add("ClientSecret is required (set it through the environment), or set WorkerKey.");
if (string.IsNullOrWhiteSpace(options.RabbitMqUri)) problems.Add("RabbitMqUri is required.");
if (options.MaxConcurrency is < 1 or > 64) problems.Add("MaxConcurrency must be 1–64.");
if (options.MaxResponseBytes is < 1024 * 1024 or > 1024L * 1024 * 1024) problems.Add("MaxResponseBytes must be 1 MiB–1 GiB.");
var platformNetworks = new List<System.Net.IPNetwork>();
foreach (var cidr in options.PlatformNetworks)
    if (System.Net.IPNetwork.TryParse(cidr, out var network)) platformNetworks.Add(network);
    else problems.Add($"PlatformNetworks: '{cidr}' is not a network in CIDR form.");
if (problems.Count > 0) throw new InvalidOperationException($"Invalid configuration ({WorkerOptions.Section}):\n- " + string.Join("\n- ", problems));

if (!builder.Environment.IsDevelopment()) builder.Logging.AddJsonConsole(o => o.UseUtcTimestamp = true);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(_ => new ClientCredentialsToken(new HttpClient(), options));
builder.Services.AddSingleton(sp => new PlatformClient(new HttpClient { BaseAddress = api, Timeout = TimeSpan.FromSeconds(100) },
    useKey ? _ => Task.FromResult(options.WorkerKey) : sp.GetRequiredService<ClientCredentialsToken>().GetAsync));
builder.Services.AddSingleton(sp => new JobRunner(sp.GetRequiredService<PlatformClient>(), sp.GetRequiredService<ILogger<JobRunner>>(),
    platformNetworks: platformNetworks, maxResponseBytes: options.MaxResponseBytes));
builder.Services.AddSingleton<JobConsumer>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<JobConsumer>());
builder.Services.AddHostedService(sp => new ServerWatch(sp.GetRequiredService<PlatformClient>(), sp.GetRequiredService<JobConsumer>(), platformNetworks,
    sp.GetRequiredService<ILogger<ServerWatch>>()));
builder.Build().Run();
