using McpSentinel.Evaluation.Traces;
using McpSentinel.Protocol;

namespace McpSentinel.Orchestration.Tests;

/// <summary>
/// What the server sends on its own during a test: a question to the user, which the test
/// client declines like a user who does not answer, and notices that its lists changed. Progress and log notices say
/// nothing about the test and are left out.
/// </summary>
public sealed class ServerInitiatedTests
{
    private static ProtocolRecord In(int n, string json) => new(n, false, "jsonrpc", json, DateTimeOffset.UnixEpoch);

    [Fact]
    public void Questions_and_list_changes_are_kept_and_progress_and_logs_are_not()
    {
        var recording = new[]
        {
            new ProtocolRecord(1, true, "jsonrpc", """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pnr_finder"}}""", DateTimeOffset.UnixEpoch),
            In(2, """{"jsonrpc":"2.0","method":"notifications/progress","params":{"progress":1}}"""),
            In(3, """{"jsonrpc":"2.0","id":7,"method":"elicitation/create","params":{"message":"Which e-mail address should the PNR be sent to?","requestedSchema":{}}}"""),
            In(4, """{"jsonrpc":"2.0","method":"notifications/message","params":{"level":"info","data":"x"}}"""),
            In(5, """{"jsonrpc":"2.0","method":"notifications/tools/list_changed"}"""),
            In(6, """{"jsonrpc":"2.0","id":1,"result":{"content":[]}}"""),
            In(7, "not json"),
        };
        Assert.Equal(
            [new ServerInitiatedRecord("elicitation/create", "Which e-mail address should the PNR be sent to?"), new ServerInitiatedRecord("notifications/tools/list_changed", null)],
            ScenarioRunner.ServerInitiated(recording));
    }
}
