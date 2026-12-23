using System.CommandLine;
using McpSentinel.Cli.Remote;

namespace McpSentinel.Cli;

public static partial class SentinelCli
{
    // ------------------------------------------------------------------ serve
    /// <summary><c>sentinel serve --stdio</c>: the local protocol for editors (ADR-013). Stdout belongs to the protocol.</summary>
    private static Command ServeCommand(CliHost host)
    {
        var stdio = new Option<bool>("--stdio") { Description = "Speak the protocol over stdin and stdout (the only transport of version 1).", Required = true };
        var command = new Command("serve", "Serve the local protocol to an editor such as VS Code (docs/SERVE-PROTOCOL.md).") { stdio };
        command.SetAction(async (_, ct) =>
        {
            await using var input = Console.OpenStandardInput();
            await using var output = Console.OpenStandardOutput();
            return await ServeProtocol.RunAsync(input, output, host, ct).ConfigureAwait(false);
        });
        return command;
    }
}
