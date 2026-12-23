using System.CommandLine;
using System.Globalization;
using McpSentinel.Cli.Remote;
using McpSentinel.Cli.Reporting;
using McpSentinel.Evaluation;
using McpSentinel.Evaluation.Assertions;
using McpSentinel.Evaluation.Conformance;
using McpSentinel.Evaluation.Gates;
using McpSentinel.Evaluation.Regression;
using McpSentinel.Orchestration;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Datasets;
using McpSentinel.Scenarios.Diagnostics;

namespace McpSentinel.Cli;

/// <summary>Process exit codes (ARCHITECTURE §12). Precedence: 3/4/5 → 2 → 1 → 0.</summary>
public static class ExitCodes
{
    public const int Passed = 0;
    public const int Failed = 1;
    public const int Errored = 2;
    public const int InvalidInput = 3;
    public const int AuthenticationFailed = 4;
    public const int PlatformUnreachable = 5;
    public const int Cancelled = 130;
}

/// <summary>The <c>sentinel</c> command line. In-process entry point so tests can verify behaviour and exit codes.</summary>
public static partial class SentinelCli
{
    public static Task<int> InvokeAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default) =>
        InvokeAsync(args, output, error, CliHost.Default, cancellationToken);

    /// <summary><paramref name="host"/>: environment variables and the platform's HTTP handler (tests replace them).</summary>
    public static async Task<int> InvokeAsync(string[] args, TextWriter output, TextWriter error, CliHost host, CancellationToken cancellationToken = default)
    {
        // Output is consumed by CI logs and tools: identical on every machine regardless of the OS locale
        // (a tr-TR machine printed "%100,0"). Culture-sensitive comparisons are explicit in assertion options.
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        Verbose.Value = args.Contains("--verbose");
        // For a person at a terminal only: colors (never with NO_COLOR, TERM=dumb or --no-color), lines fitted to the
        // terminal's width, and progress redrawn in place. Redirected output, CI logs and tests get exactly the plain text.
        var outTerminal = ReferenceEquals(output, Console.Out) && !Console.IsOutputRedirected;
        var errTerminal = ReferenceEquals(error, Console.Error) && !Console.IsErrorRedirected;
        var mayColor = Terminal.UseColor(true, host.Environment, args);
        var width = host.TerminalWidth ?? (outTerminal || errTerminal ? Terminal.WindowWidth() : 0);
        // A console that would print escape sequences as text gets none: neither colors nor a line redrawn in place.
        var escapes = (outTerminal || errTerminal) && Terminal.EscapeSequencesWork();
        var inPlace = host.InPlaceProgress ?? (outTerminal && escapes && host.Environment("TERM") != "dumb" && !Terminal.IsCi(host.Environment));
        var outColor = (host.Color ?? (outTerminal && escapes)) && mayColor;
        var errColor = (host.Color ?? (errTerminal && escapes)) && mayColor;
        var status = inPlace ? new Terminal.Status(output, width, outColor) : null;
        if (outColor || inPlace || (width > 0 && (outTerminal || host.TerminalWidth is not null)))
            output = new Terminal.TerminalWriter(output, outColor, width, status, showsStatus: true);
        // Standard error, when it is a terminal too, shares the row: an error first removes the progress line. When
        // it goes elsewhere (2> file) nothing it prints can remove that line, so the command removes it on leaving.
        if (errColor || (inPlace && errTerminal) || (width > 0 && (errTerminal || host.TerminalWidth is not null)))
            error = new Terminal.TerminalWriter(error, errColor, width, status);
        try
        {
            return await RunAsync(args, output, error, host, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await output.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            await error.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            status?.Dispose();   // the last progress line does not stay on the screen
        }
    }

    private static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CliHost host, CancellationToken cancellationToken)
    {
        if (args.Length == 0)
        {
            WriteQuickStart(output);
            return ExitCodes.Passed;
        }

        var root = BuildRoot(output, error, host);
        var parse = root.Parse(args);
        if (parse.Action is System.CommandLine.Invocation.ParseErrorAction) return ReportParseErrors(parse, error);
        try
        {
            return await parse.InvokeAsync(new InvocationConfiguration { Output = output, Error = error, EnableDefaultExceptionHandler = false }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            error.WriteLine("Cancelled.");
            return ExitCodes.Cancelled;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A command without its own error handling (or a bug): never a stack trace by default, never "failed" (1).
            return Unexpected(error, ex);
        }
    }

    /// <summary>What is wrong with a command line, without running it (empty: it parses). The documented examples are checked with it.</summary>
    public static IReadOnlyList<string> ParseErrors(string[] args) =>
        [.. BuildRoot(TextWriter.Null, TextWriter.Null, CliHost.Default).Parse(args).Errors.Select(e => e.Message)];

    private static RootCommand BuildRoot(TextWriter output, TextWriter error, CliHost host)
    {
        var root = new RootCommand("MCP TestLab — evaluate MCP servers: protocol conformance, functional behaviour and LLM tool use.");
        root.Options.Add(new Option<bool>("--verbose") { Description = "Show technical details of errors (exception type, causes and stack).", Recursive = true });
        root.Options.Add(new Option<bool>("--no-color") { Description = "No colors in the output (also: NO_COLOR=1, TERM=dumb, or output that is not a terminal).", Recursive = true });
        root.Subcommands.Add(InitCommand(output, error, host));
        root.Subcommands.Add(ValidateCommand(output, error));
        root.Subcommands.Add(DiscoverCommand(output, error, host));
        root.Subcommands.Add(RunCommand(output, error, host));
        root.Subcommands.Add(RegressCommand(output, error, host));
        root.Subcommands.Add(CompareCommand(output, error));
        root.Subcommands.Add(ProbeCommand(output, error, host));
        root.Subcommands.Add(CoverageCommand(output, error, host));
        root.Subcommands.Add(GenerateCommand(output, error, host));
        root.Subcommands.Add(ImportConversationCommand(output, error, host));
        root.Subcommands.Add(SyncCommand(output, error, host));
        root.Subcommands.Add(ReportCommand(output, error, host));
        root.Subcommands.Add(ServeCommand(host));
        root.Subcommands.Add(AuthCommand(output, error, host));
        root.Subcommands.Add(LoginCommand(output, error, host));
        root.Subcommands.Add(LogoutCommand(output, error, host));
        root.Subcommands.Add(WhoAmICommand(output, error, host));
        Polish(root);
        var help = root.Options.OfType<System.CommandLine.Help.HelpOption>().Single();
        help.Action = new SentinelHelp((System.CommandLine.Help.HelpAction)help.Action!);
        return root;
    }

    // ------------------------------------------------------------------ validate
    private static Command ValidateCommand(TextWriter output, TextWriter error)
    {
        var paths = new Argument<string[]>("paths") { Description = "Files or directories (YAML) to validate. Default: current directory.", Arity = ArgumentArity.ZeroOrMore };
        var command = new Command("validate", "Validate scenario and project files against the sentinel/v1 format.") { paths };
        command.SetAction(parse =>
        {
            var files = ExpandYaml(parse.GetValue(paths) ?? [], output);
            if (files.Count == 0)
            {
                Fail(error, "NO_FILES", "No sentinel YAML files found.", [$"Looked in: {string.Join(", ", (parse.GetValue(paths) is { Length: > 0 } given ? given : ["."]).Select(Path.GetFullPath))}"],
                    "pass the files or folders to check, e.g. 'sentinel validate sentinel.yaml scenarios'. A sentinel file starts with 'apiVersion: sentinel/v1'.");
                return ExitCodes.InvalidInput;
            }

            var errors = 0;
            var warnings = 0;
            foreach (var file in files)
            {
                var text = File.ReadAllText(file);
                IReadOnlyList<ValidationIssue> issues = DocumentLoader.DetectKind(text) switch
                {
                    "Project" => DocumentLoader.LoadProject(text, file).Issues,
                    "Scenario" => DocumentLoader.LoadScenario(text, file).Issues,
                    "QualityGatePolicy" => DocumentLoader.LoadQualityGatePolicy(text, file).Issues,
                    "JudgeRubric" => DocumentLoader.LoadJudgeRubric(text, file).Issues,
                    "CatalogOverride" => DocumentLoader.LoadCatalogOverride(text, file).Issues,
                    "DatasetManifest" => DocumentLoader.LoadDatasetManifest(text, file) is var dm && dm.Succeeded ? DatasetManifests.Verify(dm.Value!).Issues : dm.Issues,
                    var k => [new ValidationIssue("KIND", IssueSeverity.Error, k is null ? "Not a sentinel document (missing 'kind')." : $"Unsupported kind '{k}' (engine v1 validates Project, Scenario, QualityGatePolicy, JudgeRubric, CatalogOverride and DatasetManifest).")],
                };
                foreach (var i in issues) output.WriteLine($"{Relative(file)}{Position(i)}: {i.Severity.ToString().ToLowerInvariant()} {i.Code}: {i.Message}{(i.Path.Length > 0 ? $" [{i.Path}]" : "")}");
                errors += issues.Count(i => i.Severity == IssueSeverity.Error);
                warnings += issues.Count(i => i.Severity == IssueSeverity.Warning);
            }

            output.WriteLine($"{files.Count} file(s): {errors} error(s), {warnings} warning(s).");
            return errors > 0 ? ExitCodes.InvalidInput : ExitCodes.Passed;
        });
        return command;
    }

    // ------------------------------------------------------------------ discover
    private static Command DiscoverCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var project = ProjectOption();
        var server = new Option<string?>("--server") { Description = "Server key from sentinel.yaml (default: the project's only server)." };
        var env = new Option<string?>("--env") { Description = "Server environment (default: defaults.environment)." };
        var outFile = new Option<string?>("--out") { Description = "Write the full discovery result as JSON." };
        var sarifFile = new Option<string?>("--sarif") { Description = "Write conformance and lint findings as SARIF 2.1.0 (CI annotations)." };
        var allowExec = AllowExecOption();
        var command = new Command("discover", "Connect to a server, list its tools and run the conformance rules and tool lint.") { project, server, env, outFile, sarifFile, allowExec };
        command.SetAction(async (parse, ct) => await Guard(error, async () =>
        {
            var loaded = LoadProject(parse.GetValue(project), error);
            if (loaded is null) return ExitCodes.InvalidInput;
            var serverKey = ResolveServerKey(loaded, parse.GetValue(server), "sentinel discover", host, error);
            if (serverKey is null) return ExitCodes.InvalidInput;
            var resolver = new ProjectResolver(loaded, Secrets(loaded, parse.GetValue(allowExec), host, output)) { OAuthCredentials = OAuthStore(host) };
            var environment = resolver.ResolveEnvironmentName(parse.GetValue(env), null);
            var (endpoint, envConfig) = await resolver.ResolveServerAsync(serverKey, environment, ct);
            var rules = string.Join(", ", ConformanceRules.All.Select(r => r.Id));
            var scenario = DocumentLoader.LoadScenario($$"""
                apiVersion: sentinel/v1
                kind: Scenario
                metadata: { key: sentinel.discover, title: Discovery and conformance, category: protocol, type: negative }
                spec:
                  server: {{serverKey}}
                  protocol: { rules: [{{rules}}] }
                """, "discover").Value!.Document;
            var trace = await new ScenarioRunner().RunAsync(new ItemPlan { Scenario = scenario, Endpoint = endpoint, Environment = envConfig }, ct).ConfigureAwait(false);
            var evaluation = new ItemEvaluator().Evaluate(scenario, trace);

            // Two ways of observing nothing: the server did not answer (ConnectionError), or it could not even be
            // started or reached from here (HarnessError: no such program, a refused address).
            var connected = trace.ConnectionError is null && trace.HarnessError is null;
            output.WriteLine(trace.Server is { } info
                ? $"Server: {(connected ? $"{info.Name ?? "?"} {info.Version}" : serverKey)} · era {info.Era} · protocol {info.ProtocolVersion ?? "?"} · {info.Transport}"
                : $"Server: {serverKey} · {endpoint.Transport}");
            // Where, without what may be a credential: no user:password@, no query string, no command arguments.
            var where = endpoint.Url is { } url
                ? $"Address: {url.Scheme}://{url.Authority}{url.AbsolutePath}"
                : $"Command: {endpoint.Command}{(endpoint.Args.Count > 0 ? $" (and {endpoint.Args.Count} argument(s) from sentinel.yaml)" : "")}";
            if (trace.ConnectionError is { } ce)
            {
                // Nothing was observed: the conformance table would be thirty lines of "not run". Say what failed and what to try.
                Fail(output, "MCP_CONNECTION_FAILED", $"Connection: FAILED — {ce}",
                    [
                        $"Server: {serverKey} · environment: {environment}",
                        where,
                        "Possible causes: the server is not running; the address, port or command is wrong; the server needs a sign-in that is missing or was refused.",
                    ],
                    envConfig.Auth?.Type == "oauth"
                        ? $"check the server and its entry in sentinel.yaml; then sign in with 'sentinel auth login --server {serverKey}'."
                        : "check that the server is running and that its entry in sentinel.yaml (url or command) is right. --verbose shows more.");
            }
            else if (trace is { Termination: Evaluation.Traces.Termination.Credentials, HarnessError: { } refused })
            {
                // Says nothing about the server's quality: no rule is judged, and the exit code is "could not be evaluated".
                Fail(output, "CREDENTIALS_REFUSED", $"Connection: FAILED — {refused}",
                    [$"Server: {serverKey} · environment: {environment}", where],
                    envConfig.Auth?.Type == "oauth"
                        ? $"sign in again with 'sentinel auth login --server {serverKey}'."
                        : "get a new token and set it for the secret that 'auth' or 'headers' of this environment names in sentinel.yaml.");
            }
            else if (trace.HarnessError is { } notStarted)
            {
                // The same block, and not "passed": nothing was checked (this used to print every rule as "?" and exit 0).
                Fail(output, "SERVER_NOT_STARTED", $"Connection: FAILED — {notStarted}",
                    [$"Server: {serverKey} · environment: {environment}", where],
                    endpoint.Url is null
                        ? "check 'command' and 'workingDirectory' of the server in sentinel.yaml: is the program installed and on PATH?"
                        : "check the server's address in sentinel.yaml.");
            }

            if (trace.Discovery is { } d)
            {
                output.WriteLine($"Tools: {d.Tools.Count} ({d.Pages} page(s)) · catalog {d.CatalogHash}");
                foreach (var t in d.Tools) output.WriteLine($"  - {t.Name}: {Truncate(t.Description ?? "(no description)", 90)}");
            }

            if (connected)
            {
                output.WriteLine("Conformance:");
                foreach (var r in evaluation.Rules.Values.Where(r => r.RuleId.StartsWith("PROTO", StringComparison.Ordinal)).OrderBy(r => r.RuleId, StringComparer.Ordinal))
                    output.WriteLine($"  {Mark(r.Outcome)} {r.RuleId,-13} {r.Level.ToString().ToLowerInvariant(),-7} {r.Message}");
                output.WriteLine("Lint:");
                if (evaluation.Lint.Count == 0) output.WriteLine("  no findings");
                foreach (var f in evaluation.Lint) output.WriteLine($"  {f.RuleId} {f.Level.ToString().ToLowerInvariant()} {f.Tool}: {f.Message}");
            }

            if (parse.GetValue(outFile) is { } path)
            {
                // Same masking as run reports (ADR-020): probes and raw messages may carry credentials or data.
                var raw = System.Text.Json.JsonSerializer.SerializeToNode(new { trace.Server, trace.Discovery, Rules = evaluation.Rules.Values, evaluation.Lint, trace.Probes, trace.Messages }, Reports.Json);
                var masker = new Evaluation.Masking.Masker(resolver.MaskingPolicy());
                masker.Learn(raw);
                await File.WriteAllTextAsync(path, masker.Mask(raw)!.ToJsonString(Reports.Json), ct).ConfigureAwait(false);
                output.WriteLine($"Written {path}");
            }

            if (parse.GetValue(sarifFile) is { } sarifPath)
            {
                var findings = evaluation.Rules.Values.Where(r => r.Outcome == AssertionOutcome.Failed && r.RuleId.StartsWith("PROTO", StringComparison.Ordinal))
                    .Select(r => new SarifAndHtml.Finding(r.RuleId, r.Level, r.Message, null, null, null))
                    .Concat(evaluation.Lint.Select(l => new SarifAndHtml.Finding(l.RuleId, l.Level, l.Message, null, null, l.Tool))).ToList();
                await File.WriteAllTextAsync(sarifPath, SarifAndHtml.ToSarif(findings, RunCoordinator.EngineVersion, serverKey), ct).ConfigureAwait(false);
                output.WriteLine($"Written {sarifPath}");
            }

            var failedErrors = evaluation.Rules.Values.Count(r => r.Level == RuleLevel.Error && r.Outcome == AssertionOutcome.Failed);
            if (trace.HarnessError is not null) return ExitCodes.Errored;   // could not be evaluated: never a pass
            return trace.ConnectionError is not null || failedErrors > 0 ? ExitCodes.Failed : ExitCodes.Passed;
        }).ConfigureAwait(false));
        return command;
    }

    // ------------------------------------------------------------------ run / regress
    private static Command RunCommand(TextWriter output, TextWriter error, CliHost host) => RunLikeCommand(output, error, host, regress: false);

    private static Command RegressCommand(TextWriter output, TextWriter error, CliHost host) => RunLikeCommand(output, error, host, regress: true);

    /// <summary>
    /// <c>run</c>: execute, evaluate, optionally compare (<c>--baseline</c>) and gate (<c>--gate</c> or <c>defaults.gates</c>).
    /// <c>regress</c>: the same with a mandatory baseline and, when no policy is named, the built-in regression policy.
    /// </summary>
    private static Command RunLikeCommand(TextWriter output, TextWriter error, CliHost host, bool regress)
    {
        var paths = new Argument<string[]>("paths") { Description = "Scenario files or directories. Default: current directory.", Arity = ArgumentArity.ZeroOrMore };
        var project = ProjectOption();
        var env = new Option<string[]>("--env")
        {
            Description = "Server environment (default: defaults.environment). Several, as 'a,b' or a repeated --env, run every scenario in each of them, e.g. as two people.",
        };
        var models = new Option<string[]>("--models") { Description = "Model keys for agentic scenarios (default: defaults.models).", AllowMultipleArgumentsPerToken = true };
        var trials = new Option<int?>("--trials") { Description = "Override every scenario's trial count." };
        var maxErrorRate = MaxErrorRateOption();
        var serverVersion = new Option<string?>("--server-version") { Description = "Version label of the server under test (e.g. CI build id)." };
        var reports = ReportOption();
        var outDir = new Option<string>("--out-dir") { Description = "Local results directory.", DefaultValueFactory = _ => ".sentinel/runs" };
        var baseline = new Option<string?>("--baseline")
        {
            Description = regress
                ? "Baseline run report (report.json) to compare with."
                : "Baseline run report (report.json) to compare with; with --remote: a central run's execution id or a dataset baseline tag.",
            Required = regress,
        };
        var gate = GateOption(remoteKey: !regress, fallback: true);
        var remote = new Option<bool>("--remote") { Description = "Run on the platform's workers (release evidence) instead of on this machine. Token: SENTINEL_TOKEN, else the sign-in of 'sentinel login'." };
        var wait = new Option<bool>("--wait") { Description = "With --remote: wait for the verdict, print it, write --report files and exit with the run's exit code." };
        var platformUrl = new Option<string?>("--platform") { Description = "With --remote: platform URL (default: SENTINEL_URL, then platform.url)." };
        var suite = new Option<string?>("--suite") { Description = "With --remote: run the platform test suite with this key (instead of files)." };
        var dataset = new Option<string?>("--dataset")
        {
            Description = "With --remote: run a golden dataset version, KEY or KEY@VERSION (number or label; default the latest published), instead of files.",
        };
        var command = regress
            ? new Command("regress", "Run scenarios, compare with a baseline report and apply the quality gate.")
            : new Command("run", "Run scenarios locally (default) or on the platform (--remote) and evaluate them.");
        var allowExec = AllowExecOption();
        var catalogOverride = new Option<string?>("--catalog-override")
        {
            Description = "A CatalogOverride file: the model reads its tool descriptions instead of the server's. The server is not changed.",
        };
        var symbols = new List<Symbol> { paths, project, env, models, trials, maxErrorRate, serverVersion, reports, outDir, baseline, gate, allowExec, catalogOverride };
        if (!regress) symbols.AddRange([remote, wait, platformUrl, suite, dataset]);
        foreach (var o in symbols)
        {
            if (o is Argument a) command.Arguments.Add(a); else command.Options.Add((Option)o);
        }

        command.SetAction(async (parse, ct) => await Guard(error, async () =>
        {
            var loadedProject = LoadProject(parse.GetValue(project), error);
            if (loadedProject is null) return ExitCodes.InvalidInput;
            var environments = (parse.GetValue(env) ?? []).SelectMany(e => e.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Distinct(StringComparer.Ordinal).ToList();
            if (!regress && parse.GetValue(remote) && parse.GetValue(catalogOverride) is not null)
            {
                error.WriteLine("--catalog-override works for local runs only.");
                return ExitCodes.InvalidInput;
            }

            if (!regress && parse.GetValue(remote) && environments.Count > 1)
            {
                error.WriteLine("A central run (--remote) has one environment: pass one --env.");
                return ExitCodes.InvalidInput;
            }

            if (!regress && (parse.GetValue(suite) is not null || parse.GetValue(dataset) is not null))
            {
                // A platform source: the scenarios are the platform's approved (dataset) or current (suite) versions, not local files.
                if (!parse.GetValue(remote)) { error.WriteLine("--suite and --dataset name platform sources: add --remote."); return ExitCodes.InvalidInput; }
                if (parse.GetValue(suite) is not null && parse.GetValue(dataset) is not null) { error.WriteLine("Use --suite or --dataset, not both."); return ExitCodes.InvalidInput; }
                if (parse.GetValue(paths) is { Length: > 0 }) { error.WriteLine("--suite and --dataset run platform scenarios: do not pass files."); return ExitCodes.InvalidInput; }
                if (!CentralGateAndBaseline(parse.GetValue(gate), parse.GetValue(baseline), error)) return ExitCodes.InvalidInput;

                var sourceReports = ParseReports(parse.GetValue(reports) ?? [], error);
                if (sourceReports is null) return ExitCodes.InvalidInput;
                var datasetText = parse.GetValue(dataset);
                var at = datasetText?.IndexOf('@', StringComparison.Ordinal) ?? -1;
                return await RemoteRun.RunAsync(new RemoteRunOptions
                {
                    Project = loadedProject,
                    Scenarios = [],
                    Suite = parse.GetValue(suite),
                    Dataset = at < 0 ? datasetText : datasetText![..at],
                    DatasetVersion = at < 0 ? null : datasetText![(at + 1)..],
                    Platform = parse.GetValue(platformUrl),
                    Environment = environments.FirstOrDefault(),
                    Models = parse.GetValue(models) is { Length: > 0 } sm ? sm : null,
                    Trials = parse.GetValue(trials),
                    MaxErrorRate = parse.GetValue(maxErrorRate),
                    ServerVersion = parse.GetValue(serverVersion),
                    Gate = parse.GetValue(gate),
                    Baseline = parse.GetValue(baseline),
                    Wait = parse.GetValue(wait),
                    Reports = sourceReports,
                }, host, output, error, ct).ConfigureAwait(false);
            }

            var inputs = ExpandYaml(parse.GetValue(paths) ?? []);
            var invalid = false;
            // A pulled Golden Dataset runs only as published: every file must still match its manifest (read-only lock file).
            foreach (var manifestFile in inputs.Where(f => DocumentLoader.DetectKind(File.ReadAllText(f)) == "DatasetManifest"))
            {
                var manifest = DocumentLoader.LoadDatasetManifestFile(manifestFile);
                var issues = manifest.Succeeded ? DatasetManifests.Verify(manifest.Value!).Issues : manifest.Errors.ToList();
                foreach (var i in issues) error.WriteLine($"{Relative(manifestFile)}: error {i.Code}: {i.Message}");
                if (issues.Count > 0) { invalid = true; continue; }
                var meta = manifest.Value!.Document.Metadata;
                output.WriteLine($"Dataset {meta.Dataset} v{meta.Version}{(meta.Label is null ? "" : $" ({meta.Label})")}: {manifest.Value.Document.Entries.Count} scenario(s) match manifest {meta.ManifestHash}.");
            }

            if (invalid) return ExitCodes.InvalidInput;
            var files = inputs.Where(f => DocumentLoader.DetectKind(File.ReadAllText(f)) == "Scenario").ToList();
            if (files.Count == 0)
            {
                Fail(error, "NO_SCENARIOS", "No scenario files found.", [$"Looked in: {string.Join(", ", (parse.GetValue(paths) is { Length: > 0 } given ? given : ["."]).Select(Path.GetFullPath))}"],
                    $"pass the scenario files or folders, e.g. 'sentinel {(regress ? "regress" : "run")} scenarios'. No scenarios yet? Draft some: 'sentinel generate --server <key> --no-llm'.");
                return ExitCodes.InvalidInput;
            }

            var scenarios = new List<LoadedScenario>();
            foreach (var f in files)
            {
                var r = DocumentLoader.LoadScenarioFile(f);
                foreach (var i in r.Issues.Where(i => i.Severity == IssueSeverity.Error)) error.WriteLine($"{Relative(f)}{Position(i)}: error {i.Code}: {i.Message}");
                if (r.Succeeded) scenarios.Add(r.Value!); else invalid = true;
            }

            if (invalid) return ExitCodes.InvalidInput;
            var reportSpecs = ParseReports(parse.GetValue(reports) ?? [], error);
            if (reportSpecs is null) return ExitCodes.InvalidInput;

            if (!regress && parse.GetValue(remote))
            {
                if (!CentralGateAndBaseline(parse.GetValue(gate), parse.GetValue(baseline), error)) return ExitCodes.InvalidInput;

                return await RemoteRun.RunAsync(new RemoteRunOptions
                {
                    Project = loadedProject,
                    Scenarios = [.. scenarios.Select(s => (s, File.ReadAllText(s.Source)))],
                    Platform = parse.GetValue(platformUrl),
                    Environment = environments.FirstOrDefault(),
                    Models = parse.GetValue(models) is { Length: > 0 } rm ? rm : null,
                    Trials = parse.GetValue(trials),
                    MaxErrorRate = parse.GetValue(maxErrorRate),
                    ServerVersion = parse.GetValue(serverVersion),
                    Gate = parse.GetValue(gate),
                    Baseline = parse.GetValue(baseline),
                    Wait = parse.GetValue(wait),
                    Reports = reportSpecs,
                }, host, output, error, ct).ConfigureAwait(false);
            }

            if (!regress && (parse.GetValue(wait) || parse.GetValue(platformUrl) is not null))
            {
                error.WriteLine("--wait and --platform apply to central runs: add --remote.");
                return ExitCodes.InvalidInput;
            }

            // Inputs that can be wrong are checked before the (possibly long) run.
            Scenarios.Model.LoadedCatalogOverride? descriptions = null;
            if (parse.GetValue(catalogOverride) is { } overridePath)
            {
                var loadedOverride = DocumentLoader.LoadCatalogOverrideFile(overridePath);
                foreach (var i in loadedOverride.Issues) error.WriteLine($"{Relative(overridePath)}{Position(i)}: error {i.Code}: {i.Message}");
                if (!loadedOverride.Succeeded) return ExitCodes.InvalidInput;
                descriptions = loadedOverride.Value;
            }

            var baselineReport = parse.GetValue(baseline) is { } b ? RunComparison.LoadReport(b) : null;
            var policyPath = parse.GetValue(gate) ?? (loadedProject.Document.Defaults.Gates is { } g ? Path.GetFullPath(g, loadedProject.BaseDirectory) : null);
            var policy = policyPath is not null ? RunComparison.LoadPolicy(policyPath) : regress ? RunComparison.DefaultRegressionPolicy : null;
            if (policy is not null) policy = TightenWithErrorRate(policy, parse.GetValue(maxErrorRate));

            var progress = new Progress<string>(m => output.WriteLine($"  … {m}"));
            PrintRunHeader(loadedProject, environments.Count == 0 ? null : string.Join(", ", environments), parse.GetValue(models), scenarios.Count, output);
            output.WriteLine($"Running {scenarios.Count} scenario(s)…");
            var report = await new RunCoordinator(Secrets(loadedProject, parse.GetValue(allowExec), host, output)).RunAsync(new RunRequest
            {
                Project = loadedProject,
                Scenarios = scenarios,
                Environments = environments,
                Models = parse.GetValue(models) is { Length: > 0 } m ? m : null,
                Trials = parse.GetValue(trials),
                MaxErrorRate = parse.GetValue(maxErrorRate) ?? 0,
                ServerVersion = parse.GetValue(serverVersion),
                CatalogOverride = descriptions,
                OnToolAccess = access => PrintToolAccess(access, output),
                OAuthCredentials = OAuthStore(host),
                OnRotatedSecretCredential = (server, _) => error.WriteLine(
                    $"warning: the server rotated the refresh token from the secret of '{server}'; that secret is now spent — store the new credential (sentinel auth export) before the next run."),
            }, progress, ct).ConfigureAwait(false);
            report = RunComparison.Assess(report, baselineReport, policy);

            PrintSummary(report, output);
            var runDir = Path.Combine(parse.GetValue(outDir)!, report.StartedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + report.RunId[..8]);
            Directory.CreateDirectory(runDir);
            await File.WriteAllTextAsync(Path.Combine(runDir, "report.json"), Reports.ToJson(report), ct).ConfigureAwait(false);
            output.WriteLine($"Full report: {Path.Combine(runDir, "report.json")}");
            await WriteReports(report, reportSpecs, output, ct).ConfigureAwait(false);
            return ExitCode(report);
        }).ConfigureAwait(false));
        return command;
    }

    // ------------------------------------------------------------------ probe
    private static Command ProbeCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var project = ProjectOption();
        var model = new Option<string?>("--model") { Description = "Model key from sentinel.yaml (default: the project's only model)." };
        var noSave = new Option<bool>("--no-save") { Description = "Do not store the verified capabilities for later runs." };
        var allowExec = AllowExecOption();
        var command = new Command("probe", "Verify a model's tool-calling capabilities with short test conversations (a few model calls).") { project, model, noSave, allowExec };
        command.SetAction(async (parse, ct) => await Guard(error, async () =>
        {
            var loaded = LoadProject(parse.GetValue(project), error);
            if (loaded is null) return ExitCodes.InvalidInput;
            var key = ResolveModelKey(loaded, parse.GetValue(model), "sentinel probe", host, error);
            if (key is null) return ExitCodes.InvalidInput;
            var config = loaded.Document.Models.FirstOrDefault(m => m.Key == key) ?? throw new ConfigurationException($"Model '{key}' is not defined in {loaded.Source}.");

            var resolver = new ProjectResolver(loaded, Secrets(loaded, parse.GetValue(allowExec), host, output)) { UseStoredCapabilities = false };
            var stored = resolver.CapabilityFile(key);
            var client = resolver.ResolveModel(key).Client;

            output.WriteLine($"Probing {key} ({client.Provider} {client.Model})…");
            var parameters = new Providers.ModelParameters
            {
                Temperature = config.Parameters.Temperature, Seed = config.Parameters.Seed, MaxTokens = config.Parameters.MaxTokens, Reasoning = config.Parameters.Reasoning,
            };
            var report = await Providers.CapabilityProbe.RunAsync(client, parameters, ct).ConfigureAwait(false);

            var id = report.Identity;
            output.WriteLine($"Identity: {id.Resolved ?? id.Requested}{(id.Digest is null ? "" : $" · {id.Digest}")} ({id.Source}{(id.Note is null ? "" : $"; {id.Note}")})");
            foreach (var c in report.Checks)
            {
                output.WriteLine($"  {ProbeMark(c.Verdict)} {c.Id,-22} {c.Verdict,-13} {Truncate(c.Evidence, 110)}");
                foreach (var n in c.AdapterNotes) output.WriteLine($"      note: {n}");
            }

            var caps = report.Capabilities;
            output.WriteLine($"Verified: tools {caps.Tools} · tool choice [{string.Join(", ", caps.ToolChoiceModes.Order(StringComparer.Ordinal))}] · parallel {caps.ParallelToolCalls} · can disable parallel {caps.CanDisableParallelToolCalls} · usage {caps.ReturnsUsage}");
            output.WriteLine("One sample per check: re-run to confirm behaviour that matters for a release decision.");
            if (!parse.GetValue(noSave))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
                await File.WriteAllTextAsync(stored, System.Text.Json.JsonSerializer.Serialize(new StoredProbe(ProjectResolver.ModelConfigHash(config), report), Reports.Json), ct).ConfigureAwait(false);
                output.WriteLine($"Stored for later runs: {stored}");
            }

            return ExitCodes.Passed;
        }).ConfigureAwait(false));
        return command;
    }

    private static string ProbeMark(Providers.ProbeVerdict v) => v switch
    {
        Providers.ProbeVerdict.Verified => "✔", Providers.ProbeVerdict.NotHonoured => "✘", Providers.ProbeVerdict.Rejected => "✘", _ => "?",
    };

    // ------------------------------------------------------------------ coverage / generate
    private static Command CoverageCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var paths = new Argument<string[]>("paths") { Description = "Existing scenario files or directories. Default: current directory.", Arity = ArgumentArity.ZeroOrMore };
        var project = ProjectOption();
        var server = new Option<string?>("--server") { Description = "Server key from sentinel.yaml (default: the project's only server)." };
        var env = new Option<string?>("--env") { Description = "Server environment (default: defaults.environment)." };
        var allowExec = AllowExecOption();
        var command = new Command("coverage", "Show which tools of a server existing scenarios exercise, and how (positive, negative, boundary, error-handling, multi-step).") { paths, project, server, env, allowExec };
        command.SetAction(async (parse, ct) => await Guard(error, async () =>
        {
            var loaded = LoadProject(parse.GetValue(project), error);
            if (loaded is null) return ExitCodes.InvalidInput;
            var serverKey = ResolveServerKey(loaded, parse.GetValue(server), "sentinel coverage", host, error);
            if (serverKey is null) return ExitCodes.InvalidInput;
            // Coverage = generation without drafts.
            var result = await new ScenarioGenerator(Secrets(loaded, parse.GetValue(allowExec), host, output)).GenerateAsync(new GenerateRequest
            {
                Project = loaded, Server = serverKey, Environment = parse.GetValue(env), OAuthCredentials = OAuthStore(host),
                Existing = LoadExistingScenarios(parse.GetValue(paths) ?? [], error), Types = [], Count = 0, DeterministicOnly = true,
            }, ct).ConfigureAwait(false);
            PrintCoverage(result.Coverage, output);
            return ExitCodes.Passed;
        }).ConfigureAwait(false));
        return command;
    }

    private static Command GenerateCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var paths = new Argument<string[]>("paths") { Description = "Existing scenarios (coverage, known-good arguments, de-duplication). Default: current directory.", Arity = ArgumentArity.ZeroOrMore };
        var project = ProjectOption();
        var server = new Option<string?>("--server") { Description = "Server key from sentinel.yaml (default: the project's only server)." };
        var env = new Option<string?>("--env") { Description = "Server environment used for discovery and boundary calls (default: defaults.environment)." };
        var tools = new Option<string[]>("--tools") { Description = "Only these tools (default: all).", AllowMultipleArgumentsPerToken = true };
        var types = new Option<string[]>("--types") { Description = "tool-selection, negative, multi-step, error-handling, boundary (default: tool-selection negative boundary error-handling).", AllowMultipleArgumentsPerToken = true };
        var count = new Option<int>("--count") { Description = "Maximum model-written drafts.", DefaultValueFactory = _ => 5 };
        var model = new Option<string?>("--model") { Description = "Generator model key (default: generator.model)." };
        var requirements = new Option<string?>("--requirements") { Description = "Business requirement text file, given to the model as data." };
        var outDir = new Option<string>("--out") { Description = "Where drafts are written. Existing files are never overwritten.", DefaultValueFactory = _ => "generated" };
        var noLlm = new Option<bool>("--no-llm") { Description = "Only deterministic drafts computed from the schemas." };
        var allowExec = AllowExecOption();
        var command = new Command("generate", "Draft scenarios: deterministic boundary/error cases from the schemas and model-written drafts. Every expectation is unconfirmed.")
            { paths, project, server, env, tools, types, count, model, requirements, outDir, noLlm, allowExec };
        command.SetAction(async (parse, ct) => await Guard(error, async () =>
        {
            var loaded = LoadProject(parse.GetValue(project), error);
            if (loaded is null) return ExitCodes.InvalidInput;
            var requestedTypes = parse.GetValue(types) is { Length: > 0 } t ? t : null;
            if (requestedTypes?.FirstOrDefault(x => !Evaluation.Generation.LlmDrafts.Types.Contains(x)) is { } bad)
            {
                error.WriteLine($"Unknown type '{bad}' (use {string.Join(", ", Evaluation.Generation.LlmDrafts.Types)}).");
                return ExitCodes.InvalidInput;
            }

            var requirementsPath = parse.GetValue(requirements);
            if (requirementsPath is not null && !File.Exists(requirementsPath)) throw new ConfigurationException($"Requirements file not found: {requirementsPath}");
            var serverKey = ResolveServerKey(loaded, parse.GetValue(server), "sentinel generate", host, error);
            if (serverKey is null) return ExitCodes.InvalidInput;
            var request = new GenerateRequest
            {
                Project = loaded, Server = serverKey, Environment = parse.GetValue(env), OAuthCredentials = OAuthStore(host),
                Existing = LoadExistingScenarios(parse.GetValue(paths) ?? [], error),
                Tools = parse.GetValue(tools) is { Length: > 0 } tl ? tl : null,
                Count = parse.GetValue(count), ModelKey = parse.GetValue(model), DeterministicOnly = parse.GetValue(noLlm),
                Requirements = requirementsPath is null ? null : await File.ReadAllTextAsync(requirementsPath, ct).ConfigureAwait(false),
            };
            if (requestedTypes is not null) request = request with { Types = requestedTypes };

            output.WriteLine($"Generating for server {request.Server}…");
            var result = await new ScenarioGenerator(Secrets(loaded, parse.GetValue(allowExec), host, output)).GenerateAsync(request, ct).ConfigureAwait(false);
            PrintCoverage(result.Coverage, output);
            if (result.Generator is { } g) output.WriteLine($"Generator: {g.Provider} {g.Resolved ?? g.Requested} · {result.ModelCalls} call(s), {result.RepairRounds} repair round(s)");

            var dir = parse.GetValue(outDir)!;
            Directory.CreateDirectory(dir);
            var written = 0;
            foreach (var d in result.Drafts)
            {
                var path = Path.Combine(dir, d.Key + ".yaml");
                if (File.Exists(path)) { output.WriteLine($"  exists, not overwritten: {path}"); continue; }
                await File.WriteAllTextAsync(path, d.Yaml, ct).ConfigureAwait(false);
                written++;
                output.WriteLine($"  + {path} ({d.Origin}){(d.NearDuplicateOf is { } near ? $" — similar to {near}" : "")}");
            }

            foreach (var n in result.Notes) output.WriteLine($"  note: {n}");
            foreach (var x in result.Discarded) output.WriteLine($"  discarded: {x}");
            output.WriteLine($"{written} draft(s) written to {dir}, {result.Discarded.Count} discarded. Drafts are unconfirmed: review every expectation, then set confirmed: true.");
            return ExitCodes.Passed;
        }).ConfigureAwait(false));
        return command;
    }

    private static List<LoadedScenario> LoadExistingScenarios(string[] paths, TextWriter error)
    {
        var list = new List<LoadedScenario>();
        foreach (var f in ExpandYaml(paths).Where(f => DocumentLoader.DetectKind(File.ReadAllText(f)) == "Scenario"))
        {
            var r = DocumentLoader.LoadScenarioFile(f);
            if (r.Succeeded) list.Add(r.Value!);
            else error.WriteLine($"{Relative(f)}: ignored (invalid) for coverage");
        }

        return list;
    }

    private static void PrintCoverage(Evaluation.Generation.CoverageReport coverage, TextWriter output)
    {
        output.WriteLine("Coverage (positive · negative · boundary · error-handling · multi-step):");
        foreach (var t in coverage.Tools)
        {
            var marks = string.Join(" ", Evaluation.Generation.CoverageAnalyzer.Dimensions.Select(d => t.Covered.Contains(d) ? "✔" : "·"));
            output.WriteLine($"  {marks}  {t.Tool,-24} {t.Scenarios.Count} scenario(s){(t.ReadOnly ? "" : " · not read-only")}{(t.UnexercisedProperties.Count > 0 ? $" · never set: {string.Join(", ", t.UnexercisedProperties)}" : "")}");
        }

        foreach (var c in coverage.CriteriaWithoutAutomation) output.WriteLine($"  criterion without assertions: {c}");
        foreach (var u in coverage.UnknownTools) output.WriteLine($"  references a tool not in the catalog: {u}");
    }

    // ------------------------------------------------------------------ compare
    private static Command CompareCommand(TextWriter output, TextWriter error)
    {
        var baseline = new Argument<string>("baseline") { Description = "Baseline run report (report.json)." };
        var current = new Argument<string>("current") { Description = "Current run report (report.json)." };
        var gate = GateOption();
        var maxErrorRate = MaxErrorRateOption();
        var reports = ReportOption();
        var command = new Command("compare", "Compare two run reports (no execution); optionally apply a quality gate.") { baseline, current, gate, maxErrorRate, reports };
        command.SetAction(async (parse, ct) => await Guard(error, async () =>
        {
            var reportSpecs = ParseReports(parse.GetValue(reports) ?? [], error);
            if (reportSpecs is null) return ExitCodes.InvalidInput;
            var before = RunComparison.LoadReport(parse.GetValue(baseline)!);
            var after = RunComparison.LoadReport(parse.GetValue(current)!);
            var policy = parse.GetValue(gate) is { } path ? TightenWithErrorRate(RunComparison.LoadPolicy(path), parse.GetValue(maxErrorRate)) : null;

            var report = RunComparison.Assess(after, before, policy);
            PrintRegression(report, output);
            PrintGate(report, output);
            await WriteReports(report, reportSpecs, output, ct).ConfigureAwait(false);
            return report.Gate is null ? ExitCodes.Passed : ExitCode(report);
        }).ConfigureAwait(false));
        return command;
    }

    /// <summary>
    /// With a gate, the gate decides (ARCHITECTURE §12: 1 = gate failed, 2 = inconclusive). An explicit --max-error-rate
    /// tightens the policy; a policy without a reliability rule gets the strict default (0), so errors never pass silently.
    /// </summary>
    /// <summary>
    /// For a central run, <c>--gate</c> names a policy of the platform project by its key and <c>--baseline</c> a central
    /// run (execution id) or a dataset baseline tag: the platform holds the evidence, so local files do not apply.
    /// </summary>
    private static bool CentralGateAndBaseline(string? gate, string? baseline, TextWriter error)
    {
        static bool LooksLikeFile(string value) =>
            value.Contains('/', StringComparison.Ordinal) || value.Contains('\\', StringComparison.Ordinal) || File.Exists(value)
            || value.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || value.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)
            || value.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        if (gate is not null && LooksLikeFile(gate))
        {
            error.WriteLine("With --remote, --gate names a quality gate policy of the platform project by its key (a policy file gates local runs only).");
            return false;
        }

        if (baseline is not null && LooksLikeFile(baseline))
        {
            error.WriteLine("With --remote, --baseline is a central run's execution id or a dataset baseline tag (a report.json is a local baseline).");
            return false;
        }

        return true;
    }

    private static Scenarios.Model.QualityGatePolicyDocument TightenWithErrorRate(Scenarios.Model.QualityGatePolicyDocument policy, double? cli) =>
        Evaluation.Gates.GatePolicies.WithErrorRate(policy, cli);

    private static int ExitCode(RunReport report) => report.StoppedReason is not null ? ExitCodes.Errored   // a gate only saw the part that ran
        : report.Gate is { } g
        ? g.Verdict switch { GateVerdict.Passed => ExitCodes.Passed, GateVerdict.Failed => ExitCodes.Failed, _ => ExitCodes.Errored }
        : report.Verdict switch { RunVerdict.Passed => ExitCodes.Passed, RunVerdict.Failed => ExitCodes.Failed, _ => ExitCodes.Errored };

    private static async Task WriteReports(RunReport report, List<(string Format, string Path)> specs, TextWriter output, CancellationToken ct)
    {
        foreach (var (format, path) in specs)
        {
            var content = format switch
            {
                "json" => Reports.ToJson(report),
                "junit" => Reports.ToJUnit(report),
                "html" => SarifAndHtml.ToHtml(report),
                "sarif" => SarifAndHtml.ToSarif(SarifAndHtml.Findings(report), report.EngineVersion),
                _ => Reports.ToMarkdown(report),
            };
            if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir) Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(path, content, ct).ConfigureAwait(false);
            output.WriteLine($"Written {format} report: {path}");
        }
    }

    private static Option<double?> MaxErrorRateOption() =>
        new("--max-error-rate") { Description = "Fraction of scenario runs allowed to be inconclusive (default 0). Can only tighten a gate policy." };

    private static Option<string?> GateOption(bool remoteKey = false, bool fallback = false) =>
        new("--gate")
        {
            Description = "Quality gate policy file (kind: QualityGatePolicy)."
                          + (fallback ? " Default: defaults.gates of sentinel.yaml." : "")
                          + (remoteKey ? " With --remote: the key of a policy of the platform project." : ""),
        };

    private static Option<string[]> ReportOption() =>
        new("--report") { Description = "Report(s) to write: json:PATH, junit:PATH, md:PATH, html:PATH, sarif:PATH.", AllowMultipleArgumentsPerToken = true };

    // ------------------------------------------------------------------ helpers
    private static Option<bool> AllowExecOption() => new("--allow-exec")
    {
        Description = $"Let commands named under 'secrets' in sentinel.yaml run to get their value (also: {CommandSecretResolver.AllowVariable}=1). Each one is shown before it runs.",
    };

    /// <summary>Secrets of a local command: environment variables, then the project's commands if the person allowed them.</summary>
    private static CommandSecretResolver Secrets(LoadedProject project, bool allowExec, CliHost host, TextWriter output) =>
        new(project, new EnvironmentSecretResolver(), allowExec || host.Environment(CommandSecretResolver.AllowVariable) == "1", output.WriteLine);

    private static Option<string?> ProjectOption() => new("--project") { Description = "Path to sentinel.yaml (default: search upwards from the current directory)." };

    private static async Task<int> Guard(TextWriter error, Func<Task<int>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (ConfigurationException ex)
        {
            error.WriteLine($"Configuration error: {ex.Message}");
            ShowDetails(error, ex);
            return ExitCodes.InvalidInput;
        }
        catch (OperationCanceledException)
        {
            error.WriteLine("Cancelled.");
            return ExitCodes.Cancelled;
        }
        catch (Providers.ModelProviderException ex)
        {
            Fail(error, "MODEL_PROVIDER_ERROR", $"Provider error: {ex.Message}",
                fix: "check that the model's endpoint in sentinel.yaml is reachable and its API key (a ${env:…} reference) is set. 'sentinel probe --model <key>' tests one model.");
            ShowDetails(error, ex);
            return ExitCodes.Errored;
        }
        catch (GenerationException ex)
        {
            error.WriteLine(ex.Message);
            ShowDetails(error, ex);
            return ExitCodes.Errored;
        }
        catch (PlatformException ex)
        {
            error.WriteLine(ex.Message);
            if (ex.ExitCode == ExitCodes.AuthenticationFailed)
                error.WriteLine("  Fix: sign in with 'sentinel login', or set SENTINEL_TOKEN, using a personal or CI token of the platform (Account → Access tokens) that has the permission for this project.");
            ShowDetails(error, ex);
            return ex.ExitCode;
        }
        catch (Orchestration.OAuth.OAuthException ex)
        {
            error.WriteLine($"Sign-in failed: {ex.Message}");
            ShowDetails(error, ex);
            return ExitCodes.AuthenticationFailed;
        }
        catch (HttpRequestException ex)
        {
            return PlatformUnreachable(error, null, ex);
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException or UnauthorizedAccessException or PathTooLongException)
        {
            // A path that cannot be read or written (--report, --out, --out-dir, --baseline): the command line is wrong, not the tool.
            Fail(error, "FILE_ERROR", $"Could not read or write a file: {ex.Message}",
                fix: "check the paths given to the command: the folder must exist and be writable.");
            ShowDetails(error, ex);
            return ExitCodes.InvalidInput;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Unexpected(error, ex);
        }
    }

    private static LoadedProject? LoadProject(string? path, TextWriter error)
    {
        path ??= FindProjectFile();
        if (path is null || !File.Exists(path))
        {
            Fail(error, "PROJECT_NOT_FOUND", "Project file not found: pass --project or create sentinel.yaml.",
                [path is null ? $"Looked for sentinel.yaml in {Directory.GetCurrentDirectory()} and every folder above it." : $"No file at {Path.GetFullPath(path)}."],
                $"run the command inside your project's folder, pass --project PATH, or create the file with 'sentinel init'. A working example project: samples/scenarios; the guide: {QuickstartDocument}.");
            return null;
        }

        var result = DocumentLoader.LoadProjectFile(path);
        foreach (var i in result.Issues.Where(i => i.Severity == IssueSeverity.Error)) error.WriteLine($"{Relative(path)}{Position(i)}: error {i.Code}: {i.Message}");
        return result.Succeeded ? result.Value : null;
    }

    private static string? FindProjectFile()
    {
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "sentinel.yaml");
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    private static List<(string Format, string Path)>? ParseReports(string[] specs, TextWriter error)
    {
        var list = new List<(string, string)>();
        foreach (var spec in specs)
        {
            var colon = spec.IndexOf(':', StringComparison.Ordinal);
            var format = colon > 0 ? spec[..colon] : "";
            if (format is not ("json" or "junit" or "md" or "html" or "sarif") || colon == spec.Length - 1)
            {
                error.WriteLine($"Invalid --report '{spec}': use json:PATH, junit:PATH, md:PATH, html:PATH or sarif:PATH.");
                return null;
            }

            list.Add((format, spec[(colon + 1)..]));
        }

        return list;
    }

    /// <summary>
    /// Explicitly named files are always included. Files found by scanning a directory are included only when they declare
    /// <c>apiVersion: sentinel/…</c>, so helper YAML (e.g. scripted-model files) does not count as an invalid document.
    /// </summary>
    private static List<string> ExpandYaml(IEnumerable<string> inputs, TextWriter? notes = null)
    {
        var list = inputs.ToList();
        if (list.Count == 0) list.Add(".");
        var files = new List<string>();
        var ignored = 0;
        foreach (var input in list)
        {
            if (Directory.Exists(input))
            {
                // Local results and pulled datasets live in .sentinel/: skipped when scanning a project, used when named
                // (`sentinel run .sentinel/datasets/<dataset>/<version>`).
                foreach (var f in Directory.EnumerateFiles(input, "*.*", SearchOption.AllDirectories)
                    .Where(f => (f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
                                && !Path.GetRelativePath(input, f).Split(Path.DirectorySeparatorChar).Contains(".sentinel")))
                {
                    if (IsSentinelDocument(f)) files.Add(f); else ignored++;
                }
            }
            else if (File.Exists(input))
            {
                files.Add(input);
            }
        }

        if (ignored > 0) notes?.WriteLine($"({ignored} YAML file(s) without 'apiVersion: sentinel/…' ignored)");
        return [.. files.Distinct().Order(StringComparer.Ordinal)];
    }

    private static bool IsSentinelDocument(string path)
    {
        var doc = Scenarios.Yaml.SafeYamlLoader.Load(File.ReadAllText(path)).Document;
        return doc?["apiVersion"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var api) && api.StartsWith("sentinel/", StringComparison.Ordinal);
    }

    private static void PrintSummary(RunReport report, TextWriter output)
    {
        output.WriteLine();
        foreach (var w in report.Warnings) output.WriteLine($"warning: {w}");
        if (report.CatalogOverride is { } o)
            output.WriteLine($"Tool descriptions: the model read '{o.Key}' ({o.ContentHash}) instead of the server's for {string.Join(", ", o.Tools.Select(t => t.Tool))}");
        if (report.Judge is { } j)
            output.WriteLine($"Judge {j.Model}: {j.Identity.Resolved ?? j.Identity.Requested} · {j.Samples} sample(s) · rubrics {string.Join(", ", j.Rubrics.Select(r => r.Ref))} (advisory)");
        foreach (var i in report.ModelIdentities)
            output.WriteLine($"Model {i.Target}: {i.Identity.Resolved ?? i.Identity.Requested}{(i.Identity.Digest is null ? "" : $" · {i.Identity.Digest}")} ({i.Identity.Source})");
        foreach (var s in report.Scenarios)
        {
            var rate = s.Summary.PassRate is { } r ? $" pass rate {r:P0} [{s.Summary.WilsonLow:P0}–{s.Summary.WilsonHigh:P0}]" : "";
            output.WriteLine($"{Mark(s.Summary.Verdict)} {Reports.Name(report, s)}{(s.Target is null ? "" : $" [{s.Target}]")}: {s.Summary.Verdict} ({s.Summary.Passed}/{s.Summary.Trials}){rate}{(s.Summary.Flaky ? " flaky" : "")}");
            if (s.Summary.Verdict is ItemOutcome.Failed or ItemOutcome.Errored or ItemOutcome.Skipped)
            {
                var item = s.Items.FirstOrDefault(i => i.Outcome == s.Summary.Verdict) ?? s.Items[0];
                output.WriteLine($"    {item.OutcomeReason}");
                foreach (var a in item.Assertions.Where(a => a.Outcome is AssertionOutcome.Failed or AssertionOutcome.Errored).Take(5))
                    output.WriteLine($"    - {a.AssertionId}: {a.Message}");
            }

            // Judged results are shown apart from deterministic ones, always (EVALUATION-SPEC §8 reporting).
            foreach (var a in s.Items.SelectMany(i => i.Assertions).Where(a => a.Type == "judge").GroupBy(a => a.AssertionId))
                output.WriteLine($"    judged {a.Key}: {string.Join(" ", a.Select(x => x.Outcome.ToString()))} — {Truncate(a.First().Message, 140)}");
        }

        output.WriteLine();
        if (Reports.Timeouts(report) is { Length: > 0 } timeouts) output.WriteLine($"Timeouts: {timeouts}");
        if (Reports.SeveralEnvironments(report))
            foreach (var e in Reports.EnvironmentCounts(report))
                output.WriteLine($"[{e.Environment}] {e.Passed} passed · {e.Failed} failed · {e.Errored} errored · {e.Skipped} not evaluated");
        PrintCounts(report, output);
        foreach (var t in report.Targets)
            output.WriteLine($"[{t.Target}] selection {t.Metrics.ToolSelection} · arguments {t.Metrics.ArgumentAccuracy} · schema {t.Metrics.ArgumentSchemaCompliance} · execution {t.Metrics.ExecutionSuccess}{(t.Metrics.ExpectedFailures > 0 ? $" (+{t.Metrics.ExpectedFailures} expected failure(s))" : "")} · output {t.Metrics.OutputCorrectness}");
        output.WriteLine($"Result: {report.Verdict} — {report.VerdictReason}");
        PrintRegression(report, output);
        PrintGate(report, output);
    }

    private static void PrintRegression(RunReport report, TextWriter output)
    {
        if (report.Regression is not { } r) return;
        output.WriteLine();
        output.WriteLine($"Regression vs baseline {r.BaselineRunId[..Math.Min(8, r.BaselineRunId.Length)]}: {r.Comparability.Statement}");
        foreach (var d in r.Comparability.Differences) output.WriteLine($"  {d.Dimension}: {Truncate(d.Baseline, 60)} → {Truncate(d.Current, 60)}");
        var c = r.Counts;
        output.WriteLine($"  new failures {c.NewFailures} (significant {c.SignificantNewFailures}) · resolved {c.Resolved} · persistent {c.PersistentFailures} · stable {c.Stable} · " +
                         $"added {c.Added} · removed {c.Removed} · inconclusive {c.Inconclusive} · test changed {c.TestChanged} · breaking catalog changes {c.BreakingCatalogChanges}");
        foreach (var s in r.Scenarios.Where(s => s.Classification is not (ScenarioClassification.Stable)))
            output.WriteLine($"  {s.Classification,-17} {s.Key}{(s.Environment is null ? "" : $" @{s.Environment}")}{(s.Target is null ? "" : $" [{s.Target}]")} {s.BaselineVerdict?.ToString() ?? "—"} → {s.CurrentVerdict?.ToString() ?? "—"} {s.Note}".TrimEnd());
        foreach (var t in r.ToolSelection)
            output.WriteLine($"  tool {t.Tool}: chosen {t.Baseline} → {t.Current} · input tokens per test {Reports.TokenChange(t)}");
        foreach (var f in r.Findings) output.WriteLine($"  {(f.Degradation ? "▼" : "•")} {f.Kind} {f.Subject}: {f.Description}");
        foreach (var cat in r.Catalog)
            foreach (var ch in cat.Changes) output.WriteLine($"  catalog {cat.Server} {ch.Kind} {ch.Tool}: {ch.Description}");
    }

    private static void PrintGate(RunReport report, TextWriter output)
    {
        if (report.Gate is not { } g) return;
        output.WriteLine();
        output.WriteLine($"Quality gate {g.Policy}: {g.Verdict} — {g.Reason}");
        foreach (var rule in g.Rules)
            output.WriteLine($"  {GateMark(rule.Status)} {rule.Id,-28} {rule.Condition,-36} {(rule.Blocking ? "blocking" : "advisory")} {rule.Scope,-11} {rule.Detail}");
    }

    private static string GateMark(GateRuleStatus s) => s switch { GateRuleStatus.Passed => "✔", GateRuleStatus.Failed => "✘", _ => "?" };

    private static string Mark(ItemOutcome o) => o switch { ItemOutcome.Passed => "✔", ItemOutcome.Failed => "✘", ItemOutcome.Skipped => "-", _ => "!" };

    private static string Mark(AssertionOutcome o) => o switch { AssertionOutcome.Passed => "✔", AssertionOutcome.Failed => "✘", AssertionOutcome.Skipped => "-", _ => "?" };

    private static string Position(ValidationIssue i) => i.Line is { } l ? $"({l},{i.Column ?? 1})" : "";

    private static string Relative(string path) => Path.GetRelativePath(Directory.GetCurrentDirectory(), path);

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}
