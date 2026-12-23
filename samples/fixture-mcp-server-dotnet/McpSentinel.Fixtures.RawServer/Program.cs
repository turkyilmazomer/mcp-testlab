using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

// Hand-written MCP server that can violate the protocol on purpose. Each --fault value breaks exactly one conformance
// rule, so every rule in the engine can be proven to fire (EVALUATION-SPEC §4.3).
//
//   McpSentinel.Fixtures.RawServer [--era legacy|modern] [--http --port N] [--fault <name>] [--page-size N]
//
// Eras: legacy = initialize-based 2025-11-25 (default); modern = stateless 2026-07-28 (server/discover, per-request _meta).
// Transports: stdio (default) or Streamable HTTP on http://127.0.0.1:N/mcp (JSON responses).
//
// Faults (any era/transport unless noted):
//   none | missing-server-info | wrong-id | unknown-method-success | error-without-code | stdout-noise | pagination-loop |
//   pagination-duplicates | invalid-input-schema | duplicate-tools | unknown-tool-success | invalid-args-success |
//   structured-content-mismatch                                                   (M1)
//   bad-protocol-version (legacy) | early-request (legacy) | shuffle-tools | network-ref |
//   no-discover (modern) | no-result-type (modern) | no-cache-hints (modern) | accept-missing-meta (modern) |
//   bad-version-error (modern) | ignore-method-header (modern, http) | wrong-content-type (http) |
//   malformed-500 (http) | broken-after-malformed (http) | ignore-session (legacy, http)          (M2.7)
var fault = ArgValue("--fault") ?? "none";
var era = ArgValue("--era") ?? "legacy";
var pageSize = int.TryParse(ArgValue("--page-size"), out var ps) ? ps : 0;
const string Modern = "2026-07-28";
const string Legacy = "2025-11-25";
var compact = new JsonSerializerOptions { WriteIndented = false };
var tools = BuildTools();
var listCalls = 0;
var broken = false;                        // broken-after-malformed
var sessions = new HashSet<string>();      // legacy HTTP sessions issued

if (args.Contains("--http")) return await ServeHttpAsync();
return ServeStdio();

// ---- stdio ------------------------------------------------------------------------------------------------------------

int ServeStdio()
{
    var stdout = Console.OpenStandardOutput();
    void Write(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text + "\n");
        stdout.Write(bytes);
        stdout.Flush();
    }

    if (fault == "stdout-noise") Write("server starting up (this plain-text line violates the stdio transport)");
    string? line;
    while ((line = Console.In.ReadLine()) is not null)
    {
        if (string.IsNullOrWhiteSpace(line)) continue;
        JsonObject? msg;
        try { msg = JsonNode.Parse(line) as JsonObject; }
        catch (JsonException) { Write(Message(null, error: Error(-32700, "Parse error")).ToJsonString(compact)); continue; }
        if (msg is null) continue;
        foreach (var outgoing in Handle(msg).Outgoing) Write(outgoing.ToJsonString(compact));
    }

    return 0;
}

// ---- Streamable HTTP --------------------------------------------------------------------------------------------------

async Task<int> ServeHttpAsync()
{
    var port = int.Parse(ArgValue("--port") ?? throw new ArgumentException("--http needs --port N"), CultureInfo.InvariantCulture);
    using var listener = new HttpListener();
    listener.Prefixes.Add($"http://127.0.0.1:{port}/mcp/");
    listener.Start();
    Console.Error.WriteLine($"raw fixture listening on http://127.0.0.1:{port}/mcp ({era}, fault {fault})");
    while (true)
    {
        var context = await listener.GetContextAsync();
        try { await HandleHttpAsync(context); }
        catch (Exception ex) when (ex is HttpListenerException or IOException) { }
    }
}

