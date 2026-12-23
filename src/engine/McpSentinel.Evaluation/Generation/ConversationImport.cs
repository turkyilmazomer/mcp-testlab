using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace McpSentinel.Evaluation.Generation;

/// <summary>A scenario draft made from a conversation, or why none could be made.</summary>
/// <param name="Turn">Which user message (1 = the first) the draft tests.</param>
/// <param name="Turns">Numbers of the user messages the assistant answered with tool calls.</param>
public sealed record ConversationDraft(JsonObject? Document, string? Error, int Turn = 0, IReadOnlyList<int>? Turns = null, IReadOnlyList<string>? Notes = null)
{
    public static ConversationDraft Failed(string error) => new(null, error);
}

/// <summary>
/// Turns a conversation somebody had with an assistant into a scenario draft (docs/SCENARIO-FORMAT.md §12.5). Input: the
/// <c>messages</c> array of the OpenAI chat-completions format, alone or inside an object. What the assistant did is only a
/// proposal for what it should do, so every expectation is unconfirmed until a person has read it. Pure: no I/O.
/// </summary>
public static class ConversationImport
{
    public const string Template = "conversation-import@1";

    /// <summary>Longer text is content, not a value to compare exactly.</summary>
    private const int LongestExpectedText = 100;

    private sealed record Call(string Tool, JsonObject Arguments);

    private sealed record Message(string Role, string Text, List<Call> Calls);

