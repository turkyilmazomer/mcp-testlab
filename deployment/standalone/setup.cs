#:property PublishAot=false
#:project ../../src/platform/McpSentinel.Infrastructure/McpSentinel.Infrastructure.csproj
// One machine, no containers (docs/tr/KURULUM.md §2b): prepares everything the Api and one worker need to run as plain
// .NET programs against a SQL Server and a RabbitMQ that are already there. Run from anywhere:
//
//   dotnet run deployment/standalone/setup.cs -- --sql "Server=localhost;Integrated Security=True;TrustServerCertificate=True"
//
// It checks what is needed, creates certificates and passwords under .local/ (git-ignored), creates or upgrades the
// database, builds the dashboard and publishes the Api and the worker. Safe to run again: what exists is kept, the
// database is upgraded, the programs are rebuilt (that is also how a newer version is installed). Then: start.cs.
//
// It also runs from a package built by package.sh (no source, no build tools, no package downloads on that machine):
// there the programs are already built and only the checks, the certificates and the database are done.
//
// Not for production: the Api uses the login you give here (in production it runs with the application role only and a
// separate login migrates, deployment/sql), and the TLS certificate is the .NET development certificate.
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using McpSentinel.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

// Two layouts: the repository (this file under deployment/standalone, programs built into .local/app) and a package
// (this program under <package>/setup, the programs prebuilt in <package>/app, the SQL scripts in <package>/sql).
var packageRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
var packaged = File.Exists(Path.Combine(packageRoot, "app", "api", "McpSentinel.Api.dll"));
var here = packaged ? packageRoot : Here();
var root = packaged ? packageRoot : Path.GetFullPath(Path.Combine(here, "..", ".."));
Console.OutputEncoding = System.Text.Encoding.UTF8;   // ✔ and ✘ were "?" in a console with another code page
// A package's folder is replaced when a newer package is unpacked, and what was in it went with it — the passwords and
// the certificate that stored secrets need (found in real use, 2026-12-20). From a package, they live in the person's
// profile; an installation that still has them in the package's folder is moved once.
var local = packaged
    ? Environment.GetEnvironmentVariable("SENTINEL_STANDALONE_HOME") is { Length: > 0 } chosen ? chosen
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "mcp-sentinel", "standalone")
    : Path.Combine(here, ".local");
var legacy = Path.Combine(packageRoot, ".local");
if (packaged && !File.Exists(Path.Combine(local, "settings.local.json")) && File.Exists(Path.Combine(legacy, "settings.local.json")))
{
    Directory.CreateDirectory(local);
    // The settings file last: until it is there, the next run takes the old place again, so a copy that stops halfway
    // is simply done again.
    foreach (var file in Directory.GetFiles(legacy).OrderBy(f => Path.GetFileName(f) == "settings.local.json"))
        File.Copy(file, Path.Combine(local, Path.GetFileName(file)), overwrite: true);
    Console.WriteLine($"Settings and certificates moved out of the package's folder, to {local}");
    try
    {
        Directory.Delete(legacy, recursive: true);
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        // A file in it is held open (a virus scanner, a log still being written): the copy is what counts.
        Console.WriteLine($"  (The old folder could not be removed and is no longer used: {legacy})");
    }
}
var sqlScripts = packaged ? Path.Combine(packageRoot, "sql") : Path.Combine(root, "deployment", "sql");
var startCommand = packaged
    ? OperatingSystem.IsWindows() ? "start.cmd      (or, if that does nothing:  dotnet start\\start.dll)" : "./start.sh"
    : "dotnet run deployment/standalone/start.cs";
