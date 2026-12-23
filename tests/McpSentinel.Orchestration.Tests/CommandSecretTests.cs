using System.Text.Json;
using McpSentinel.Evaluation;
using McpSentinel.Protocol;
using McpSentinel.Scenarios;
using McpSentinel.Tests.Shared;

namespace McpSentinel.Orchestration.Tests;

/// <summary>Secrets a command prints (docs/SCENARIO-FORMAT.md §14). The commands are ones every developer machine and CI agent has.</summary>
public sealed class CommandSecretTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static LoadedProject Project(string exec, string environment = "test: { transport: streamable-http, url: \"http://127.0.0.1:9/mcp\" }")
    {
        var r = DocumentLoader.LoadProject($"apiVersion: sentinel/v1\nkind: Project\nservers:\n  - key: library\n    environments:\n      {environment}\nsecrets:\n  CMD_TOKEN: {{ exec: {exec} }}\n",
            Path.Combine(Path.GetTempPath(), "sentinel.yaml"));
        Assert.True(r.Succeeded, string.Join("\n", r.Issues));
        return r.Value!;
    }

    private static string Fixture(string name) => Fixtures.Dll(name).Replace('\\', '/');

    [Fact]
    public void A_command_runs_once_and_only_when_allowed()
    {
        var project = Project("{ command: dotnet, args: [--version] }");
        var shown = new List<string>();
        var refused = Assert.Throws<ConfigurationException>(() => new CommandSecretResolver(project, new EnvironmentSecretResolver(), allowed: false, shown.Add).Resolve("CMD_TOKEN"));
        Assert.Contains("(dotnet --version)", refused.Message, StringComparison.Ordinal);
        Assert.Contains("--allow-exec", refused.Message, StringComparison.Ordinal);
        Assert.Empty(shown);

        var secrets = new CommandSecretResolver(project, new EnvironmentSecretResolver(), allowed: true, shown.Add);
        var value = secrets.Resolve("CMD_TOKEN");
        Assert.Matches(@"^\d+\.\d+\.\S+$", value);   // trimmed
        Assert.Equal(value, secrets.Resolve("CMD_TOKEN"));
        Assert.Equal(["Running the command of secret CMD_TOKEN: dotnet --version"], shown);
        secrets.Renew("CMD_TOKEN");
        Assert.Equal(2, shown.Count);
        // A name without a command is an ordinary secret.
        Assert.Contains("SENTINEL_SECRET_NOT_SET_ANYWHERE", Assert.Throws<ConfigurationException>(() => secrets.Resolve("NOT_SET_ANYWHERE")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_environment_variable_wins_and_the_command_never_runs()
    {
        var project = DocumentLoader.LoadProject("apiVersion: sentinel/v1\nkind: Project\nservers: [ { key: any, environments: { test: { transport: stdio, command: x } } } ]\nsecrets: { CMD_WINS: { exec: { command: no-such-program } } }\n", "sentinel.yaml").Value!;
        Environment.SetEnvironmentVariable("SENTINEL_SECRET_CMD_WINS", "from-the-environment");
        var secrets = new CommandSecretResolver(project, new EnvironmentSecretResolver(), allowed: false, _ => Assert.Fail("ran"));
        Assert.Equal("from-the-environment", secrets.Resolve("CMD_WINS"));
        Assert.False(secrets.CanRenew("CMD_WINS"));
    }

    public static TheoryData<string, string> Broken() => new()
    {
        { "{ command: no-such-program-for-sentinel }", "could not be started" },
        { "{ command: curl, args: [-s, \"http://127.0.0.1:9/\"] }", "ended with exit code" },
        { $"{{ command: dotnet, args: [\"{Fixture(Fixtures.Raw)}\"] }}", "printed nothing" },                 // its stdin is closed, so it ends at once
        { "{ command: dotnet, args: [--info] }", "more than one line" },
        { $"{{ command: dotnet, args: [\"{Fixture(Fixtures.Library)}\", --http, --port, \"0\"], timeout: 700ms }}", "did not finish within 0.7 s" },
    };

    [Theory]
    [MemberData(nameof(Broken))]
    public void A_command_that_does_not_print_one_value_is_a_configuration_error(string exec, string message)
    {
        var secrets = new CommandSecretResolver(Project(exec), new EnvironmentSecretResolver(), allowed: true, _ => { });
        var error = Assert.Throws<ConfigurationException>(() => secrets.Resolve("CMD_TOKEN")).Message;
        Assert.Contains(message, error, StringComparison.Ordinal);
        Assert.DoesNotContain(".NET SDK", error, StringComparison.Ordinal);   // what the command printed is not repeated
    }

    [Fact]
    public async Task A_central_run_refuses_a_project_with_commands()
    {
        var request = new RunRequest { Project = Project("{ command: dotnet, args: [--version] }"), Scenarios = [], Environment = "test", ToolPolicies = new ToolPolicySet(ToolPolicyAction.Block, new Dictionary<string, ToolPolicyEntry>()) };
        await Assert.ThrowsAsync<ConfigurationException>(() => new RunCoordinator(new EnvironmentSecretResolver()).RunAsync(request, cancellationToken: Ct));
        await Assert.ThrowsAsync<ConfigurationException>(() => new RunCoordinator(new EnvironmentSecretResolver()).RunAsync(request with { ToolPolicies = null, Egress = new EgressPolicy([]) }, cancellationToken: Ct));
    }

    private static LoadedScenario Limit(int i)
    {
        var r = DocumentLoader.LoadScenario($"apiVersion: sentinel/v1\nkind: Scenario\nmetadata: {{ key: limit.{i}, title: Limit, category: functional, type: functional }}\nspec:\n  server: library\n  steps: [ {{ id: read, call: get_borrowing_limit, assertions: [ {{ id: a, type: result-contains, expected: {{ remainingLoans: 14 }} }} ] }} ]\n", $"b{i}.yaml");
        Assert.True(r.Succeeded, string.Join("\n", r.Issues));
        return r.Value!;
    }

    [Fact]
    public async Task An_expired_token_is_fetched_again_and_the_call_repeated()
    {
        await using var server = await LibraryServer.StartAsync("--token-calls", "2");
        var project = Project($$"""{ command: curl, args: [-s, -X, POST, "{{server.TokenUrl("U1002")}}"] }""",
            $$"""test: { transport: streamable-http, url: "{{server.Url}}", headers: { user_token: "${secret:CMD_TOKEN}" } }""");
        var commands = 0;
        var secrets = new CommandSecretResolver(project, new EnvironmentSecretResolver(), allowed: true, _ => commands++);
        var report = await new RunCoordinator(secrets).RunAsync(new RunRequest { Project = project, Scenarios = [.. Enumerable.Range(1, 5).Select(Limit)], Environment = "test" }, cancellationToken: Ct);

        // Two calls per token: tokens 1, 1, 2, 2, 3. The renewed token is there for the next test, not fetched anew.
        Assert.True(report.Verdict == RunVerdict.Passed, report.VerdictReason);
        Assert.Equal(3, commands);
        var state = await server.StateAsync();
        Assert.Equal((2, 5), (state["unauthorized"]!.GetValue<int>(), state["calls"]!["get_borrowing_limit"]!.GetValue<int>()));
        Assert.All(report.Scenarios, s => Assert.Single(s.Items[0].Trace.ToolCalls));
        Assert.Equal("library (test) refused its credentials during the run; they were fetched again (CMD_TOKEN).", Assert.Single(report.Warnings));
        Assert.DoesNotContain("fixture-", JsonSerializer.Serialize(report, ReportJson.Options).Replace("sentinel-fixture-library", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_that_stays_invalid_is_fetched_again_once_per_refusal_and_the_run_stops()
    {
        await using var server = await LibraryServer.StartAsync();
        var project = Project("{ command: dotnet, args: [--version] }", $$"""test: { transport: streamable-http, url: "{{server.Url}}", headers: { user_token: "${secret:CMD_TOKEN}" } }""");
        var commands = 0;
        var report = await new RunCoordinator(new CommandSecretResolver(project, new EnvironmentSecretResolver(), allowed: true, _ => commands++))
            .RunAsync(new RunRequest { Project = project, Scenarios = [.. Enumerable.Range(1, 5).Select(Limit)], Environment = "test" }, cancellationToken: Ct);
        Assert.NotNull(report.StoppedReason);
        Assert.Equal((3, 4, 6), (report.Scenarios.Count, commands, (await server.StateAsync())["unauthorized"]!.GetValue<int>()));
        Assert.All(report.Scenarios, s => Assert.Equal(["credentials"], s.Items[0].FailureCategories));
    }

    [Fact]
    public async Task A_refusal_while_connecting_is_repeated_with_new_credentials()
    {
        await using var server = await LibraryServer.StartAsync();
        // Without test mode the server refuses this header with 403 already at initialize.
        var renewed = 0;
        EndpointCredentials Credentials(bool helps) => new(new Dictionary<string, string> { ["X-Test-User"] = "U1001" }, _ =>
        {
            renewed++;
            return Task.FromResult<IReadOnlyDictionary<string, string>?>(helps ? new Dictionary<string, string>() : null);
        });
        var endpoint = new ServerEndpoint { Transport = "streamable-http", Url = server.Url, Credentials = Credentials(helps: true) };
        await using (var session = await McpSessionFactory.ConnectAsync(endpoint, cancellationToken: Ct))
            Assert.Equal(6, (await session.DiscoverToolsAsync(Ct)).Tools.Count);
        Assert.Equal(1, renewed);
        var refused = await Assert.ThrowsAsync<McpConnectException>(() => McpSessionFactory.ConnectAsync(endpoint with { Credentials = Credentials(helps: false) }, cancellationToken: Ct));
        Assert.Contains("HTTP 403", refused.CredentialsRefused, StringComparison.Ordinal);
    }
}
