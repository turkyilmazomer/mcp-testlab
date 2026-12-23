#:property PublishAot=false
// Starts what setup.cs prepared (docs/tr/KURULUM.md §2b): the Api with the dashboard and one worker, as plain .NET
// programs on this machine. Stop both with Ctrl+C.
//
//   dotnet run deployment/standalone/start.cs
//
// The first start signs in once as the first administrator, gives that account a new password (shown once and kept in
// .local/settings.local.json), and creates the worker pool "local" with a worker key for this machine's worker.
// When that is not possible (the administrator's password was changed by a person and the key was lost), it says what
// to do in the dashboard instead. Logs: .local/logs/api.log and worker.log.
//
//   dotnet run deployment/standalone/start.cs -- --stop     stops what an earlier start left running (its window was
//                                                           closed hard, or the machine went to sleep in between)
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

// The same two layouts as setup.cs: the repository, or a package with the programs prebuilt in <package>/app.
var packageRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
var packaged = File.Exists(Path.Combine(packageRoot, "app", "api", "McpSentinel.Api.dll"));
var here = packaged ? packageRoot : Here();
Console.OutputEncoding = System.Text.Encoding.UTF8;
// Where setup keeps what must outlive the package's folder; an installation not moved yet still has it in that folder.
var profile = Environment.GetEnvironmentVariable("SENTINEL_STANDALONE_HOME") is { Length: > 0 } chosen ? chosen
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "mcp-sentinel", "standalone");
var local = packaged && File.Exists(Path.Combine(profile, "settings.local.json")) ? profile : Path.Combine(here, ".local");
var settingsPath = Path.Combine(local, "settings.local.json");
var app = packaged ? Path.Combine(packageRoot, "app") : Path.Combine(local, "app");
var setupCommand = packaged ? (OperatingSystem.IsWindows() ? "dotnet setup\\setup.dll" : "./setup.sh") : "dotnet run deployment/standalone/setup.cs --";   // the .dll form: .cmd files are emptied on some machines
var stopCommand = packaged ? (OperatingSystem.IsWindows() ? "start.cmd --stop" : "./start.sh --stop") : "dotnet run deployment/standalone/start.cs -- --stop";
if (!File.Exists(settingsPath) || !File.Exists(Path.Combine(app, "api", "McpSentinel.Api.dll")))
    return Fail("Nothing has been prepared on this machine yet.", $"Run first:  {setupCommand} --sql \"<connection string>\"");
var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(settingsPath))!;
if (settings.SetupFinished == false)
    return Fail("Setup did not finish on this machine: it stopped at a line marked ✘.", $"Run it again and correct what that line says:  {setupCommand}");
var address = $"https://localhost:{settings.Port}";
var logs = Directory.CreateDirectory(Path.Combine(local, "logs")).FullName;
var runningPath = Path.Combine(local, "running.json");
var children = new List<Process>();

// What an earlier start left behind: only processes this program started itself (same id and same start time).
var left = Earlier();
if (args.Contains("--stop"))
{
    foreach (var process in left) process.Kill(entireProcessTree: true);
    File.Delete(runningPath);
    Console.WriteLine(left.Count == 0 ? "Nothing was running." : $"Stopped {left.Count} program(s).");
    return 0;
}
if (left.Count > 0)
    return Fail($"It is already running at {address} (started {left.Min(p => p.StartTime):HH:mm}).", $"Use it as it is, or stop it first:  {stopCommand}");

// Ctrl+C, a closed window and a shutdown all end the Api and the worker with this program.
using var stop = new CancellationTokenSource();
var signals = new[] { PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP, PosixSignal.SIGQUIT }
    .Select(s => PosixSignalRegistration.Create(s, context =>
    {
        context.Cancel = true;
        stop.Cancel();
    })).ToList();
AppDomain.CurrentDomain.ProcessExit += (_, _) => StopChildren();

