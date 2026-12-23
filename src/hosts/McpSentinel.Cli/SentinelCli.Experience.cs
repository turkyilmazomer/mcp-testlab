using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.Reflection;
using System.Text.RegularExpressions;
using McpSentinel.Cli.Remote;
using McpSentinel.Evaluation;
using McpSentinel.Orchestration;
using McpSentinel.Scenarios;

namespace McpSentinel.Cli;

// What a person sees when they do not know the CLI yet: the quick start, help with examples, what went wrong and what
// to do about it. Nothing here changes what a command does or its exit code for a valid invocation.
public static partial class SentinelCli
{
    /// <summary>The step-by-step guide the CLI points to (in the repository).</summary>
    public const string QuickstartDocument = "docs/tr/CLI-QUICKSTART.md";

    /// <summary>Set by <c>--verbose</c>: errors also show the exception (type, message chain, stack).</summary>
    private static readonly AsyncLocal<bool> Verbose = new();

    private static string ProductVersion =>
        (typeof(SentinelCli).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    // ------------------------------------------------------------------ no arguments: the quick start

    /// <summary>
    /// <c>sentinel</c> alone: what the tool is and the first commands, with the server keys of the project in this folder
    /// when there is one. Not an error — a person looking for where to begin gets exit code 0, like <c>--help</c>.
    /// </summary>
    private static void WriteQuickStart(TextWriter output)
    {
        var project = FindProjectFile() is { } file && DocumentLoader.LoadProjectFile(file) is { Succeeded: true } loaded ? loaded.Value : null;
        var server = project?.Document.Servers.FirstOrDefault()?.Key ?? "<server-key>";
        output.WriteLine($"MCP TestLab {ProductVersion}");
        output.WriteLine("Test and govern MCP servers: protocol conformance, tool behaviour and how models use the tools.");
        output.WriteLine();
        if (project is not null)
            output.WriteLine($"Project: {project.Document.Metadata?.Project ?? "(unnamed)"} · {Relative(project.Source)} · servers: {string.Join(", ", project.Document.Servers.Select(s => s.Key))}");
        else
            output.WriteLine("No sentinel.yaml in this folder or above it. Create one with 'sentinel init'; a working example project: samples/scenarios.");
        output.WriteLine();
        output.WriteLine("Quick start (on this machine):");
        if (project is null) output.WriteLine("  0. Create the project file    sentinel init            # sentinel.yaml: which MCP server, where, how to connect");
        output.WriteLine("  1. Check your files           sentinel validate");
        output.WriteLine($"  2. See the server's tools     sentinel discover --server {server}");
        output.WriteLine($"  3. Draft test scenarios       sentinel generate --server {server} --no-llm");
        output.WriteLine("  4. Run them                   sentinel run generated");
        output.WriteLine("  5. Compare with a baseline    sentinel regress generated --baseline <report.json>");
        output.WriteLine();
        output.WriteLine("On the platform (the result is kept there as release evidence):");
        output.WriteLine("  sentinel login --platform <url>         # once: keeps your personal token on this machine (in CI: SENTINEL_TOKEN)");
        output.WriteLine("  sentinel run <paths> --remote --wait");
        output.WriteLine();
        output.WriteLine("Run 'sentinel --help' for all commands and 'sentinel <command> --help' for options and examples.");
        output.WriteLine($"Step-by-step guide: {QuickstartDocument}");
    }

    // ------------------------------------------------------------------ help

    private static void WriteRootHelp(TextWriter output)
    {
        output.WriteLine($"MCP TestLab {ProductVersion}");
        output.WriteLine("Test and govern MCP servers: protocol conformance, tool behaviour and how models use the tools.");
        output.WriteLine();
        output.WriteLine("Usage:");
        output.WriteLine("  sentinel <command> [options]");
        output.WriteLine();
        output.WriteLine("Test a server on this machine:");
        output.WriteLine("  init           Create a first sentinel.yaml for one MCP server");
        output.WriteLine("  validate       Check scenario and project files (YAML) against the format");
        output.WriteLine("  discover       Connect to a server, list its tools and check protocol conformance");
        output.WriteLine("  probe          Check what a model can do with tools (a few model calls)");
        output.WriteLine("  coverage       Show which tools the existing scenarios exercise");
        output.WriteLine("  generate       Draft scenarios from the tools' schemas, and with a model");
        output.WriteLine("  import-conversation  Draft a scenario from a conversation with an assistant (OpenAI messages)");
        output.WriteLine("  run            Run scenarios and evaluate them");
        output.WriteLine("  regress        Run scenarios, compare with a baseline report, apply the quality gate");
        output.WriteLine("  compare        Compare two run reports without running anything");
        output.WriteLine();
        output.WriteLine("Work with the platform (SENTINEL_URL; a token from 'sentinel login' or SENTINEL_TOKEN):");
        output.WriteLine("  login          Sign in to the platform: keeps a personal token on this machine (logout forgets it, whoami shows the account)");
        output.WriteLine("  run --remote   Run on the platform's workers instead of this machine (release evidence)");
        output.WriteLine("  report export  Write the reports of a finished central run");
        output.WriteLine("  sync           Exchange scenario files with the platform: status, pull, push, resolve");
        output.WriteLine();
        output.WriteLine("MCP servers that need a person's sign-in, and editors:");
        output.WriteLine("  auth           Sign in to an MCP server under test with OAuth (not the platform): login, status, logout, export");
        output.WriteLine("  serve          Local protocol for editors such as VS Code (serve --stdio)");
        output.WriteLine();
        output.WriteLine("Options:");
        output.WriteLine("  -h, --help     Show help; for a command: sentinel run --help");
        output.WriteLine("  --version      Show the version");
        output.WriteLine("  --verbose      Show technical details of errors");
        output.WriteLine("  --no-color     No colors in the output (also NO_COLOR=1)");
        output.WriteLine();
        output.WriteLine("Exit codes:");
        output.WriteLine("  0    passed");
        output.WriteLine("  1    failed: a scenario or the quality gate failed");
        output.WriteLine("  2    could not be evaluated: harness, provider or infrastructure error");
        output.WriteLine("  3    invalid input: files, options or configuration");
        output.WriteLine("  4    sign-in or permission problem");
        output.WriteLine("  5    the platform is unreachable");
        output.WriteLine("  130  cancelled");
        output.WriteLine();
        output.WriteLine("New here? Run 'sentinel' without arguments for a quick start.");
        output.WriteLine($"Step-by-step guide: {QuickstartDocument}");
    }

    /// <summary>Examples per command, written with the CLI's real syntax (each one is run by the CLI tests against the sample project or parsed).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Examples = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["sentinel init"] =
        [
            "sentinel init                                  # at a terminal: asks for the server's address or start command",
            "sentinel init --url https://mcp.example.com/mcp --auth bearer",
            "sentinel init --server inventory --command \"npx -y my-mcp-server --stdio\"",
        ],
        ["sentinel login"] =
        [
            "sentinel login --platform https://sentinel.example.internal     # asks for the token without showing it",
            "sentinel login --token-stdin                                    # for scripts: the token is read from standard input, never from an argument",
        ],
        ["sentinel logout"] = ["sentinel logout"],
        ["sentinel whoami"] = ["sentinel whoami"],
        ["sentinel validate"] =
        [
            "sentinel validate                              # every sentinel YAML file below the current folder",
            "sentinel validate sentinel.yaml inventory      # a file and a folder",
        ],
        ["sentinel discover"] =
        [
            "sentinel discover --server inventory",
            "sentinel discover --server inventory --env legacy-stdio --sarif discovery.sarif --out discovery.json",
        ],
        ["sentinel probe"] = ["sentinel probe --model local-qwen", "sentinel probe --model local-qwen --no-save"],
        ["sentinel coverage"] = ["sentinel coverage inventory --server inventory"],
        ["sentinel generate"] =
        [
            "sentinel generate inventory --server inventory --no-llm              # only cases computed from the schemas",
            "sentinel generate inventory --server inventory --model local-qwen --count 5 --out drafts",
        ],
        ["sentinel import-conversation"] = ["sentinel import-conversation chat.json --server inventory", "sentinel import-conversation chat.json --server inventory --turn 1 --key inventory.first-question --out drafts"],
        ["sentinel run"] =
        [
            "On this machine:",
            "sentinel run inventory",
            "sentinel run inventory --models scripted-inventory --trials 3 --report junit:results.xml --report html:report.html",
            "sentinel run inventory --gate gates/release.yaml --baseline baseline/report.json",
            "sentinel run inventory --env test-member,test-organizer --allow-exec",
            "On the platform (--remote; needs SENTINEL_URL and SENTINEL_TOKEN; nothing runs on this machine):",
            "sentinel run inventory --remote --wait --report junit:results.xml",
            "sentinel run --remote --wait --dataset gold --gate release --baseline last-release",
        ],
        ["sentinel regress"] = ["sentinel regress inventory --baseline baseline/report.json", "sentinel regress inventory --baseline baseline/report.json --gate gates/release.yaml --report md:regression.md", "sentinel regress inventory --baseline baseline/report.json --catalog-override overrides/clearer-stock-lookup.yaml"],
        ["sentinel compare"] = ["sentinel compare baseline/report.json current/report.json", "sentinel compare baseline/report.json current/report.json --gate gates/release.yaml --report md:comparison.md"],
        ["sentinel report export"] = ["sentinel report export --execution 0193f4c2-0000-7000-8000-000000000101 --report junit:results.xml --report html:report.html"],
        ["sentinel sync status"] = ["sentinel sync status"],
        ["sentinel sync pull"] = ["sentinel sync pull                                 # every scenario of the project", "sentinel sync pull inventory.lookup --force", "sentinel sync pull --dataset gold@3"],
        ["sentinel sync push"] = ["sentinel sync push inventory"],
        ["sentinel sync resolve"] = ["sentinel sync resolve inventory/lookup-stock-by-sku.yaml"],
        ["sentinel auth login"] = ["sentinel auth login --server inventory", "sentinel auth login --url https://mcp.example.com/mcp", "sentinel auth login --server inventory --device"],
        ["sentinel auth status"] = ["sentinel auth status --server inventory"],
        ["sentinel auth logout"] = ["sentinel auth logout --server inventory"],
        ["sentinel auth export"] = ["sentinel auth export --server inventory     # prints a secret: paste it into a secret store only"],
        ["sentinel serve"] = ["sentinel serve --stdio"],
    };