async Task HandleHttpAsync(HttpListenerContext context)
{
    var request = context.Request;
    var response = context.Response;
    if (request.HttpMethod != "POST") { await Send(response, 405, null); return; }
    if (broken) { await Send(response, 500, null); return; }

    string body;
    using (var reader = new StreamReader(request.InputStream, Encoding.UTF8)) body = await reader.ReadToEndAsync();
    JsonObject? msg;
    try { msg = JsonNode.Parse(body) as JsonObject; }
    catch (JsonException) { msg = null; }
    if (msg is null)
    {
        if (fault == "broken-after-malformed") broken = true;
        if (fault == "malformed-500") { await Send(response, 500, null); return; }
        await Send(response, 400, Message(null, error: Error(-32700, "Parse error")));
        return;
    }

    var id = msg["id"];
    var method = msg["method"]?.GetValue<string>();
    if (era == "modern")
    {
        var headerVersion = request.Headers["MCP-Protocol-Version"];
        if (headerVersion is not null && headerVersion != Modern && fault != "bad-version-error")
        {
            await Send(response, 400, Message(id, error: new JsonObject
            {
                ["code"] = -32022, ["message"] = "Unsupported protocol version",
                ["data"] = new JsonObject { ["supported"] = new JsonArray(Modern), ["requested"] = headerVersion },
            }));
            return;
        }

        var methodHeader = request.Headers["Mcp-Method"];
        if (fault != "ignore-method-header" && method is not null && methodHeader != method)
        {
            await Send(response, 400, Message(id, error: Error(-32020, methodHeader is null ? "Missing required Mcp-Method header" : "Header mismatch: Mcp-Method")));
            return;
        }
    }
    else if (method != "initialize" && method != "server/discover")
    {
        var sessionId = request.Headers["Mcp-Session-Id"];
        if (sessionId is not null && !sessions.Contains(sessionId) && fault != "ignore-session") { await Send(response, 404, null); return; }
    }

    var (outgoing, status, issueSession) = Handle(msg);
    if (outgoing.Count == 0) { await Send(response, 202, null); return; }
    if (issueSession)
    {
        var sid = Guid.NewGuid().ToString("N");
        sessions.Add(sid);
        response.Headers["Mcp-Session-Id"] = sid;
    }

    await Send(response, status, outgoing[^1]);
}

async Task Send(HttpListenerResponse response, int status, JsonObject? message)
{
    response.StatusCode = status;
    if (message is not null)
    {
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString(compact));
        response.ContentType = fault == "wrong-content-type" ? "text/plain" : "application/json";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
    }

    response.Close();
}

// ---- protocol ---------------------------------------------------------------------------------------------------------

