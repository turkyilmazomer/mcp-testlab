using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Cli.Remote;
using McpSentinel.Orchestration;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Diagnostics;

namespace McpSentinel.Cli;

/// <summary>
/// <c>sentinel serve --stdio</c> (ADR-013, docs/SERVE-PROTOCOL.md): the local protocol the VS Code extension speaks —
/// JSON-RPC 2.0 framed like LSP (<c>Content-Length</c>, empty line, UTF-8 JSON). Version 1. Stdout carries protocol
/// messages only; every command's own output is captured and returned. Requests are served one at a time, in order.
/// </summary>
public static class ServeProtocol
{
    public const string Version = "1";

    private static readonly string[] Methods = ["initialize", "shutdown", "document/validate", "project/describe", "schemas/get", "server/discover", "cli/execute"];

    private static readonly Dictionary<string, string> SchemaFiles = new(StringComparer.Ordinal)
    {
        ["Scenario"] = "scenario.schema.json", ["Project"] = "project.schema.json", ["QualityGatePolicy"] = "quality-gate-policy.schema.json",
        ["JudgeRubric"] = "judge-rubric.schema.json", ["DatasetManifest"] = "dataset-manifest.schema.json",
    };

    public static async Task<int> RunAsync(Stream input, Stream output, CliHost host, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var message = await ReadAsync(input, ct).ConfigureAwait(false);
            if (message is null) return ExitCodes.Passed;   // the editor closed the pipe
            if (message["id"] is not { } id)
            {
                if (message["method"]?.GetValue<string>() == "exit") return ExitCodes.Passed;
                continue;   // notifications from the client are not used in version 1
            }

            var method = message["method"]?.GetValue<string>() ?? "";
            JsonObject response;
            try
            {
                var result = await DispatchAsync(method, message["params"] as JsonObject ?? [], host, ct).ConfigureAwait(false);
                response = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result };
            }
            catch (ProtocolError e)
            {
                response = Error(id, e.Code, e.Message);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                response = Error(id, -32603, e.Message);
            }

