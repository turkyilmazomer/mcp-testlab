using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Conformance;
using McpSentinel.Evaluation.Traces;

namespace McpSentinel.Evaluation.Tests;

public sealed class ExtendedLintTests
{
    private static ToolDefinition Tool(string name, string? description, string schema = """{"type":"object"}""") =>
        new() { Name = name, Description = description, InputSchema = JsonNode.Parse(schema), Raw = [] };

    private static List<string> Ids(params ToolDefinition[] tools) => [.. ToolLint.Lint(tools).Select(f => f.RuleId)];

    [Fact]
    public void Description_length_is_bounded()
    {
        Assert.Contains("TOOL-LINT-002", Ids(Tool("t", "Gets it.")));
        Assert.Contains("TOOL-LINT-002", Ids(Tool("t", new string('x', 2001))));
        Assert.DoesNotContain("TOOL-LINT-002", Ids(Tool("t", "Returns the stock level of an item in a warehouse.")));
    }

    [Fact]
    public void Keywords_outside_the_portable_subset_are_reported_once()
    {
        var finding = Assert.Single(ToolLint.Lint([Tool("t", "Returns the stock level of an item in a warehouse.", """
            {"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object","additionalProperties":false,
             "properties":{"a":{"oneOf":[{"type":"string"},{"type":"integer","exclusiveMinimum":0}]},"b":{"const":"x"}}}
            """)]), f => f.RuleId == "TOOL-LINT-005");
        Assert.Contains("additionalProperties, const, exclusiveMinimum, oneOf", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("$schema", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Near_duplicate_tools_and_unexplained_enums_are_flagged()
    {
        var ids = Ids(
            Tool("get_stock", "Returns the stock level of an item in a warehouse."),
            Tool("get_stock_level", "Returns the stock level of an item in a warehouse."),
            Tool("set_mode", "Switches the reservation mode for a warehouse.", """{"type":"object","properties":{"mode":{"type":"string","enum":["fifo","lifo"],"description":"fifo: oldest first."}}}"""));
        Assert.Contains("TOOL-LINT-006", ids);
        var enumFinding = Assert.Single(ToolLint.Lint([Tool("set_mode", "Switches the reservation mode for a warehouse.", """{"type":"object","properties":{"mode":{"type":"string","enum":["fifo","lifo"],"description":"fifo: oldest first."}}}""")]), f => f.RuleId == "TOOL-LINT-010");
        Assert.EndsWith("lifo.", enumFinding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("TOOL-LINT-006", Ids(Tool("get_stock", "Returns the stock level of an item in a warehouse."), Tool("adjust_stock", "Changes stock by a signed delta. Mutating.")));
    }

    [Fact]
    public void The_tool_limit_rule_says_it_has_no_verified_limit()
    {
        var rules = ConformanceRules.Evaluate(new TraceBuilder().Tool("t", """{"type":"object"}""").Build());
        Assert.Equal(Assertions.AssertionOutcome.Skipped, rules["TOOL-LINT-008"].Outcome);
        Assert.Contains("TOOL-LINT-010", rules.Keys);
    }
}