    private static void WriteExamples(string commandPath, TextWriter output)
    {
        if (!Examples.TryGetValue(commandPath, out var lines)) return;
        output.WriteLine("Examples:");
        foreach (var line in lines) output.WriteLine(line.StartsWith("sentinel ", StringComparison.Ordinal) ? "  " + line : "  " + line);
        output.WriteLine();
        if (commandPath == "sentinel run")
        {
            output.WriteLine("Local or central:");
            output.WriteLine("  Without --remote everything runs on this machine and nothing is sent to the platform.");
            output.WriteLine("  With --remote the scenarios run on the platform's workers; --wait prints the verdict and makes the exit code the run's.");
            output.WriteLine("  --wait, --platform, --suite and --dataset are refused without --remote, so a local run cannot start a central one by accident.");
            output.WriteLine();
        }
    }

    /// <summary>The library's help for a command, then its examples; the root gets the grouped overview.</summary>
    private sealed class SentinelHelp(HelpAction inner) : SynchronousCommandLineAction
    {
        public override bool ClearsParseErrors => true;

        public override int Invoke(ParseResult parseResult)
        {
            var output = parseResult.InvocationConfiguration.Output;
            var command = parseResult.CommandResult.Command;
            if (command is RootCommand)
            {
                WriteRootHelp(output);
                return ExitCodes.Passed;
            }

            var code = inner.Invoke(parseResult);
            WriteExamples(CommandPath(command), output);
            return code;
        }
    }