            await WriteAsync(output, response, ct).ConfigureAwait(false);
            if (method == "shutdown") return ExitCodes.Passed;
        }

        return ExitCodes.Cancelled;
    }

    private static async Task<JsonNode?> DispatchAsync(string method, JsonObject p, CliHost host, CancellationToken ct) => method switch
    {
        "initialize" => new JsonObject
        {
            ["protocolVersion"] = Version, ["engineVersion"] = RunCoordinator.EngineVersion, ["methods"] = new JsonArray([.. Methods.Select(m => (JsonNode)m)]),
        },
        "shutdown" => null,
        "document/validate" => Validate(Text(p, "text"), p["path"]?.GetValue<string>() ?? "document"),
        "project/describe" => Describe(Text(p, "projectFile")),
        "schemas/get" => SchemaFiles.TryGetValue(Text(p, "kind"), out var file)
            ? JsonValue.Create(DocumentLoader.GetSchemaText(file))
            : throw new ProtocolError(-32602, $"No schema for kind '{p["kind"]}': one of {string.Join(", ", SchemaFiles.Keys)}."),
        "server/discover" => await DiscoverAsync(Text(p, "projectFile"), Text(p, "server"), p["environment"]?.GetValue<string>(), host, ct).ConfigureAwait(false),
        "cli/execute" => await ExecuteAsync(p, host, ct).ConfigureAwait(false),
        _ => throw new ProtocolError(-32601, $"Unknown method '{method}'."),
    };

    /// <summary>The engine's own loader for the document's kind: schema, semantic rules and positions, as the CLI validates.</summary>
    private static JsonObject Validate(string text, string path)
    {
        var kind = DocumentLoader.DetectKind(text);
        IReadOnlyList<ValidationIssue> issues = kind switch
        {
            "Scenario" => DocumentLoader.LoadScenario(text, path).Issues,
            "Project" => DocumentLoader.LoadProject(text, path).Issues,
            "QualityGatePolicy" => DocumentLoader.LoadQualityGatePolicy(text, path).Issues,
            "JudgeRubric" => DocumentLoader.LoadJudgeRubric(text, path).Issues,
            "DatasetManifest" => DocumentLoader.LoadDatasetManifest(text, path).Issues,
            null => DocumentLoader.LoadScenario(text, path).Issues is { Count: > 0 } syntax
                ? syntax
                : [new ValidationIssue("unknown-kind", IssueSeverity.Error, "The document has no 'kind'.")],
            _ => [new ValidationIssue("unknown-kind", IssueSeverity.Error, $"Unknown kind '{kind}'.")],
        };
        return new JsonObject
        {
            ["kind"] = kind,
            ["issues"] = new JsonArray([.. issues.Select(i => (JsonNode)new JsonObject
            {
                ["severity"] = i.Severity == IssueSeverity.Error ? "error" : "warning", ["code"] = i.Code, ["message"] = i.Message,
                ["path"] = i.Path.Length == 0 ? null : i.Path, ["line"] = i.Line, ["column"] = i.Column,
            })]),
        };
    }

    private static JsonObject Describe(string projectFile)
    {
        var loaded = DocumentLoader.LoadProject(File.ReadAllText(projectFile), projectFile);
        if (!loaded.Succeeded) throw new ProtocolError(-32602, $"{projectFile} does not load: {string.Join("; ", loaded.Errors.Take(3))}");
        var document = loaded.Value!.Document;
        return new JsonObject
        {
            ["project"] = document.Metadata?.Project,
            ["servers"] = new JsonArray([.. document.Servers.Select(s => (JsonNode)new JsonObject
            {
                ["key"] = s.Key, ["environments"] = new JsonArray([.. s.Environments.Keys.Order(StringComparer.Ordinal).Select(e => (JsonNode)e)]),
            })]),
        };
    }

    /// <summary>The CLI's discover with its masked JSON output: tools, conformance failures and lint, or why it could not connect.</summary>
    private static async Task<JsonObject> DiscoverAsync(string projectFile, string server, string? environment, CliHost host, CancellationToken ct)
    {
        var file = Path.Combine(Path.GetTempPath(), $"sentinel-discover-{Guid.NewGuid():N}.json");
        try
        {
            string[] args = ["discover", "--project", projectFile, "--server", server, "--out", file, .. environment is null ? Array.Empty<string>() : ["--env", environment]];
            var (code, stdout, stderr) = await InvokeAsync(args, host, ct).ConfigureAwait(false);
            var connection = stdout.Split('\n').FirstOrDefault(l => l.StartsWith("Connection: FAILED", StringComparison.Ordinal))?.Trim();
            var result = new JsonObject { ["server"] = server, ["environment"] = environment ?? "", ["catalogHash"] = null, ["tools"] = new JsonArray(), ["findings"] = new JsonArray() };
            if (!File.Exists(file))
            {
                result["error"] = (stderr.Trim().Length > 0 ? stderr.Trim() : stdout.Trim()) is { Length: > 0 } text ? text : $"discover exited with {code}";
                return result;
            }

            var json = JsonNode.Parse(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false))!;
            result["error"] = connection;
            if (json["discovery"] is JsonObject discovery)
            {
                result["catalogHash"] = discovery["catalogHash"]?.DeepClone();
                result["tools"] = new JsonArray([.. (discovery["tools"] as JsonArray ?? []).Select(t => (JsonNode)new JsonObject
                {
                    ["name"] = t?["name"]?.DeepClone(), ["title"] = t?["title"]?.DeepClone(), ["description"] = t?["description"]?.DeepClone(),
                    ["readOnly"] = t?["annotations"]?["readOnlyHint"]?.GetValue<bool>() == true,
                    ["destructive"] = t?["annotations"]?["destructiveHint"]?.GetValue<bool>() == true,
                })]);
            }

            var findings = new JsonArray();
            foreach (var rule in json["rules"] as JsonArray ?? [])
                if (rule?["outcome"]?.GetValue<string>() == "failed")
                    findings.Add(new JsonObject { ["severity"] = Severity(rule["level"]), ["code"] = rule["ruleId"]?.DeepClone(), ["message"] = rule["message"]?.DeepClone() });
            foreach (var lint in json["lint"] as JsonArray ?? [])
                findings.Add(new JsonObject
                {
                    ["severity"] = Severity(lint?["level"]), ["code"] = lint?["ruleId"]?.DeepClone(), ["message"] = $"{lint?["tool"]}: {lint?["message"]}",
                });
            result["findings"] = findings;
            return result;
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static string Severity(JsonNode? level) => level?.GetValue<string>() == "error" ? "error" : "warning";

    /// <summary>
    /// A CLI command with its output captured. <c>env</c> applies to this command only (e.g. the platform token from the
    /// editor's keychain); the engine's own environment is not changed.
    /// </summary>
    private static async Task<JsonObject> ExecuteAsync(JsonObject p, CliHost host, CancellationToken ct)
    {
        var args = (p["args"] as JsonArray ?? throw new ProtocolError(-32602, "args (an array of strings) is required.")).Select(a => a?.GetValue<string>() ?? "").ToArray();
        if (args.Length == 0 || args[0] == "serve") throw new ProtocolError(-32602, "args names a CLI command other than serve.");
        var env = (p["env"] as JsonObject ?? []).ToDictionary(kv => kv.Key, kv => kv.Value?.GetValue<string>(), StringComparer.Ordinal);
        // Standard input is the protocol's own stream here: a command run for the editor never asks a question and
        // never colors its text, whatever the process was started on.
        var scoped = new CliHost
        {
            Environment = env.Count == 0 ? host.Environment : name => env.TryGetValue(name, out var value) ? value : host.Environment(name),
            PlatformHandler = host.PlatformHandler, PollInterval = host.PollInterval, OAuthHandler = host.OAuthHandler, OpenBrowser = host.OpenBrowser,
            OAuthDelay = host.OAuthDelay, PlatformLogins = host.PlatformLogins, Choose = null, Ask = null, AskSecret = null, Input = TextReader.Null,
            Color = false, TerminalWidth = 0, InPlaceProgress = false,
        };
        var (code, stdout, stderr) = await InvokeAsync(args, scoped, ct).ConfigureAwait(false);
        return new JsonObject { ["exitCode"] = code, ["stdout"] = stdout, ["stderr"] = stderr };
    }

    private static async Task<(int Code, string Stdout, string Stderr)> InvokeAsync(string[] args, CliHost host, CancellationToken ct)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = await SentinelCli.InvokeAsync(args, stdout, stderr, host, ct).ConfigureAwait(false);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private static string Text(JsonObject p, string name) =>
        p[name] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : throw new ProtocolError(-32602, $"'{name}' (a string) is required.");

    private static JsonObject Error(JsonNode id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

    // ---- framing ---------------------------------------------------------------------------------------------------

    /// <summary>One message, or null at end of input. Headers end with an empty line; Content-Length counts UTF-8 bytes.</summary>
    internal static async Task<JsonObject?> ReadAsync(Stream input, CancellationToken ct)
    {
        int? length = null;
        for (;;)
        {
            var line = await ReadLineAsync(input, ct).ConfigureAwait(false);
            if (line is null) return null;
            if (line.Length == 0)
            {
                if (length is null) throw new InvalidDataException("A frame without Content-Length.");
                break;
            }

            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                length = int.Parse(line["Content-Length:".Length..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
        }

        if (length is < 0 or > 64 * 1024 * 1024) throw new InvalidDataException($"Frame length {length} is out of range.");
        var body = new byte[length!.Value];
        await input.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        return JsonNode.Parse(body) as JsonObject ?? throw new InvalidDataException("A frame that is not a JSON object.");
    }

    private static async Task<string?> ReadLineAsync(Stream input, CancellationToken ct)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        for (;;)
        {
            if (await input.ReadAsync(one, ct).ConfigureAwait(false) == 0) return bytes.Count == 0 ? null : Encoding.ASCII.GetString([.. bytes]);
            if (one[0] == (byte)'\n') return Encoding.ASCII.GetString([.. bytes]).TrimEnd('\r');
            bytes.Add(one[0]);
        }
    }

    internal static async Task WriteAsync(Stream output, JsonNode message, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(message.ToJsonString());
        var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        await output.WriteAsync(header, ct).ConfigureAwait(false);
        await output.WriteAsync(body, ct).ConfigureAwait(false);
        await output.FlushAsync(ct).ConfigureAwait(false);
    }

    private sealed class ProtocolError(int code, string message) : Exception(message)
    {
        public int Code { get; } = code;
    }
}