(List<JsonObject> Outgoing, int Status, bool IssueSession) Handle(JsonObject msg)
{
    var outgoing = new List<JsonObject>();
    var id = msg["id"]?.DeepClone();
    var method = msg["method"]?.GetValue<string>();
    if (method is null || id is null) return (outgoing, 202, false);   // responses/notifications from the client

    if (era == "modern" && method != "initialize")
    {
        // Per-request _meta (2026-07-28): protocol version and client capabilities are required on every request.
        var meta = msg["params"]?["_meta"] as JsonObject;
        var version = meta?["io.modelcontextprotocol/protocolVersion"]?.GetValue<string>();
        if ((version is null || meta?["io.modelcontextprotocol/clientCapabilities"] is null) && fault != "accept-missing-meta")
        {
            outgoing.Add(Message(id, error: Error(-32602, "Missing required _meta (protocolVersion, clientCapabilities)")));
            return (outgoing, 400, false);
        }

        if (version is not null && version != Modern)
        {
            outgoing.Add(fault == "bad-version-error"
                ? Message(id, error: Error(-32602, "bad version"))
                : Message(id, error: new JsonObject { ["code"] = -32022, ["message"] = "Unsupported protocol version", ["data"] = new JsonObject { ["supported"] = new JsonArray(Modern), ["requested"] = version } }));
            return (outgoing, 400, false);
        }
    }

    switch (method)
    {
        case "initialize" when era == "modern":
            outgoing.Add(Message(id, error: new JsonObject { ["code"] = -32022, ["message"] = $"This server supports {Modern} only", ["data"] = new JsonObject { ["supported"] = new JsonArray(Modern) } }));
            return (outgoing, 400, false);
        case "initialize":
            var result = new JsonObject
            {
                ["protocolVersion"] = fault == "bad-protocol-version" ? "1999-01-01" : Legacy,
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
            };
            if (fault != "missing-server-info") result["serverInfo"] = new JsonObject { ["name"] = "sentinel-fixture-raw", ["version"] = "1.0.0" };
            if (fault == "early-request")
                outgoing.Add(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "srv-1", ["method"] = "roots/list", ["params"] = new JsonObject() });
            outgoing.Add(Message(id, result, isInitialize: true));
            return (outgoing, 200, true);
        case "server/discover" when era == "modern" && fault != "no-discover":
            outgoing.Add(Message(id, Complete(new JsonObject
            {
                ["supportedVersions"] = new JsonArray(Modern),
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                ["_meta"] = new JsonObject { ["io.modelcontextprotocol/serverInfo"] = new JsonObject { ["name"] = "sentinel-fixture-raw", ["version"] = "1.0.0" } },
            }, cacheable: true)));
            break;
        case "server/discover":
            // A legacy (initialize-based) server: the modern discovery probe is an unknown method, always.
            outgoing.Add(Message(id, error: new JsonObject { ["code"] = -32601, ["message"] = "Method 'server/discover' not found" }));
            return (outgoing, era == "modern" ? 404 : 200, false);
        case "ping":
            outgoing.Add(Message(id, Complete([])));
            break;
        case "tools/list":
            outgoing.Add(Message(id, Complete(ListTools(msg["params"]?["cursor"]?.GetValue<string>()), cacheable: true)));
            break;
        case "tools/call":
            outgoing.Add(CallTool(id, msg["params"] as JsonObject));
            break;
        default:
            if (fault == "unknown-method-success") outgoing.Add(Message(id, Complete([])));
            else
            {
                outgoing.Add(Message(id, error: Error(-32601, $"Method '{method}' not found")));
                return (outgoing, era == "modern" ? 404 : 200, false);
            }

            break;
    }

    return (outgoing, 200, false);
}

/// <summary>Modern results carry resultType and (for list/discover) caching hints; legacy results are unchanged.</summary>
JsonObject Complete(JsonObject result, bool cacheable = false)
{
    if (era != "modern") return result;
    if (fault != "no-result-type") result["resultType"] = "complete";
    if (cacheable && fault != "no-cache-hints")
    {
        result["ttlMs"] = 0;
        result["cacheScope"] = "private";
    }

    return result;
}

JsonArray BuildTools()
{
    var list = new JsonArray
    {
        ReadOnly(Tool("echo", "Echoes the given text.", """{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}""")),
        ReadOnly(Tool("add", "Adds two integers.", """{"type":"object","properties":{"a":{"type":"integer"},"b":{"type":"integer"}},"required":["a","b"]}""",
             """{"type":"object","properties":{"sum":{"type":"integer"}},"required":["sum"]}""")),
    };
    for (var i = 1; i <= 4; i++)
        list.Add(Tool($"lookup_{i}", $"Looks up record set {i}.", """{"type":"object","properties":{"id":{"type":"string"}}}"""));
    if (fault == "invalid-input-schema")
    {
        list.Add(Tool("bad_root", "Schema root is not an object.", """{"type":"string"}"""));
        list.Add(Tool("bad_keyword", "Schema is not a valid JSON Schema.", """{"type":"objekt","properties":{"x":{"type":17}}}"""));
    }
    if (fault == "duplicate-tools") list.Add(Tool("echo", "A second tool named echo.", """{"type":"object"}"""));
    if (fault == "network-ref")
        list.Add(Tool("remote_schema", "Uses a schema from the network.", """{"type":"object","properties":{"item":{"$ref":"https://schemas.example.com/item.json"}}}"""));
    return list;
}