    public static ConversationDraft Draft(string json, string server, int? turn, string? key, DateTimeOffset now)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException ex) { return ConversationDraft.Failed($"not JSON: {ex.Message}"); }
        if ((root as JsonArray ?? root?["messages"] as JsonArray) is not { Count: > 0 } array)
            return ConversationDraft.Failed("expected an array of messages, or an object with a \"messages\" array (OpenAI chat-completions format).");

        var messages = new List<Message>();
        for (var i = 0; i < array.Count; i++)
        {
            var (message, error) = Read(array[i]);
            if (error is not null) return ConversationDraft.Failed($"message {(i + 1).ToString(CultureInfo.InvariantCulture)}: {error}");
            messages.Add(message!);
        }

        // One draft tests one user message: what the assistant called between it and the next one.
        var users = messages.Select((m, i) => (m, i)).Where(x => x.m.Role == "user").Select(x => x.i).ToList();
        if (users.Count == 0) return ConversationDraft.Failed("the conversation has no user message.");
        List<Call> CallsOf(int n) => [.. messages.Skip(users[n] + 1).TakeWhile(m => m.Role != "user").SelectMany(m => m.Calls)];
        var withCalls = Enumerable.Range(0, users.Count).Where(n => CallsOf(n).Count > 0).Select(n => n + 1).ToList();
        if (turn is < 1 || turn > users.Count) return ConversationDraft.Failed($"there is no user message {turn}: the conversation has {users.Count}.");
        var chosen = turn ?? (withCalls.Count > 0 ? withCalls[^1] : users.Count);

        var calls = CallsOf(chosen - 1);
        var notes = new List<string>();
        var history = messages.Take(users[chosen - 1] + 1).ToList();
        if (messages.Any(m => m.Role is "system" or "developer")) notes.Add("the system prompt was left out: it belongs in an agent profile of sentinel.yaml");
        if (history.Any(m => m.Calls.Count > 0)) notes.Add("tool calls before the tested message are not part of the draft; the model only sees what was said");
        var said = history.Where(m => m.Role is "user" or "assistant" && m.Text.Length > 0).ToList();
        var prompt = said[^1].Text;

        var input = said.Count == 1
            ? new JsonObject { ["prompt"] = prompt }
            : new JsonObject { ["messages"] = new JsonArray([.. said.Select(m => (JsonNode)new JsonObject { ["role"] = m.Role, ["content"] = m.Text })]) };
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        var document = new JsonObject
        {
            ["apiVersion"] = Scenarios.DocumentLoader.ApiVersion,
            ["kind"] = "Scenario",
            ["metadata"] = new JsonObject
            {
                ["key"] = key ?? $"imported.conversation-{hash[..8]}-{chosen.ToString(CultureInfo.InvariantCulture)}",
                ["title"] = Title(prompt),
                ["category"] = "agentic",
                ["type"] = calls.Count == 0 ? "negative" : calls.Count > 1 ? "multi-step" : "tool-selection",
                ["tags"] = new JsonArray("imported"),
            },
            ["spec"] = new JsonObject { ["server"] = server, ["input"] = input, ["assertions"] = Assertions(calls, notes) },
            ["x-generation"] = new JsonObject
            {
                ["template"] = Template,
                ["generator"] = "conversation: what the assistant did, not what a person approved",
                ["conversationHash"] = "sha256:" + hash,
                ["turn"] = chosen,
                ["generatedAt"] = now.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            },
        };
        return new ConversationDraft(document, null, chosen, withCalls, notes);
    }

    private static JsonArray Assertions(List<Call> calls, List<string> notes)
    {
        var assertions = new JsonArray();
        void Add(string id, string type, params (string Name, JsonNode? Value)[] fields)
        {
            var a = new JsonObject { ["id"] = id, ["type"] = type };
            foreach (var (name, value) in fields) a[name] = value;
            a["confirmed"] = false;
            assertions.Add((JsonNode)a);
        }

        if (calls.Count == 0) Add("no-tool", "no-tool-called");
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < calls.Count; i++)
        {
            var (tool, arguments) = calls[i];
            var n = seen[tool] = seen.GetValueOrDefault(tool) + 1;
            var id = "call-" + (i + 1).ToString(CultureInfo.InvariantCulture);
            Add(id, "tool-selected", ("tool", tool), ("position", i + 1));
            foreach (var (name, value) in arguments)
            {
                // Values worth an exact comparison: not text somebody would word differently, nor nested structures.
                if (value is not JsonValue v || v.GetValueKind() == JsonValueKind.Null) { if (value is not null) notes.Add($"{tool}.{name}: not checked (not a single value)"); continue; }
                if (v.GetValueKind() == JsonValueKind.String && v.GetValue<string>().Length > LongestExpectedText) { notes.Add($"{tool}.{name}: not checked (longer than {LongestExpectedText} characters)"); continue; }
                Add($"{id}-{Slug(name)}", "argument-equals", ("tool", tool), ("occurrence", n), ("path", JsonPath(name)), ("expected", v.DeepClone()));
            }
        }

        return assertions;
    }

    private static (Message? Message, string? Error) Read(JsonNode? node)
    {
        if (node is not JsonObject m || m["role"] is not JsonValue r || !r.TryGetValue<string>(out var role)) return (null, "needs a \"role\".");
        if (role is not ("system" or "developer" or "user" or "assistant" or "tool")) return (null, $"unknown role \"{role}\" (system, developer, user, assistant or tool).");
        var text = m["content"] switch
        {
            null => "",
            JsonValue v when v.TryGetValue<string>(out var s) => s,
            JsonArray parts when parts.All(p => p?["type"]?.ToString() is "text" && p["text"] is JsonValue) => string.Join("\n", parts.Select(p => p!["text"]!.ToString())),
            _ => null,
        };
        if (text is null) return (null, "\"content\" must be text, or a list of text parts.");
        if (role == "user" && string.IsNullOrWhiteSpace(text)) return (null, "a user message without text.");

        var calls = new List<Call>();
        foreach (var c in role == "assistant" ? m["tool_calls"] as JsonArray ?? [] : [])
        {
            if (c?["function"]?["name"] is not JsonValue n || !n.TryGetValue<string>(out var name) || name.Length == 0) return (null, "a tool call without \"function.name\".");
            JsonNode? arguments;
            try { arguments = c["function"]!["arguments"] is JsonValue a && a.TryGetValue<string>(out var s) ? (s.Length == 0 ? new JsonObject() : JsonNode.Parse(s)) : c["function"]!["arguments"] ?? new JsonObject(); }
            catch (JsonException) { arguments = null; }
            if (arguments is not JsonObject o) return (null, $"the arguments of \"{name}\" are not a JSON object.");
            calls.Add(new Call(name, o.DeepClone().AsObject()));
        }

        return (new Message(role, text.Trim(), calls), null);
    }

    private static string Title(string prompt)
    {
        var line = prompt.ReplaceLineEndings(" ");
        return line.Length <= 100 ? line : line[..99] + "…";
    }

    private static string Slug(string name)
    {
        var slug = new string([.. name.Take(40).Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '-')]);
        return slug.Length == 0 ? "argument" : slug;
    }

    private static string JsonPath(string name) => name.Length > 0 && !char.IsAsciiDigit(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
        ? "$." + name
        : $"$['{name.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal)}']";
}
