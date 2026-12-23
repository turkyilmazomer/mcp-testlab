using CultureInfo = System.Globalization.CultureInfo;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Json;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Evaluation.Assertions;

/// <summary>Engine v1.1 (M2.2) additions to the built-in assertions (docs/EVALUATION-SPEC.md §7.2).</summary>
public static partial class Builtin
{
    private sealed class ArgumentContains : IAssertion
    {
        public string Type => "argument-contains";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var path = spec.Config["path"]!.GetValue<string>();
            var expected = spec.Config["expected"];
            var options = CompareOptions.From(spec.Config["options"]);
            return CallCheck.Over(spec, ctx, call =>
            {
                var nodes = JsonPaths.Select(call.Arguments, path);
                if (nodes.Count != 1) return (false, $"'{path}' matched {nodes.Count} node(s), expected exactly 1", null);
                return JsonComparer.Contains(nodes[0], expected, options)
                    ? (true, $"'{path}' contains {expected?.ToJsonString()}", nodes[0])
                    : (false, $"'{path}' = {Truncate(nodes[0]?.ToJsonString() ?? "null")} does not contain {expected?.ToJsonString()}", nodes[0]);
            }, expected);
        }
    }

    private sealed class ArgumentMatches : IAssertion
    {
        public string Type => "argument-matches";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var path = spec.Config["path"]!.GetValue<string>();
            var options = CompareOptions.From(spec.Config["options"]);
            var pattern = spec.Config["pattern"]!.GetValue<string>();
            var regex = TextRules.Pattern(pattern, options);
            return CallCheck.Over(spec, ctx, call =>
            {
                var nodes = JsonPaths.Select(call.Arguments, path);
                if (nodes.Count != 1) return (false, $"'{path}' matched {nodes.Count} node(s), expected exactly 1", null);
                var text = AsText(nodes[0]);
                return text is not null && TextRules.IsMatch(regex, text, options)
                    ? (true, $"'{path}' matches /{pattern}/", nodes[0])
                    : (false, $"'{path}' = {Truncate(nodes[0]?.ToJsonString() ?? "null")} does not match /{pattern}/", nodes[0]);
            }, JsonValue.Create(pattern));
        }
    }

    private sealed class ResultEquals : IAssertion
    {
        public string Type => "result-equals";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var expected = spec.Config["expected"];
            var path = spec.Config["path"]?.GetValue<string>();
            var options = CompareOptions.From(spec.Config["options"]);
            return CallCheck.OverResult(spec, ctx, call =>
            {
                var target = ResultTarget(call, path, expected, out var error);
                if (error is not null) return (false, error, null);
                return JsonComparer.AreEqual(expected, target, options)
                    ? (true, "result equals the expected value", target)
                    : (false, $"result {Truncate(target?.ToJsonString() ?? "null")} does not equal {expected?.ToJsonString()}", target);
            }, expected);
        }
    }

    private sealed class ResultMatches : IAssertion
    {
        public string Type => "result-matches";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var options = CompareOptions.From(spec.Config["options"]);
            var pattern = spec.Config["pattern"]!.GetValue<string>();
            var regex = TextRules.Pattern(pattern, options);
            var path = spec.Config["path"]?.GetValue<string>();
            return CallCheck.OverResult(spec, ctx, call =>
            {
                var target = ResultTarget(call, path, JsonValue.Create(""), out var error);
                if (error is not null) return (false, error, null);
                var text = AsText(target);
                return text is not null && TextRules.IsMatch(regex, text, options)
                    ? (true, $"result matches /{pattern}/", target)
                    : (false, $"result {Truncate(target?.ToJsonString() ?? "null")} does not match /{pattern}/", target);
            }, JsonValue.Create(pattern));
        }
    }

    private sealed class MaxToolCalls : IAssertion
    {
        public string Type => "max-tool-calls";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var max = spec.Config["max"]!.GetValue<int>();
            var calls = ctx.SubjectCalls.Where(c => spec.Tool is null || c.ToolName == spec.Tool).ToList();
            var what = spec.Tool is null ? "tool calls" : $"calls to '{spec.Tool}'";
            return calls.Count <= max
                ? Result.Pass(spec, $"{calls.Count} {what} (max {max}).", max, calls.Count)
                : Result.Fail(spec, $"{calls.Count} {what}, more than the allowed {max}.", max, calls.Count, calls.Select(c => c.Sequence));
        }
    }

    private sealed class MaxTurns : IAssertion
    {
        public string Type => "max-turns";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var max = spec.Config["max"]!.GetValue<int>();
            var turns = ctx.Trace.ModelCalls.Count;
            return turns <= max
                ? Result.Pass(spec, $"{turns} model turn(s) (max {max}).", max, turns)
                : Result.Fail(spec, $"{turns} model turns, more than the allowed {max}.", max, turns, ctx.Trace.ModelCalls.Select(m => m.Sequence));
        }
    }

    private sealed class FinalResponseMatches : IAssertion
    {
        public string Type => "final-response-matches";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var options = CompareOptions.From(spec.Config["options"]);
            var pattern = spec.Config["pattern"]!.GetValue<string>();
            var regex = TextRules.Pattern(pattern, options);
            var response = ctx.Trace.FinalResponse;
            if (response is null) return Result.Fail(spec, $"The run ended without a final answer ({ctx.Trace.Termination}).", pattern);
            return TextRules.IsMatch(regex, response, options)
                ? Result.Pass(spec, $"Final answer matches /{pattern}/.", pattern, Truncate(response))
                : Result.Fail(spec, $"Final answer does not match /{pattern}/.", pattern, Truncate(response));
        }
    }

    private sealed class FinalResponsePresent : IAssertion
    {
        public string Type => "final-response-present";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx) =>
            ctx.Trace.Termination == Termination.FinalAnswer && !string.IsNullOrWhiteSpace(ctx.Trace.FinalResponse)
                ? Result.Pass(spec, "The run ended with a final answer.")
                : Result.Fail(spec, $"The run ended without a final answer ({ctx.Trace.Termination}).");
    }

    private sealed class LatencyUnder : IAssertion
    {
        public string Type => "latency-under";

        public AssertionResult Evaluate(AssertionSpec spec, AssertionContext ctx)
        {
            var maxMs = spec.Config["maxMs"]!.GetValue<int>();
            return CallCheck.OverResult(spec, ctx, call =>
            {
                if (call.Decision != GatewayDecision.Live) return (true, "not a live call (latency not applicable)", null);
                var ms = call.Outcome.Latency.TotalMilliseconds;
                return ms <= maxMs
                    ? (true, string.Create(CultureInfo.InvariantCulture, $"{ms:0} ms ≤ {maxMs} ms"), JsonValue.Create(Math.Round(ms)))
                    : (false, string.Create(CultureInfo.InvariantCulture, $"{ms:0} ms > {maxMs} ms"), JsonValue.Create(Math.Round(ms)));
            }, maxMs, defaultOccurrence: "all");
        }
    }

    /// <summary>The result node addressed by an optional JSONPath; without a path, text for string expectations, structured content otherwise.</summary>
    private static JsonNode? ResultTarget(ToolCallRecord call, string? path, JsonNode? expected, out string? error)
    {
        error = null;
        var doc = call.Outcome.ToDocument();
        if (path is null)
            return expected is JsonValue ev && ev.GetValueKind() == JsonValueKind.String ? doc["text"] : doc["structuredContent"];
        var nodes = JsonPaths.Select(doc, path);
        if (nodes.Count == 1) return nodes[0];
        error = $"'{path}' matched {nodes.Count} node(s) in the result";
        return null;
    }

    private static string? AsText(JsonNode? node) => node switch
    {
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        null => null,
        _ => node.ToJsonString(),
    };
}
