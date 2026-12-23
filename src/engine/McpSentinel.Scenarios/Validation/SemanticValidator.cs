using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using McpSentinel.Scenarios.Diagnostics;
using Meziantou.Framework.Json;

namespace McpSentinel.Scenarios.Validation;

/// <summary>
/// Rules JSON Schema cannot express (docs/SCENARIO-FORMAT.md §15, static level). Operates on the schema-valid JSON.
/// Catalog-aware checks (tools exist, paths plausible against tool schemas) need a tool catalog and run elsewhere.
/// </summary>
public static partial class SemanticValidator
{
    // Assertion types that need an explicit `tool` when declared at scenario level.
    private static readonly HashSet<string> NeedsToolAtTopLevel = ["argument-exists", "argument-equals", "argument-contains", "argument-matches", "arguments-schema-valid", "result-schema"];

    // Assertion types meaningful inline in a functional step (they target that step's call).
    private static readonly HashSet<string> AllowedInStep = ["execution-succeeded", "execution-failed", "result-contains", "result-equals", "result-matches", "result-schema", "latency-under"];

    // Agentic-only assertions (they are about model behaviour).
    private static readonly HashSet<string> AgenticOnly = ["tool-selected", "tool-set", "no-tool-called", "final-response-contains", "final-response-matches", "final-response-present", "max-turns", "max-tool-calls", "judge"];

    private static readonly string[] SensitiveKeyFragments = ["authorization", "password", "passwd", "secret", "token", "apikey", "api_key", "cookie"];

    public static IReadOnlyList<ValidationIssue> ValidateScenario(JsonObject doc)
    {
        var issues = new List<ValidationIssue>();
        var category = doc["metadata"]!["category"]!.GetValue<string>();
        var spec = doc["spec"]!.AsObject();

        // Secrets are never allowed in scenarios (docs/SCENARIO-FORMAT.md §14).
        foreach (var (pointer, text) in Strings(doc, ""))
        {
            if (text.Contains("${secret:", StringComparison.Ordinal))
                issues.Add(Error("SCN007", "Secret references are not allowed in scenarios; put credentials in the project configuration.", pointer));
            else if (text.Contains("${env:", StringComparison.Ordinal))
                issues.Add(Error("SCN016", "Environment references are not allowed in scenarios (they would make the content environment-dependent).", pointer));
        }

        // Literal values under sensitive-looking keys: allowed for synthetic test data, but flagged.
        foreach (var (pointer, key) in Keys(spec, "/spec"))
        {
            var k = key.ToLowerInvariant();
            if (SensitiveKeyFragments.Any(f => k.Contains(f, StringComparison.Ordinal)))
                issues.Add(Warning("SCN008", $"Key '{key}' looks sensitive; make sure the value is synthetic test data, never a real credential.", pointer));
        }

        // Assertions: ids unique across scenario and steps; placement rules.
        var assertionIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (pointer, assertion, inStep) in Assertions(spec))
        {
            var id = assertion["id"]!.GetValue<string>();
            var type = assertion["type"]!.GetValue<string>();
            if (!assertionIds.TryAdd(id, pointer))
                issues.Add(Error("SCN001", $"Duplicate assertion id '{id}'.", pointer));

            if (inStep && !AllowedInStep.Contains(type))
                issues.Add(Error("SCN011", $"Assertion type '{type}' cannot be used inside a step (allowed: {string.Join(", ", AllowedInStep)}).", pointer));
            if (!inStep && NeedsToolAtTopLevel.Contains(type) && assertion["tool"] is null)
                issues.Add(Error("SCN004", $"Assertion type '{type}' needs 'tool' when declared at scenario level.", pointer));
            if (category == "protocol" && type != "protocol-rule")
                issues.Add(Error("SCN012", "Protocol scenarios may only contain 'protocol-rule' assertions.", pointer));
            if (category != "protocol" && type == "protocol-rule")
                issues.Add(Error("SCN012", "'protocol-rule' assertions are only allowed in protocol scenarios.", pointer));
            if (category == "functional" && AgenticOnly.Contains(type))
                issues.Add(Error("SCN015", $"'{type}' evaluates model behaviour and is not applicable to functional scenarios.", pointer));

            if (assertion["confirmed"] is JsonValue confirmed && confirmed.GetValueKind() == System.Text.Json.JsonValueKind.False)
                issues.Add(Warning("SCN019", "Unconfirmed (generated) expectation: reported but advisory until a reviewer sets 'confirmed: true'.", pointer + "/confirmed"));

            // ADR-016: a judge may block only after calibration against human labels, which needs the platform (M5).
            if (type == "judge" && assertion["severity"]?.GetValue<string>() == "blocking")
                issues.Add(Error("SCN017", "Judge assertions are advisory in engine v1: blocking requires a calibrated rubric (platform, docs/EVALUATION-SPEC.md §8).", pointer + "/severity"));

            CheckPath(assertion["path"], pointer + "/path", issues);
            CheckRegex(assertion["expect"]?["messageMatches"], pointer + "/expect/messageMatches", issues);
            CheckRegex(assertion["pattern"], pointer + "/pattern", issues);
            if (assertion["calls"] is JsonArray calls)
            {
                var aliases = new HashSet<string>(StringComparer.Ordinal);
                for (var i = 0; i < calls.Count; i++)
                {
                    if (calls[i]!["as"]?.GetValue<string>() is { } alias && !aliases.Add(alias))
                        issues.Add(Error("SCN014", $"Duplicate sequence alias '{alias}'.", $"{pointer}/calls/{i}/as"));
                    CheckMatchers(calls[i]!["arguments"] as JsonObject, $"{pointer}/calls/{i}/arguments", issues);
                }
            }
        }

