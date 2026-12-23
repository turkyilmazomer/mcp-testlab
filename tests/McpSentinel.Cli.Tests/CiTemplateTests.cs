using System.Diagnostics;
using System.Text.RegularExpressions;
using McpSentinel.Cli.Remote;
using McpSentinel.Tests.Shared;
using YamlDotNet.RepresentationModel;

namespace McpSentinel.Cli.Tests;

/// <summary>
/// The CI templates (deployment/ci, ARCHITECTURE §13) call the CLI with arguments it accepts: each template's script is
/// run by a real shell with a stand-in <c>sentinel</c> that records its arguments, and those arguments go to the real
/// CLI with an unreachable platform — exit code 5 means they parsed and the run reached the platform call. Argument
/// mistakes would end with 3 (or a parse error) instead.
/// </summary>
[Collection(CliProcess.Name)]
public sealed partial class CiTemplateTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sentinel-ci-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("", "")]
    [InlineData("release", "default")]
    public async Task The_azure_devops_template_calls_the_cli_with_valid_arguments(string gate, string baseline)
    {
        var yaml = Load("deployment/ci/azure-devops/sentinel-central-run.yml");
        var parameters = ((YamlSequenceNode)yaml["parameters"]).Cast<YamlMappingNode>()
            .ToDictionary(p => ((YamlScalarNode)p["name"]).Value!, p => p.Children.TryGetValue("default", out var d) ? ((YamlScalarNode)d).Value ?? "" : "");
        parameters["platformUrl"] = "https://sentinel.example.internal";
        parameters["dataset"] = "inventory-golden";
        parameters["serverVersion"] = "abc123";
        parameters["reportsDirectory"] = Path.Combine(_dir, "reports");
        parameters["gate"] = gate;
        parameters["baseline"] = baseline;
        var job = (YamlMappingNode)((YamlSequenceNode)yaml["jobs"])[0];
        var script = ((YamlScalarNode)((YamlSequenceNode)job["steps"]).Cast<YamlMappingNode>().Single(s => s.Children.ContainsKey("script"))["script"]).Value!;

        // Template expressions as Azure DevOps expands them: conditional insertions, then parameter values.
        script = Conditional().Replace(script, m => parameters[m.Groups[1].Value] != "" ? m.Groups[2].Value : "");
        script = Parameter().Replace(script, m => parameters[m.Groups[1].Value]);
        Assert.DoesNotContain("${{", script, StringComparison.Ordinal);

        var args = await RecordedArgumentsAsync(script, []);
        Assert.Equal(["run", "--remote", "--wait"], args.Take(3));
        if (gate != "") Assert.Contains("--gate", args);
        else Assert.DoesNotContain("--gate", args);
        Assert.Equal(5, args.Count(a => a == "--report"));
        Assert.Equal(ExitCodes.PlatformUnreachable, await CliAsync(args, parameters["platformUrl"]));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("release", "nightly")]
    public async Task The_gitlab_template_calls_the_cli_with_valid_arguments(string gate, string baseline)
    {
        var yaml = Load("deployment/ci/gitlab/sentinel-central-run.gitlab-ci.yml");
        var job = (YamlMappingNode)yaml[".sentinel-central-run"];
        var variables = ((YamlMappingNode)job["variables"]).Children.ToDictionary(v => ((YamlScalarNode)v.Key).Value!, v => ((YamlScalarNode)v.Value).Value ?? "");
        variables["CI_COMMIT_SHA"] = "abc123";
        variables["SENTINEL_SERVER_VERSION"] = "abc123";
        variables["SENTINEL_DATASET"] = "inventory-golden";
        variables["SENTINEL_GATE"] = gate;
        variables["SENTINEL_BASELINE"] = baseline;
        variables["SENTINEL_REPORTS"] = Path.Combine(_dir, "reports");
        var script = string.Join("\n", ((YamlSequenceNode)job["script"]).Select(s => ((YamlScalarNode)s).Value));

        var args = await RecordedArgumentsAsync(script, variables);
        Assert.Equal(["run", "--remote", "--wait"], args.Take(3));
        Assert.Equal(gate != "", args.Contains("--gate"));
        Assert.Equal(baseline != "", args.Contains("--baseline"));
        Assert.Equal(ExitCodes.PlatformUnreachable, await CliAsync(args, "https://sentinel.example.internal"));
    }

    [Fact]
    public void The_cli_image_runs_the_cli_with_a_shell()
    {
        var dockerfile = File.ReadAllText(Path.Combine(Fixtures.RepoRoot, "deployment", "docker", "cli.Dockerfile"));
        Assert.Contains("dotnet publish src/hosts/McpSentinel.Cli/McpSentinel.Cli.csproj", dockerfile, StringComparison.Ordinal);
        Assert.Contains("exec dotnet /opt/sentinel/sentinel.dll", dockerfile, StringComparison.Ordinal);
        Assert.DoesNotContain("chiseled", dockerfile.Split('\n').Single(l => l.StartsWith("FROM mcr.microsoft.com/dotnet/runtime", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Contains("USER app", dockerfile, StringComparison.Ordinal);
    }

    private static YamlMappingNode Load(string relative)
    {
        var stream = new YamlStream();
        using var reader = new StringReader(File.ReadAllText(Path.Combine(Fixtures.RepoRoot, relative)));
        stream.Load(reader);
        return (YamlMappingNode)stream.Documents[0].RootNode;
    }

    /// <summary>Runs the script with sh, a stand-in <c>sentinel</c> on PATH that writes each argument on its own line.</summary>
    private async Task<List<string>> RecordedArgumentsAsync(string script, Dictionary<string, string> environment)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The templates' scripts run in a POSIX shell (Linux CI agents and containers).");
        var bin = Directory.CreateDirectory(Path.Combine(_dir, "bin")).FullName;
        var recorded = Path.Combine(_dir, "args.txt");
        var stub = Path.Combine(bin, "sentinel");
        await File.WriteAllTextAsync(stub, $"#!/bin/sh\nfor a in \"$@\"; do printf '%s\\n' \"$a\"; done > '{recorded}'\n", Ct);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(stub, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true, RedirectStandardError = true, WorkingDirectory = _dir };
        start.Environment["PATH"] = bin + ":" + Environment.GetEnvironmentVariable("PATH");
        foreach (var (k, v) in environment) start.Environment[k] = Regex.Replace(v, @"\$\{(\w+)\}", m => environment.GetValueOrDefault(m.Groups[1].Value, ""));
        using var shell = Process.Start(start)!;
        await shell.StandardInput.WriteAsync(script);
        shell.StandardInput.Close();
        await shell.WaitForExitAsync(Ct);
        Assert.True(shell.ExitCode == 0, await shell.StandardError.ReadToEndAsync(Ct));
        return [.. (await File.ReadAllLinesAsync(recorded, Ct))];
    }

    /// <summary>The real CLI, with a sentinel.yaml in the working directory and a platform that refuses connections.</summary>
    private async Task<int> CliAsync(List<string> args, string platform)
    {
        var project = Path.Combine(_dir, "sentinel.yaml");
        await File.WriteAllTextAsync(project, """
            apiVersion: sentinel/v1
            kind: Project
            metadata: { project: stock }
            servers:
              - key: inventory
                environments:
                  test: { transport: streamable-http, url: "http://127.0.0.1:9/mcp" }
            defaults: { environment: test }
            """, Ct);
        var index = args.IndexOf("--project");
        var adjusted = args.ToList();
        adjusted[index + 1] = project;   // the templates name the repository's file; here it is the temporary one
        using var output = new StringWriter();
        using var error = new StringWriter();
        var host = new CliHost
        {
            Environment = name => name switch { "SENTINEL_URL" => platform, "SENTINEL_TOKEN" => "sntc_" + new string('a', 60), _ => null },
            PlatformHandler = () => new RefusingHandler(),
        };
        var code = await SentinelCli.InvokeAsync([.. adjusted], output, error, host, Ct);
        Assert.True(code == ExitCodes.PlatformUnreachable, $"exit {code}\n{output}\n{error}");
        return code;
    }

    private sealed class RefusingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Connection refused (sentinel.example.internal:443)");
    }

    [GeneratedRegex(@"\$\{\{ if ne\(parameters\.(\w+), ''\) \}\}(.*?)\$\{\{ end \}\}")]
    private static partial Regex Conditional();

    [GeneratedRegex(@"\$\{\{ parameters\.(\w+) \}\}")]
    private static partial Regex Parameter();
}
