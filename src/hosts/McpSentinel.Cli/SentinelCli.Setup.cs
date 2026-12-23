using System.CommandLine;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using McpSentinel.Cli.Remote;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Diagnostics;

namespace McpSentinel.Cli;

/// <summary>
/// Getting started: <c>sentinel init</c> writes a first <c>sentinel.yaml</c>, and <c>sentinel login</c> / <c>logout</c> /
/// <c>whoami</c> keep a personal platform token on this machine so that it need not be exported in every shell.
/// Everything a person may be asked can also be given as an option: a pipeline is never asked anything.
/// </summary>
public static partial class SentinelCli
{
    // ------------------------------------------------------------------ init

    private static Command InitCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var file = new Option<string?>("--project") { Description = "The file to create (default: sentinel.yaml in this folder). An existing file is never overwritten." };
        var server = new Option<string?>("--server") { Description = "A short key for the server: lower-case letters, digits, '-', '_' and '.' (default: from the address or the command)." };
        var url = new Option<string?>("--url") { Description = "The MCP server's address, e.g. https://mcp.example.com/mcp." };
        var commandLine = new Option<string?>("--command") { Description = "Or: the command that starts the server on this machine (stdio), e.g. \"npx -y my-mcp-server\"." };
        var transport = new Option<string?>("--transport") { Description = "With --url: streamable-http (default) or legacy-sse." };
        transport.AcceptOnlyFromAmong("streamable-http", "legacy-sse");
        var env = new Option<string>("--env") { Description = "The name of the server's environment.", DefaultValueFactory = _ => "dev" };
        var auth = new Option<string>("--auth") { Description = "With --url, how the server is signed in to: none, bearer (a token from a secret) or oauth (a person's account).", DefaultValueFactory = _ => "none" };
        auth.AcceptOnlyFromAmong("none", "bearer", "oauth");
        var name = new Option<string?>("--name") { Description = "The project's key on the platform (metadata.project): only needed for central runs and sync." };
        var platform = new Option<string?>("--platform") { Description = "The platform's address (platform.url, https): only needed for central runs and sync." };

