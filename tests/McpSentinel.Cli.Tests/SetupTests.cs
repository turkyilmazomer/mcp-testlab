using System.Net;
using System.Text;
using McpSentinel.Cli.Remote;
using McpSentinel.Tests.Shared;

namespace McpSentinel.Cli.Tests;

/// <summary>
/// <c>sentinel init</c> and <c>sentinel login</c> / <c>logout</c> / <c>whoami</c>: the first steps of a new user. Every path
/// is absolute and the platform is always named, so these tests do not depend on the current directory.
/// </summary>
[Collection(CliProcess.Name)]
public sealed class SetupTests : IDisposable
{
    private const string Platform = "https://sentinel.test.internal";
    private const string GoodToken = "sntp_good-token-for-the-tests";
    private readonly string _dir = Directory.CreateTempSubdirectory("sentinel-setup-").FullName;
    private readonly List<(string Path, string? Authorization)> _requests = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Logins => Path.Combine(_dir, "home", "platform-credentials.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>The platform: it knows one token, says who it belongs to, and refuses everything else.</summary>
    private sealed class PlatformStub(List<(string Path, string? Authorization)> seen) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var authorization = request.Headers.Authorization?.ToString();
            seen.Add((request.RequestUri!.AbsolutePath, authorization));
            if (authorization != "Bearer " + GoodToken) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            if (request.RequestUri.AbsolutePath != "/api/v1/me") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"userId":"0193f4c2-0000-7000-8000-000000000001","displayName":"Alice Tester","email":"alice@example.com","authenticatedBy":"personal-token",
                     "globalPermissions":[],"projects":[{"projectKey":"retail","permissions":["execution.create"]},{"projectKey":"example","permissions":[]}],"localAccount":false}
                    """, Encoding.UTF8, "application/json"),
            });
        }
    }

    private CliHost Host(string? typedSecret = null, string? standardInput = null, string? sentinelToken = null, Func<string, string?, string?>? ask = null) => new()
    {
        Environment = name => name == "SENTINEL_TOKEN" ? sentinelToken : null,
        PlatformHandler = () => new PlatformStub(_requests),
        PlatformLogins = Logins,
        AskSecret = typedSecret is null ? null : _ => typedSecret,
        Input = standardInput is null ? null : new StringReader(standardInput),
        Ask = ask,
        Choose = null,
    };

    private static async Task<(int Code, string Out, string Err)> Sentinel(CliHost host, params string[] args)
    {
        using var o = new StringWriter();
        using var e = new StringWriter();
        var code = await SentinelCli.InvokeAsync(args, o, e, host, Ct);
        return (code, o.ToString(), e.ToString());
    }

    // ------------------------------------------------------------------ init

    [Fact]
    public async Task Init_writes_a_project_file_that_works_at_once_and_never_overwrites_one()
    {
        var file = Path.Combine(_dir, "new", "sentinel.yaml");
        var created = await Sentinel(Host(), "init", "--project", file, "--server", "inventory", "--command", $"dotnet \"{Fixtures.Dll(Fixtures.Modern)}\" --stdio");
        Assert.True(created.Code == ExitCodes.Passed, created.Out + created.Err);
        Assert.Contains("(server inventory, environment dev)", created.Out, StringComparison.Ordinal);
        Assert.Contains("sentinel discover --project", created.Out, StringComparison.Ordinal);

        // Not a template to fill in: the next command the output names connects to the real server.
        var discovered = await Sentinel(Host(), "discover", "--project", file);
        Assert.True(discovered.Code == ExitCodes.Passed, discovered.Out + discovered.Err);
        Assert.Contains("Tools: 5", discovered.Out, StringComparison.Ordinal);

        // A second time: refused, and the file is as it was.
        var before = await File.ReadAllTextAsync(file, Ct);
        var again = await Sentinel(Host(), "init", "--project", file, "--url", "https://other.example.com/mcp");
        Assert.Equal(ExitCodes.InvalidInput, again.Code);
        Assert.Contains("already exists: nothing was changed.", again.Err, StringComparison.Ordinal);
        Assert.Contains("  Code: PROJECT_EXISTS", again.Err, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllTextAsync(file, Ct));
    }

    [Fact]
    public async Task Init_for_a_remote_server_names_the_secret_and_never_holds_its_value()
    {
        var file = Path.Combine(_dir, "remote.yaml");
        var created = await Sentinel(Host(), "init", "--project", file, "--url", "https://mcp.stock.example.com/mcp", "--auth", "bearer", "--name", "retail", "--platform", "https://sentinel.example.internal");
        Assert.True(created.Code == ExitCodes.Passed, created.Out + created.Err);
        var text = await File.ReadAllTextAsync(file, Ct);
        Assert.Contains("key: \"stock\"", text, StringComparison.Ordinal);                     // from the address, without "mcp."
        Assert.Contains("auth: { type: bearer, token: \"${secret:STOCK_TOKEN}\" }", text, StringComparison.Ordinal);
        Assert.Contains("export SENTINEL_SECRET_STOCK_TOKEN=...", created.Out, StringComparison.Ordinal);
        Assert.Contains("project: \"retail\"", text, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Passed, (await Sentinel(Host(), "validate", file)).Code);

        var oauth = Path.Combine(_dir, "oauth.yaml");
        var signedIn = await Sentinel(Host(), "init", "--project", oauth, "--url", "https://mcp.stock.example.com/mcp", "--auth", "oauth");
        Assert.Contains("auth: { type: oauth }", await File.ReadAllTextAsync(oauth, Ct), StringComparison.Ordinal);
        Assert.Contains("sentinel auth login --server stock --project", signedIn.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Init_asks_a_person_and_tells_a_pipeline_what_to_pass()
    {
        // Nobody to ask: an error with the command to type, and no file.
        var file = Path.Combine(_dir, "asked.yaml");
        var silent = await Sentinel(Host(), "init", "--project", file);
        Assert.Equal(ExitCodes.InvalidInput, silent.Code);
        Assert.Contains("  Code: SERVER_NOT_GIVEN", silent.Err, StringComparison.Ordinal);
        Assert.Contains("sentinel init --url https://mcp.example.com/mcp", silent.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(file));

        // A person: one question for the server, one for its key with a suggestion (Enter takes it).
        var questions = new List<string>();
        var person = Host(ask: (question, fallback) => { questions.Add($"{question} [{fallback}]"); return fallback ?? "https://api.orders.example.com/mcp"; });
        var asked = await Sentinel(person, "init", "--project", file);
        Assert.True(asked.Code == ExitCodes.Passed, asked.Out + asked.Err);
        Assert.Equal(2, questions.Count);
        Assert.EndsWith("[orders]", questions[1], StringComparison.Ordinal);
        var text = await File.ReadAllTextAsync(file, Ct);
        Assert.Contains("url: \"https://api.orders.example.com/mcp\"", text, StringComparison.Ordinal);
        Assert.Contains("transport: streamable-http", text, StringComparison.Ordinal);

        // Everything given: nothing is asked, also at a terminal.
        questions.Clear();
        Assert.Equal(ExitCodes.Passed, (await Sentinel(person, "init", "--project", Path.Combine(_dir, "given.yaml"), "--server", "orders", "--url", "https://api.orders.example.com/mcp")).Code);
        Assert.Empty(questions);
    }

    [Fact]
    public async Task Init_refuses_what_would_not_be_a_valid_file_in_plain_words_and_writes_nothing()
    {
        var file = Path.Combine(_dir, "bad.yaml");
        var key = await Sentinel(Host(), "init", "--project", file, "--server", "My Server", "--url", "https://mcp.example.com/mcp");
        Assert.Equal(ExitCodes.InvalidInput, key.Code);
        Assert.Contains("'My Server' cannot be a server key.", key.Err, StringComparison.Ordinal);
        Assert.Contains("use for example 'my-server'", key.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("^[a-z0-9]", key.Err, StringComparison.Ordinal);   // words, not the format's regular expression

        Assert.Equal(ExitCodes.InvalidInput, (await Sentinel(Host(), "init", "--project", file, "--url", "https://a.example.com/mcp", "--command", "node server.js")).Code);
        Assert.Equal(ExitCodes.InvalidInput, (await Sentinel(Host(), "init", "--project", file, "--command", "node server.js", "--auth", "bearer")).Code);
        Assert.Equal(ExitCodes.InvalidInput, (await Sentinel(Host(), "init", "--project", file, "--url", "not an address")).Code);
        Assert.False(File.Exists(file));

        // Characters that mean something in YAML stay data: the file loads and the argument is what was typed.
        var special = await Sentinel(Host(), "init", "--project", file, "--server", "local", "--command", "node server.js --label \"a: b #c\" --x={y}");
        Assert.True(special.Code == ExitCodes.Passed, special.Out + special.Err);
        Assert.Contains("args: [\"server.js\", \"--label\", \"a: b #c\", \"--x={y}\"]", await File.ReadAllTextAsync(file, Ct), StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Passed, (await Sentinel(Host(), "validate", file)).Code);
    }

    // ------------------------------------------------------------------ login / whoami / logout

    [Fact]
    public async Task Login_checks_the_token_keeps_it_for_this_user_only_and_never_prints_it()
    {
        // A token the platform does not know is not stored.
        var refused = await Sentinel(Host(typedSecret: "sntp_mistyped-token"), "login", "--platform", Platform, "--verbose");
        Assert.Equal(ExitCodes.AuthenticationFailed, refused.Code);
        Assert.False(File.Exists(Logins));
        Assert.DoesNotContain("sntp_mistyped-token", refused.Out + refused.Err, StringComparison.Ordinal);

        var signedIn = await Sentinel(Host(typedSecret: $"  {GoodToken}\n"), "login", "--platform", Platform);
        Assert.True(signedIn.Code == ExitCodes.Passed, signedIn.Out + signedIn.Err);
        Assert.Contains($"Signed in to {Platform}/ as Alice Tester.", signedIn.Out, StringComparison.Ordinal);
        Assert.Contains($"{Platform}/account", signedIn.Err, StringComparison.Ordinal);   // where a token is made
        Assert.DoesNotContain(GoodToken, signedIn.Out + signedIn.Err, StringComparison.Ordinal);
        Assert.Contains(GoodToken, await File.ReadAllTextAsync(Logins, Ct), StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Logins));

        var who = await Sentinel(Host(), "whoami", "--verbose");   // the only platform signed in to: no --platform needed
        Assert.True(who.Code == ExitCodes.Passed, who.Out + who.Err);
        Assert.Contains("User        Alice Tester <alice@example.com>", who.Out, StringComparison.Ordinal);
        Assert.Contains("Token       stored by 'sentinel login' · personal-token", who.Out, StringComparison.Ordinal);
        Assert.Contains("Projects    example, retail", who.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(GoodToken, who.Out + who.Err, StringComparison.Ordinal);

        var signedOut = await Sentinel(Host(), "logout");
        Assert.Equal(ExitCodes.Passed, signedOut.Code);
        Assert.Contains("the stored token was removed", signedOut.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(GoodToken, await File.ReadAllTextAsync(Logins, Ct), StringComparison.Ordinal);
        var nobody = await Sentinel(Host(), "whoami", "--platform", Platform);
        Assert.Equal(ExitCodes.AuthenticationFailed, nobody.Code);
        Assert.Contains("  Code: NOT_SIGNED_IN", nobody.Err, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Passed, (await Sentinel(Host(), "logout")).Code);   // nothing stored: said, not an error
    }

    [Fact]
    public async Task Login_never_takes_a_token_from_the_command_line_and_never_waits_in_a_pipeline()
    {
        // No terminal and no --token-stdin: an error at once, with the way for scripts.
        var pipeline = await Sentinel(Host(), "login", "--platform", Platform);
        Assert.Equal(ExitCodes.InvalidInput, pipeline.Code);
        Assert.Contains("  Code: NOBODY_TO_ASK", pipeline.Err, StringComparison.Ordinal);
        Assert.Contains("--token-stdin", pipeline.Err, StringComparison.Ordinal);
        Assert.Empty(_requests);

        // There is no option that takes the token: it would end up in the shell history and the process list.
        Assert.NotEmpty(SentinelCli.ParseErrors(["login", "--platform", Platform, "--token", GoodToken]));
        Assert.NotEmpty(SentinelCli.ParseErrors(["login", GoodToken]));

        var script = await Sentinel(Host(standardInput: GoodToken + "\n"), "login", "--platform", Platform, "--token-stdin");
        Assert.True(script.Code == ExitCodes.Passed, script.Out + script.Err);
        Assert.Equal(ExitCodes.InvalidInput, (await Sentinel(Host(standardInput: ""), "login", "--platform", Platform, "--token-stdin")).Code);

        // A token is a bearer credential: not over plain http to another machine.
        var plain = await Sentinel(Host(standardInput: GoodToken + "\n"), "login", "--platform", "http://sentinel.test.internal", "--token-stdin");
        Assert.Equal(ExitCodes.InvalidInput, plain.Code);
        Assert.Contains("Refusing to send a token over http", plain.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Platform_commands_use_the_stored_sign_in_and_the_environment_wins_over_it()
    {
        var project = Path.Combine(_dir, "sentinel.yaml");
        await File.WriteAllTextAsync(project, $$"""
            apiVersion: sentinel/v1
            kind: Project
            metadata: { project: retail }
            servers:
              - key: inventory
                environments:
                  dev: { transport: stdio, command: dotnet, args: ["{{Fixtures.Dll(Fixtures.Modern)}}", --stdio] }
            defaults: { environment: dev }
            """, Ct);

        // Not signed in and no SENTINEL_TOKEN: said before anything is sent, with both ways out.
        var none = await Sentinel(Host(), "sync", "status", "--project", project, "--platform", Platform);
        Assert.Equal(ExitCodes.AuthenticationFailed, none.Code);
        Assert.Contains("No token: set SENTINEL_TOKEN", none.Err, StringComparison.Ordinal);
        Assert.Contains("'sentinel login'", none.Err, StringComparison.Ordinal);
        Assert.Empty(_requests);

        Assert.Equal(ExitCodes.Passed, (await Sentinel(Host(standardInput: GoodToken), "login", "--platform", Platform, "--token-stdin")).Code);
        _requests.Clear();
        await Sentinel(Host(), "sync", "status", "--project", project, "--platform", Platform);
        Assert.NotEmpty(_requests);
        Assert.All(_requests, r => Assert.Equal("Bearer " + GoodToken, r.Authorization));

        // A pipeline's token is never replaced by what somebody once stored on the machine.
        _requests.Clear();
        await Sentinel(Host(sentinelToken: "sntc_from-the-environment"), "sync", "status", "--project", project, "--platform", Platform);
        Assert.NotEmpty(_requests);
        Assert.All(_requests, r => Assert.Equal("Bearer sntc_from-the-environment", r.Authorization));
        var who = await Sentinel(Host(sentinelToken: GoodToken), "whoami", "--platform", Platform);
        Assert.Contains("Token       SENTINEL_TOKEN (environment)", who.Out, StringComparison.Ordinal);

        // A central run says where it goes and as whom before it sends anything — the token's origin, never the token.
        var scenario = Path.Combine(_dir, "lookup.yaml");
        File.Copy(Path.Combine(Fixtures.RepoRoot, "samples", "scenarios", "inventory", "lookup-stock-by-sku.yaml"), scenario);
        _requests.Clear();
        var central = await Sentinel(Host(), "run", scenario, "--project", project, "--platform", Platform, "--remote", "--env", "dev");
        Assert.Equal(ExitCodes.AuthenticationFailed, central.Code);   // the stub platform allows nothing but "who am I"
        Assert.StartsWith("MCP TestLab ", central.Out, StringComparison.Ordinal);
        Assert.Contains("· central run (on the platform's workers; nothing runs on this machine)", central.Out, StringComparison.Ordinal);
        Assert.Contains($"  Platform     {Platform}/", central.Out, StringComparison.Ordinal);
        Assert.Contains("  Project      retail", central.Out, StringComparison.Ordinal);
        Assert.Contains("  Signed in    with 'sentinel login'", central.Out, StringComparison.Ordinal);
        Assert.Contains("  Server       inventory", central.Out, StringComparison.Ordinal);
        Assert.Contains("  Environment  dev", central.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("local run", central.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(GoodToken, central.Out + central.Err, StringComparison.Ordinal);
        Assert.Contains(_requests, r => r.Path.EndsWith("/executions", StringComparison.Ordinal));
        var fromEnvironment = await Sentinel(Host(sentinelToken: "sntc_from-the-environment"), "run", scenario, "--project", project, "--platform", Platform, "--remote", "--env", "dev");
        Assert.Contains("  Signed in    with SENTINEL_TOKEN", fromEnvironment.Out, StringComparison.Ordinal);
        // A dataset is the platform's, not these files.
        var dataset = await Sentinel(Host(), "run", "--project", project, "--platform", Platform, "--remote", "--dataset", "gold@3", "--env", "dev");
        Assert.Contains("  Source       dataset gold@3 (the platform's approved versions)", dataset.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("  Server  ", dataset.Out, StringComparison.Ordinal);

        // The sign-in is for the platform it was made at, not for any address.
        _requests.Clear();
        var other = await Sentinel(Host(), "sync", "status", "--project", project, "--platform", "https://another.test.internal");
        Assert.Equal(ExitCodes.AuthenticationFailed, other.Code);
        Assert.Empty(_requests);
    }

    private sealed class UntrustedCertificate : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("The SSL connection could not be established, see inner exception.",
                new System.Security.Authentication.AuthenticationException("The remote certificate is invalid because of errors in the certificate chain: PartialChain"));
    }

    [Fact]
    public async Task A_platform_certificate_this_machine_does_not_trust_is_said_with_what_to_do_and_no_check_is_relaxed()
    {
        var host = new CliHost { Environment = _ => null, PlatformHandler = () => new UntrustedCertificate(), PlatformLogins = Logins, Input = new StringReader(GoodToken), Choose = null, Ask = null, AskSecret = null };
        var (code, output, err) = await Sentinel(host, "login", "--platform", Platform, "--token-stdin");
        Assert.Equal(ExitCodes.PlatformUnreachable, code);
        Assert.StartsWith($"The platform at {Platform}/ is unreachable: The SSL connection could not be established: The remote certificate is invalid", err, StringComparison.Ordinal);
        Assert.DoesNotContain("see inner exception", err, StringComparison.Ordinal);   // the reason itself, without --verbose
        Assert.Contains("add your organization's CA certificate", err, StringComparison.Ordinal);
        Assert.Contains("Certificate checks are never switched off.", err, StringComparison.Ordinal);
        Assert.Contains("  Code: PLATFORM_UNREACHABLE", err, StringComparison.Ordinal);
        Assert.False(File.Exists(Logins));   // a token that could not be checked is not kept
        Assert.DoesNotContain(GoodToken, output + err, StringComparison.Ordinal);
    }

    [Fact]
    public void A_sign_in_is_kept_in_the_users_own_folder_never_relative_to_where_the_command_ran()
    {
        foreach (var file in new[] { "platform-credentials.json", "oauth-credentials.json" })
        {
            var path = Orchestration.OAuth.UserFiles.SignInFile(file, "SENTINEL_X");
            Assert.True(Path.IsPathRooted(path), path);
            Assert.EndsWith(Path.Combine(".config", "mcp-sentinel", file), path, StringComparison.Ordinal);
        }

        Assert.True(Path.IsPathRooted(new Orchestration.OAuth.FileOAuthCredentialStore().Path));
    }

    /// <summary>Inside <c>serve --stdio</c> standard input is the protocol's stream and nobody is at a terminal: the editor cannot make the CLI read a token from either.</summary>
    [Fact]
    public async Task A_sign_in_run_for_an_editor_reads_no_token_from_the_protocol_stream_and_asks_nobody()
    {
        var asked = 0;
        var host = new CliHost
        {
            Environment = _ => null, PlatformHandler = () => new PlatformStub(_requests), PlatformLogins = Logins,
            AskSecret = _ => { asked++; return GoodToken; }, Ask = (_, _) => { asked++; return Platform; }, Input = new StringReader(GoodToken + "\n"),
        };
        foreach (var arguments in new[] { new[] { "login", "--platform", Platform }, ["login", "--platform", Platform, "--token-stdin"], ["init", "--project", Path.Combine(_dir, "editor.yaml")] })
        {
            var request = Encoding.UTF8.GetBytes(new System.Text.Json.Nodes.JsonObject
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "cli/execute",
                ["params"] = new System.Text.Json.Nodes.JsonObject { ["args"] = new System.Text.Json.Nodes.JsonArray([.. arguments.Select(a => (System.Text.Json.Nodes.JsonNode)a)]) },
            }.ToJsonString());
            using var input = new MemoryStream([.. Encoding.ASCII.GetBytes($"Content-Length: {request.Length}\r\n\r\n"), .. request]);
            using var output = new MemoryStream();
            await ServeProtocol.RunAsync(input, output, host, Ct);
            var frame = Encoding.UTF8.GetString(output.ToArray());
            var result = System.Text.Json.Nodes.JsonNode.Parse(frame[(frame.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..])!["result"]!;
            Assert.Equal(ExitCodes.InvalidInput, result["exitCode"]!.GetValue<int>());
        }

        Assert.Equal(0, asked);
        Assert.Empty(_requests);
        Assert.False(File.Exists(Logins));
        Assert.False(File.Exists(Path.Combine(_dir, "editor.yaml")));
    }

    [Fact]
    public async Task The_oauth_commands_take_the_projects_only_oauth_server_like_discover_takes_the_only_server()
    {
        var one = Path.Combine(_dir, "one-oauth.yaml");
        await File.WriteAllTextAsync(one, """
            apiVersion: sentinel/v1
            kind: Project
            servers:
              - key: open
                environments:
                  dev: { transport: streamable-http, url: "https://open.example.com/mcp" }
              - key: accounts
                environments:
                  dev: { transport: streamable-http, url: "https://accounts.example.com/mcp", auth: { type: oauth } }
            defaults: { environment: dev }
            """, Ct);
        var host = new CliHost { Environment = name => name == "SENTINEL_OAUTH_CREDENTIALS" ? Path.Combine(_dir, "home", "oauth.json") : null, Choose = null };
        var status = await Sentinel(host, "auth", "status", "--project", one);
        Assert.Equal(ExitCodes.AuthenticationFailed, status.Code);
        Assert.Contains("Not signed in to https://accounts.example.com/mcp", status.Out + status.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("Which server?", status.Err, StringComparison.Ordinal);

        // Several: they are named, and none is picked.
        var two = Path.Combine(_dir, "two-oauth.yaml");
        await File.WriteAllTextAsync(two, (await File.ReadAllTextAsync(one, Ct)).Replace("url: \"https://open.example.com/mcp\" }", "url: \"https://open.example.com/mcp\", auth: { type: oauth } }", StringComparison.Ordinal), Ct);
        var several = await Sentinel(host, "auth", "status", "--project", two);
        Assert.Equal(ExitCodes.InvalidInput, several.Code);
        Assert.Contains("several servers that sign in with OAuth: open, accounts", several.Err, StringComparison.Ordinal);
    }
}