var settingsPath = Path.Combine(local, "settings.local.json");
Directory.CreateDirectory(local);
if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(local, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

var options = Options.Parse(args);
if (options.Help)
{
    Console.WriteLine("""
        Prepares MCP TestLab on this machine without containers.

          dotnet run deployment/standalone/setup.cs -- [options]      (from a package: setup.cmd [options])

          --sql <CONNECTION>     SQL Server connection string (needed the first time). A database name is optional
                                 (default: Sentinel). Windows sign-in: "Server=localhost;Integrated Security=True;TrustServerCertificate=True"
          --rabbitmq <URI>       RabbitMQ address (default: amqp://guest:guest@localhost:5672/). On a shared broker give
                                 the user without the password, amqp://user@host:5672/vhost: the password is asked for
                                 and not shown.
          --port <N>             The dashboard's HTTPS port on this machine (default: 8443)
          --skip-build           Only certificates, settings and the database; keep the programs built earlier
        """);
    return 0;
}

var settings = File.Exists(settingsPath) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(settingsPath))! : new Settings();
// An address given now is kept only once it has been checked. This program used to store what it was given first and
// check afterwards: a refused RabbitMQ address (a virtual host mistyped again, 2026-12-21) stayed in the settings, the
// next start used it, and every test waited for a worker that could not sign in. Until its check has passed, what was
// in use before stays in the file.
var (usedSql, usedRabbit) = (settings.ConnectionString, settings.RabbitMqUri);
var (sqlChecked, rabbitChecked) = (options.Sql is null, options.RabbitMq is null);
if (!File.Exists(settingsPath)) settings.SetupFinished = false;   // start refuses an installation whose first setup stopped halfway
if (options.Sql is not null) settings.ConnectionString = WithDatabase(options.Sql);
if (options.RabbitMq is not null)
{
    // An address pasted from a browser ("amqp://user@http://10.0.0.5/:5672/vhost") still parses, with "http" as the
    // host: said before a password is asked for (found in real use, 2026-12-20).
    if (!Uri.TryCreate(options.RabbitMq, UriKind.Absolute, out var address) || address.Scheme is not ("amqp" or "amqps") || address.Host.Length == 0
        || options.RabbitMq.IndexOf("://", StringComparison.Ordinal) != options.RabbitMq.LastIndexOf("://", StringComparison.Ordinal))
        return Fail("The RabbitMQ address is not in the form amqp://user@host:5672/vhost.",
            "Write the host name or its IP address alone, without http:// — for example:  --rabbitmq amqp://user@10.0.0.5:5672/myvhost");
    if (address.Segments.Length > 2)
        return Fail("The RabbitMQ address has more than one name after the port.",
            "The virtual host is one name. When that name itself starts with '/', write %2F for it:  amqp://user@host:5672/%2Fname");
    // A password is never needed on the command line: a user without one is asked for it, unseen.
    var given = new UriBuilder(options.RabbitMq);
    if (given.UserName.Length > 0 && given.Password.Length == 0)
    {
        Console.Write($"RabbitMQ password for {Uri.UnescapeDataString(given.UserName)} at {given.Host} (not shown): ");
        given.Password = Uri.EscapeDataString(ReadHidden());
        if (given.Password.Length == 0) return Fail("No password was given.", "Run this again and type the password, or give a user that needs none.");
    }
    settings.RabbitMqUri = given.Uri.AbsoluteUri;
}
if (options.Port is { } port) settings.Port = port;
if (string.IsNullOrWhiteSpace(settings.ConnectionString))
    return Fail("The SQL Server connection is not known yet.",
        "Give it once with --sql, for example:  --sql \"Server=localhost;Integrated Security=True;TrustServerCertificate=True\"");
settings.TlsPassword ??= Secret(16);
settings.KeyRingPassword ??= Secret(16);
settings.BootstrapAdminPassword ??= "Admin-" + Secret(8);
Save();

// 1 ───────────────────────────────────────────────────────────────────────────────────────────────────────────────────
Step(1, "Checking what is needed");
if (!options.SkipBuild && !packaged)
{
    if (Capture("node", "--version") is not { } node) return Fail("Node.js was not found.", "The dashboard is built with it. Install Node.js 22 or newer (https://nodejs.org) and run this again.");
    Ok($"Node.js {node}");
}
var builder = new SqlConnectionStringBuilder(settings.ConnectionString);
var database = builder.InitialCatalog;
try
{
    await using var master = new SqlConnection(new SqlConnectionStringBuilder(settings.ConnectionString) { InitialCatalog = "master", ConnectTimeout = 15 }.ConnectionString);
    await master.OpenAsync();
    var major = int.Parse(master.ServerVersion.Split('.')[0], System.Globalization.CultureInfo.InvariantCulture);
    if (major < 16)
        return Fail($"This SQL Server is version {master.ServerVersion}; MCP TestLab needs SQL Server 2022 (16.x) or newer.",
            "Use a newer SQL Server instance (the free Developer or Express edition of 2022 is enough for a trial).");
    Ok($"SQL Server {master.ServerVersion} at {builder.DataSource}");
    if (!sqlChecked)
    {
        sqlChecked = true;
        settings.SetupFinished = false;   // another database: not usable until this run has prepared it
        Save();
    }
}
catch (SqlException e)
{
    return Fail($"SQL Server at '{builder.DataSource}' could not be reached: {e.Message}",
        "Check the --sql connection string: the server name (for a named instance: Server=localhost\\SQLEXPRESS), that the service runs, and the sign-in.");
}

