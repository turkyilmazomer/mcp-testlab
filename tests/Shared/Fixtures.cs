using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace McpSentinel.Tests.Shared;

/// <summary>Locates and runs the fixture MCP servers built alongside the tests (samples/fixture-mcp-server-dotnet).</summary>
internal static class Fixtures
{
    public const string Modern = "McpSentinel.Fixtures.McpServer";
    public const string Legacy = "McpSentinel.Fixtures.McpServer.Legacy";
    public const string Raw = "McpSentinel.Fixtures.RawServer";

    /// <summary>The library server behind user tokens (samples/fixture-mcp-server-library, HTTP only).</summary>
    public const string Library = "McpSentinel.Fixtures.LibraryServer";

    public static string RepoRoot { get; } = FindRoot();

    /// <summary>Path to a fixture's DLL for the same build configuration as the running tests.</summary>
    public static string Dll(string project)
    {
        var config = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? "Release" : "Debug";
        var folder = project == Library ? "fixture-mcp-server-library" : Path.Combine("fixture-mcp-server-dotnet", project);
        var path = Path.Combine(RepoRoot, "samples", folder, "bin", config, "net10.0", project + ".dll");
        return File.Exists(path) ? path : throw new FileNotFoundException($"Fixture not built: {path}");
    }

    public static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    /// <summary>The Node fixture (official TypeScript SDK v2). Usable only after <c>npm ci</c> in its folder and with node on PATH.</summary>
    public static string NodeServer => Path.Combine(RepoRoot, "samples", "fixture-mcp-server-node", "server.mjs");

    public static string? NodeUnavailableReason
    {
        get
        {
            if (!Directory.Exists(Path.Combine(RepoRoot, "samples", "fixture-mcp-server-node", "node_modules", "@modelcontextprotocol", "server")))
                return "Node fixture packages not installed (run `npm ci` in samples/fixture-mcp-server-node).";
            try
            {
                using var p = Process.Start(new ProcessStartInfo("node", "--version") { RedirectStandardOutput = true, UseShellExecute = false });
                p!.WaitForExit(5000);
                return p.ExitCode == 0 ? null : "node --version failed.";
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return "node is not on PATH.";
            }
        }
    }

    /// <summary>Starts an HTTP fixture and waits until it listens. Dispose to stop it.</summary>
    public static Task<HttpFixture> StartHttpAsync(string project, params string[] extraArgs) =>
        StartAsync("dotnet", [Dll(project)], extraArgs, project);

    public static Task<HttpFixture> StartNodeHttpAsync() => StartAsync("node", [NodeServer], [], "node fixture");

    /// <summary>
    /// Ready means the process itself reported listening on its port (every fixture prints <c>127.0.0.1:PORT</c> once
    /// bound: Kestrel's "Now listening on", the raw and node fixtures' own line). Not a TCP probe: a connection that
    /// arrives while .NET's managed HttpListener is still starting crashes it (ArgumentNullException in
    /// HttpEndPointListener), and a probe can also reach another test's fixture that took the same free port. A process
    /// that exits before it is ready is started again on a new port.
    /// </summary>
    private static async Task<HttpFixture> StartAsync(string command, string[] lead, string[] extraArgs, string name)
    {
        var problems = new List<string>();
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var port = FreePort();
            var psi = new ProcessStartInfo(command) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in lead.Concat(["--http", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture)]).Concat(extraArgs)) psi.ArgumentList.Add(a);
            var fixture = new HttpFixture(Process.Start(psi)!, port);
            var listening = $"127.0.0.1:{port}";
            for (var i = 0; i < 400; i++)
            {
                if (fixture.Output.Any(l => l.Contains(listening, StringComparison.Ordinal))) return fixture;
                if (fixture.HasExited) break;
                await Task.Delay(25);
            }

            problems.Add($"attempt {attempt} on {port}: {(fixture.HasExited ? "exited" : "no listening line within 10 s")}: {string.Join(" / ", fixture.Output.Take(3))}");
            await fixture.DisposeAsync();
        }

        throw new TimeoutException($"{name} did not start: {string.Join("; ", problems)}");
    }

    private static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Directory.Packages.props"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}

internal sealed class HttpFixture : IAsyncDisposable
{
    private readonly Process _process;
    private readonly List<string> _output = [];

    public HttpFixture(Process process, int port)
    {
        _process = process;
        Port = port;
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (_output) _output.Add(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (_output) _output.Add(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    public int Port { get; }

    public bool HasExited => _process.HasExited;

    public Uri Url => new($"http://127.0.0.1:{Port}/mcp");

    public IReadOnlyList<string> Output
    {
        get { lock (_output) return [.. _output]; }
    }

    private bool _disposed;

    /// <summary>Stops the server; safe to call again (a test may stop it early to prove it is no longer needed).</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try { _process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        await _process.WaitForExitAsync();
        _process.Dispose();
    }
}
