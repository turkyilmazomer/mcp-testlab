using McpSentinel.Scenarios;

namespace McpSentinel.Scenarios.Tests;

/// <summary>Every way a scenario names a tool (impact analysis and coverage input).</summary>
public sealed class ToolReferencesTests
{
    [Fact]
    public void Every_kind_of_tool_reference_is_found_once()
    {
        var loaded = DocumentLoader.LoadScenario("""
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: demo.refs, title: All references, category: agentic, type: multi-step }
            spec:
              server: inventory
              input: { prompt: "Move stock" }
              agent: { tools: [get_stock, transfer_stock, list_warehouses] }
              toolExecution:
                mode: stub
                stubs:
                  - { tool: transfer_stock, result: { content: [{ type: text, text: ok }] } }
              setup:
                - { id: before, call: list_warehouses }
              assertions:
                - { id: a1, type: tool-called, tool: get_stock }
                - { id: a2, type: tool-not-called, tool: delete_stock }
                - { id: a3, type: tool-set, required: [get_stock], allowed: [list_warehouses], forbidden: [delete_stock, purge] }
                - { id: a4, type: sequence, mode: ordered, calls: [{ tool: get_stock }, { tool: transfer_stock }] }
                - { id: a5, type: argument-equals, tool: transfer_stock, path: $.qty, expected: 2 }
            """, "refs");
        Assert.True(loaded.Succeeded, string.Join("\n", loaded.Errors));

        var refs = ToolReferences.Of(loaded.Value!.Document).Select(r => $"{r.Tool}:{r.Kind}").ToList();
        Assert.Equal([
            "delete_stock:Forbidden",
            "get_stock:Expected", "get_stock:Exposed",
            "list_warehouses:Allowed", "list_warehouses:Step", "list_warehouses:Exposed",
            "purge:Forbidden",
            "transfer_stock:Expected", "transfer_stock:Stubbed", "transfer_stock:Exposed",
        ], refs);
    }
}