        // Probes share the id space of assertions (acceptance criteria may refer to them).
        var probes = spec["protocol"]?["probes"] as JsonArray ?? [];
        for (var i = 0; i < probes.Count; i++)
        {
            var pointer = $"/spec/protocol/probes/{i}";
            if (!assertionIds.TryAdd(probes[i]!["id"]!.GetValue<string>(), pointer))
                issues.Add(Error("SCN001", $"Duplicate assertion/probe id '{probes[i]!["id"]}'.", pointer));
            var expectations = probes[i]!["expect"]?["anyOf"] as JsonArray ?? new JsonArray(probes[i]!["expect"]?.DeepClone());
            for (var j = 0; j < expectations.Count; j++)
                CheckRegex(expectations[j]?["error"]?["messageMatches"], $"{pointer}/expect/{j}/error/messageMatches", issues);
        }

        // Acceptance criteria → assertions
        var criteria = spec["acceptanceCriteria"] as JsonArray ?? [];
        var criterionIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < criteria.Count; i++)
        {
            var c = criteria[i]!.AsObject();
            var pointer = $"/spec/acceptanceCriteria/{i}";
            if (!criterionIds.Add(c["id"]!.GetValue<string>()))
                issues.Add(Error("SCN001", $"Duplicate acceptance criterion id '{c["id"]}'.", pointer));
            if (c["verifiedBy"] is JsonArray refs)
            {
                foreach (var r in refs.Select(r => r!.GetValue<string>()).Where(r => !assertionIds.ContainsKey(r)))
                    issues.Add(Error("SCN003", $"Acceptance criterion refers to unknown assertion '{r}'.", pointer + "/verifiedBy"));
            }
        }

        // Judge assertions evaluate a named acceptance criterion: it must exist.
        foreach (var (pointer, assertion, _) in Assertions(spec))
        {
            if (assertion["type"]!.GetValue<string>() == "judge" && assertion["criterion"]?.GetValue<string>() is { } criterion && !criterionIds.Contains(criterion))
                issues.Add(Error("SCN018", $"Judge assertion refers to unknown acceptance criterion '{criterion}'.", pointer + "/criterion"));
        }

        // Steps: unique ids across setup/steps/teardown; references only to earlier steps.
        var stepIds = new List<string>();
        foreach (var section in new[] { "setup", "steps", "teardown" })
        {
            if (spec[section] is not JsonArray steps) continue;
            for (var i = 0; i < steps.Count; i++)
            {
                var step = steps[i]!.AsObject();
                var pointer = $"/spec/{section}/{i}";
                var id = step["id"]!.GetValue<string>();
                if (stepIds.Contains(id)) issues.Add(Error("SCN002", $"Duplicate step id '{id}'.", pointer));
                foreach (var (refPointer, text) in Strings(step["arguments"], pointer + "/arguments"))
                {
                    foreach (Match m in ReferenceRegex().Matches(text))
                    {
                        var kind = m.Groups["kind"].Value;
                        var target = m.Groups["target"].Value;
                        if (kind is "setup" or "steps" && !stepIds.Contains(target))
                            issues.Add(Error("SCN016", $"Reference '{m.Value}' points to step '{target}', which does not run earlier.", refPointer));
                    }
                }

                stepIds.Add(id);
            }
        }

        // Tool execution: stub matchers; exposure consistency.
        if (spec["toolExecution"]?["stubs"] is JsonArray stubs)
        {
            for (var i = 0; i < stubs.Count; i++)
                CheckMatchers(stubs[i]!["when"]?["arguments"] as JsonObject, $"/spec/toolExecution/stubs/{i}/when/arguments", issues);
        }

        if (spec["agent"] is JsonObject agent && agent["toolExposure"]?.GetValue<string>() == "listed"
            && (agent["tools"] as JsonArray ?? []).Count == 0)
        {
            issues.Add(Error("SCN010", "toolExposure 'listed' requires a non-empty 'tools' list.", "/spec/agent/tools"));
        }

        return issues;
    }

    private static void CheckMatchers(JsonObject? matchers, string pointer, List<ValidationIssue> issues)
    {
        if (matchers is null) return;
        foreach (var (name, matcher) in matchers)
            CheckRegex(matcher?["matches"], $"{pointer}/{name}/matches", issues);
    }

    private static void CheckRegex(JsonNode? node, string pointer, List<ValidationIssue> issues)
    {
        if (node?.GetValue<string>() is not { } pattern) return;
        try
        {
            // Non-backtracking engine: linear time, immune to ReDoS (SECURITY §12). Backreferences/lookarounds unsupported.
            _ = new Regex(pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            issues.Add(Error("SCN005", $"Invalid or unsupported regular expression: {ex.Message}", pointer));
        }
    }

    private static void CheckPath(JsonNode? node, string pointer, List<ValidationIssue> issues)
    {
        if (node?.GetValue<string>() is not { } path) return;
        if (!JsonPath.TryParse(path, out _))
            issues.Add(Error("SCN006", $"Invalid JSONPath (RFC 9535): '{path}'.", pointer));
    }

    private static IEnumerable<(string Pointer, JsonObject Assertion, bool InStep)> Assertions(JsonObject spec)
    {
        if (spec["assertions"] is JsonArray top)
            for (var i = 0; i < top.Count; i++) yield return ($"/spec/assertions/{i}", top[i]!.AsObject(), false);
        foreach (var section in new[] { "setup", "steps", "teardown" })
        {
            if (spec[section] is not JsonArray steps) continue;
            for (var s = 0; s < steps.Count; s++)
            {
                if (steps[s]!["assertions"] is not JsonArray inline) continue;
                for (var i = 0; i < inline.Count; i++) yield return ($"/spec/{section}/{s}/assertions/{i}", inline[i]!.AsObject(), true);
            }
        }
    }

    private static IEnumerable<(string Pointer, string Value)> Strings(JsonNode? node, string pointer)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o)
                    foreach (var x in Strings(v, $"{pointer}/{Escape(k)}")) yield return x;
                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                    foreach (var x in Strings(a[i], $"{pointer}/{i}")) yield return x;
                break;
            case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                yield return (pointer, v.GetValue<string>());
                break;
        }
    }

    private static IEnumerable<(string Pointer, string Key)> Keys(JsonNode? node, string pointer)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o)
                {
                    var p = $"{pointer}/{Escape(k)}";
                    if (v is JsonValue) yield return (p, k);
                    foreach (var x in Keys(v, p)) yield return x;
                }

                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                    foreach (var x in Keys(a[i], $"{pointer}/{i}")) yield return x;
                break;
        }
    }

    private static string Escape(string key) => key.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    private static ValidationIssue Error(string code, string message, string pointer) => new(code, IssueSeverity.Error, message, pointer);

    private static ValidationIssue Warning(string code, string message, string pointer) => new(code, IssueSeverity.Warning, message, pointer);

    [GeneratedRegex(@"\$\{(?<kind>setup|steps|calls|vars|run|item)\.(?<target>[A-Za-z0-9._-]+?)(\.[^}]*)?\}")]
    private static partial Regex ReferenceRegex();
}