var rabbit = new Uri(settings.RabbitMqUri);
var broker = $"{rabbit.Host}:{(rabbit.Port < 0 ? 5672 : rabbit.Port)}";
try
{
    using var tcp = new TcpClient();
    await tcp.ConnectAsync(rabbit.Host, rabbit.Port < 0 ? 5672 : rabbit.Port).WaitAsync(TimeSpan.FromSeconds(5));
}
catch (Exception e) when (e is SocketException or TimeoutException)
{
    return Fail($"RabbitMQ at {broker} does not answer.",
        "The platform hands tests to its worker through RabbitMQ. Install it (https://www.rabbitmq.com/docs/install-windows needs Erlang first), start its service, and run this again. Elsewhere: --rabbitmq amqp://user:password@host:5672/")
        ;
}
// An open port is not a sign-in: the user, the password and the virtual host are tried, and what the platform will
// create there is created now — a worker that is refused later only says "not reachable" for ever (found in real
// use, 2026-12-20: the dashboard worked and every test waited).
try
{
    var factory = new ConnectionFactory { Uri = rabbit, ClientProvidedName = "mcp-sentinel-setup" };
    await using var connection = await factory.CreateConnectionAsync();
    await using var channel = await connection.CreateChannelAsync();
    var quorum = new Dictionary<string, object?> { ["x-queue-type"] = "quorum" };
    await channel.ExchangeDeclareAsync("sentinel.jobs", ExchangeType.Direct, durable: true, autoDelete: false);
    await channel.ExchangeDeclareAsync("sentinel.jobs.dlx", ExchangeType.Fanout, durable: true, autoDelete: false);
    await channel.QueueDeclareAsync("sentinel.jobs.dead", durable: true, exclusive: false, autoDelete: false, quorum);
    await channel.QueueBindAsync("sentinel.jobs.dead", "sentinel.jobs.dlx", "");
    var queue = "sentinel.jobs." + settings.Pool;
    await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false,
        new Dictionary<string, object?> { ["x-queue-type"] = "quorum", ["x-dead-letter-exchange"] = "sentinel.jobs.dlx" });
    await channel.QueueBindAsync(queue, "sentinel.jobs", settings.Pool);
    Ok($"RabbitMQ at {broker}: signed in as {Uri.UnescapeDataString(rabbit.UserInfo.Split(':')[0])}, virtual host '{factory.VirtualHost}', queues ready");
    if (!rabbitChecked)
    {
        rabbitChecked = true;
        Save();
    }
}
catch (Exception e) when (e is BrokerUnreachableException or OperationInterruptedException or AlreadyClosedException or IOException or TimeoutException)
{
    var reason = BrokerReason(e);
    var user = Uri.UnescapeDataString(rabbit.UserInfo.Split(':')[0]);
    var vhost = Uri.UnescapeDataString(rabbit.AbsolutePath.TrimStart('/')) is { Length: > 0 } v ? v : "/";
    var fix = reason.Contains("Login was refused", StringComparison.OrdinalIgnoreCase) || reason.Contains("authentication", StringComparison.OrdinalIgnoreCase)
            ? $"The user name '{user}' or its password is not accepted. Run this again and type the password carefully."
        : reason.Contains("vhost", StringComparison.OrdinalIgnoreCase) && !reason.Contains("exchange", StringComparison.OrdinalIgnoreCase) && !reason.Contains("queue", StringComparison.OrdinalIgnoreCase)
            ? $"The virtual host '{vhost}' does not exist or '{user}' may not use it. The address ends with the virtual host's name, exactly as the broker shows it (capitals count): amqp://user@host:5672/NAME — nothing after the last '/' for the default one, and %2F for a '/' the name starts with (a virtual host shown as /name is written …:5672/%2Fname)."
        : reason.Contains("ACCESS_REFUSED", StringComparison.OrdinalIgnoreCase)
            ? $"'{user}' may sign in but may not create what the platform needs in '{vhost}': two exchanges and two queues whose names start with sentinel.jobs. Ask the broker's team for configure, write and read permission on names matching ^sentinel\\.jobs.* — or for a virtual host of your own."
        : reason.Contains("quorum", StringComparison.OrdinalIgnoreCase) || reason.Contains("x-queue-type", StringComparison.OrdinalIgnoreCase)
            ? "This RabbitMQ does not offer quorum queues (it is older than 3.8, or they are switched off). The platform needs them."
        : "Check the address (amqp://user@host:5672/vhost; amqps and port 5671 when the broker uses TLS).";
    return Fail($"RabbitMQ at {broker} refused: {reason}", fix);
}

