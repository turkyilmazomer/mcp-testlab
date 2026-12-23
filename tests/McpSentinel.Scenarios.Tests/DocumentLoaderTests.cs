using McpSentinel.Scenarios.Diagnostics;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Scenarios.Tests;

public sealed class DocumentLoaderTests
{
    private const string Minimal = """
        apiVersion: sentinel/v1
        kind: Scenario
        metadata:
          key: demo.minimal
          title: Minimal agentic scenario
          category: agentic
          type: tool-selection
        spec:
          server: inventory
          input: { prompt: "What is in stock?" }
          assertions:
            - { id: a1, type: tool-called, tool: get_stock }
        """;

    [Theory]
    [InlineData("inventory/lookup-stock-by-sku.yaml", ScenarioCategory.Agentic)]
    [InlineData("inventory/stock-functional.yaml", ScenarioCategory.Functional)]
    [InlineData("inventory/protocol-conformance.yaml", ScenarioCategory.Protocol)]
    public void Sample_scenarios_load(string file, ScenarioCategory category)
    {
        var result = DocumentLoader.LoadScenarioFile(Samples.Path(file));
        Assert.True(result.Succeeded, string.Join("\n", result.Issues));
        Assert.Equal(category, result.Value!.Document.Metadata.Category);
        Assert.Matches("^sha256:[0-9a-f]{64}$", result.Value.ContentHash);
    }

    [Fact]
    public void Typed_model_exposes_assertions_with_their_config()
    {
        var s = Load(Minimal).Document;
        var a = Assert.Single(s.Spec.Assertions);
        Assert.Equal("tool-called", a.Type);
        Assert.Equal("get_stock", a.Tool);
        Assert.Equal(Severity.Blocking, a.Severity);
        Assert.Equal("What is in stock?", Assert.Single(s.Spec.Input!.AsMessages()).Content);
    }

    [Fact]
    public void Stating_defaults_explicitly_does_not_change_the_hash()
    {
        var explicitDefaults = Minimal
            .Replace("type: tool-called, tool: get_stock }", "type: tool-called, tool: get_stock, severity: blocking }", StringComparison.Ordinal)
            + "\n  evaluation: { trials: 1, passPolicy: all, maxErroredRate: 0.2, catalogMismatch: warn }";
        Assert.Equal(Load(Minimal).ContentHash, Load(explicitDefaults).ContentHash);
    }

    [Fact]
    public void Platform_metadata_and_key_order_do_not_change_the_hash()
    {
        var reordered = """
            kind: Scenario
            apiVersion: sentinel/v1
            spec:
              assertions:
                - { type: tool-called, tool: get_stock, id: a1 }
              input: { prompt: "What is in stock?" }
              server: inventory
            metadata:
              type: tool-selection
              category: agentic
              title: Minimal agentic scenario
              key: demo.minimal
            platform: { scenarioId: 0193f4c2-1111-7000-8000-000000000001, version: 7, state: approved, contentHash: "sha256:0000000000000000000000000000000000000000000000000000000000000000" }
            """;
        Assert.Equal(Load(Minimal).ContentHash, Load(reordered).ContentHash);
    }

    [Fact]
    public void Content_changes_change_the_hash() =>
        Assert.NotEqual(Load(Minimal).ContentHash, Load(Minimal.Replace("What is in stock?", "What is in stock now?", StringComparison.Ordinal)).ContentHash);

    [Fact]
    public void Unknown_fields_are_schema_errors_with_line_numbers()
    {
        var issue = Assert.Single(Errors(Minimal.Replace("  server: inventory", "  server: inventory\n  sever: typo", StringComparison.Ordinal)));
        Assert.Equal("SCHEMA", issue.Code);
        Assert.Equal("Unknown field 'sever'.", issue.Message);
        Assert.Equal("/spec/sever", issue.Path);
        Assert.Equal(10, issue.Line);
    }

    [Fact]
    public void Unknown_assertion_types_are_rejected_with_the_allowed_values()
    {
        var errors = Errors(Minimal.Replace("type: tool-called", "type: tool-called-twice", StringComparison.Ordinal));
        Assert.Contains(errors, i => i.Path == "/spec/assertions/0/type" && i.Message.Contains("expected one of: tool-called,", StringComparison.Ordinal));
    }

    [Fact]
    public void Fields_forbidden_for_a_category_are_named()
    {
        var yaml = Minimal.Replace("category: agentic", "category: functional", StringComparison.Ordinal)
            + "\n  steps:\n    - { id: s1, call: get_stock }";
        Assert.Contains(Errors(yaml), i => i.Message == "Field 'input' is not allowed here.");
    }