    private static string CommandPath(Command command)
    {
        var names = new List<string>();
        for (Symbol? s = command; s is Command c; s = s.Parents.OfType<Command>().FirstOrDefault()) names.Insert(0, c is RootCommand ? "sentinel" : c.Name);
        return string.Join(" ", names);
    }

    /// <summary>What an option's value is, shown in help instead of the option's own name (<c>--server KEY</c>, not <c>--server &lt;server&gt;</c>).</summary>
    private static readonly IReadOnlyDictionary<string, string> ValueNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["--project"] = "PATH", ["--server"] = "KEY", ["--env"] = "NAME", ["--out"] = "PATH", ["--sarif"] = "FILE", ["--models"] = "KEY", ["--model"] = "KEY",
        ["--trials"] = "N", ["--max-error-rate"] = "FRACTION", ["--server-version"] = "LABEL", ["--report"] = "FORMAT:PATH", ["--out-dir"] = "DIR",
        ["--baseline"] = "REPORT", ["--gate"] = "POLICY", ["--platform"] = "URL", ["--suite"] = "KEY", ["--dataset"] = "KEY[@VERSION]", ["--tools"] = "NAME",
        ["--command"] = "COMMAND", ["--name"] = "KEY", ["--types"] = "TYPE", ["--count"] = "N", ["--requirements"] = "FILE", ["--execution"] = "ID", ["--dir"] = "DIR", ["--url"] = "URL", ["--scope"] = "SCOPE",
        ["--client-id"] = "ID", ["--turn"] = "N", ["--key"] = "KEY", ["--catalog-override"] = "FILE",
    };

    /// <summary>
    /// One pass over every command: value names for help, and a check on file arguments. A list of paths accepts any
    /// token, so a mistyped option (<c>run --modle x</c>) was taken as two paths and answered "No scenario files found".
    /// </summary>
    private static void Polish(Command command)
    {
        foreach (var option in command.Options)
            if (option.HelpName is null && ValueNames.TryGetValue(option.Name, out var name)) option.HelpName = name;
        foreach (var argument in command.Arguments.Where(a => a.Arity.MaximumNumberOfValues > 1))
            argument.Validators.Add(result =>
            {
                foreach (var token in result.Tokens.Where(t => t.Value.StartsWith('-') && t.Value.Length > 1 && !File.Exists(t.Value) && !Directory.Exists(t.Value)))
                    result.AddError($"Unrecognized option '{token.Value}'.");
            });
        foreach (var child in command.Subcommands) Polish(child);
    }

    // ------------------------------------------------------------------ a command line that does not parse

    /// <summary>
    /// What is wrong, the closest thing that exists, and where the usage is — instead of the whole help text. Exit code 3
    /// (invalid input): the library's default of 1 is this CLI's "a scenario or the gate failed", which a mistyped
    /// pipeline step must not look like.
    /// </summary>
    private static int ReportParseErrors(ParseResult parse, TextWriter error)
    {
        var command = parse.CommandResult.Command;
        var path = CommandPath(command);
        var options = command.Options.Concat(parse.RootCommandResult.Command.Options.Where(o => o.Recursive)).Select(o => o.Name).Distinct(StringComparer.Ordinal).ToList();
        var commands = command.Subcommands.Select(c => c.Name).ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var needsCommand = false;
        var afterUnknownOption = false;
        foreach (var message in parse.Errors.Select(e => e.Message))
        {
            if (message == "Required command was not provided.")
            {
                needsCommand = true;
                continue;
            }

            if (!seen.Add(message)) continue;
            // The library names the .NET type ("System.Nullable`1[System.Int32]"): say what is expected in words.
            if (BadValue().Match(message) is { Success: true } bad)
            {
                var expected = bad.Groups[3].Value switch
                {
                    var t when t.Contains("Int", StringComparison.Ordinal) => "a whole number",
                    var t when t.Contains("Double", StringComparison.Ordinal) || t.Contains("Decimal", StringComparison.Ordinal) => "a number such as 0.05",
                    var t when t.Contains("Boolean", StringComparison.Ordinal) => "true or false",
                    _ => "another kind of value",
                };
                error.WriteLine($"error: '{bad.Groups[1].Value}' is not a valid value for {bad.Groups[2].Value}: {expected} is expected.");
                continue;
            }

            if (UnrecognizedToken().Match(message) is { Success: true } m)
            {
                var token = m.Groups[1].Value;
                var isOption = token.StartsWith('-') && token.Length > 1;
                // The word after a mistyped option is its value: reporting it as a second unknown thing only adds noise.
                if (!isOption && afterUnknownOption)
                {
                    afterUnknownOption = false;
                    continue;
                }

                afterUnknownOption = isOption;
                // One wording for one mistake, whichever part of the parser noticed it.
                error.WriteLine(isOption ? $"error: Unrecognized option '{token}'." : $"error: {message}");
                var closest = Closest(token, isOption ? options : commands);
                if (closest is not null) error.WriteLine($"  Did you mean '{closest}'?");
                else if (token == "help") error.WriteLine($"  Help is an option: '{path} --help'.");
                continue;
            }

            afterUnknownOption = false;
            error.WriteLine($"error: {message}");
        }

        if (needsCommand && seen.Count == 0)
            error.WriteLine($"error: '{path}' needs a command: {string.Join(", ", commands)}.");
        error.WriteLine($"Run '{path} --help' for usage and examples.");
        return ExitCodes.InvalidInput;
    }

    [GeneratedRegex("^Unrecognized (?:command or argument|option) '(.+)'\\.$")]
    private static partial Regex UnrecognizedToken();

    [GeneratedRegex("^Cannot parse argument '(.*)' for option '(.+)' as expected type '(.+)'\\.")]
    private static partial Regex BadValue();

    /// <summary>The candidate within a small edit distance (a typo), or null.</summary>
    public static string? Closest(string token, IReadOnlyList<string> candidates)
    {
        static int Distance(string a, string b)
        {
            var previous = Enumerable.Range(0, b.Length + 1).ToArray();
            for (var i = 1; i <= a.Length; i++)
            {
                var current = new int[b.Length + 1];
                current[0] = i;
                for (var j = 1; j <= b.Length; j++)
                    current[j] = Math.Min(Math.Min(current[j - 1], previous[j]) + 1, previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                previous = current;
            }

            return previous[b.Length];
        }

        var best = candidates.Select(c => (Name: c, Distance: Distance(token, c))).OrderBy(c => c.Distance).ThenBy(c => c.Name, StringComparer.Ordinal).FirstOrDefault();
        return best.Name is not null && best.Distance <= Math.Max(2, token.Length / 3) ? best.Name : null;
    }

    // ------------------------------------------------------------------ errors a person can act on

    /// <summary>
    /// An error as a block: what happened (the same first line as before), what it concerns, what to do, and a stable
    /// code to search for. Never a secret: callers pass names, paths and addresses only.
    /// </summary>
    private static void Fail(TextWriter error, string code, string title, IEnumerable<string>? details = null, string? fix = null)
    {
        error.WriteLine(title);
        foreach (var line in details ?? []) error.WriteLine("  " + line);
        if (fix is not null) error.WriteLine("  Fix: " + fix);
        error.WriteLine("  Code: " + code);
    }

    private static void ShowDetails(TextWriter error, Exception ex)
    {
        if (Verbose.Value) error.WriteLine(ex.ToString());
    }

    /// <summary>The platform did not answer: the same block wherever it happens, and never a reason to relax a certificate check.</summary>
    internal static int PlatformUnreachable(TextWriter error, Uri? platform, Exception ex)
    {
        // The first message is often "see inner exception": the innermost one says why (refused, unknown host, untrusted certificate).
        var innermost = ex;
        var certificate = false;
        for (var e = ex; e is not null; e = e.InnerException)
        {
            innermost = e;
            certificate |= e is System.Security.Authentication.AuthenticationException;
        }

        var why = ReferenceEquals(innermost, ex) || ex.Message.Contains(innermost.Message, StringComparison.Ordinal) ? ex.Message : $"{ex.Message.Replace(", see inner exception", "", StringComparison.Ordinal).TrimEnd('.')}: {innermost.Message}";
        Fail(error, "PLATFORM_UNREACHABLE", $"The platform{(platform is null ? "" : $" at {platform}")} is unreachable: {why}",
            fix: certificate
                ? "this machine does not trust the platform's certificate: add your organization's CA certificate to the machine's trusted certificates (in a container: SSL_CERT_FILE). Certificate checks are never switched off."
                : "check SENTINEL_URL (or --platform, or platform.url in sentinel.yaml) and the network. TLS problems are shown with --verbose; certificate checks are never switched off.");
        ShowDetails(error, ex);
        return ExitCodes.PlatformUnreachable;
    }

    /// <summary>An error no command expected: said plainly, with the technical part behind --verbose, and "could not be evaluated" (2), not "failed".</summary>
    private static int Unexpected(TextWriter error, Exception ex)
    {
        Fail(error, "UNEXPECTED_ERROR", $"Unexpected error: {ex.GetType().Name}: {ex.Message}",
            fix: Verbose.Value ? null : "run the command again with --verbose to see the technical details, and report it with them.");
        ShowDetails(error, ex);
        return ExitCodes.Errored;
    }

    // ------------------------------------------------------------------ which server, which model

    /// <summary>
    /// The server a command works on: the one named, or the project's only one. With several, a person at a terminal
    /// is asked; a pipeline (no terminal, or CI) gets an error that names them — it never waits for input.
    /// </summary>
    private static string? ResolveServerKey(LoadedProject project, string? given, string commandPath, CliHost host, TextWriter error) =>
        ResolveKey(given, [.. project.Document.Servers.Select(s => s.Key)], "server", "--server", commandPath, host, error);

    private static string? ResolveModelKey(LoadedProject project, string? given, string commandPath, CliHost host, TextWriter error) =>
        ResolveKey(given, [.. project.Document.Models.Select(m => m.Key)], "model", "--model", commandPath, host, error);

    private static string? ResolveKey(string? given, IReadOnlyList<string> keys, string what, string option, string commandPath, CliHost host, TextWriter error)
    {
        if (!string.IsNullOrWhiteSpace(given)) return given;
        if (keys.Count == 1) return keys[0];
        if (keys.Count == 0)
        {
            Fail(error, $"NO_{what.ToUpperInvariant()}S", $"sentinel.yaml defines no {what}.", fix: $"add a {what} to sentinel.yaml (see {QuickstartDocument}).");
            return null;
        }

        if (host.Choose?.Invoke($"Which {what}?", keys) is { } chosen) return chosen;
        Fail(error, $"{what.ToUpperInvariant()}_REQUIRED", $"Option '{option}' is required: sentinel.yaml has several {what}s.",
            [$"Available: {string.Join(", ", keys)}"], $"{commandPath} {option} {keys[0]}");
        return null;
    }

    // ------------------------------------------------------------------ a run at a glance

    private static void PrintRunHeader(LoadedProject project, string? environment, IReadOnlyList<string>? models, int scenarios, TextWriter output)
    {
        output.WriteLine($"MCP TestLab {ProductVersion} · local run (on this machine)");
        output.WriteLine($"  Project      {project.Document.Metadata?.Project ?? Relative(project.Source)}");
        output.WriteLine($"  Environment  {environment ?? project.Document.Defaults.Environment ?? "(each server's default)"}");
        var chosen = models is { Count: > 0 } ? models : project.Document.Defaults.Models;
        if (chosen.Count > 0) output.WriteLine($"  Models       {string.Join(", ", chosen)}");
        output.WriteLine($"  Scenarios    {scenarios}");
        output.WriteLine();
    }

    /// <summary>What the run may do to a real server, said before it does anything.</summary>
    private static void PrintToolAccess(LiveToolAccess access, TextWriter output)
    {
        output.WriteLine($"Tools of {access.Server} in {access.Environment}:");
        if (access.Error is { } error)
        {
            output.WriteLine($"  could not be listed: {error}");
            return;
        }

        output.WriteLine($"  called live  {(access.Live.Count == 0 ? "none" : string.Join(", ", access.Live))}");
        if (access.Blocked.Count > 0)
            output.WriteLine($"  blocked      {string.Join(", ", access.Blocked)} (not annotated read-only; a stub in the scenario still answers{(access.ProductionLike ? "" : ", 'allowLiveTools' in sentinel.yaml allows one")})");
        if (access.Unknown.Count > 0)
            output.WriteLine($"  warning: allowLiveTools names tools this server does not have: {string.Join(", ", access.Unknown)}");
    }

    /// <summary>
    /// The same opening as a local run, so that the two are told apart at a glance: where the run is sent, as whom, and
    /// what it runs — before anything is sent. The token's origin is named, never the token.
    /// </summary>
    internal static void PrintCentralRunHeader(TextWriter output, PlatformConnection connection, string? server, string? source, string environment, IReadOnlyList<string>? models, int files)
    {
        output.WriteLine($"MCP TestLab {ProductVersion} · central run (on the platform's workers; nothing runs on this machine)");
        output.WriteLine($"  Platform     {connection.Platform}");
        output.WriteLine($"  Project      {connection.Project}");
        output.WriteLine($"  Signed in    with {connection.TokenSource}");
        output.WriteLine(source is null ? $"  Server       {server}" : $"  Source       {source} (the platform's approved versions)");
        output.WriteLine($"  Environment  {environment}");
        if (models is { Count: > 0 }) output.WriteLine($"  Models       {string.Join(", ", models)}");
        if (source is null) output.WriteLine($"  Scenarios    {files} file(s)");
        output.WriteLine();
    }

    /// <summary>The counts a reader looks for first. "Not evaluated" is said apart: it is neither a pass nor a failure.</summary>
    private static void PrintCounts(RunReport report, TextWriter output)
    {
        int Count(ItemOutcome outcome) => report.Scenarios.Count(s => s.Summary.Verdict == outcome);
        var passed = Count(ItemOutcome.Passed);
        var failed = Count(ItemOutcome.Failed);
        var open = report.Scenarios.Count - passed - failed;
        output.WriteLine("Summary");
        output.WriteLine($"  Scenario runs  {report.Scenarios.Count}");
        output.WriteLine($"  Passed         {passed}");
        output.WriteLine($"  Failed         {failed}");
        output.WriteLine($"  Not evaluated  {open}{(open > 0 ? "   (errored, or no confirmed expectation: see the lines marked ! and - above)" : "")}");
        if (passed + failed > 0) output.WriteLine($"  Pass rate      {(double)passed / (passed + failed):P1} of the evaluated runs");
        output.WriteLine();
    }
}
