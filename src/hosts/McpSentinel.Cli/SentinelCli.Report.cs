using System.CommandLine;
using McpSentinel.Cli.Remote;

namespace McpSentinel.Cli;

public static partial class SentinelCli
{
    // ------------------------------------------------------------------ report export

    /// <summary>
    /// <c>sentinel report export</c> (ARCHITECTURE §12): the reports of a finished central run, by execution id — the same
    /// documents <c>run --remote --wait --report</c> writes. Exit code 0 once written: an export is not a gate.
    /// </summary>
    private static Command ReportCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var command = new Command("report", "Reports of central runs.");
        var execution = new Option<Guid>("--execution") { Description = "The central run's execution id.", Required = true };
        var project = ProjectOption();
        var platformUrl = new Option<string?>("--platform") { Description = "Platform URL (default: SENTINEL_URL, then platform.url)." };
        var reports = ReportOption();
        var export = new Command("export", "Write the reports of a finished central run: json, junit, md, html or sarif (token: SENTINEL_TOKEN, else the sign-in of 'sentinel login').")
        {
            execution, project, platformUrl, reports,
        };
        export.SetAction(async (parse, ct) => await Guard(error, async () =>
        {
            var loadedProject = LoadProject(parse.GetValue(project), error);
            if (loadedProject is null) return ExitCodes.InvalidInput;
            var specs = ParseReports(parse.GetValue(reports) ?? [], error);
            if (specs is null) return ExitCodes.InvalidInput;
            if (specs.Count == 0)
            {
                error.WriteLine("Name at least one --report format:path (json, junit, md, html, sarif).");
                return ExitCodes.InvalidInput;
            }

            if (PlatformConnection.Resolve(loadedProject, parse.GetValue(platformUrl), host, error, out var exit) is not { } connection) return exit;
            var api = connection.Api(host);
            try
            {
                var id = parse.GetValue(execution);
                var (found, _) = await api.GetAsync(id, null, ct).ConfigureAwait(false);
                var run = found!;
                if (!RemoteRun.Terminal(run.Status))
                {
                    error.WriteLine($"The central run {id} is still {run.Status}: export it once it has finished (or use run --remote --wait).");
                    return ExitCodes.InvalidInput;
                }

                var link = new Uri(connection.Platform, $"projects/{Uri.EscapeDataString(connection.Project)}/executions/{id}");
                var report = await RemoteRun.ReportAsync(api, connection.Platform, connection.Project, link, run, ct).ConfigureAwait(false);
                await RemoteRun.WriteReportsAsync(api, report, specs, output, ct).ConfigureAwait(false);
                return ExitCodes.Passed;
            }
            catch (PlatformException ex)
            {
                error.WriteLine($"Could not export: {ex.Message}");
                return ex.ExitCode;
            }
            catch (Exception ex) when (PlatformApi.Transient(ex))
            {
                return PlatformUnreachable(error, connection.Platform, ex);
            }
        }));
        command.Subcommands.Add(export);
        return command;
    }
}