// 2 ───────────────────────────────────────────────────────────────────────────────────────────────────────────────────
Step(2, "Certificates");
var keyRing = Path.Combine(local, "keyring.pfx");
if (!File.Exists(keyRing))
{
    // Protects the keys that encrypt stored secrets and sign-in cookies. Losing it makes stored secrets unreadable.
    using var key = RSA.Create(3072);
    var request = new CertificateRequest("CN=MCP Sentinel key ring (this machine)", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment | X509KeyUsageFlags.DataEncipherment, true));
    using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(5));
    File.WriteAllBytes(keyRing, certificate.Export(X509ContentType.Pkcs12, settings.KeyRingPassword));
    Ok($"Key ring certificate created (keep {keyRing}: stored secrets cannot be read without it)");
}
else Ok("Key ring certificate kept");

var tls = Path.Combine(local, "api-tls.pfx");
if (Run("dotnet", $"dev-certs https --export-path \"{tls}\" --password {settings.TlsPassword}", root, quiet: true) != 0 || !File.Exists(tls))
    return Fail("The .NET development certificate for https://localhost could not be exported.", "Run:  dotnet dev-certs https   and then this again.");
var trusted = Run("dotnet", "dev-certs https --check --trust", root, quiet: true) == 0;
Ok(trusted ? "HTTPS certificate for localhost: trusted on this machine" : "HTTPS certificate for localhost: exported");
if (!trusted)
    Note("This machine does not trust that certificate yet: the browser would warn and the worker could not reach the Api.",
        "Run once (it asks for a confirmation):  dotnet dev-certs https --trust");

