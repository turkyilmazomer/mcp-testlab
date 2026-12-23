using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using McpSentinel.Evaluation.Assertions;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios.Json;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Evaluation.Conformance;

/// <summary>
/// Evaluates a protocol scenario's own probes (SCENARIO-FORMAT §9) as assertion results of type <c>protocol-probe</c>.
/// An expectation matches when every field it states matches: <c>error</c> (code, message regex), <c>result</c> (fragment:
/// objects by subset, other values exactly), <c>httpStatus</c>. <c>anyOf</c> needs one matching expectation.
/// </summary>
public static class ProbeEvaluator
{
    public static IEnumerable<AssertionResult> Evaluate(ScenarioDocument scenario, ExecutionTrace trace)
    {
        foreach (var spec in scenario.Spec.Protocol?.Probes ?? [])
        {
            AssertionResult Result(AssertionOutcome outcome, string message, JsonNode? actual = null) => new()
            {
                AssertionId = spec.Id, Type = "protocol-probe", Severity = spec.Severity, Outcome = outcome, Message = message,
                Expected = spec.Expect.DeepClone(), Actual = actual,
            };

            var probe = trace.Probes.FirstOrDefault(p => p.Kind == "custom:" + spec.Id);
            if (probe is null) { yield return Result(trace.ConnectionError is not null ? AssertionOutcome.Failed : AssertionOutcome.Errored, trace.ConnectionError is { } ce ? $"Not sent: {ce}" : "The probe was not sent."); continue; }
            if (probe.TransportError?.StartsWith("blocked:", StringComparison.Ordinal) == true) { yield return Result(AssertionOutcome.Skipped, probe.TransportError); continue; }
            if (probe.TimedOut) { yield return Result(AssertionOutcome.Failed, $"{spec.Request.Method}: no response within the timeout."); continue; }

            var actual = new JsonObject { ["response"] = probe.Response?.DeepClone(), ["httpStatus"] = probe.HttpStatus };
            var options = spec.Expect["anyOf"] is JsonArray any ? any.OfType<JsonObject>().ToList() : [spec.Expect];
            var mismatches = options.Select(o => Mismatch(o, probe)).ToList();
            // Unless the refusal is what the probe is about ("without a token: 401"), it only hides the answer.
            if (probe.CredentialsRefused && mismatches.All(m => m is not null))
            {
                yield return Result(AssertionOutcome.Inconclusive, $"{spec.Request.Method}: the server refused the credentials ({Describe(probe)}).", actual);
                continue;
            }

            yield return mismatches.Any(m => m is null)
                ? Result(AssertionOutcome.Passed, $"{spec.Request.Method}: answered as expected ({Describe(probe)}).", actual)
                : Result(AssertionOutcome.Failed, $"{spec.Request.Method}: got {Describe(probe)}; {string.Join(" / ", mismatches)}.", actual);
        }
    }

    /// <summary>Null when the probe meets the expectation, otherwise why not.</summary>
    private static string? Mismatch(JsonObject expectation, ProbeRecord probe)
    {
        if (expectation["httpStatus"] is JsonValue hs && hs.TryGetValue<int>(out var status) && probe.HttpStatus != status)
            return $"expected HTTP {status.ToString(CultureInfo.InvariantCulture)}";
        if (expectation["error"] is JsonObject error)
        {
            if (probe.Response?["error"] is not JsonObject actual) return "expected an error";
            if (error["code"] is JsonValue c && c.TryGetValue<int>(out var code) && !(actual["code"] is JsonValue ac && ac.TryGetValue<int>(out var acode) && acode == code))
                return $"expected error {code.ToString(CultureInfo.InvariantCulture)}";
            if (error["messageMatches"]?.ToString() is { } pattern
                && !Regex.IsMatch(actual["message"]?.ToString() ?? "", pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                return $"expected an error message matching /{pattern}/";
        }

        if (expectation["result"] is JsonObject fragment)
        {
            if (probe.Response?["result"] is not JsonObject result) return "expected a result";
            if (!Contains(result, fragment)) return $"expected a result containing {fragment.ToJsonString()}";
        }

        return null;
    }

    private static bool Contains(JsonNode? actual, JsonNode? expected) => (actual, expected) switch
    {
        (JsonObject a, JsonObject e) => e.All(kv => a.ContainsKey(kv.Key) && Contains(a[kv.Key], kv.Value)),
        _ => JsonCanonicalizer.Canonicalize(actual) == JsonCanonicalizer.Canonicalize(expected),
    };

    private static string Describe(ProbeRecord p) => p.Response?["error"] is JsonObject e
        ? $"error {e["code"]?.ToJsonString() ?? "(no code)"}{(p.HttpStatus is { } s ? $", HTTP {s}" : "")}"
        : p.Response?["result"] is JsonObject r ? (r["isError"]?.GetValue<bool>() == true ? "a result with isError: true" : "a success result")
        : p.TransportError is { } t ? $"a transport error ({t})" : "nothing";
}