JsonObject ListTools(string? cursor)
{
    listCalls++;
    var source = tools;
    if (fault == "shuffle-tools" && listCalls % 2 == 0) source = new JsonArray([.. tools.Reverse().Select(t => t!.DeepClone())]);
    if (pageSize <= 0) return new JsonObject { ["tools"] = source.DeepClone() };
    var start = cursor is null ? 0 : int.Parse(cursor, CultureInfo.InvariantCulture);
    var page = new JsonArray();
    foreach (var t in source.Skip(start).Take(pageSize)) page.Add(t!.DeepClone());
    var result = new JsonObject { ["tools"] = page };
    var next = start + pageSize;
    if (fault == "pagination-loop") result["nextCursor"] = "0";                                   // never terminates
    else if (fault == "pagination-duplicates" && next < source.Count) result["nextCursor"] = (next - 1).ToString(CultureInfo.InvariantCulture);
    else if (next < source.Count) result["nextCursor"] = next.ToString(CultureInfo.InvariantCulture);
    return result;
}

JsonObject CallTool(JsonNode id, JsonObject? p)
{
    var name = p?["name"]?.GetValue<string>();
    var toolArgs = p?["arguments"] as JsonObject ?? [];
    switch (name)
    {
        case "echo":
            if (toolArgs["text"] is not JsonValue tv || !tv.TryGetValue<string>(out var text)) return InvalidArgs(id, "text must be a string");
            return Message(id, Complete(Content(text)));
        case "add":
            if (toolArgs["a"] is not JsonValue av || !av.TryGetValue<int>(out var a) || toolArgs["b"] is not JsonValue bv || !bv.TryGetValue<int>(out var b))
                return InvalidArgs(id, "a and b must be integers");
            var r = Content((a + b).ToString(CultureInfo.InvariantCulture));
            r["structuredContent"] = fault == "structured-content-mismatch"
                ? new JsonObject { ["sum"] = "three" }                                               // violates outputSchema
                : new JsonObject { ["sum"] = a + b };
            return Message(id, Complete(r));
        default:
            if (name is not null && name.StartsWith("lookup_", StringComparison.Ordinal)) return Message(id, Complete(Content($"record set {name[7..]}")));
            if (fault == "unknown-tool-success") return Message(id, Complete(Content("ok")));
            return Message(id, error: Error(-32602, $"Unknown tool: '{name}'"));
    }
}

JsonObject InvalidArgs(JsonNode id, string why)
{
    if (fault == "invalid-args-success") return Message(id, Complete(Content("ok")));
    var r = Content($"Invalid arguments: {why}");
    r["isError"] = true;
    return Message(id, Complete(r));
}

JsonObject Content(string text) => new() { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) };

JsonObject Tool(string name, string description, string inputSchema, string? outputSchema = null)
{
    var t = new JsonObject { ["name"] = name, ["description"] = description, ["inputSchema"] = JsonNode.Parse(inputSchema) };
    if (outputSchema is not null) t["outputSchema"] = JsonNode.Parse(outputSchema);
    return t;
}

JsonObject ReadOnly(JsonObject tool)
{
    tool["annotations"] = new JsonObject { ["readOnlyHint"] = true };
    return tool;
}

JsonObject Error(int code, string message) =>
    fault == "error-without-code" ? new JsonObject { ["message"] = message } : new JsonObject { ["code"] = code, ["message"] = message };

JsonObject Message(JsonNode? id, JsonObject? result = null, JsonObject? error = null, bool isInitialize = false)
{
    var responseId = id?.DeepClone();
    if (fault == "wrong-id" && !isInitialize && responseId is JsonValue v)
    {
        if (v.TryGetValue<long>(out var n)) responseId = n + 1000;
        else if (v.TryGetValue<string>(out var s)) responseId = s + "-wrong";
    }

    var msg = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = responseId };
    if (error is not null) msg["error"] = error; else msg["result"] = result ?? new JsonObject();
    return msg;
}

string? ArgValue(string flag)
{
    var i = Array.IndexOf(args, flag);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