// 3 ───────────────────────────────────────────────────────────────────────────────────────────────────────────────────
Step(3, $"Database '{database}'");
try
{
    await using (var master = new SqlConnection(new SqlConnectionStringBuilder(settings.ConnectionString) { InitialCatalog = "master" }.ConnectionString))
    {
        await master.OpenAsync();
        await using var create = master.CreateCommand();
        create.CommandText = "IF DB_ID(@name) IS NULL BEGIN DECLARE @sql nvarchar(400) = N'CREATE DATABASE ' + QUOTENAME(@name); EXEC (@sql); SELECT 1; END ELSE SELECT 0;";
        create.Parameters.AddWithValue("@name", database);
        Ok(Convert.ToInt32(await create.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) == 1 ? "Created" : "Exists: it is upgraded, nothing in it is removed");
    }
    await Script("00-database.sql");
    await using (var context = new SentinelDbContext(SentinelDatabase.Options(settings.ConnectionString)))
    {
        context.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
        var pending = (await context.Database.GetPendingMigrationsAsync()).Count();
        await context.Database.MigrateAsync();
        Ok(pending == 0 ? "Schema is current" : $"Schema upgraded ({pending} step(s))");
    }
    await Script("10-roles.sql");
    // A database without accounts knows neither the administrator's password nor the worker key kept from an earlier
    // one. They used to stay in the settings: start then took the installation for a finished one and pointed to a
    // password that nothing accepted (found in real use, 2026-12-23). Cleared, start makes new ones and shows the password.
    if ((settings.AdminPassword ?? settings.WorkerKey) is not null && await HasNoAccounts())
    {
        var kept = Path.Combine(local, $"settings.before-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        File.Copy(settingsPath, kept);
        (settings.AdminPassword, settings.WorkerKey) = (null, null);
        Save();
        Ok("This database has no accounts yet: the earlier administrator's password does not work here, start shows a new one");
        Console.WriteLine($"    (The earlier settings are kept in {kept})");
    }
}
catch (Exception e) when (e is SqlException or InvalidOperationException)
{
    return Fail($"The database could not be prepared: {e.Message}",
        "The sign-in of --sql must be allowed to create the database and its tables (on your own machine: a member of sysadmin, or dbcreator and owner of the database).");
}

// 4 ───────────────────────────────────────────────────────────────────────────────────────────────────────────────────
var app = packaged ? Path.Combine(packageRoot, "app") : Path.Combine(local, "app");
if (packaged) Step(4, "Programs: already built in this package");
else if (options.SkipBuild) Step(4, "Programs: kept as built earlier (--skip-build)");
else
{
    Step(4, "Building the dashboard, the Api and the worker (a few minutes the first time)");
    if (Npm("ci --ignore-scripts --no-audit --no-fund") != 0) return Fail("The dashboard's packages could not be installed.", "This needs the npm registry: behind a company proxy, configure npm for it (npm config set registry …) and run this again.");
    if (Npm("run build") != 0) return Fail("The dashboard could not be built.", "The lines above say why.");
    Ok("Dashboard built");
    foreach (var (name, project) in new[]
             {
                 ("api", "src/platform/McpSentinel.Api/McpSentinel.Api.csproj"), ("worker", "src/hosts/McpSentinel.Worker/McpSentinel.Worker.csproj"),
                 // The example MCP server of the Getting-started page: start runs it on this machine only.
                 ("example", "samples/fixture-mcp-server-dotnet/McpSentinel.Fixtures.McpServer/McpSentinel.Fixtures.McpServer.csproj"),
             })
    {
        var output = Path.Combine(app, name);
        if (Directory.Exists(output)) Directory.Delete(output, recursive: true);
        if (Run("dotnet", $"publish \"{Path.Combine(root, project)}\" -c Release -o \"{output}\" --no-self-contained -p:UseAppHost=false --nologo -v quiet", root) != 0)
            return Fail($"The {name} could not be built.", "The lines above say why. Packages come from nuget.org: behind a company proxy, a NuGet source for it is needed.");
        Ok($"{(name == "api" ? "Api" : name == "worker" ? "Worker" : "Example MCP server")} built");
    }
    CopyDirectory(Path.Combine(root, "dashboard", "dist"), Path.Combine(app, "api", "wwwroot"));
}
if (!File.Exists(Path.Combine(app, "api", "McpSentinel.Api.dll")) || !File.Exists(Path.Combine(app, "api", "wwwroot", "index.html")))
    return Fail("The Api with its dashboard has not been built yet.", packaged ? "This package is incomplete: build it again with package.sh." : "Run this again without --skip-build.");

settings.SetupFinished = true;
Save();
Console.WriteLine();
Console.WriteLine("Ready. Start it with:");
Console.WriteLine($"  {startCommand}");
return 0;

// ─────────────────────────────────────────────────────────────────────────────────────────────────────────────────────
string WithDatabase(string connection)
{
    var b = new SqlConnectionStringBuilder(connection);
    if (string.IsNullOrWhiteSpace(b.InitialCatalog)) b.InitialCatalog = "Sentinel";
    return b.ConnectionString;
}

void Save()
{
    // Written with the addresses that are known to work: one given in this run takes its place once it has been checked.
    var given = (settings.ConnectionString, settings.RabbitMqUri);
    if (!sqlChecked) settings.ConnectionString = usedSql;
    if (!rabbitChecked) settings.RabbitMqUri = usedRabbit;
    File.WriteAllText(settingsPath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
    (settings.ConnectionString, settings.RabbitMqUri) = given;
    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(settingsPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
}

async Task<bool> HasNoAccounts()
{
    await using var connection = new SqlConnection(settings.ConnectionString);
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = "SELECT CASE WHEN EXISTS (SELECT 1 FROM iam.Users) THEN 0 ELSE 1 END;";
    return Convert.ToInt32(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) == 1;
}

async Task Script(string name)
{
    // The scripts a DBA runs in production (deployment/sql), with QUOTED_IDENTIFIER ON as they require.
    await using var connection = new SqlConnection(settings.ConnectionString);
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = "SET QUOTED_IDENTIFIER ON;\n" + File.ReadAllText(Path.Combine(sqlScripts, name));
    command.CommandTimeout = 300;
    await command.ExecuteNonQueryAsync();
    Ok($"{name} applied");
}

int Npm(string arguments) =>
    OperatingSystem.IsWindows() ? Run("cmd.exe", "/c npm " + arguments, root) : Run("npm", arguments, root);

static int Run(string file, string arguments, string directory, bool quiet = false)
{
    try
    {
        using var process = Process.Start(new ProcessStartInfo(file, arguments)
        {
            WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = quiet, RedirectStandardError = quiet,
        })!;
        if (quiet)
        {
            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
        }
        process.WaitForExit();
        return process.ExitCode;
    }
    catch (System.ComponentModel.Win32Exception)
    {
        return -1;   // the program is not installed
    }
}

static string? Capture(string file, string arguments)
{
    try
    {
        using var process = Process.Start(new ProcessStartInfo(OperatingSystem.IsWindows() ? "cmd.exe" : file, OperatingSystem.IsWindows() ? $"/c {file} {arguments}" : arguments)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var text = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        return process.ExitCode == 0 && text.Length > 0 ? text : null;
    }
    catch (System.ComponentModel.Win32Exception)
    {
        return null;
    }
}

static void CopyDirectory(string from, string to)
{
    Directory.CreateDirectory(to);
    foreach (var directory in Directory.GetDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(directory.Replace(from, to, StringComparison.Ordinal));
    foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) File.Copy(file, file.Replace(from, to, StringComparison.Ordinal), overwrite: true);
}

/// <summary>What the broker itself said: the client wraps it in "none of the specified endpoints were reachable".</summary>
static string BrokerReason(Exception e)
{
    for (var inner = e; inner is not null; inner = inner.InnerException)
    {
        if (inner is OperationInterruptedException { ShutdownReason.ReplyText: { Length: > 0 } text }) return text;
        if (inner.InnerException is null) return inner.Message;
    }
    return e.Message;
}

static string ReadHidden()
{
    if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
    var typed = new System.Text.StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) break;
        if (key.Key == ConsoleKey.Backspace)
        {
            if (typed.Length > 0) typed.Length--;
        }
        else if (!char.IsControl(key.KeyChar)) typed.Append(key.KeyChar);
    }
    Console.WriteLine();
    return typed.ToString();
}

static string Secret(int bytes) => Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes)).ToLowerInvariant();
static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
static void Step(int number, string text) => Console.WriteLine($"\n[{number}/4] {text}");
static void Ok(string text) => Console.WriteLine($"  ✔ {text}");

static void Note(string text, string fix)
{
    Console.WriteLine($"  ! {text}");
    Console.WriteLine($"    {fix}");
}

static int Fail(string text, string fix)
{
    Console.Error.WriteLine($"\n  ✘ {text}");
    Console.Error.WriteLine($"    {fix}");
    return 1;
}

/// <summary>What this machine's installation is made of. Kept in .local/settings.local.json, readable by its owner only.</summary>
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

sealed record Options(string? Sql, string? RabbitMq, int? Port, bool SkipBuild, bool Help)
{
    public static Options Parse(string[] args)
    {
        string? sql = null, rabbit = null;
        int? port = null;
        bool skip = false, help = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--sql" when i + 1 < args.Length: sql = args[++i]; break;
                case "--rabbitmq" when i + 1 < args.Length: rabbit = args[++i]; break;
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p): port = p; i++; break;
                case "--skip-build": skip = true; break;
                default: help = true; break;
            }
        }
        return new Options(sql, rabbit, port, skip, help);
    }
}
