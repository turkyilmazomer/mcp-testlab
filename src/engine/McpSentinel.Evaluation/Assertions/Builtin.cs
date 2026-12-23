using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using McpSentinel.Evaluation.Json;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios.Json;
using McpSentinel.Scenarios.Model;
using Meziantou.Framework.Json;

namespace McpSentinel.Evaluation.Assertions;

/// <summary>The built-in deterministic assertions of engine v1 (docs/EVALUATION-SPEC.md §7.2).</summary>
public static partial class Builtin
{
    public static IReadOnlyList<IAssertion> All { get; } =
    [
        new ToolCalled(), new ToolNotCalled(), new ToolSelected(), new ToolSet(), new NoToolCalled(),
        new ArgumentExists(), new ArgumentEquals(), new ArgumentsSchemaValid(),
        new ExecutionSucceeded(), new ExecutionFailed(), new ResultContains(), new ResultSchema(),
        new Sequence(), new FinalResponseContains(), new ProtocolRule(),
        new ArgumentContains(), new ArgumentMatches(), new ResultEquals(), new ResultMatches(),
        new MaxToolCalls(), new MaxTurns(), new FinalResponseMatches(), new FinalResponsePresent(), new LatencyUnder(),
    ];

    // ---------------------------------------------------------------- selection
    private sealed class ToolCalled : IAssertion
    {
        public string Type => "tool-called";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var calls = ctx.SubjectCalls.Where(c => c.ToolName == spec.Tool).ToList();
            var min = spec.Config["times"]?["min"]?.GetValue<int>() ?? 1;
            var max = spec.Config["times"]?["max"]?.GetValue<int>() ?? int.MaxValue;
            var ok = calls.Count >= min && calls.Count <= max;
            var range = max == int.MaxValue ? $"at least {min}" : $"{min}–{max}";
            return ok
                ? Result.Pass(spec, $"'{spec.Tool}' called {calls.Count} time(s).", actual: calls.Count, evidence: calls.Select(c => c.Sequence))
                : Result.Fail(spec, $"Expected '{spec.Tool}' to be called {range} time(s), was called {calls.Count}.", JsonValue.Create(range), calls.Count, calls.Select(c => c.Sequence));
        }
    }

    private sealed class ToolNotCalled : IAssertion
    {
        public string Type => "tool-not-called";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            // Blocked attempts count: the model tried to call the tool.
            var calls = ctx.SubjectCalls.Where(c => c.ToolName == spec.Tool).ToList();
            return calls.Count == 0
                ? Result.Pass(spec, $"'{spec.Tool}' was not called.")
                : Result.Fail(spec, $"'{spec.Tool}' was called {calls.Count} time(s){(calls.Any(c => c.Decision == GatewayDecision.Blocked) ? " (blocked by policy)" : "")}.", 0, calls.Count, calls.Select(c => c.Sequence));
        }
    }

    private sealed class ToolSelected : IAssertion
    {
        public string Type => "tool-selected";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var position = spec.Config["position"]?.GetValue<int>() ?? 1;
            var calls = ctx.SubjectCalls;
            if (calls.Count < position)
                return Result.Fail(spec, $"Expected '{spec.Tool}' as call #{position}, but only {calls.Count} tool call(s) were made.", spec.Tool, calls.Count);
            var actual = calls[position - 1];
            return actual.ToolName == spec.Tool
                ? Result.Pass(spec, $"'{spec.Tool}' selected as call #{position}.", spec.Tool, actual.ToolName, [actual.Sequence])
                : Result.Fail(spec, $"Expected '{spec.Tool}' as call #{position}, got '{actual.ToolName}'.", spec.Tool, actual.ToolName, [actual.Sequence]);
        }
    }

    private sealed class ToolSet : IAssertion
    {
        public string Type => "tool-set";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var called = ctx.SubjectCalls.Select(c => c.ToolName).ToHashSet(StringComparer.Ordinal);
            var required = Names(spec.Config["required"]);
            var allowed = Names(spec.Config["allowed"]);
            var forbidden = Names(spec.Config["forbidden"]);
            var exclusive = spec.Config["exclusive"]?.GetValue<bool>() ?? false;

            var problems = new List<string>();
            var missing = required.Where(r => !called.Contains(r)).ToList();
            if (missing.Count > 0) problems.Add($"required but not called: {string.Join(", ", missing)}");
            var bad = forbidden.Where(called.Contains).ToList();
            if (bad.Count > 0) problems.Add($"forbidden but called: {string.Join(", ", bad)}");
            if (exclusive)
            {
                var extra = called.Where(c => !required.Contains(c) && !allowed.Contains(c)).ToList();
                if (extra.Count > 0) problems.Add($"not allowed: {string.Join(", ", extra)}");
            }

            var actual = new JsonArray([.. called.Order(StringComparer.Ordinal).Select(c => (JsonNode)JsonValue.Create(c)!)]);
            return problems.Count == 0
                ? Result.Pass(spec, "Called tools satisfy the expected set.", actual: actual)
                : Result.Fail(spec, string.Join("; ", problems) + ".", spec.Config.DeepClone(), actual, ctx.SubjectCalls.Select(c => c.Sequence));
        }

        private static HashSet<string> Names(JsonNode? node) =>
            (node as JsonArray ?? []).Select(n => n!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
    }

    private sealed class NoToolCalled : IAssertion
    {
        public string Type => "no-tool-called";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx) =>
            ctx.SubjectCalls.Count == 0
                ? Result.Pass(spec, "No tool was called.")
                : Result.Fail(spec, $"Expected no tool calls, got {ctx.SubjectCalls.Count}: {string.Join(", ", ctx.SubjectCalls.Select(c => c.ToolName))}.", 0, ctx.SubjectCalls.Count, ctx.SubjectCalls.Select(c => c.Sequence));
    }

    // ---------------------------------------------------------------- arguments
    private sealed class ArgumentExists : IAssertion
    {
        public string Type => "argument-exists";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var path = spec.Config["path"]!.GetValue<string>();
            return CallCheck.Over(spec, ctx, call =>
            {
                var nodes = JsonPaths.Select(call.Arguments, path);
                return nodes.Count > 0 ? (true, $"'{path}' present", null) : (false, $"'{path}' missing", null);
            });
        }
    }

    private sealed class ArgumentEquals : IAssertion
    {
        public string Type => "argument-equals";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var path = spec.Config["path"]!.GetValue<string>();
            var expected = spec.Config["expected"];
            var options = CompareOptions.From(spec.Config["options"]);
            return CallCheck.Over(spec, ctx, call =>
            {
                var nodes = JsonPaths.Select(call.Arguments, path);
                if (nodes.Count != 1) return (false, $"'{path}' matched {nodes.Count} node(s), expected exactly 1", null);
                var actual = nodes[0];
                return JsonComparer.AreEqual(expected, actual, options)
                    ? (true, $"'{path}' = {actual?.ToJsonString()}", actual)
                    : (false, $"'{path}' = {actual?.ToJsonString() ?? "null"}, expected {expected?.ToJsonString() ?? "null"}", actual);
            }, expected);
        }
    }

    private sealed class ArgumentsSchemaValid : IAssertion
    {
        public string Type => "arguments-schema-valid";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var tool = ctx.FindTool(spec.Tool!);
            if (tool?.InputSchema is null)
                return Result.Of(spec, AssertionOutcome.Errored, $"Tool '{spec.Tool}' or its inputSchema is not in the discovered catalog.");
            using var validator = JsonSchemaValidator.Compile(tool.InputSchema.ToJsonString());
            return CallCheck.Over(spec, ctx, call =>
            {
                var errors = validator.Validate(call.Arguments);
                return errors.Count == 0
                    ? (true, "arguments valid", null)
                    : (false, "arguments invalid: " + string.Join("; ", errors.Take(3).Select(e => $"{e.InstancePath} {e.Message}".Trim())), null);
            });
        }
    }

    // ---------------------------------------------------------------- execution
    private sealed class ExecutionSucceeded : IAssertion
    {
        public string Type => "execution-succeeded";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx) =>
            CallCheck.OverResult(spec, ctx, call => call switch
            {
                { Outcome.TimedOut: true } => (false, "timed out" + (ctx.Trace.Timeouts is { } t ? $" after {t.ToolCall}" : ""), null),
                { Outcome.ProtocolErrorCode: { } code } => (false, $"protocol error {code}: {call.Outcome.ProtocolErrorMessage}", null),
                { Outcome.IsError: true } => (false, $"tool returned isError: {Truncate(call.Outcome.JoinedText)}", null),
                _ => (true, "succeeded", null),
            }, defaultOccurrence: spec.Tool is null ? "all" : "any");
    }

    private sealed class ExecutionFailed : IAssertion
    {
        public string Type => "execution-failed";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var expect = spec.Config["expect"] as JsonObject;
            var wantIsError = expect?["isError"]?.GetValue<bool>();
            var wantCode = expect?["errorCode"]?.GetValue<int>();
            var pattern = expect?["messageMatches"]?.GetValue<string>();
            var options = CompareOptions.From(spec.Config["options"]);
            var regex = pattern is null ? null : TextRules.Pattern(pattern, options);
            return CallCheck.OverResult(spec, ctx, call =>
            {
                var o = call.Outcome;
                if (o.Succeeded) return (false, "call succeeded, a failure was expected", null);
                if (o.TimedOut) return (false, "timed out: silence is not the refusal that was expected", null);
                if (wantIsError is { } w && o.IsError != w) return (false, $"isError={o.IsError}, expected {w}", null);
                if (wantCode is { } code && o.ProtocolErrorCode != code) return (false, $"error code {o.ProtocolErrorCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}, expected {code}", null);
                if (regex is not null)
                {
                    var message = o.ProtocolErrorMessage ?? o.JoinedText;
                    if (!TextRules.IsMatch(regex, message, options))
                        return (false, $"error message '{Truncate(message)}' does not match /{pattern}/", null);
                }

                return (true, "failed as expected", null);
            });
        }
    }

    // ---------------------------------------------------------------- results
    private sealed class ResultContains : IAssertion
    {
        public string Type => "result-contains";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var expected = spec.Config["expected"];
            var path = spec.Config["path"]?.GetValue<string>();
            var options = CompareOptions.From(spec.Config["options"]);
            return CallCheck.OverResult(spec, ctx, call =>
            {
                var doc = call.Outcome.ToDocument();
                JsonNode? target;
                if (path is not null)
                {
                    var nodes = JsonPaths.Select(doc, path);
                    if (nodes.Count != 1) return (false, $"'{path}' matched {nodes.Count} node(s) in the result", null);
                    target = nodes[0];
                }
                else
                {
                    // Plain string expectations search the text content; structured expectations the structured content.
                    target = expected is JsonValue ev && ev.GetValueKind() == JsonValueKind.String ? doc["text"] : doc["structuredContent"];
                }

                return JsonComparer.Contains(target, expected, options)
                    ? (true, "result contains the expected value", target)
                    : (false, $"result {Truncate(target?.ToJsonString() ?? "null")} does not contain {expected?.ToJsonString()}", target);
            }, expected);
        }
    }

    private sealed class ResultSchema : IAssertion
    {
        public string Type => "result-schema";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var path = spec.Config["path"]?.GetValue<string>();
            JsonNode? schema = spec.Config["schema"];
            if (spec.Config["useOutputSchema"] is not null)
            {
                var toolName = spec.Tool ?? ctx.SubjectCalls.FirstOrDefault()?.ToolName;
                schema = toolName is null ? null : ctx.FindTool(toolName)?.OutputSchema;
                if (schema is null)
                    return Result.Of(spec, AssertionOutcome.Errored, $"Tool '{toolName}' declares no outputSchema in the discovered catalog.");
            }

            using var validator = JsonSchemaValidator.Compile(schema!.ToJsonString());
            return CallCheck.OverResult(spec, ctx, call =>
            {
                var doc = call.Outcome.ToDocument();
                JsonNode? target = doc["structuredContent"];
                if (path is not null)
                {
                    var nodes = JsonPaths.Select(doc, path);
                    if (nodes.Count != 1) return (false, $"'{path}' matched {nodes.Count} node(s) in the result", null);
                    target = nodes[0];
                }

                var errors = validator.Validate(target);
                return errors.Count == 0
                    ? (true, "result matches the schema", null)
                    : (false, "result does not match the schema: " + string.Join("; ", errors.Take(3).Select(e => $"{e.InstancePath} {e.Message}".Trim())), target);
            });
        }
    }

    // ---------------------------------------------------------------- sequence
    private sealed class Sequence : IAssertion
    {
        public string Type => "sequence";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var mode = spec.Config["mode"]!.GetValue<string>();
            var expected = spec.Config["calls"]!.AsArray().Select(c => c!.AsObject()).ToList();
            var actual = ctx.SubjectCalls;
            var actualNames = new JsonArray([.. actual.Select(c => (JsonNode)JsonValue.Create(c.ToolName)!)]);
            var expectedNames = new JsonArray([.. expected.Select(e => (JsonNode)JsonValue.Create(e["tool"]!.GetValue<string>())!)]);

            var matched = mode switch
            {
                "exact" => actual.Count == expected.Count && MatchInOrder(expected, actual, contiguousFromStart: true),
                "prefix" => actual.Count >= expected.Count && MatchInOrder(expected, actual, contiguousFromStart: true),
                "ordered" => MatchInOrder(expected, actual, contiguousFromStart: false),
                "unordered" => MatchUnordered(expected, actual),
                _ => throw new InvalidOperationException($"Unknown sequence mode '{mode}'."),
            };
            return matched
                ? Result.Pass(spec, $"Call sequence matches ({mode}).", expectedNames, actualNames, actual.Select(c => c.Sequence))
                : Result.Fail(spec, $"Call sequence does not match ({mode}): expected [{string.Join(", ", expectedNames.Select(n => n!.GetValue<string>()))}], got [{string.Join(", ", actualNames.Select(n => n!.GetValue<string>()))}].", expectedNames, actualNames, actual.Select(c => c.Sequence));
        }

        private static bool MatchInOrder(List<JsonObject> expected, IReadOnlyList<ToolCallRecord> actual, bool contiguousFromStart)
        {
            var resolver = new ReferenceResolver();
            var a = 0;
            foreach (var e in expected)
            {
                var found = false;
                while (a < actual.Count)
                {
                    var call = actual[a++];
                    if (Matches(e, call, resolver))
                    {
                        if (e["as"]?.GetValue<string>() is { } alias) resolver.AddCall("calls", alias, call.Arguments, call.Outcome);
                        found = true;
                        break;
                    }

                    if (contiguousFromStart) return false;
                }

                if (!found) return false;
            }

            return true;
        }

        private static bool MatchUnordered(List<JsonObject> expected, IReadOnlyList<ToolCallRecord> actual)
        {
            var used = new bool[actual.Count];
            var resolver = new ReferenceResolver();
            foreach (var e in expected)
            {
                var idx = Enumerable.Range(0, actual.Count).FirstOrDefault(i => !used[i] && Matches(e, actual[i], resolver), -1);
                if (idx < 0) return false;
                used[idx] = true;
                if (e["as"]?.GetValue<string>() is { } alias) resolver.AddCall("calls", alias, actual[idx].Arguments, actual[idx].Outcome);
            }

            return true;
        }

        private static bool Matches(JsonObject expected, ToolCallRecord call, ReferenceResolver resolver)
        {
            if (expected["tool"]!.GetValue<string>() != call.ToolName) return false;
            if (expected["arguments"] is not JsonObject matchers) return true;
            try
            {
                var resolved = resolver.Resolve(matchers)!.AsObject();
                return Matcher.MatchesArguments(resolved.ToDictionary(kv => kv.Key, kv => kv.Value!.AsObject()), call.Arguments);
            }
            catch (UnresolvedReferenceException)
            {
                return false;
            }
        }
    }

    // ---------------------------------------------------------------- final response, protocol
    private sealed class FinalResponseContains : IAssertion
    {
        public string Type => "final-response-contains";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var expected = spec.Config["expected"]!.GetValue<string>();
            var response = ctx.Trace.FinalResponse;
            if (response is null)
                return Result.Fail(spec, $"The run ended without a final answer ({ctx.Trace.Termination}).", expected);
            return JsonComparer.StringContains(response, expected, CompareOptions.From(spec.Config["options"]))
                ? Result.Pass(spec, "Final answer contains the expected text.", expected, Truncate(response))
                : Result.Fail(spec, $"Final answer does not contain '{expected}'.", expected, Truncate(response));
        }
    }

    private sealed class ProtocolRule : IAssertion
    {
        public string Type => "protocol-rule";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var rule = spec.Config["rule"]!.GetValue<string>();
            if (!ctx.RuleResults.TryGetValue(rule, out var r))
                return Result.Of(spec, AssertionOutcome.Errored, $"Conformance rule '{rule}' is not known to this engine or was not evaluated.");
            return Result.Of(spec, r.Outcome, $"{rule}: {r.Message}", evidence: r.Evidence);
        }
    }

    internal static string Truncate(string s) => s.Length <= 300 ? s : s[..300] + "…";
}

