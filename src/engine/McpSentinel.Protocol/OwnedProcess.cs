using System.Collections.Concurrent;
using System.Diagnostics;

namespace McpSentinel.Protocol;

/// <summary>
/// A stdio MCP server process started and owned by Sentinel (spike S1: needed for raw stdout capture and stderr; the
/// hook where the sandbox launcher of ADR-009 plugs in later). The child does not inherit Sentinel's environment —
/// only a minimal safe set plus the variables the endpoint declares — so Sentinel's own secrets never reach the SUT.
/// </summary>
internal sealed class OwnedProcess : IAsyncDisposable
{
    private static readonly string[] SafeInheritedVariables =
        ["PATH", "HOME", "USERPROFILE", "TMPDIR", "TEMP", "TMP", "LANG", "LC_ALL", "SYSTEMROOT", "WINDIR", "DOTNET_ROOT", "NUGET_PACKAGES", "APPDATA", "LOCALAPPDATA"];

    private readonly Process _process;
    private readonly ConcurrentQueue<string> _stderr = new();
    private readonly int _maxStderr;

    private OwnedProcess(Process process, int maxStderr)
    {
        _process = process;
        _maxStderr = maxStderr;
        _process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null || _stderr.Count >= _maxStderr) return;
            _stderr.Enqueue(e.Data);
        };
        _process.BeginErrorReadLine();
    }

    public Stream StandardInput => _process.StandardInput.BaseStream;

    public Stream StandardOutput => _process.StandardOutput.BaseStream;

    public IReadOnlyList<string> Stderr => [.. _stderr];

    public bool HasExited => _process.HasExited;

    public static OwnedProcess Start(ServerEndpoint endpoint, int maxStderrLines)
    {
        if (string.IsNullOrWhiteSpace(endpoint.Command)) throw new ArgumentException("A stdio endpoint needs a command.", nameof(endpoint));
        var psi = new ProcessStartInfo(endpoint.Command)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = endpoint.WorkingDirectory ?? Environment.CurrentDirectory,
        };
        foreach (var a in endpoint.Args) psi.ArgumentList.Add(a);

        psi.Environment.Clear();
        foreach (var name in SafeInheritedVariables)
        {
            if (Environment.GetEnvironmentVariable(name) is { } value) psi.Environment[name] = value;
        }

        foreach (var (name, value) in endpoint.Environment) psi.Environment[name] = value;

        var process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start '{endpoint.Command}'.");
        return new OwnedProcess(process, maxStderrLines);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _process.StandardInput.Close();
        }
        catch (IOException)
        {
        }
        catch (InvalidOperationException)
        {
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await _process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { _process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        }

        _process.Dispose();
    }
}