try
{
    // The example MCP server the Getting-started page connects to: the same one the development stack has, on this
    // machine only, on the port after the dashboard's. Without it the page's example had nothing to connect to here.
    string? exampleUrl = null, exampleTrouble = null;
    Process? example = null;
    if (File.Exists(Path.Combine(app, "example", "McpSentinel.Samples.PaymentsServer.dll")) && !args.Contains("--no-example"))
    {
        var port = settings.Port + 1;
        if (PortIsFree(port))
        {
            example = Start("example", "McpSentinel.Samples.PaymentsServer.dll", [], $"--port {port}");
            exampleUrl = $"http://127.0.0.1:{port}/mcp";
        }
        else exampleTrouble = $"port {port} is in use by another program";
    }

    var api = Start("api", "McpSentinel.Api.dll", new()
    {
        ["Sentinel__Example__ServerUrl"] = exampleUrl ?? "",
        // One person uses this installation: who writes a test may approve it (the audit log still says who did both).
        ["Sentinel__Scenarios__FourEyes"] = settings.FourEyes ? "true" : "false",
        ["ASPNETCORE_ENVIRONMENT"] = "Production",
        ["ASPNETCORE_URLS"] = address,
        ["Kestrel__Certificates__Default__Path"] = Path.Combine(local, "api-tls.pfx"),
        ["Kestrel__Certificates__Default__Password"] = settings.TlsPassword!,
        ["ConnectionStrings__Sentinel"] = settings.ConnectionString,
        ["Sentinel__Authentication__Authority"] = "",                       // no identity provider: Sentinel's own accounts
        ["Sentinel__Authentication__LocalAccounts__Enabled"] = "true",
        ["Sentinel__Bootstrap__LocalAdminUserName"] = "admin",
        ["Sentinel__Bootstrap__LocalAdminPassword"] = settings.BootstrapAdminPassword!,
        ["Sentinel__DataProtection__CertificatePath"] = Path.Combine(local, "keyring.pfx"),
        ["Sentinel__DataProtection__CertificatePassword"] = settings.KeyRingPassword!,
        ["Sentinel__RabbitMq__Uri"] = settings.RabbitMqUri,
    });
    Console.WriteLine($"Starting the Api at {address} …");
    using var http = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() }) { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(20) };
    if (!await Ready(http, api, stop.Token))
        return stop.IsCancellationRequested ? 0 : Fail("The Api did not become ready.", $"Its last lines:\n{Tail(Path.Combine(logs, "api.log"))}");
    Console.WriteLine("  ✔ The Api is ready");

    var firstPassword = false;
    if (string.IsNullOrWhiteSpace(settings.WorkerKey))
    {
        try
        {
            firstPassword = await FirstStart(http);
            Console.WriteLine($"  ✔ Worker pool '{settings.Pool}' and a worker key for this machine created");
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            Console.WriteLine($"  ! The worker could not be set up automatically ({e.Message}).");
            Console.WriteLine($"    Sign in at {address}, open Administration → Workers, create the pool '{settings.Pool}' and a worker key for it,");
            Console.WriteLine($"    put the key into \"WorkerKey\" in {settingsPath} and start again. Until then tests wait for a worker.");
        }
    }
    if (!string.IsNullOrWhiteSpace(settings.WorkerKey))
    {
        Start("worker", "McpSentinel.Worker.dll", new()
        {
            ["DOTNET_ENVIRONMENT"] = "Production",
            ["Sentinel__Worker__ApiUrl"] = address,
            ["Sentinel__Worker__Pool"] = settings.Pool,
            ["Sentinel__Worker__WorkerKey"] = settings.WorkerKey!,
            ["Sentinel__Worker__RabbitMqUri"] = settings.RabbitMqUri,
            // The platform itself lives on this machine: never a test target unless a network rule names it (SECURITY §8.2).
            ["Sentinel__Worker__PlatformNetworks__0"] = "127.0.0.0/8",
            ["Sentinel__Worker__PlatformNetworks__1"] = "::1/128",
        });
        // A worker that cannot register or cannot read its queue keeps running and keeps trying: said here, not left
        // to be found as tests that wait for ever (found in real use, 2026-12-20).
        var trouble = await WorkerTrouble(Path.Combine(logs, "worker.log"), stop.Token);
        if (trouble is null) Console.WriteLine("  ✔ The worker is started");
        else
        {
            Console.WriteLine("  ! The worker is running but cannot work yet:");
            Console.WriteLine($"      {trouble}");
            Console.WriteLine($"    It keeps trying; tests, discoveries and AI drafts wait until this is solved. Its log: {Path.Combine(logs, "worker.log")}");
            Console.WriteLine($"    If the RabbitMQ address, user, password or virtual host is wrong: stop this (Ctrl+C) and give the right one with");
            Console.WriteLine($"      {setupCommand} --rabbitmq amqp://user@host:5672/vhost      (a virtual host shown as /name is written %2Fname)");
        }
    }

    if (example is { HasExited: true }) (exampleUrl, exampleTrouble) = (null, $"it stopped; its log: {Path.Combine(logs, "example.log")}");
    if (exampleUrl is not null) Console.WriteLine($"  ✔ The example MCP server is at {exampleUrl} (this machine only; Getting started uses it)");
    else if (exampleTrouble is not null)
        Console.WriteLine($"  ! The example MCP server was not started: {exampleTrouble}. Everything else works; only the example on the Getting-started page does not.");

    Console.WriteLine();
    Console.WriteLine($"Open {address} and sign in with the user name 'admin'.");
    Console.WriteLine(firstPassword
        ? $"Password (shown once; also in {settingsPath}):  {settings.AdminPassword}"
        : settings.AdminPassword is null ? $"First sign-in: the password is \"BootstrapAdminPassword\" in {settingsPath}; you choose a new one then."
        : $"The password is the one you chose, or \"AdminPassword\" in {settingsPath} if you never changed it.");
    Console.WriteLine("Stop with Ctrl+C.");

    while (!stop.IsCancellationRequested)
    {
        if (children.FirstOrDefault(c => c.HasExited) is { } gone)
            return Fail($"The {(gone == api ? "Api" : "worker")} stopped by itself (exit code {gone.ExitCode}).", $"Its last lines:\n{Tail(Path.Combine(logs, gone == api ? "api.log" : "worker.log"))}");
        await Task.Delay(1000, stop.Token).ContinueWith(_ => { }, TaskScheduler.Default);
    }
    Console.WriteLine("\nStopping…");
    return 0;
}
finally
{
    StopChildren();
    File.Delete(runningPath);
    foreach (var signal in signals) signal.Dispose();
}

