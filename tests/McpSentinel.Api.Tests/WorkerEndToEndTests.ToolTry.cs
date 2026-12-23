using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Tests.Shared;

namespace McpSentinel.Api.Tests;

/// <summary>"Dene": one call of one tool, from the Api over a worker to a real MCP server, and its answer read back.</summary>
public sealed partial class WorkerEndToEndTests
{
    [Fact]
    public async Task A_tool_is_tried_with_typed_values_and_its_answer_error_and_duration_are_read_back()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        await using var worker = await StartWorkerAsync(host, pool);
        await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/inventory/environments/test/tool-policies/get_stock", new PutToolPolicyRequest("read-only", "allow", true), Ct);

        async Task<(ExecutionDto Run, JsonNode Call)> TryAsync(JsonObject arguments)
        {
            var response = await owner.PostAsJsonAsync("/api/v1/projects/stock/tool-tries", new ToolTryRequest("inventory", "test", "get_stock", arguments), Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
            var id = (await response.Content.ReadFromJsonAsync<ExecutionDto>(Ct))!.Id;
            var done = await WaitAsync(owner, id, e => e.Status is "completed" or "failed" or "cancelled");
            Assert.Equal("completed", done.Status);
            var trace = await owner.GetFromJsonAsync<JsonObject>($"/api/v1/projects/stock/executions/{id}/items/tool-try/0/1/trace", Ct);
            return (done, Assert.Single(trace!["trace"]!["toolCalls"]!.AsArray())!);
        }

        var (_, known) = await TryAsync(new JsonObject { ["sku"] = "AB-1234", ["warehouse"] = "IST" });
        Assert.Equal(("live", false, 18), (known["decision"]!.GetValue<string>(), known["outcome"]!["isError"]!.GetValue<bool>(),
            known["outcome"]!["structuredContent"]!["quantity"]!.GetValue<int>()));
        Assert.Equal("AB-1234", known["arguments"]!["sku"]!.GetValue<string>());
        Assert.True(TimeSpan.Parse(known["outcome"]!["latency"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture) > TimeSpan.Zero);

        // A wrong value reaches the server although the schema check is on: the server's own answer is what a try is for.
        var (_, refused) = await TryAsync(new JsonObject { ["sku"] = "ZZ-1", ["warehouse"] = "IST" });
        Assert.Equal("live", refused["decision"]!.GetValue<string>());
        Assert.True(refused["outcome"]!["isError"]!.GetValue<bool>());

        Assert.Empty((await owner.GetFromJsonAsync<ExecutionPage>("/api/v1/projects/stock/executions", Ct))!.Items);
    }
}
