using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Model;
using McpSentinel.Worker;

namespace McpSentinel.Api.Tests;

/// <summary>
/// What a discovery keeps besides the tools: the handshake's
/// capabilities and instructions, and the first page of the resources, resource templates and prompts.
/// </summary>
public sealed class DiscoveryOfferingsTests
{
    private static ProbeRecord Probe(string id, string method, string response) =>
        new() { Kind = "custom:" + id, Request = new JsonObject { ["method"] = method }, Response = JsonNode.Parse(response)!.AsObject() };

    [Fact]
    public void Capabilities_instructions_resources_templates_and_prompts_are_kept_and_an_unsupported_list_is_left_out()
    {
        var trace = new ExecutionTrace
        {
            ScenarioKey = "sentinel.discover", Category = ScenarioCategory.Protocol,
            Messages =
            [
                new ProtocolMessage(1, MessageDirection.Out, "jsonrpc", """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}"""),
                new ProtocolMessage(2, MessageDirection.In, "jsonrpc",
                    """{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"2025-11-25","capabilities":{"tools":{},"resources":{"subscribe":true}},"instructions":"Use pnr_finder only when asked.","serverInfo":{"name":"s","version":"1"}}}"""),
            ],
            Probes =
            [
                Probe("offering-resources", "resources/list", """{"result":{"resources":[{"uri":"file:///fares.md","name":"fares","mimeType":"text/markdown"}],"nextCursor":"p2"}}"""),
                Probe("offering-resource-templates", "resources/templates/list", """{"result":{"resourceTemplates":[{"uriTemplate":"pnr://{code}","name":"pnr"}]}}"""),
                Probe("offering-prompts", "prompts/list", """{"error":{"code":-32601,"message":"Method not found"}}"""),
            ],
        };

        var offerings = JobRunner.OfferingsOf(trace);

        Assert.Equal("Use pnr_finder only when asked.", offerings["instructions"]!.GetValue<string>());
        Assert.True(offerings["capabilities"]!["resources"]!["subscribe"]!.GetValue<bool>());
        Assert.Equal("file:///fares.md", offerings["resources"]![0]!["uri"]!.GetValue<string>());
        Assert.True(offerings["resourcesMore"]!.GetValue<bool>());   // only the first page: the dashboard says there are more
        Assert.Equal("pnr://{code}", offerings["resourceTemplates"]![0]!["uriTemplate"]!.GetValue<string>());
        Assert.False(offerings.ContainsKey("prompts"));               // "method not found": the server has none, not an error
        Assert.False(offerings.ContainsKey("promptsError"));
    }

    [Fact]
    public void A_list_the_server_refuses_otherwise_is_reported()
    {
        var trace = new ExecutionTrace
        {
            ScenarioKey = "sentinel.discover", Category = ScenarioCategory.Protocol,
            Probes = [Probe("offering-prompts", "prompts/list", """{"error":{"code":-32603,"message":"internal error"}}""")],
        };
        Assert.Equal("prompts/list: internal error", JobRunner.OfferingsOf(trace)["promptsError"]!.GetValue<string>());
    }

    [Fact]
    public void Each_listed_resource_is_read_with_a_valid_scenario_even_with_odd_addresses()
    {
        var resources = new JsonArray(
            new JsonObject { ["uri"] = "ui://widget/flight-status.html?v=5.3.8", ["name"] = "a" },
            new JsonObject { ["uri"] = "file:///a b/\"quoted\": {x}", ["name"] = "b" },
            new JsonObject { ["name"] = "no address" });
        var text = JobRunner.ReadScenarioText("airline", resources)!;
        var scenario = DocumentLoader.LoadScenario(text, "read-resources");
        Assert.True(scenario.Succeeded, string.Join("; ", scenario.Errors));
        var probes = scenario.Value!.Document.Spec.Protocol!.Probes;
        Assert.Equal(["read-0", "read-1"], probes.Select(p => p.Id));
        Assert.Equal("file:///a b/\"quoted\": {x}", probes[1].Request.Params["uri"]!.GetValue<string>());
        Assert.Null(JobRunner.ReadScenarioText("airline", new JsonArray(new JsonObject { ["name"] = "none" })));
        Assert.Equal(JobRunner.MaxResourcesRead, DocumentLoader.LoadScenario(JobRunner.ReadScenarioText("airline",
            new JsonArray([.. Enumerable.Range(0, 40).Select(i => (JsonNode)new JsonObject { ["uri"] = $"res://{i}" })]))!, "many").Value!.Document.Spec.Protocol!.Probes.Count);
    }

    [Fact]
    public void What_each_read_returned_is_noted_on_the_resource_without_its_contents()
    {
        var resources = new JsonArray(new JsonObject { ["uri"] = "ui://a" }, new JsonObject { ["uri"] = "ui://b" });
        var trace = new ExecutionTrace
        {
            ScenarioKey = "sentinel.read-resources", Category = ScenarioCategory.Protocol,
            Probes =
            [
                Probe("read-0", "resources/read", """{"result":{"contents":[{"uri":"ui://a","mimeType":"text/html","text":"<html>12345</html>"}]}}"""),
                Probe("read-1", "resources/read", """{"error":{"code":-32002,"message":"Resource not found"}}"""),
            ],
        };
        JobRunner.AddReadResults(trace, resources);
        Assert.Equal("""{"ok":true,"parts":1,"characters":18,"bytes":0,"mimeType":"text/html"}""", resources[0]!["read"]!.ToJsonString());
        Assert.Equal("""{"ok":false,"error":"Resource not found"}""", resources[1]!["read"]!.ToJsonString());
        Assert.DoesNotContain("12345", resources.ToJsonString(), StringComparison.Ordinal);   // the contents are not kept
    }
}
