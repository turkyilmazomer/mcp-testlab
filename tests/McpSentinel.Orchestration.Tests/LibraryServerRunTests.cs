using McpSentinel.Evaluation;
using McpSentinel.Evaluation.Regression;
using McpSentinel.Scenarios;
using McpSentinel.Tests.Shared;

namespace McpSentinel.Orchestration.Tests;

/// <summary>Whole runs against the library fixture: headers, people, tokens (docs/SCENARIO-FORMAT.md §3).</summary>
public sealed class LibraryServerRunTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static LoadedProject Project(string environments, string more = "")
    {
        var r = DocumentLoader.LoadProject($"apiVersion: sentinel/v1\nkind: Project\nservers:\n  - key: library\n    environments:\n{environments}\n{more}\n", Path.Combine(Path.GetTempPath(), "sentinel.yaml"));
        Assert.True(r.Succeeded, string.Join("\n", r.Issues));
        return r.Value!;
    }

    private static LoadedScenario Read(string key, string tool, string assertion, string extra = "")
    {
        var r = DocumentLoader.LoadScenario($$"""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: {{key}}, title: {{key}}, category: functional, type: functional }
            spec:
              server: library
              {{extra}}
              steps:
                - { id: read, call: {{tool}}, assertions: [ { id: a, {{assertion}} } ] }
            """, key + ".yaml");
        Assert.True(r.Succeeded, string.Join("\n", r.Issues));
        return r.Value!;
    }

    private static Task<RunReport> RunAsync(LoadedProject project, ISecretResolver secrets, IReadOnlyList<LoadedScenario> scenarios, params string[] environments) =>
        new RunCoordinator(secrets).RunAsync(new RunRequest { Project = project, Scenarios = scenarios, Environments = environments }, cancellationToken: Ct);

    private sealed class Secrets(string value) : ISecretResolver
    {
        public string Resolve(string name) => value;
    }

    [Fact]
    public async Task What_a_run_may_call_is_said_before_the_first_scenario()
    {
        await using var server = await LibraryServer.StartAsync();
        const string auth = "headers: { user_token: \"${secret:T}\" }";
        var project = Project($$"""
                  closed: { transport: streamable-http, url: "{{server.Url}}", {{auth}} }
                  open: { transport: streamable-http, url: "{{server.Url}}", {{auth}}, allowLiveTools: [create_room_booking, create_room_bookin] }
                  prod: { transport: streamable-http, url: "{{server.Url}}", {{auth}}, isProductionLike: true }
                  down: { transport: streamable-http, url: "http://127.0.0.1:9/mcp", {{auth}} }
            """);
        var said = new List<LiveToolAccess>();
        var report = await new RunCoordinator(new Secrets(await server.TokenAsync("U1002"))).RunAsync(new RunRequest
        {
            Project = project, Scenarios = [Read("limit.one", "get_borrowing_limit", "type: execution-succeeded"), Read("limit.two", "get_borrowing_limit", "type: execution-succeeded")],
            Environments = ["closed", "open", "prod", "down"], OnToolAccess = said.Add,
        }, cancellationToken: Ct);
        Assert.Equal(["closed", "open", "prod", "down"], said.Select(a => a.Environment));   // once each, not once per scenario
        string[] reads = ["get_borrowing_limit", "get_home_branch", "get_summary_status", "list_group_members"], writes = ["cancel_room_booking", "create_room_booking"];
        Assert.Equal(reads, said[0].Live);
        Assert.Equal(writes, said[0].Blocked);
        Assert.Equal(["create_room_booking", .. reads], said[1].Live);
        Assert.Equal(["cancel_room_booking"], said[1].Blocked);
        Assert.Equal(["create_room_bookin"], said[1].Unknown);
        Assert.Equal(reads, said[2].Live);
        Assert.Equal(writes, said[2].Blocked);
        Assert.True(said[2].ProductionLike);
        Assert.NotNull(said[3].Error);
        Assert.Equal(8, report.Scenarios.Count);
        Assert.Equal(0, await server.WritesAsync());
    }

    [Fact]
    public async Task A_run_stops_when_the_token_expires_and_says_so()
    {
        await using var server = await LibraryServer.StartAsync("--token-calls", "2");
        var project = Project($$"""      test: { transport: streamable-http, url: "{{server.Url}}", headers: { user_token: "${secret:T}" } }""");
        var scenarios = Enumerable.Range(1, 8).Select(i => Read($"limit.{i}", "get_borrowing_limit", "type: execution-succeeded")).ToList();
        var report = await RunAsync(project, new Secrets(await server.TokenAsync("U1002")), scenarios, "test");

        Assert.Equal([ItemOutcome.Passed, ItemOutcome.Passed, ItemOutcome.Errored, ItemOutcome.Errored, ItemOutcome.Errored], report.Scenarios.Select(s => s.Summary.Verdict));
        Assert.All(report.Scenarios.Skip(2), s => Assert.Equal(["credentials"], s.Items[0].FailureCategories));
        Assert.Contains("(HTTP 401, error -32001: Oturum bilgisi yok ya da süresi dolmuş.", report.Scenarios[2].Items[0].OutcomeReason, StringComparison.Ordinal);
        Assert.Equal((RunVerdict.Errored, "The server refused the credentials 3 time(s) in a row: the token is not valid or has expired. The run was stopped."), (report.Verdict, report.StoppedReason));
        Assert.Equal(report.StoppedReason, report.VerdictReason);
        Assert.Equal(3, (await server.StateAsync())["unauthorized"]!.GetValue<int>());

        // The limit is the project's, and the trials of one scenario count.
        var patient = Project($$"""      test: { transport: streamable-http, url: "{{server.Url}}", headers: { user_token: "${secret:T}" } }""", "defaults: { stopAfterCredentialErrors: 5 }");
        var trials = await new RunCoordinator(new Secrets("expired")).RunAsync(new RunRequest { Project = patient, Scenarios = scenarios, Environment = "test", Trials = 4, MaxErrorRate = 1 }, cancellationToken: Ct);
        Assert.Equal((RunVerdict.Errored, 5), (trials.Verdict, trials.Scenarios.Sum(s => s.Items.Count)));
    }

    [Theory]
    [InlineData("", ItemOutcome.Failed, "server-error")]                              // an unknown error code is the server's answer …
    [InlineData(", credentialErrorCodes: [-32001]", ItemOutcome.Errored, "credentials")]   // … unless the environment says what it means
    public async Task A_refusal_without_401_is_recognised_by_its_code(string setting, ItemOutcome outcome, string category)
    {
        await using var server = await LibraryServer.StartAsync("--soft-refusal");
        var project = Project($$"""      test: { transport: streamable-http, url: "{{server.Url}}", headers: { user_token: "${secret:T}" }{{setting}} }""");
        var item = (await RunAsync(project, new Secrets("expired"), [Read("limit.one", "get_borrowing_limit", "type: execution-succeeded")], "test")).Scenarios[0].Items[0];
        Assert.Equal((outcome, category), (item.Outcome, Assert.Single(item.FailureCategories)));
    }

    [Theory]
    [InlineData("", "", "", 30, "default")]
    [InlineData("", "", "2s", 2, "project")]
    [InlineData("", "3s", "2s", 3, "environment")]
    [InlineData("4s", "3s", "2s", 4, "scenario")]
    [InlineData("4s", "", "", 4, "scenario")]
    public void The_nearest_timeout_wins(string scenario, string environment, string project, double seconds, string source)
    {
        static Scenarios.Model.TimeoutsSpec Spec(string toolCall) => new() { ToolCall = toolCall.Length == 0 ? null : toolCall };
        var effective = ScenarioRunner.EffectiveTimeouts(Spec(scenario), Spec(environment), Spec(project));
        Assert.Equal((new Evaluation.Traces.TimeoutRecord(seconds, source), new(300, "default"), new(120, "default")), (effective.ToolCall, effective.Item, effective.ModelCall));
    }

    [Fact]
    public async Task A_slow_tool_is_cut_off_by_the_environments_timeout_and_the_report_says_which()
    {
        await using var server = await LibraryServer.StartAsync("--slow-ms", "1500");
        var token = await server.TokenAsync("U1002");
        var project = Project($$"""
                  short: { transport: streamable-http, url: "{{server.Url}}", headers: { user_token: "${secret:T}" }, timeouts: { toolCall: 300ms } }
                  long: { transport: streamable-http, url: "{{server.Url}}", headers: { user_token: "${secret:T}" } }
            """, "defaults: { timeouts: { toolCall: 20s, modelCall: 200s } }");
        var slow = Read("summary.status", "get_summary_status, arguments: { period: 2026-11 }", "type: execution-succeeded");
        var report = await RunAsync(project, new Secrets(token), [slow], "short", "long");
        var (cut, waited) = (report.Scenarios[0].Items[0], report.Scenarios[1].Items[0]);
        Assert.Equal((ItemOutcome.Failed, "server-timeout"), (cut.Outcome, cut.FailureCategories[0]));
        Assert.Contains("timed out after 0.3 s (environment)", cut.Assertions[0].Message, StringComparison.Ordinal);
        Assert.Equal((ItemOutcome.Passed, new Evaluation.Traces.TimeoutsRecord(new(300, "default"), new(20, "project"), new(200, "project"))), (waited.Outcome, waited.Trace.Timeouts));
    }

    [Fact]
    public async Task The_same_server_as_two_people_in_one_run()
    {
        await using var server = await LibraryServer.StartAsync("--test-mode");
        var token = await server.TokenAsync("U1003");
        var project = Project($$"""
                  member: { transport: streamable-http, url: "{{server.Url}}", headers: { user_token: "${secret:T}", X-Test-User: U1002 } }
                  organizer: { transport: streamable-http, url: "{{server.Url}}", auth: { type: header, header: user_token, value: "${secret:T}" }, headers: { X-Test-User: U1001 } }
            """);
        var group = Read("group.members", "list_group_members", "type: result-contains, expected: { isOrganizer: true }");
        var onlyMember = Read("group.closed", "list_group_members", "type: result-contains, expected: { isOrganizer: false }", "environment: member");
        var elsewhere = Read("group.elsewhere", "list_group_members", "type: execution-succeeded", "environment: other");

        var report = await RunAsync(project, new Secrets(token), [group, onlyMember, elsewhere], "organizer", "member");
        Assert.Equal([("group.members", "organizer", ItemOutcome.Passed), ("group.members", "member", ItemOutcome.Failed), ("group.closed", "member", ItemOutcome.Passed)],
            report.Scenarios.Select(s => (s.Key, s.Environment!, s.Summary.Verdict)));
        Assert.Equal("member, organizer", report.Environment);
        Assert.Equal("Not run: scenario 'group.elsewhere' is for environment 'other', which this run does not include (organizer, member).", Assert.Single(report.Warnings));
        Assert.DoesNotContain(token, System.Text.Json.JsonSerializer.Serialize(report, ReportJson.Options), StringComparison.Ordinal);

        // Each environment is compared with itself, so the member's failure is an old one and the organizer's result is stable.
        var again = RunComparison.Assess(await RunAsync(project, new Secrets(token), [group, onlyMember], "member", "organizer"), report, null).Regression!;
        Assert.Equal([("group.closed", "member", ScenarioClassification.Stable), ("group.members", "member", ScenarioClassification.PersistentFailure), ("group.members", "organizer", ScenarioClassification.Stable)],
            again.Scenarios.Select(s => (s.Key, s.Environment!, s.Classification)));

        // One environment on each side is still a comparison between environments.
        var one = await RunAsync(project, new Secrets(token), [group], "organizer");
        var other = RunComparison.Assess(await RunAsync(project, new Secrets(token), [group], "member"), one, null).Regression!;
        Assert.Equal((ScenarioClassification.NewFailure, null), (Assert.Single(other.Scenarios).Classification, other.Scenarios[0].Environment));
        Assert.Contains(other.Comparability.Differences, d => d.Dimension == "environment");
    }
}