        var command = new Command("init", "Create a first sentinel.yaml for one MCP server. Asks for what is missing at a terminal; never overwrites a file.")
        {
            file, server, url, commandLine, transport, env, auth, name, platform,
        };
        command.SetAction((parse, ct) => Guard(error, () =>
        {
            var path = Path.GetFullPath(parse.GetValue(file) ?? "sentinel.yaml");
            // Below this folder: the short path. Elsewhere: the whole one, not a row of "../".
            var shown = Relative(path) is var relative && !relative.StartsWith("..", StringComparison.Ordinal) ? relative : path;
            if (File.Exists(path))
            {
                Fail(error, "PROJECT_EXISTS", $"{shown} already exists: nothing was changed.",
                    fix: "edit the file, or create another one with --project PATH.");
                return Task.FromResult(ExitCodes.InvalidInput);
            }

            var address = parse.GetValue(url);
            var start = parse.GetValue(commandLine);
            if (address is not null && start is not null)
            {
                error.WriteLine("Give either --url (a server that is already running) or --command (a server this machine starts), not both.");
                return Task.FromResult(ExitCodes.InvalidInput);
            }

            if (address is null && start is null)
            {
                // One question instead of two: an address and a command cannot be mistaken for each other.
                var answer = host.Ask?.Invoke("The server's address (https://…/mcp), or the command that starts it", null);
                if (string.IsNullOrWhiteSpace(answer))
                {
                    Fail(error, "SERVER_NOT_GIVEN", "Which MCP server? Its address or its start command is needed.",
                        fix: "sentinel init --url https://mcp.example.com/mcp     (or: sentinel init --command \"npx -y my-mcp-server\")");
                    return Task.FromResult(ExitCodes.InvalidInput);
                }

                if (answer.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || answer.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) address = answer;
                else start = answer;
            }

            var words = start is null ? [] : CommandWord().Matches(start).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Value).ToList();
            if (start is not null && words.Count == 0)
            {
                error.WriteLine("--command is empty.");
                return Task.FromResult(ExitCodes.InvalidInput);
            }

            if (address is null && (parse.GetValue(auth) != "none" || parse.GetValue(transport) is not null))
            {
                error.WriteLine("--auth and --transport apply to a server reached by --url; a server started with --command is a local process.");
                return Task.FromResult(ExitCodes.InvalidInput);
            }

            var suggested = SuggestKey(address, words);
            var key = parse.GetValue(server) ?? host.Ask?.Invoke("A short key for the server", suggested) ?? suggested;
            var environment = parse.GetValue(env)!;
            // Said in words here; the format check below would answer with a regular expression.
            if (!ServerKey().IsMatch(key) || !EnvironmentName().IsMatch(environment))
            {
                var (what, value) = ServerKey().IsMatch(key) ? ("an environment name", environment) : ("a server key", key);
                Fail(error, "INVALID_KEY", $"'{value}' cannot be {what}.",
                    ["Allowed: lower-case letters, digits, '-' and '_' (a server key also '.'), starting with a letter or a digit."],
                    $"use for example '{Tidy(value)}'.");
                return Task.FromResult(ExitCodes.InvalidInput);
            }

            var secret = Regex.Replace(key.ToUpperInvariant(), "[^A-Z0-9]", "_") + "_TOKEN";

            var yaml = new StringBuilder();
            yaml.AppendLine($"# MCP TestLab project file. Guide: {QuickstartDocument}");
            yaml.AppendLine("apiVersion: sentinel/v1");
            yaml.AppendLine("kind: Project");
            if (parse.GetValue(name) is { } projectKey) yaml.AppendLine("metadata:").AppendLine($"  project: {Quote(projectKey)}");
            if (parse.GetValue(platform) is { } platformUrl) yaml.AppendLine("platform:").AppendLine($"  url: {Quote(platformUrl)}");
            yaml.AppendLine("servers:");
            yaml.AppendLine($"  - key: {Quote(key)}");
            yaml.AppendLine("    environments:");
            yaml.AppendLine($"      {Quote(environment)}:");
            if (address is not null)
            {
                yaml.AppendLine($"        transport: {parse.GetValue(transport) ?? "streamable-http"}");
                yaml.AppendLine($"        url: {Quote(address)}");
                switch (parse.GetValue(auth))
                {
                    case "bearer":
                        yaml.AppendLine($"        auth: {{ type: bearer, token: \"${{secret:{secret}}}\" }}   # the value comes from the environment variable SENTINEL_SECRET_{secret}");
                        break;
                    case "oauth":
                        yaml.AppendLine($"        auth: {{ type: oauth }}   # sign in once with: sentinel auth login --server {key}");
                        break;
                }
            }
            else
            {
                yaml.AppendLine("        transport: stdio");
                yaml.AppendLine($"        command: {Quote(words[0])}");
                if (words.Count > 1) yaml.AppendLine($"        args: [{string.Join(", ", words.Skip(1).Select(Quote))}]");
            }

            yaml.AppendLine("defaults:");
            yaml.AppendLine($"  environment: {Quote(environment)}");
            yaml.AppendLine("# A model is needed only for tests in which a model uses the tools (and for 'sentinel generate --model'):");
            yaml.AppendLine("# models:");
            yaml.AppendLine("#   - key: local-qwen");
            yaml.AppendLine("#     provider: openai-compatible");
            yaml.AppendLine("#     endpoint: http://127.0.0.1:11434/v1");
            yaml.AppendLine("#     model: qwen3:8b");

            // What is written is a file the CLI itself accepts: a wrong key or address is reported here, not at the next command.
            var text = yaml.ToString();
            var checkedFile = DocumentLoader.LoadProject(text, path);
            var problems = checkedFile.Issues.Where(i => i.Severity == IssueSeverity.Error).ToList();
            if (problems.Count > 0)
            {
                foreach (var i in problems) error.WriteLine($"error {i.Code}: {i.Message}");
                error.WriteLine("Nothing was written. Correct the value and run the command again ('sentinel init --help' shows what each option expects).");
                return Task.FromResult(ExitCodes.InvalidInput);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))   // never over a file that appeared meanwhile
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                writer.Write(text);

            // The commands below find sentinel.yaml of this folder by themselves; any other file must be named.
            var project = path == Path.GetFullPath("sentinel.yaml") ? "" : $" --project {(shown.Contains(' ') ? $"\"{shown}\"" : shown)}";
            var next = new List<(string Command, string Why)>();
            // How a variable is set differs by shell: the line a person can type where they are.
            if (address is not null && parse.GetValue(auth) == "bearer")
                next.Add(OperatingSystem.IsWindows()
                    ? ($"set \"SENTINEL_SECRET_{secret}=...\"", $"the server's token: in the environment, never in the file (PowerShell: $env:SENTINEL_SECRET_{secret} = \"...\")")
                    : ($"export SENTINEL_SECRET_{secret}=...", "the server's token: in the environment, never in the file"));
            if (address is not null && parse.GetValue(auth) == "oauth") next.Add(($"sentinel auth login --server {key}{project}", "sign in to the server once"));
            next.Add(($"sentinel discover{project}", "connect, list the tools, check the protocol"));
            next.Add(($"sentinel generate --no-llm --out scenarios{project}", "draft tests from the tools' schemas"));
            next.Add(($"sentinel run scenarios{project}", "run them"));
            output.WriteLine($"Created {shown} (server {key}, environment {environment}).");
            output.WriteLine("Next:");
            var column = next.Max(n => n.Command.Length) + 3;
            foreach (var (line, why) in next) output.WriteLine($"  {line.PadRight(column)}# {why}");
            return Task.FromResult(ExitCodes.Passed);
        }));
        return command;
    }

    [GeneratedRegex("\"([^\"]*)\"|\\S+")]
    private static partial Regex CommandWord();

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,127}$")]
    private static partial Regex ServerKey();

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,63}$")]
    private static partial Regex EnvironmentName();

    /// <summary>The nearest value that is allowed as a key: what the person most likely meant.</summary>
    private static string Tidy(string value)
    {
        var key = Regex.Replace(value.ToLowerInvariant(), "[^a-z0-9_-]+", "-").Trim('-', '_');
        return key.Length == 0 ? "server" : key.Length > 40 ? key[..40] : key;
    }

    /// <summary>A double-quoted YAML scalar (JSON's string syntax is YAML's): no value can break out of its place in the file.</summary>
    private static string Quote(string value) => JsonSerializer.Serialize(value, QuoteOptions);

    private static readonly JsonSerializerOptions QuoteOptions = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A key a person would have chosen: the address's host name or the command's last word, in the characters a key may have.</summary>
    private static string SuggestKey(string? address, IReadOnlyList<string> words)
    {
        var source = address is not null && Uri.TryCreate(address, UriKind.Absolute, out var uri)
            ? uri.IsLoopback ? "local" : uri.Host.Split('.') is { Length: > 2 } labels && labels[0] is "mcp" or "api" or "www" ? labels[1] : uri.Host.Split('.')[0]
            : Path.GetFileNameWithoutExtension(words.LastOrDefault(w => !w.StartsWith('-')) ?? "");
        return Tidy(source);
    }

    // ------------------------------------------------------------------ login / logout / whoami

    private static Command LoginCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var platform = SignInPlatformOption(stored: false);
        var project = SignInProjectOption();
        var tokenStdin = new Option<bool>("--token-stdin") { Description = "Read the token from standard input instead of asking (for scripts). A token is never given as an argument: arguments end up in the shell history." };
        var command = new Command("login", "Sign in to the MCP TestLab platform: keep a personal token on this machine, so SENTINEL_TOKEN need not be set in every shell. The token is checked first. (To sign in to an MCP server that needs OAuth, use 'sentinel auth login'.)")
        {
            platform, project, tokenStdin,
        };
        command.SetAction((parse, ct) => Guard(error, async () =>
        {
            var address = PlatformAddress(parse.GetValue(platform), parse.GetValue(project), host, error, ask: true, stored: false);
            if (address is null) return ExitCodes.InvalidInput;

            string? token;
            if (parse.GetValue(tokenStdin))
            {
                token = (host.Input ?? Console.In).ReadLine();
            }
            else if (host.AskSecret is { } ask)
            {
                error.WriteLine($"Create a personal token in the dashboard: {new Uri(address, "account")}");
                token = ask("Personal token (what you type or paste is not shown)");
            }
            else
            {
                Fail(error, "NOBODY_TO_ASK", "The token cannot be asked for here: this is not a terminal (or it is a pipeline).",
                    fix: "pass it on standard input: sentinel login --token-stdin < token-file    (in a pipeline, set SENTINEL_TOKEN instead)");
                return ExitCodes.InvalidInput;
            }

            token = token?.Trim();
            if (string.IsNullOrEmpty(token))
            {
                error.WriteLine("No token was given: nothing was stored.");
                return ExitCodes.InvalidInput;
            }

            // Checked before it is kept: a mistyped token fails now, not in the middle of the next run.
            Contracts.Iam.MeResponse me;
            try
            {
                me = await PlatformApi.Create(address, token, "", host).MeAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (PlatformApi.Transient(ex))
            {
                return PlatformUnreachable(error, address, ex);
            }

            var store = PlatformLoginStore.For(host);
            store.Save(new PlatformLogin(PlatformLoginStore.Key(address), token, me.DisplayName, DateTimeOffset.UtcNow));
            output.WriteLine($"Signed in to {address} as {me.DisplayName}.");
            output.WriteLine($"  Token kind  {me.AuthenticatedBy}");
            output.WriteLine($"  Stored in   {store.Path} (readable by you only)");
            output.WriteLine(string.IsNullOrWhiteSpace(host.Environment("SENTINEL_TOKEN"))
                ? "  'sentinel run --remote', 'sync' and 'report export' now work without SENTINEL_TOKEN. 'sentinel logout' forgets the token."
                : "  Note: SENTINEL_TOKEN is set in this shell and is used instead of this sign-in while it is set.");
            return ExitCodes.Passed;
        }));
        return command;
    }

    private static Command LogoutCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var platform = SignInPlatformOption(stored: true);
        var project = SignInProjectOption();
        var command = new Command("logout", "Forget the platform token that 'sentinel login' stored on this machine. The token itself stays valid: revoke it in the dashboard if it leaked.")
        {
            platform, project,
        };
        command.SetAction((parse, ct) => Guard(error, () =>
        {
            if (parse.GetValue(platform) is null && string.IsNullOrWhiteSpace(host.Environment("SENTINEL_URL")) && PlatformLoginStore.For(host).All().Count == 0)
            {
                output.WriteLine("There is no stored sign-in on this machine.");
                return Task.FromResult(ExitCodes.Passed);
            }

            var address = PlatformAddress(parse.GetValue(platform), parse.GetValue(project), host, error, ask: false, stored: true);
            if (address is null) return Task.FromResult(ExitCodes.InvalidInput);
            output.WriteLine(PlatformLoginStore.For(host).Remove(address)
                ? $"Signed out of {address}: the stored token was removed from this machine."
                : $"There was no stored sign-in for {address}.");
            return Task.FromResult(ExitCodes.Passed);
        }));
        return command;
    }

    private static Command WhoAmICommand(TextWriter output, TextWriter error, CliHost host)
    {
        var platform = SignInPlatformOption(stored: true);
        var project = SignInProjectOption();
        var command = new Command("whoami", "Show which platform account the CLI would use, and where its token comes from. The token itself is never shown.")
        {
            platform, project,
        };
        command.SetAction((parse, ct) => Guard(error, async () =>
        {
            var address = PlatformAddress(parse.GetValue(platform), parse.GetValue(project), host, error, ask: false, stored: true);
            if (address is null) return ExitCodes.InvalidInput;
            var fromEnvironment = !string.IsNullOrWhiteSpace(host.Environment("SENTINEL_TOKEN"));
            var token = fromEnvironment ? host.Environment("SENTINEL_TOKEN") : PlatformLoginStore.For(host).Get(address)?.Token;
            if (string.IsNullOrWhiteSpace(token))
            {
                Fail(error, "NOT_SIGNED_IN", $"Not signed in to {address}.", fix: "run 'sentinel login', or set SENTINEL_TOKEN to a personal or CI token.");
                return ExitCodes.AuthenticationFailed;
            }

            Contracts.Iam.MeResponse me;
            try
            {
                me = await PlatformApi.Create(address, token, "", host).MeAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (PlatformApi.Transient(ex))
            {
                return PlatformUnreachable(error, address, ex);
            }

            output.WriteLine($"Platform    {address}");
            output.WriteLine($"User        {me.DisplayName}{(string.IsNullOrWhiteSpace(me.Email) ? "" : $" <{me.Email}>")}");
            output.WriteLine($"Token       {(fromEnvironment ? "SENTINEL_TOKEN (environment)" : "stored by 'sentinel login'")} · {me.AuthenticatedBy}");
            output.WriteLine($"Projects    {(me.Projects.Count == 0 ? "(none)" : string.Join(", ", me.Projects.Select(p => p.ProjectKey).Order(StringComparer.Ordinal)))}");
            return ExitCodes.Passed;
        }));
        return command;
    }

    private static Option<string?> SignInPlatformOption(bool stored) => new("--platform")
    {
        Description = "The platform's address (default: SENTINEL_URL, then platform.url of sentinel.yaml" + (stored ? ", then the only platform signed in to)." : "; asked for at a terminal)."),
    };

    private static Option<string?> SignInProjectOption() => new("--project") { Description = "The sentinel.yaml whose platform.url is used (default: search upwards from the current directory). No project file is needed." };

    /// <summary>
    /// The platform these commands are about: <c>--platform</c>, then SENTINEL_URL, then <c>platform.url</c> of the project
    /// file here; then, to sign out or to look, the only platform somebody signed in to; then, to sign in, a question.
    /// </summary>
    private static Uri? PlatformAddress(string? option, string? projectPath, CliHost host, TextWriter error, bool ask, bool stored)
    {
        var text = option ?? host.Environment("SENTINEL_URL");
        if (string.IsNullOrWhiteSpace(text) && (projectPath ?? FindProjectFile()) is { } file && File.Exists(file)
            && DocumentLoader.LoadProjectFile(file) is { Succeeded: true } loaded)
            text = loaded.Value!.Document.Platform?.Url;
        if (string.IsNullOrWhiteSpace(text) && stored)
        {
            var logins = PlatformLoginStore.For(host).All();
            if (logins.Count == 1) text = logins[0].Platform;
            else if (logins.Count > 1)
            {
                Fail(error, "PLATFORM_REQUIRED", "Which platform? There are stored sign-ins for several.",
                    [$"Stored: {string.Join(", ", logins.Select(l => l.Platform))}"], $"pass --platform {logins[0].Platform}");
                return null;
            }
        }

        if (string.IsNullOrWhiteSpace(text) && ask) text = host.Ask?.Invoke("The platform's address (https://…)", null);
        return PlatformConnection.Address(text, error);
    }
}
