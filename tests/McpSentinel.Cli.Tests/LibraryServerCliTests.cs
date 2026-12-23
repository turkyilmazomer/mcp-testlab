using System.Xml.Linq;
using McpSentinel.Tests.Shared;

namespace McpSentinel.Cli.Tests;

/// <summary>The commands a person uses against a server behind short-lived user tokens (samples/fixture-mcp-server-library).</summary>
[Collection(CliProcess.Name)]
public sealed class LibraryServerCliTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _dir = Directory.CreateTempSubdirectory("sentinel-library-cli-").FullName;

    public LibraryServerCliTests()
    {
        foreach (var (key, tool) in new[] { ("a", "get_borrowing_limit"), ("b", "get_home_branch"), ("c", "get_borrowing_limit"), ("d", "get_borrowing_limit") })
            Write($"scenarios/{key}.yaml", $$"""
                apiVersion: sentinel/v1
                kind: Scenario
                metadata: { key: library.{{key}}, title: Read {{key}}, category: functional, type: functional }
                spec:
                  server: library
                  steps: [ { id: read, call: {{tool}}, assertions: [ { id: ok, type: execution-succeeded } ] } ]
                """);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private void Write(string file, string text)
    {
        var path = Path.Combine(_dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void Project(string environments, string more = "") =>
        Write("sentinel.yaml", $"apiVersion: sentinel/v1\nkind: Project\nmetadata: {{ project: library }}\nservers:\n  - key: library\n    environments:\n{environments}\n{more}\n");

    private async Task<(int Code, string Out, string Err)> Sentinel(params string[] args)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        var previous = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(_dir);
        try
        {
            return (await SentinelCli.InvokeAsync(args, output, error, Remote.CliHost.Default, Ct), output.ToString(), error.ToString());
        }
        finally
        {
            Directory.SetCurrentDirectory(previous);
        }
    }

    [Fact]
    public async Task Discover_without_a_valid_token_judges_what_it_saw_and_blames_nobody_for_the_rest()
    {
        await using var server = await LibraryServer.StartAsync();
        Project($$"""
                  test: { transport: streamable-http, url: "{{server.Url}}" }
                  refused: { transport: streamable-http, url: "{{server.Url}}", headers: { X-Test-User: U1001 } }
            """);
        // tools/list needs no token, tools/call does: the rules whose probe was refused are open, the others are judged.
        var listed = await Sentinel("discover", "--env", "test");
        Assert.True(listed.Code == ExitCodes.Passed, listed.Out + listed.Err);
        Assert.Contains("? PROTO-TL-005  error   Not evaluated: the server refused the credentials", listed.Out, StringComparison.Ordinal);
        Assert.Contains("✔ PROTO-J-002", listed.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("✘", listed.Out, StringComparison.Ordinal);

        // Refused at the door: nothing is judged, and it is neither a pass nor a failure of the server.
        var refused = await Sentinel("discover", "--env", "refused");
        Assert.Equal(ExitCodes.Errored, refused.Code);
        Assert.Contains("  Code: CREDENTIALS_REFUSED", refused.Out, StringComparison.Ordinal);
        Assert.Contains("HTTP 403", refused.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("PROTO-", refused.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_whose_token_expires_exits_with_2_even_when_the_gate_would_pass()
    {
        await using var server = await LibraryServer.StartAsync("--token-calls", "1");
        Environment.SetEnvironmentVariable("SENTINEL_SECRET_LIBRARY_CLI_TOKEN", await server.TokenAsync("U1002"));
        Project($$"""      test: { transport: streamable-http, url: "{{server.Url}}", headers: { user_token: "${secret:LIBRARY_CLI_TOKEN}" } }""", "defaults: { environment: test, stopAfterCredentialErrors: 2 }");
        Write("gate.yaml", "apiVersion: sentinel/v1\nkind: QualityGatePolicy\nmetadata: { key: lax }\nspec: { rules: [ { metric: scenarioPassRate, op: \">=\", value: 1 }, { metric: erroredRate, op: \"<=\", value: 1 } ] }\n");

        var run = await Sentinel("run", "scenarios", "--gate", "gate.yaml", "--report", "junit:junit.xml");
        Assert.True(run.Code == ExitCodes.Errored, run.Out + run.Err);
        Assert.Contains("Quality gate lax: Passed", run.Out, StringComparison.Ordinal);
        Assert.Contains("Result: Errored — The server refused the credentials 2 time(s) in a row: the token is not valid or has expired. The run was stopped.", run.Out, StringComparison.Ordinal);
        // Said before the first scenario ran.
        Assert.Contains("  called live  get_borrowing_limit, get_home_branch, get_summary_status, list_group_members", run.Out, StringComparison.Ordinal);
        Assert.Contains("  blocked      cancel_room_booking, create_room_booking (not annotated read-only", run.Out, StringComparison.Ordinal);
        var junit = XDocument.Load(Path.Combine(_dir, "junit.xml"));
        Assert.Equal(("3", "2"), (junit.Root!.Attribute("tests")!.Value, junit.Root.Attribute("errors")!.Value));   // the fourth never ran
        Assert.Equal(0, await server.WritesAsync());
    }

    [Fact]
    public async Task A_command_in_sentinel_yaml_runs_only_when_the_person_says_so_and_its_value_is_never_written()
    {
        await using var server = await LibraryServer.StartAsync("--token-calls", "1");
        Project($$"""      test: { transport: streamable-http, url: "{{server.Url}}", headers: { user_token: "${secret:LIBRARY_CLI_COMMAND_TOKEN}" } }""",
            $$"""secrets: { LIBRARY_CLI_COMMAND_TOKEN: { exec: { command: curl, args: [-s, -X, POST, "{{server.TokenUrl("U1002")}}"], timeout: 10s } } }""");

        foreach (var command in new string[][] { ["run", "scenarios", "--env", "test"], ["discover", "--env", "test"] })
        {
            var refused = await Sentinel(command);
            Assert.Equal(ExitCodes.InvalidInput, refused.Code);
            Assert.Contains("add --allow-exec or set SENTINEL_ALLOW_EXEC=1", refused.Err, StringComparison.Ordinal);
            Assert.DoesNotContain("Running the command", refused.Out, StringComparison.Ordinal);
        }

        var run = await Sentinel("run", "scenarios", "--env", "test", "--allow-exec", "--report", "json:run.json", "--report", "html:run.html");
        Assert.True(run.Code == ExitCodes.Passed, run.Out + run.Err);
        Assert.Contains("Running the command of secret LIBRARY_CLI_COMMAND_TOKEN: curl -s -X POST http://127.0.0.1", run.Out, StringComparison.Ordinal);
        Assert.Contains("warning: library (test) refused its credentials during the run; they were fetched again", run.Out, StringComparison.Ordinal);
        var written = string.Concat(Directory.EnumerateFiles(_dir, "*.*", SearchOption.AllDirectories).Select(File.ReadAllText)) + run.Out + run.Err;
        Assert.DoesNotMatch("fixture-[0-9a-f]{32}", written);
    }

    /// <summary>The pilot in small (samples/scenarios-library): the README's commands and what it promises about them.</summary>
    [Fact]
    public async Task The_library_sample_project_does_what_its_readme_says_and_changes_nothing()
    {
        await using var server = await LibraryServer.StartAsync("--test-mode", "--slow-ms", "3000");
        var sample = Path.Combine(Fixtures.RepoRoot, "samples", "scenarios-library");
        foreach (var file in Directory.EnumerateFiles(sample, "*.yaml", SearchOption.AllDirectories))
            Write(Path.GetRelativePath(sample, file), File.ReadAllText(file).Replace("127.0.0.1:5199", $"127.0.0.1:{server.Url.Port}", StringComparison.Ordinal));

        Assert.Equal(ExitCodes.Passed, (await Sentinel("discover", "--env", "test-uye", "--allow-exec")).Code);

        var good = await Sentinel("run", "senaryolar", "--env", "test-uye,test-sorumlu", "--allow-exec", "--report", "json:good.json");
        Assert.True(good.Code == ExitCodes.Passed, good.Out + good.Err);
        Assert.Contains("[test-uye] 6 passed · 0 failed · 0 errored · 0 not evaluated", good.Out, StringComparison.Ordinal);
        Assert.Contains("[test-sorumlu] 5 passed · 0 failed · 0 errored · 0 not evaluated", good.Out, StringComparison.Ordinal);

        var bad = await Sentinel("run", "beklenen-hatalar", "--allow-exec", "--report", "json:bad.json");
        Assert.Equal(ExitCodes.Errored, bad.Code);
        var items = Orchestration.RunComparison.LoadReport(Path.Combine(_dir, "bad.json")).Scenarios.ToDictionary(s => s.Key, s => s.Items[0]);
        Assert.Equal((Evaluation.ItemOutcome.Errored, "credentials"), (items["kutuphane.suresi-dolmus-token"].Outcome, Assert.Single(items["kutuphane.suresi-dolmus-token"].FailureCategories)));
        Assert.Equal((Evaluation.ItemOutcome.Failed, "server-timeout"), (items["kutuphane.yavas-arac"].Outcome, items["kutuphane.yavas-arac"].FailureCategories[0]));

        // "Açıklama deneyi": the same tests notice a bad description, and the report says that only the description differs.
        Assert.Equal(ExitCodes.Passed, (await Sentinel("run", "senaryolar", "--allow-exec", "--report", "json:temel.json")).Code);
        var worse = await Sentinel("regress", "senaryolar", "--baseline", "temel.json", "--catalog-override", "bozuk-aciklama.yaml", "--allow-exec", "--report", "json:bozuk.json", "--report", "md:bozuk.md", "--report", "html:bozuk.html");
        Assert.True(worse.Code == ExitCodes.Failed, worse.Out + worse.Err);
        Assert.Contains("Only the tool description differs: changes can be attributed to it.", worse.Out, StringComparison.Ordinal);
        Assert.Contains("NewFailure        kutuphane.odunc-hakki", worse.Out, StringComparison.Ordinal);
        Assert.Matches(@"tool get_borrowing_limit: chosen 100\.0 % \(1/1\) → 0\.0 % \(0/1\) · input tokens per test \d+ → \d+ \([+-]\d+\)", worse.Out);
        Assert.Matches(@"tool list_group_members: chosen 100\.0 % \(2/2\) → 100\.0 % \(2/2\)", worse.Out);
        var broken = Orchestration.RunComparison.LoadReport(Path.Combine(_dir, "bozuk.json"));
        var change = Assert.Single(broken.CatalogOverride!.Tools);
        Assert.Equal(("get_borrowing_limit", "Üyenin kendi ödünç alma hakkını (daha kaç kitap alabileceğini) getirir.", "Kayıt getirir."), (change.Tool, change.ServerDescription, change.Description));
        Assert.Matches("^sha256:[0-9a-f]{64}$", broken.CatalogOverride.ContentHash);
        Assert.Empty(broken.Regression!.Catalog);   // the server's own catalog is what the trace keeps
        foreach (var file in new[] { "bozuk.md", "bozuk.html" }) Assert.Contains("Kayıt getirir.", File.ReadAllText(Path.Combine(_dir, file)), StringComparison.Ordinal);

        // A tool the server does not have, or a server nobody uses, is a mistake in the file.
        var good0 = File.ReadAllText(Path.Combine(_dir, "bozuk-aciklama.yaml"));
        foreach (var (name, text, message) in new[] { ("typo.yaml", good0.Replace("get_borrowing_limit", "get_borrowing_limi", StringComparison.Ordinal), "names tools that library does not have: get_borrowing_limi."),
            ("other.yaml", good0.Replace("server: library", "server: others", StringComparison.Ordinal), "no scenario of this run lets a model use that server"), ("schema.yaml", good0.Replace("description:", "title:", StringComparison.Ordinal), "error SCHEMA") })
        {
            Write(name, text);
            var refused = await Sentinel("run", "senaryolar", "--catalog-override", name, "--allow-exec");
            Assert.True(refused.Code == ExitCodes.InvalidInput, refused.Out + refused.Err);
            Assert.Contains(message, refused.Err, StringComparison.Ordinal);
        }

        Assert.Equal(0, await server.WritesAsync());
    }

    [Fact]
    public async Task A_conversation_becomes_a_draft_that_runs_but_decides_nothing_until_it_is_confirmed()
    {
        await using var server = await LibraryServer.StartAsync();
        Environment.SetEnvironmentVariable("SENTINEL_SECRET_LIBRARY_CLI_TOKEN", await server.TokenAsync("U1002"));
        Project($$"""      test: { transport: streamable-http, url: "{{server.Url}}", headers: { user_token: "${secret:LIBRARY_CLI_TOKEN}" } }""",
            "models: [ { key: scripted, provider: scripted, model: m, script: model.yaml } ]\ndefaults: { environment: test, models: [scripted] }");
        Write("model.yaml", "rules:\n  - when: { turn: 1 }\n    respond: { toolCalls: [ { name: get_summary_status, arguments: { period: 2026-11 } } ] }\n  - respond: { text: Hazır }\n");
        Write("chat.json", """[ { "role": "user", "content": "Kasım okuma özetim hazır mı?" }, { "role": "assistant", "tool_calls": [ { "function": { "name": "get_summary_status", "arguments": "{\"period\":\"2026-11\"}" } } ] } ]""");

        var import = await Sentinel("import-conversation", "chat.json", "--key", "library.ozet");
        Assert.True(import.Code == ExitCodes.Passed, import.Err);
        Assert.Contains("(user message 1, 2 unconfirmed expectation(s))", import.Out, StringComparison.Ordinal);
        Assert.Contains("Remove personal data", import.Out, StringComparison.Ordinal);
        var path = Path.Combine(_dir, "generated", "library.ozet.yaml");
        var yaml = File.ReadAllText(path);
        Assert.Contains("Kasım okuma özetim hazır mı?", yaml, StringComparison.Ordinal);   // readable, not escaped

        Assert.Equal(ExitCodes.Errored, (await Sentinel("run", "generated")).Code);      // nobody confirmed it
        File.WriteAllText(path, yaml.Replace("confirmed: false", "confirmed: true", StringComparison.Ordinal));
        var confirmed = await Sentinel("run", "generated");
        Assert.True(confirmed.Code == ExitCodes.Passed, confirmed.Out);

        var again = await Sentinel("import-conversation", "chat.json", "--key", "library.ozet");
        Assert.Equal(ExitCodes.InvalidInput, again.Code);
        Assert.Contains("is not overwritten", again.Err, StringComparison.Ordinal);
        Write("wrong.json", "{}");
        Assert.Contains("Code: NOT_A_CONVERSATION", (await Sentinel("import-conversation", "wrong.json")).Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_environments_in_one_run_are_two_suites_in_the_reports()
    {
        await using var server = await LibraryServer.StartAsync("--test-mode");
        Environment.SetEnvironmentVariable("SENTINEL_SECRET_LIBRARY_CLI_TOKEN", await server.TokenAsync("U1002"));
        Project($$"""
                  member: { transport: streamable-http, url: "{{server.Url}}", headers: { user_token: "${secret:LIBRARY_CLI_TOKEN}" } }
                  organizer: { transport: streamable-http, url: "{{server.Url}}", headers: { user_token: "${secret:LIBRARY_CLI_TOKEN}", X-Test-User: U1001 } }
            """);
        foreach (var environments in new string[][] { ["--env", "member,organizer"], ["--env", "member", "--env", "organizer"] })
        {
            var run = await Sentinel(["run", "scenarios/a.yaml", "scenarios/b.yaml", .. environments, "--report", "junit:junit.xml", "--report", "md:run.md", "--report", "html:run.html"]);
            Assert.True(run.Code == ExitCodes.Passed, run.Out + run.Err);
            Assert.Contains("[member] 2 passed · 0 failed · 0 errored · 0 not evaluated", run.Out, StringComparison.Ordinal);
            Assert.Contains("[organizer] 2 passed", run.Out, StringComparison.Ordinal);
            Assert.Contains("✔ library.a @organizer", run.Out, StringComparison.Ordinal);
        }

        Assert.Equal(["library.no-model@member", "library.no-model@organizer"], XDocument.Load(Path.Combine(_dir, "junit.xml")).Root!.Elements("testsuite").Select(s => s.Attribute("name")!.Value));
        Assert.Contains("| `member` | 2 | 0 | 0 | 0 |", File.ReadAllText(Path.Combine(_dir, "run.md")), StringComparison.Ordinal);
        Assert.Contains("Timeouts: tool call 30 s (default) · model call 120 s (default) · test 300 s (default)", File.ReadAllText(Path.Combine(_dir, "run.md")), StringComparison.Ordinal);
        Assert.Contains("library.b @member", File.ReadAllText(Path.Combine(_dir, "run.html")), StringComparison.Ordinal);
        // An --env before the paths still means one environment and one path.
        Assert.Equal(ExitCodes.Passed, (await Sentinel("run", "--env", "member", "scenarios/a.yaml")).Code);
        var remote = await Sentinel("run", "scenarios/a.yaml", "--remote", "--env", "member,organizer");
        Assert.Equal(ExitCodes.InvalidInput, remote.Code);
        Assert.Contains("pass one --env", remote.Err, StringComparison.Ordinal);
    }
}