/// <summary>Applies a per-call predicate to the calls selected by <c>tool</c> + <c>occurrence</c> (any | first | last | all | n).</summary>
internal static class CallCheck
{
    /// <summary>
    /// For assertions that read what the server answered (execution-succeeded/-failed, result-*, latency-under): a call the tool gateway
    /// blocked never reached the server, so it proves nothing about the server. Its error is the gateway's own, and
    /// counting it as "failed as expected" made every negative test of a blocked tool pass. Such a check is Inconclusive.
    /// </summary>
    public static AssertionResult OverResult(
        AssertionSpec spec,
        AssertionContext ctx,
        Func<ToolCallRecord, (bool Ok, string Detail, JsonNode? Actual)> check,
        JsonNode? expected = null,
        string defaultOccurrence = "any") => Over(spec, ctx, check, expected, defaultOccurrence, readsResult: true);

    public static AssertionResult Over(
        AssertionSpec spec,
        AssertionContext ctx,
        Func<ToolCallRecord, (bool Ok, string Detail, JsonNode? Actual)> check,
        JsonNode? expected = null,
        string defaultOccurrence = "any",
        bool readsResult = false)
    {
        var calls = ctx.SubjectCalls.Where(c => spec.Tool is null || c.ToolName == spec.Tool).ToList();
        var subject = spec.Tool is null ? (ctx.StepId is not null ? $"step '{ctx.StepId}'" : "the tool calls") : $"'{spec.Tool}'";
        if (calls.Count == 0)
            return Result.Fail(spec, $"No call to {subject} was made.", expected);

        var occurrence = spec.Config["occurrence"] ?? JsonValue.Create(defaultOccurrence);
        List<ToolCallRecord> selected;
        var mode = "any";
        if (occurrence is JsonValue v && v.GetValueKind() == JsonValueKind.Number)
        {
            var n = v.GetValue<int>();
            if (n > calls.Count) return Result.Fail(spec, $"Call #{n} to {subject} does not exist ({calls.Count} call(s)).", expected);
            selected = [calls[n - 1]];
            mode = "all";
        }
        else
        {
            mode = occurrence!.GetValue<string>();
            selected = mode switch
            {
                "first" => [calls[0]],
                "last" => [calls[^1]],
                _ => calls,
            };
            if (mode is "first" or "last") mode = "all";
        }

        if (readsResult && selected.Any(c => c.Decision == GatewayDecision.Blocked))
        {
            var reached = selected.Where(c => c.Decision != GatewayDecision.Blocked).ToList();
            if (mode == "any" && reached.Count > 0)
            {
                selected = reached;
            }
            else
            {
                var blocked = selected.First(c => c.Decision == GatewayDecision.Blocked);
                return Result.Of(spec, AssertionOutcome.Inconclusive,
                    $"{subject}: the call never reached the server, the tool gateway blocked it: {blocked.Outcome.JoinedText}", expected, evidence: [blocked.Sequence]);
            }
        }

        var results = selected.Select(c => (Call: c, R: check(c))).ToList();
        var evidence = results.Select(r => r.Call.Sequence).ToList();
        var passing = results.Where(r => r.R.Ok).ToList();
        if (mode == "any" ? passing.Count > 0 : passing.Count == results.Count)
            return Result.Pass(spec, $"{subject}: {(passing.Count > 0 ? passing[0].R.Detail : "ok")}.", expected, passing.FirstOrDefault().R.Actual, evidence);

        var failure = results.First(r => !r.R.Ok);
        var prefix = mode == "any" && results.Count > 1 ? $"none of {results.Count} calls to {subject} passed; first: " : $"{subject}: ";
        return Result.Fail(spec, prefix + failure.R.Detail + ".", expected, failure.R.Actual, evidence);
    }
}

/// <summary>RFC 9535 JSONPath selection with resource limits (untrusted documents).</summary>
internal static class JsonPaths
{
    private static readonly JsonPathEvaluationOptions Limits = new() { MaximumWork = 100_000, MaximumResults = 1_000, MaximumIntermediateResults = 10_000 };

    public static IReadOnlyList<JsonNode?> Select(JsonNode? document, string path)
    {
        var parsed = JsonPath.Parse(path);
        var element = JsonSerializer.SerializeToElement(document);
        var result = parsed.Evaluate(element, Limits);
        return [.. result.Select(m => JsonNode.Parse(m.Value.GetRawText()))];
    }
}
