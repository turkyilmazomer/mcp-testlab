using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Models;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Contracts.Secrets;
using McpSentinel.Tests.Shared;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Api.Tests;

/// <summary>
/// Central scenario generation end to end (M5.5): a real worker runs the engine's generator on the platform's catalog
/// snapshot and calls an OpenAI-compatible model through its egress rules with a credential released for this job only.
/// </summary>
public sealed partial class WorkerEndToEndTests
{
    [Fact]
    public async Task A_worker_generates_drafts_with_a_permitted_model_through_its_egress_rules_and_records_their_provenance()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var llm = FakeLlm.Start(
            """{"scenarios":[{"type":"tool-selection","prompt":"How many units of AB-1234 are in the Istanbul warehouse?","criterion":"Looks the stock up.","expectedTools":["get_stock"]},{"type":"tool-selection","prompt":"Add 2 and 3.","criterion":"Adds.","expectedTools":["sum"]}]}""",
            """{"scenarios":[{"type":"tool-selection","prompt":"Add 2 and 3.","criterion":"Adds.","expectedTools":["add"],"expectedArguments":{"add":{"a":2,"b":3}}}]}""");
        await using var host = await HostAsync();
        var (owner, pool) = await SetUpAsync(host, fixture.Url);
        var (admin, _) = await host.CallerWithRoleAsync("model admin", "platform-admin");
        Assert.Equal(HttpStatusCode.Created, (await admin.PutAsJsonAsync("/api/v1/secrets/GATEWAY_KEY", new PutSecretRequest("gw-s3cret", null), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/model-providers",
            new CreateProviderRequest("gateway", "openai-compatible", llm.Url + "v1", "GATEWAY_KEY", "on-prem", "restricted"), Ct)).StatusCode);
        Assert.True((await admin.PostAsync("/api/v1/model-providers/gateway/credential-binding", null, Ct)).IsSuccessStatusCode);
        var model = await (await admin.PostAsJsonAsync("/api/v1/model-providers/gateway/models", new AllowModelRequest("drafter-1", null, null), Ct)).Content.ReadFromJsonAsync<AllowedModelDto>(Ct);
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/projects/stock/model-configurations",
            new CreateModelConfigurationRequest("drafter", model!.Id, new JsonObject { ["temperature"] = 0.2 }), Ct)).StatusCode);
        await using var worker = await StartWorkerAsync(host, pool);
        Assert.Equal("completed", (await DiscoverAsync(owner)).Status);

        const string Requirements = "Warehouse staff ask how many units of an item are in stock in a warehouse.";
        var ask = new CreateGenerationRequest("inventory", "test", ["get_stock", "add"], ["tool-selection", "boundary"], 2, "drafter", Requirements, false, "tr");

        // Without a network rule for models, the worker's egress policy stops the model call: the request fails, nothing is kept.
        var refused = await GenerateAsync(owner, ask);
        Assert.Equal(("failed", 0), (refused.Status, refused.Scenarios.Count));
        Assert.Empty(llm.Requests);

        // With a rule for models — and the server under test stopped: generation works from the catalog snapshot alone.
        await fixture.DisposeAsync();
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/network-rules", new CreateNetworkRuleRequest("llm", pool, null, "127.0.0.1/32", "*", true), Ct)).StatusCode);
        var generation = await GenerateAsync(owner, ask);
        Assert.True(generation.Status == "completed", $"{generation.Status}: {generation.Error}");
        var result = generation.Result!;
        Assert.Equal((2, 1), (result.ModelCalls, result.RepairRounds));   // one draft named an unknown tool and was repaired
        Assert.StartsWith("openai-compatible drafter-1", result.Generator, StringComparison.Ordinal);

        // The model got the requirement and the tools as data, with the credential released for this job.
        Assert.Equal(2, llm.Requests.Count);
        Assert.All(llm.Requests, r => Assert.Equal("Bearer gw-s3cret", r.Authorization));
        Assert.Contains(Requirements, llm.Requests[0].Body, StringComparison.Ordinal);
        // The language the person asked for reaches the model through the platform, the job and the worker.
        Assert.Contains("Write every title, prompt and criterion in Turkish", llm.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("get_stock", llm.Requests[0].Body, StringComparison.Ordinal);

        // The two model-written drafts (the fixture's schemas give no boundary cases), each with its provenance naming the model.
        // Deterministic drafts and their model-free provenance are covered by GenerationTests.
        Assert.Equal(["gen.inventory.add.tool-selection-1", "gen.inventory.get_stock.tool-selection-1"], generation.Scenarios.Select(s => s.Scenario));
        foreach (var key in generation.Scenarios.Select(s => s.Scenario))
        {
            var file = (await owner.GetFromJsonAsync<ScenarioFileDto>($"/api/v1/projects/stock/sync/scenarios/{key}/versions/1", Ct))!;
            Assert.Equal((generation.Id, "openai-compatible", "drafter-1", "scenario-gen@1"),
                (file.Platform.GenerationRequestId, file.Platform.Generator!.Provider, file.Platform.Generator.Model, file.Platform.Generator.Template));
            Assert.Contains("confirmed: false", file.Yaml, StringComparison.Ordinal);
        }

        Assert.All(generation.Scenarios, s => Assert.Equal((1, "draft"), (s.CurrentVersion, s.State)));

        // The job got the model's credential and nothing else.
        await using var db = host.Db();
        var released = await db.AuditEvents.Where(e => e.Action == "secret.released").Select(e => e.Changes).ToListAsync(Ct);
        Assert.Contains(released, c => c != null && c.Contains("GATEWAY_KEY", StringComparison.Ordinal));

        // Deleting the project takes everything in it, the unchangeable model setting versions too, and nothing of another
        // project. The AI service and the audit log are not the project's.
        var other = await host.ProjectAsync("billing");
        var (keeper, _) = await host.CallerWithRoleAsync("keeper", "project-owner", other);
        Assert.Equal(HttpStatusCode.Created, (await keeper.PostAsJsonAsync("/api/v1/projects/billing/model-configurations",
            new CreateModelConfigurationRequest("kept", model.Id, null), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await keeper.PostAsJsonAsync("/api/v1/projects/billing/servers", new global::McpSentinel.Contracts.Workspace.RegisterServerRequest("inventory", "Same key, other project"), Ct)).StatusCode);
        // As production runs: a login in the sentinel_app role, which may not delete an approval or a release decision itself.
        await using var production = new ApiHost(await AuditTests.AppLoginAsync(host.ConnectionString), Idp);
        var ownerThere = production.WithBearer(Idp.AccessToken(new IdpUser("owner", "owner")));
        var deleted = await ownerThere.DeleteAsync("/api/v1/projects/stock?confirm=stock", Ct);
        Assert.True(deleted.StatusCode == HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync(Ct));
        Assert.Equal(["billing"], await db.Projects.Select(p => p.Key).ToListAsync(Ct));
        Assert.Equal([other.Id], await db.McpServers.Select(s => s.ProjectId).ToListAsync(Ct));
        Assert.Equal([(Guid?)other.Id], await db.ModelConfigurations.Select(c => (Guid?)c.ProjectId).ToListAsync(Ct));
        Assert.Equal(1, await db.ModelConfigurationVersions.CountAsync(Ct));
        Assert.False(await db.GenerationRequests.AnyAsync(Ct) || await db.Scenarios.AnyAsync(Ct) || await db.Jobs.AnyAsync(Ct) || await db.Discoveries.AnyAsync(Ct));
        Assert.Equal(1, await db.ModelProviders.CountAsync(Ct));
        Assert.Equal(1, await db.AuditEvents.CountAsync(a => a.Action == "project.deleted", Ct));
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM models.ModelConfigurationVersions", Ct));   // still refused outside a purge
    }

    private static async Task<GenerationRequestDto> GenerateAsync(HttpClient owner, CreateGenerationRequest ask)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/projects/stock/generation-requests", ask, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var generation = (await response.Content.ReadFromJsonAsync<GenerationRequestDto>(Ct))!;
        for (var i = 0; i < 300 && generation.Status is "pending" or "running"; i++)
        {
            await Task.Delay(100, Ct);
            generation = (await owner.GetFromJsonAsync<GenerationRequestDto>($"/api/v1/projects/stock/generation-requests/{generation.Id}", Ct))!;
        }

        return generation;
    }

    /// <summary>An OpenAI-compatible chat endpoint answering with the given texts in turn; it records what it was sent.</summary>
    private sealed class FakeLlm : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly string[] _answers;
        private readonly Task _loop;

        private FakeLlm(string[] answers)
        {
            _answers = answers;
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Url = $"http://127.0.0.1:{port}/";
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _loop = Task.Run(ServeAsync);
        }

        public string Url { get; }

        public List<(string Authorization, string Body)> Requests { get; } = [];

        public static FakeLlm Start(params string[] answers) => new(answers);

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }

                using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                var body = await reader.ReadToEndAsync();
                string answer;
                lock (Requests)
                {
                    Requests.Add((context.Request.Headers["Authorization"] ?? "", body));
                    answer = _answers[Math.Min(Requests.Count, _answers.Length) - 1];
                }

                var json = new JsonObject
                {
                    ["id"] = "chatcmpl-1", ["model"] = "drafter-1",
                    ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["finish_reason"] = "stop", ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = answer } }),
                    ["usage"] = new JsonObject { ["prompt_tokens"] = 100, ["completion_tokens"] = 50 },
                };
                var bytes = Encoding.UTF8.GetBytes(json.ToJsonString());
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            _listener.Close();
            await _loop;
        }
    }
}