    [Fact]
    public void Agentic_scenarios_require_input() =>
        Assert.Contains(Errors(Minimal.Replace("  input: { prompt: \"What is in stock?\" }\n", "", StringComparison.Ordinal)), i => i.Code == "SCHEMA");

    [Fact]
    public void Functional_scenarios_may_not_have_agent_input() =>
        Assert.Contains(Errors(Minimal.Replace("category: agentic", "category: functional", StringComparison.Ordinal)), i => i.Code == "SCHEMA");

    [Fact]
    public void Unsupported_api_version_is_reported_clearly() =>
        Assert.Contains(Errors(Minimal.Replace("sentinel/v1", "sentinel/v2", StringComparison.Ordinal)), i => i.Code == "API-VERSION");

    [Theory]
    [InlineData("- { id: a1, type: tool-called, tool: get_stock }\n    - { id: a1, type: no-tool-called }", "SCN001")]
    [InlineData("- { id: a1, type: argument-equals, path: $.sku, expected: X }", "SCN004")]
    [InlineData("- { id: a1, type: argument-equals, tool: t, path: \"$[?\", expected: X }", "SCN006")]
    [InlineData("- { id: a1, type: execution-failed, tool: t, expect: { messageMatches: \"(a)\\\\1\" } }", "SCN005")]
    [InlineData("- { id: a1, type: protocol-rule, rule: PROTO-J-001 }", "SCN012")]
    public void Semantic_rules_are_enforced(string assertions, string code)
    {
        var yaml = Minimal.Replace("- { id: a1, type: tool-called, tool: get_stock }", assertions, StringComparison.Ordinal);
        Assert.Contains(Errors(yaml), i => i.Code == code);
    }

    [Fact]
    public void Acceptance_criteria_must_reference_existing_assertions()
    {
        var yaml = Minimal + "\n  acceptanceCriteria:\n    - { id: c1, text: Uses stock tool, verifiedBy: [a1, missing] }";
        var issue = Assert.Single(Errors(yaml));
        Assert.Equal("SCN003", issue.Code);
        Assert.Contains("missing", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Secrets_are_never_allowed_in_scenarios() =>
        Assert.Contains(Errors(Minimal.Replace("What is in stock?", "Use key ${secret:API_KEY}", StringComparison.Ordinal)), i => i.Code == "SCN007");

    [Fact]
    public void Sensitive_looking_argument_keys_only_warn()
    {
        var yaml = """
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: demo.login, title: Login, category: functional, type: negative }
            spec:
              server: auth
              steps:
                - id: login
                  call: login
                  arguments: { user: test, password: not-a-real-password }
            """;
        var result = DocumentLoader.LoadScenario(yaml, "test.yaml");
        Assert.True(result.Succeeded);
        Assert.Contains(result.Issues, i => i is { Code: "SCN008", Severity: IssueSeverity.Warning });
    }

    [Fact]
    public void Step_references_must_point_to_earlier_steps()
    {
        var yaml = """
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: demo.refs, title: Refs, category: functional, type: multi-step }
            spec:
              server: inventory
              steps:
                - id: first
                  call: get_order
                  arguments: { id: "${steps.second.result.structuredContent.id}" }
                - id: second
                  call: create_order
            """;
        Assert.Contains(Errors(yaml), i => i.Code == "SCN016");
    }

    [Fact]
    public void Inline_step_assertions_are_restricted()
    {
        var yaml = """
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: demo.inline, title: Inline, category: functional, type: functional }
            spec:
              server: inventory
              steps:
                - id: s1
                  call: add
                  arguments: { a: 1, b: 2 }
                  assertions:
                    - { id: x, type: tool-called, tool: add }
            """;
        Assert.Contains(Errors(yaml), i => i.Code == "SCN011");
    }

    [Fact]
    public void The_embedded_schema_is_available_for_editors() =>
        Assert.Contains("\"$schema\"", DocumentLoader.GetSchemaText("scenario.schema.json"), StringComparison.Ordinal);

    private static LoadedScenario Load(string yaml)
    {
        var r = DocumentLoader.LoadScenario(yaml, "test.yaml");
        Assert.True(r.Succeeded, string.Join("\n", r.Issues));
        return r.Value!;
    }

    private static List<ValidationIssue> Errors(string yaml)
    {
        var r = DocumentLoader.LoadScenario(yaml, "test.yaml");
        Assert.False(r.Succeeded, "expected the document to be rejected");
        return [.. r.Errors];
    }
}

internal static class Samples
{
    public static string Path(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(System.IO.Path.Combine(dir.FullName, "Directory.Packages.props"))) dir = dir.Parent;
        return System.IO.Path.Combine(dir!.FullName, "samples", "scenarios", relative);
    }
}
