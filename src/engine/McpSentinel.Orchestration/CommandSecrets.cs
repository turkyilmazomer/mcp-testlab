using System.Diagnostics;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Orchestration;

/// <summary>Secrets that can be fetched again when a server says they are no longer valid.</summary>
public interface IRenewableSecrets : ISecretResolver
{
    bool CanRenew(string name);

    /// <summary>Fetches the secret again; the next <see cref="ISecretResolver.Resolve"/> returns the new value.</summary>
    void Renew(string name);
}

/// <summary>
/// Local/CI mode only: secrets that a command prints (<c>secrets.NAME.exec</c> in sentinel.yaml, SCENARIO-FORMAT §14).
/// A sentinel.yaml can come from anybody, so a command runs only when the person allowed it for this run, and is shown
/// before it starts. The value lives in memory only and is masked like every other secret. Workers never create this
/// class, and <see cref="RunCoordinator"/> refuses a central run whose project has such secrets.
/// </summary>
/// <param name="environment">Asked first: a variable <c>SENTINEL_SECRET_NAME</c> wins over the command.</param>
/// <param name="announce">Told the command line right before it runs.</param>
public sealed class CommandSecretResolver(LoadedProject project, EnvironmentSecretResolver environment, bool allowed, Action<string> announce) : IRenewableSecrets
{
    public const string AllowVariable = "SENTINEL_ALLOW_EXEC";

    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    public string Resolve(string name)
    {
        if (!FromCommand(name, out var exec)) return environment.Resolve(name);
        lock (_lock)
        {
            if (!_values.TryGetValue(name, out var value)) _values[name] = value = Run(name, exec);
            return value;
        }
    }

    public bool CanRenew(string name) => FromCommand(name, out _);

    public void Renew(string name)
    {
        if (!FromCommand(name, out var exec)) return;
        lock (_lock) _values[name] = Run(name, exec);
    }

    private bool FromCommand(string name, out ExecSecretConfig exec)
    {
        exec = project.Document.Secrets.TryGetValue(name, out var source) ? source.Exec : null!;
        return exec is not null && !environment.Has(name);
    }

    private string Run(string name, ExecSecretConfig exec)
    {
        var shown = string.Join(' ', new[] { exec.Command }.Concat(exec.Args).Select(a => a.Length == 0 || a.Contains(' ', StringComparison.Ordinal) ? $"\"{a}\"" : a));
        if (!allowed)
            throw new ConfigurationException($"Secret '{name}' comes from a command, and commands only run when you allow it: read it in {project.Source} ({shown}), then add --allow-exec or set {AllowVariable}=1. Or set SENTINEL_SECRET_{name} yourself.");
        announce($"Running the command of secret {name}: {shown}");

        var timeout = ScenarioRunner.ParseDuration(exec.Timeout, TimeSpan.FromSeconds(30));
        // A relative path means a file of the project; a bare name is looked up on PATH.
        var isPath = exec.Command.Contains('/', StringComparison.Ordinal) || exec.Command.Contains('\\', StringComparison.Ordinal);
        var start = new ProcessStartInfo(isPath ? Path.GetFullPath(exec.Command, project.BaseDirectory) : exec.Command, exec.Args)
        {
            WorkingDirectory = project.BaseDirectory, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        Process process;
        try
        {
            process = Process.Start(start)!;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            throw new ConfigurationException($"The command of secret '{name}' could not be started: {ex.Message}");
        }

        using (process)
        {
            // Nothing may wait for a person here. The error output is read, or the command could block on it, but never shown:
            // tools like to print what they send.
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeout))
            {
                process.Kill(entireProcessTree: true);
                throw new ConfigurationException(FormattableString.Invariant($"The command of secret '{name}' did not finish within {timeout.TotalSeconds:0.#} s."));
            }

            const string Advice = "Run it yourself to see why; its output is not shown here because it may hold the secret.";
            if (process.ExitCode != 0) throw new ConfigurationException($"The command of secret '{name}' ended with exit code {process.ExitCode}. {Advice}");
            var value = output.GetAwaiter().GetResult().Trim().Trim('\uFEFF').Trim();
            if (value.Length == 0) throw new ConfigurationException($"The command of secret '{name}' printed nothing. {Advice}");
            if (value.Contains('\n', StringComparison.Ordinal)) throw new ConfigurationException($"The command of secret '{name}' printed more than one line; it must print the value and nothing else. {Advice}");
            return value;
        }
    }
}
