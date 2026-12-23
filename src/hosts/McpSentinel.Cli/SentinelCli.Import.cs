using System.CommandLine;
using McpSentinel.Cli.Remote;
using McpSentinel.Evaluation.Generation;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Yaml;

namespace McpSentinel.Cli;

public static partial class SentinelCli
{
    // ------------------------------------------------------------------ import-conversation
    private static Command ImportConversationCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var file = new Argument<string>("file") { Description = "JSON file with the conversation: the 'messages' array of the OpenAI chat-completions format, alone or in an object." };
        var project = ProjectOption();
        var server = new Option<string?>("--server") { Description = "Server key from sentinel.yaml (default: the project's only server)." };
        var turn = new Option<int?>("--turn") { Description = "The user message to test, counted from 1 (default: the last one the assistant answered with a tool call)." };
        var key = new Option<string?>("--key") { Description = "Key of the scenario (default: from the content of the conversation)." };
        var outDir = new Option<string>("--out") { Description = "Where the draft is written. An existing file is never overwritten.", DefaultValueFactory = _ => "generated" };
        var command = new Command("import-conversation", "Make a scenario draft from a conversation with an assistant. Every expectation is unconfirmed.") { file, project, server, turn, key, outDir };
        command.SetAction(async (parse, ct) => await Guard(error, async () =>
        {
            var loaded = LoadProject(parse.GetValue(project), error);
            if (loaded is null) return ExitCodes.InvalidInput;
            var serverKey = ResolveServerKey(loaded, parse.GetValue(server), "sentinel import-conversation", host, error);
            if (serverKey is null) return ExitCodes.InvalidInput;

            var source = parse.GetValue(file)!;
            var draft = ConversationImport.Draft(await File.ReadAllTextAsync(source, ct).ConfigureAwait(false), serverKey, parse.GetValue(turn), parse.GetValue(key), DateTimeOffset.UtcNow);
            if (draft.Document is not { } document)
            {
                Fail(error, "NOT_A_CONVERSATION", $"{source}: {draft.Error}", fix: "export the 'messages' the assistant was called with; the format is described in docs/SCENARIO-FORMAT.md, §12.5.");
                return ExitCodes.InvalidInput;
            }

            var yaml = YamlWriter.Write(document, "DRAFT made by `sentinel import-conversation` from what an assistant did.\nEvery expectation is unconfirmed: decide whether it was right, fix it, then set confirmed: true.");
            var name = document["metadata"]!["key"]!.GetValue<string>();
            var check = DocumentLoader.LoadScenario(yaml, name);
            if (!check.Succeeded)
            {
                foreach (var i in check.Errors) error.WriteLine($"{name}: error {i.Code}: {i.Message} {i.Path}");
                return ExitCodes.InvalidInput;
            }

            var directory = parse.GetValue(outDir)!;
            var path = Path.Combine(directory, name + ".yaml");
            if (File.Exists(path))
            {
                Fail(error, "FILE_EXISTS", $"{path} exists and is not overwritten.", fix: "remove it, or choose another --key or --out.");
                return ExitCodes.InvalidInput;
            }

            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(path, yaml, ct).ConfigureAwait(false);
            output.WriteLine($"Draft written: {path} (user message {draft.Turn}, {document["spec"]!["assertions"]!.AsArray().Count} unconfirmed expectation(s))");
            if (draft.Turns!.Where(t => t != draft.Turn).ToList() is { Count: > 0 } others)
                output.WriteLine($"  note: the assistant also called tools after user message {string.Join(", ", others)}; draft those with --turn.");
            foreach (var n in draft.Notes!) output.WriteLine($"  note: {n}");
            output.WriteLine("  note: the draft contains what was said. Remove personal data before you share or commit it.");
            return ExitCodes.Passed;
        }).ConfigureAwait(false));
        return command;
    }
}