// ─────────────────────────────────────────────────────────────────────────────────────────────────────────────────────
static bool PortIsFree(int port)
{
    try
    {
        using var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
        probe.Start();
        return true;
    }
    catch (System.Net.Sockets.SocketException)
    {
        return false;
    }
}

Process Start(string name, string dll, Dictionary<string, string> environment, string arguments = "")
{
    var info = new ProcessStartInfo("dotnet", $"\"{Path.Combine(app, name, dll)}\" {arguments}")
    {
        WorkingDirectory = Path.Combine(app, name), UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var (key, value) in environment) info.Environment[key] = value;
    var log = new StreamWriter(Path.Combine(logs, name + ".log"), append: false) { AutoFlush = true };
    var process = new Process { StartInfo = info };
    process.OutputDataReceived += (_, e) => Write(e.Data);
    process.ErrorDataReceived += (_, e) => Write(e.Data);
    process.Start();
    process.BeginOutputReadLine();
    process.BeginErrorReadLine();
    children.Add(process);
    File.WriteAllText(runningPath, JsonSerializer.Serialize(children.Select(c => new Running(c.Id, c.StartTime.ToUniversalTime()))));
    return process;

    void Write(string? line)
    {
        if (line is null) return;
        lock (log) log.WriteLine(line);
    }
}

void StopChildren()
{
    foreach (var child in children)
    {
        try
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // already gone
        }
    }
}

/// <summary>What the worker last complained about in its first seconds, or null when it said nothing of the kind.</summary>
static async Task<string?> WorkerTrouble(string log, CancellationToken stop)
{
    await Task.Delay(TimeSpan.FromSeconds(8), stop).ContinueWith(_ => { }, TaskScheduler.Default);
    if (!File.Exists(log)) return null;
    string? last = null;
    using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);   // the worker is still writing
    using var reader = new StreamReader(stream);
    while (await reader.ReadLineAsync(stop) is { } line)
    {
        if (!line.StartsWith('{')) continue;
        try
        {
            using var entry = JsonDocument.Parse(line);
            var level = entry.RootElement.TryGetProperty("LogLevel", out var l) ? l.GetString() : null;
            if (level is "Warning" or "Error" or "Critical" && entry.RootElement.TryGetProperty("Message", out var message)) last = message.GetString();
        }
        catch (JsonException)
        {
            // not a log entry
        }
    }
    return last is { Length: > 400 } ? last[..400] + "…" : last;
}

