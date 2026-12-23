using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Generation;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;
using McpSentinel.Scenarios.Yaml;

namespace McpSentinel.Evaluation.Tests;

public sealed class ConversationImportTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.FromHours(3));

    private const string Conversation = """
        { "model": "any", "messages": [
          { "role": "system", "content": "Sen bir kütüphane asistanısın." },
          { "role": "user", "content": "Kaç kitap daha alabilirim?" },
          { "role": "assistant", "content": null, "tool_calls": [ { "id": "1", "type": "function", "function": { "name": "get_borrowing_limit", "arguments": "{}" } } ] },
          { "role": "tool", "tool_call_id": "1", "content": "{\"remainingLoans\":14}" },
          { "role": "assistant", "content": "14 kitap daha alabilirsiniz." },
          { "role": "user", "content": [ { "type": "text", "text": "28-31 Aralık için oda ayırt, gruba da bak." } ] },
          { "role": "assistant", "content": "", "tool_calls": [
            { "id": "2", "type": "function", "function": { "name": "create_room_booking", "arguments": "{\"roomType\":\"sessiz\",\"days\":4,\"half\":false,\"note\":null,\"range\":{\"from\":\"x\"},\"start-date\":\"2026-12-28\"}" } },
            { "id": "3", "type": "function", "function": { "name": "list_group_members", "arguments": { "page": 1 } } } ] },
          { "role": "tool", "tool_call_id": "2", "content": "ok" },
          { "role": "assistant", "content": "Oluşturdum.", "tool_calls": [ { "function": { "name": "list_group_members", "arguments": "{\"page\":2}" } } ] },
          { "role": "user", "content": "Teşekkürler!" },
          { "role": "assistant", "content": "Rica ederim." } ] }
        """;

    private static ScenarioDocument Load(ConversationDraft draft)
    {
        Assert.Null(draft.Error);
        var r = DocumentLoader.LoadScenario(YamlWriter.Write(draft.Document!), "draft.yaml");
        Assert.True(r.Succeeded, string.Join("\n", r.Issues));
        return r.Value!.Document;
    }

    [Fact]
    public void The_last_message_that_led_to_tool_calls_becomes_the_test()
    {
        var draft = ConversationImport.Draft(Conversation, "library", null, null, Now);
        var scenario = Load(draft);
        Assert.Equal([("user", "Kaç kitap daha alabilirim?"), ("assistant", "14 kitap daha alabilirsiniz."), ("user", "28-31 Aralık için oda ayırt, gruba da bak.")],
            scenario.Spec.Input!.AsMessages().Select(m => (m.Role, m.Content)));
        Assert.Equal(("library", ScenarioCategory.Agentic, "multi-step", 2), (scenario.Spec.Server, scenario.Metadata.Category, scenario.Metadata.Type, draft.Turn));
        Assert.Equal([1, 2], draft.Turns);

        Assert.All(scenario.Spec.Assertions, a => Assert.False(a.Confirmed));
        Assert.Equal(
        [
            "tool-selected create_room_booking #1", "argument-equals create_room_booking 1 $.roomType \"sessiz\"", "argument-equals create_room_booking 1 $.days 4",
            "argument-equals create_room_booking 1 $.half false", "argument-equals create_room_booking 1 $['start-date'] \"2026-12-28\"",
            "tool-selected list_group_members #2", "argument-equals list_group_members 1 $.page 1", "tool-selected list_group_members #3", "argument-equals list_group_members 2 $.page 2",
        ], scenario.Spec.Assertions.Select(a => a.Type == "tool-selected" ? $"tool-selected {a.Tool} #{a.Config["position"]}" : $"{a.Type} {a.Tool} {a.Config["occurrence"]} {a.Config["path"]} {a.Config["expected"]!.ToJsonString()}"));
        Assert.Contains(draft.Notes!, n => n.StartsWith("create_room_booking.range: not checked", StringComparison.Ordinal));
        Assert.Contains(draft.Notes!, n => n.Contains("system prompt", StringComparison.Ordinal));

        var provenance = draft.Document!["x-generation"]!;
        Assert.Equal(("conversation-import@1", 2, "2026-12-21T09:00:00Z"), (provenance["template"]!.GetValue<string>(), provenance["turn"]!.GetValue<int>(), provenance["generatedAt"]!.GetValue<string>()));
        Assert.Matches("^sha256:[0-9a-f]{64}$", provenance["conversationHash"]!.GetValue<string>());
    }

    [Fact]
    public void The_same_behaviour_holds_all_expectations_and_still_decides_nothing()
    {
        var scenario = Load(ConversationImport.Draft(Conversation, "library", null, null, Now));
        var trace = new TraceBuilder { FinalResponse = "Oluşturdum." }
            .Call("create_room_booking", """{"roomType":"sessiz","days":4,"half":false,"start-date":"2026-12-28"}""").Call("list_group_members", """{"page":1}""").Call("list_group_members", """{"page":2}""").Build();
        var item = new ItemEvaluator().Evaluate(scenario, trace);
        Assert.All(item.Assertions, a => Assert.Equal(Assertions.AssertionOutcome.Passed, a.Outcome));
        Assert.Equal(ItemOutcome.Skipped, item.Outcome);
    }

    [Theory]
    [InlineData(1, "tool-selected", "tool-selection", 1)]
    [InlineData(3, "no-tool-called", "negative", 5)]
    public void Another_message_can_be_chosen(int turn, string assertion, string type, int messages)
    {
        var scenario = Load(ConversationImport.Draft(Conversation, "library", turn, "library.chosen", Now));
        Assert.Equal((assertion, type, messages, "library.chosen"), (Assert.Single(scenario.Spec.Assertions).Type, scenario.Metadata.Type, scenario.Spec.Input!.AsMessages().Count, scenario.Metadata.Key));
        Assert.Equal(turn == 1, scenario.Spec.Input.Prompt is not null);
    }

    [Theory]
    [InlineData("nope", "not JSON")]
    [InlineData("{}", "an array of messages")]
    [InlineData("[]", "an array of messages")]
    [InlineData("""[ { "role": "assistant", "content": "x" } ]""", "no user message")]
    [InlineData("""[ { "content": "x" } ]""", "message 1: needs a \"role\"")]
    [InlineData("""[ { "role": "human", "content": "x" } ]""", "unknown role \"human\"")]
    [InlineData("""[ { "role": "user", "content": [ { "type": "image_url" } ] } ]""", "must be text")]
    [InlineData("""[ { "role": "user", "content": " " } ]""", "without text")]
    [InlineData("""[ { "role": "user", "content": "x" }, { "role": "assistant", "tool_calls": [ { "function": { "arguments": "{}" } } ] } ]""", "message 2: a tool call without")]
    [InlineData("""[ { "role": "user", "content": "x" }, { "role": "assistant", "tool_calls": [ { "function": { "name": "t", "arguments": "{broken" } } ] } ]""", "are not a JSON object")]
    [InlineData("""[ { "role": "user", "content": "x" } ]""", "there is no user message 2", 2)]
    public void What_is_wrong_with_the_file_is_said(string json, string message, int? turn = null)
    {
        var draft = ConversationImport.Draft(json, "library", turn, null, Now);
        Assert.Null(draft.Document);
        Assert.Contains(message, draft.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Long_texts_are_left_to_the_reviewer()
    {
        var json = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = new string('a', 300) }, new JsonObject
        {
            ["role"] = "assistant", ["tool_calls"] = new JsonArray(new JsonObject { ["function"] = new JsonObject { ["name"] = "t", ["arguments"] = new JsonObject { ["text"] = new string('b', 101), ["short"] = new string('c', 100) } } }),
        }).ToJsonString();
        var scenario = Load(ConversationImport.Draft(json, "library", null, null, Now));
        Assert.Equal(["tool-selected", "argument-equals"], scenario.Spec.Assertions.Select(a => a.Type));
        Assert.Equal(100, scenario.Metadata.Title.Length);
    }
}