List<Process> Earlier()
{
    if (!File.Exists(runningPath)) return [];
    var found = new List<Process>();
    foreach (var entry in JsonSerializer.Deserialize<List<Running>>(File.ReadAllText(runningPath)) ?? [])
    {
        try
        {
            var process = Process.GetProcessById(entry.Id);
            // The same id may belong to another program by now: the start time tells them apart.
            if (!process.HasExited && Math.Abs((process.StartTime.ToUniversalTime() - entry.StartedUtc).TotalSeconds) < 2) found.Add(process);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // gone
        }
    }
    return found;
}

static async Task<bool> Ready(HttpClient http, Process api, CancellationToken stop)
{
    for (var i = 0; i < 120 && !api.HasExited && !stop.IsCancellationRequested; i++)
    {
        try
        {
            using var response = await http.GetAsync("/health/ready", stop);
            if (response.IsSuccessStatusCode) return true;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            // not listening yet
        }
        await Task.Delay(1000, stop).ContinueWith(_ => { }, TaskScheduler.Default);
    }
    return false;
}

/// <summary>Signs in as the first administrator with a new password, creates the pool and a worker key. True when the password is new.</summary>
async Task<bool> FirstStart(HttpClient http)
{
    var changed = false;
    await Antiforgery(http);
    if (settings.AdminPassword is null)
    {
        var chosen = "Key-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(10)).ToLowerInvariant();
        (await http.PostAsJsonAsync("/bff/local-login", new { userName = "admin", password = settings.BootstrapAdminPassword, newPassword = chosen })).EnsureSuccessStatusCode();
        settings.AdminPassword = chosen;
        Save();
        changed = true;
    }
    else (await http.PostAsJsonAsync("/bff/local-login", new { userName = "admin", password = settings.AdminPassword })).EnsureSuccessStatusCode();
    await Antiforgery(http);   // the token belongs to the signed-in session

    var pools = await http.GetFromJsonAsync<JsonElement>("/api/v1/worker-pools");
    if (!pools.EnumerateArray().Any(p => p.GetProperty("key").GetString() == settings.Pool))
        (await http.PostAsJsonAsync("/api/v1/worker-pools", new { key = settings.Pool, name = "This machine", networkZone = "local" })).EnsureSuccessStatusCode();
    var created = await http.PostAsJsonAsync("/api/v1/worker-keys", new { name = $"standalone-{Environment.MachineName}".ToLowerInvariant(), pools = new[] { settings.Pool } });
    created.EnsureSuccessStatusCode();
    settings.WorkerKey = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString();
    Save();
    await http.PostAsync("/bff/logout", null);
    return changed;
}

static async Task Antiforgery(HttpClient http)
{
    var token = await http.GetFromJsonAsync<JsonElement>("/bff/antiforgery");
    var header = token.GetProperty("headerName").GetString()!;
    http.DefaultRequestHeaders.Remove(header);
    http.DefaultRequestHeaders.Add(header, token.GetProperty("requestToken").GetString());
}

void Save()
{
    File.WriteAllText(settingsPath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(settingsPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
}

static string Tail(string path) =>
    File.Exists(path) ? string.Join('\n', File.ReadLines(path).TakeLast(12).Select(l => "    " + (l.Length > 300 ? l[..300] + "…" : l))) : "    (no log)";

static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

static int Fail(string text, string fix)
{
    Console.Error.WriteLine($"\n  ✘ {text}");
    Console.Error.WriteLine($"    {fix}");
    return 1;
}

/// <summary>A program this start began: its id and when, to recognize it later.</summary>
sealed record Running(int Id, DateTime StartedUtc);

/// <summary>The same file setup.cs writes: .local/settings.local.json.</summary>
sealed class Settings
{
    public string ConnectionString { get; set; } = "";
    public string RabbitMqUri { get; set; } = "amqp://guest:guest@localhost:5672/";
    public int Port { get; set; } = 8443;
    /// <summary>False while a first setup, or a setup for another database, has not reached its end; absent in files written before 2026-12-21.</summary>
    public bool? SetupFinished { get; set; }
    /// <summary>Whether a second person must approve what someone wrote (Sentinel:Scenarios:FourEyes). Off here: this installation is one person's; set it to true in the file when several people share this machine's dashboard.</summary>
    public bool FourEyes { get; set; }
    public string? TlsPassword { get; set; }
    public string? KeyRingPassword { get; set; }
    public string? BootstrapAdminPassword { get; set; }
    public string? AdminPassword { get; set; }
    public string? WorkerKey { get; set; }
    public string Pool { get; set; } = "local";
}
