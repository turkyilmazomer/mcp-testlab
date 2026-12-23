using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Registry;
using McpSentinel.Infrastructure.Tests;
using Microsoft.EntityFrameworkCore;
using static McpSentinel.Api.Tests.ApiTokenTests;

namespace McpSentinel.Api.Tests;

/// <summary>Projects, environments, MCP servers, server environments and tool policies (DOMAIN-MODEL §3, §9).</summary>
public sealed class RegistryTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    [Fact]
    public async Task Onboarding_creates_a_project_with_its_owner_and_no_implicit_admin_access()
    {
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        var owner = new IdpUser("oya", "Oya");
        var ownerUser = await Host.UserAsync(owner);
        await admin.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest("stock-team", "Stock", null), Ct);

        var created = await admin.PostAsJsonAsync("/api/v1/projects",
            new CreateProjectRequest("stock", "Stock service", "stock-team", "internal", ownerUser.Id, [new("test", false), new("prod-like", true)]), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        await AssertProblemAsync(admin.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest("stock", "x", "stock-team", "internal", ownerUser.Id, null), Ct),
            409, "project-exists");
        await AssertProblemAsync(admin.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest("other", "x", "stock-team", "secret", ownerUser.Id, null), Ct),
            400, "invalid-data-classification");
        await AssertProblemAsync(admin.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest("other", "x", "stock-team", "internal", Guid.NewGuid(), null), Ct),
            400, "invalid-owner");

        // The admin created it but cannot read it: project access is always explicit (SECURITY §4.2).
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/v1/projects/stock", Ct)).StatusCode);
        Assert.Empty((await admin.GetFromJsonAsync<List<ProjectDto>>("/api/v1/projects", Ct))!);

        var ownerClient = Host.WithBearer(Idp.AccessToken(owner));
        var project = (await ownerClient.GetFromJsonAsync<List<ProjectDto>>("/api/v1/projects", Ct))!.Single();
        Assert.Equal(("stock", "stock-team", "internal"), (project.Key, project.TeamKey, project.DataClassification));
        Assert.Equal(["prod-like", "test"], project.Environments.Select(e => e.Key));
    }

    [Fact]
    public async Task The_project_list_shows_only_projects_with_read_permission()
    {
        var project = await Host.ProjectAsync("stock");
        var (owner, _) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        Assert.Equal("stock", Assert.Single((await owner.GetFromJsonAsync<List<ProjectDto>>("/api/v1/projects", Ct))!).Key);

        // A token with project permissions but without project.read does not list the project.
        var token = await (await owner.PostAsJsonAsync("/api/v1/me/tokens", new Contracts.Iam.CreateTokenRequest("runner", ["executions.run"], 1), Ct))
            .Content.ReadFromJsonAsync<Contracts.Iam.CreatedToken>(Ct);
        Assert.Empty((await Host.WithBearer(token!.Token).GetFromJsonAsync<List<ProjectDto>>("/api/v1/projects", Ct))!);
    }

    [Fact]
    public async Task Project_updates_need_the_current_etag()
    {
        var project = await Host.ProjectAsync("stock");
        var (owner, _) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        var get = await owner.GetAsync("/api/v1/projects/stock", Ct);
        var etag = get.Headers.ETag!.Tag;

        await AssertProblemAsync(owner.PutAsJsonAsync("/api/v1/projects/stock", new UpdateProjectRequest("Stock 2", "confidential"), Ct), 428, "precondition-required");

        var update = new HttpRequestMessage(HttpMethod.Put, "/api/v1/projects/stock") { Content = JsonContent.Create(new UpdateProjectRequest("Stock 2", "confidential")) };
        update.Headers.IfMatch.ParseAdd(etag);
        var updated = await owner.SendAsync(update, Ct);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.NotEqual(etag, updated.Headers.ETag!.Tag);
        Assert.Equal("confidential", (await updated.Content.ReadFromJsonAsync<ProjectDto>(Ct))!.DataClassification);

        // A second writer with the old ETag loses, explicitly.
        var stale = new HttpRequestMessage(HttpMethod.Put, "/api/v1/projects/stock") { Content = JsonContent.Create(new UpdateProjectRequest("Stock 3", "internal")) };
        stale.Headers.IfMatch.ParseAdd(etag);
        await AssertProblemAsync(owner.SendAsync(stale, Ct), 412, "precondition-failed");

        await using var db = Host.Db();
        var history = await db.Projects.TemporalAll().Where(p => p.Key == "stock").Select(p => p.Name).ToListAsync(Ct);
        Assert.Contains("Stock 2", history);
    }

    [Fact]
    public async Task Archived_projects_are_read_only()
    {
        var project = await Host.ProjectAsync("stock");
        var (owner, _) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        Assert.Equal("archived", (await (await owner.PostAsync("/api/v1/projects/stock/archive", null, Ct)).Content.ReadFromJsonAsync<ProjectDto>(Ct))!.Status);
        await AssertProblemAsync(owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("srv", "S"), Ct), 400, "project-archived");
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/v1/projects/stock", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_project_is_deleted_only_with_its_key_repeated_and_its_key_is_free_again()
    {
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        var project = await Host.ProjectAsync("stock");
        await Host.ProjectAsync("billing");
        var (owner, ownerUser) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        await owner.PostAsync("/api/v1/projects/stock/archive", null, Ct);   // archived or not, it can be deleted

        await AssertProblemAsync(owner.DeleteAsync("/api/v1/projects/stock", Ct), 400, "confirm-key");
        await AssertProblemAsync(owner.DeleteAsync("/api/v1/projects/stock?confirm=billing", Ct), 400, "confirm-key");
        var developer = (await Host.CallerWithRoleAsync("dev", "developer", project)).Client;
        Assert.Equal(HttpStatusCode.Forbidden, (await developer.DeleteAsync("/api/v1/projects/stock?confirm=stock", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync("/api/v1/projects/stock?confirm=stock", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/api/v1/projects/stock", Ct)).StatusCode);
        Assert.Empty((await owner.GetFromJsonAsync<List<ProjectDto>>("/api/v1/projects", Ct))!);
        Assert.Empty((await owner.GetFromJsonAsync<Contracts.Iam.MeResponse>("/api/v1/me", Ct))!.Projects);
        await using (var db = Host.Db())
        {
            Assert.Equal(["billing"], await db.Projects.Select(x => x.Key).ToListAsync(Ct));   // gone, not hidden; the other project stays
            Assert.False(await db.RoleAssignments.AnyAsync(a => a.ProjectId == project.Id, Ct) || await db.ProjectEnvironments.AnyAsync(e => e.ProjectId == project.Id, Ct));
            Assert.Equal(1, await db.AuditEvents.CountAsync(a => a.Action == "project.deleted" && a.EntityId == "stock", Ct));
        }

        await admin.PostAsJsonAsync("/api/v1/teams", new CreateTeamRequest("stock-team", "Stock", null), Ct);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/projects",
            new CreateProjectRequest("stock", "Stock again", "stock-team", "internal", ownerUser.Id, null), Ct)).StatusCode);
        Assert.Equal("Stock again", (await owner.GetFromJsonAsync<ProjectDto>("/api/v1/projects/stock", Ct))!.Name);
    }

    [Fact]
    public async Task Server_environments_use_the_sentinel_yaml_shape_and_never_hold_secret_values()
    {
        var (owner, _) = await OwnerWithEnvironmentsAsync();
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("stock-mcp", "Stock MCP"), Ct)).StatusCode);
        await AssertProblemAsync(owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("stock-mcp", "Again"), Ct), 409, "server-exists");

        var http = Connection("https://stock.test/mcp", new JsonObject { ["type"] = "bearer", ["token"] = "${secret:STOCK_TOKEN}" });
        var put = await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/stock-mcp/environments/test", new PutServerEnvironmentRequest(http, "confidential", null, null), Ct);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var environment = (await put.Content.ReadFromJsonAsync<ServerEnvironmentDto>(Ct))!;
        Assert.Equal(("streamable-http", "stock.test", "block", "confidential"), (environment.Transport, environment.EndpointHost, environment.DefaultToolAction, environment.EffectiveClassification));
        // SECURITY §11 (decided 2026-12-18): unclassified tools are blocked by default; an owner may allow them outside production only.
        var allow = new HttpRequestMessage(HttpMethod.Put, "/api/v1/projects/stock/servers/stock-mcp/environments/test")
        {
            Content = JsonContent.Create(new PutServerEnvironmentRequest(http, "confidential", "allow", null)),
        };
        allow.Headers.IfMatch.ParseAdd(environment.ETag);
        var allowed = await owner.SendAsync(allow, Ct);
        Assert.True(allowed.IsSuccessStatusCode, await allowed.Content.ReadAsStringAsync(Ct));
        Assert.Equal("allow", (await allowed.Content.ReadFromJsonAsync<ServerEnvironmentDto>(Ct))!.DefaultToolAction);
        await AssertProblemAsync(owner.PutAsJsonAsync("/api/v1/projects/stock/servers/stock-mcp/environments/prod-like",
            new PutServerEnvironmentRequest(http, "confidential", "allow", null), Ct), 400, "default-allow-in-production");
        // ADR-022 (M9.2): centrally the delegated credential is a bound secret the token broker keeps. Without a name, the
        // platform names it, and the dashboard's "Sign in to the server" stores the sign-in there.
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("oauth-mcp", "OAuth MCP"), Ct)).StatusCode);
        var oauth = await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/oauth-mcp/environments/prod-like",
            new PutServerEnvironmentRequest(Connection("https://stock.test/mcp", new JsonObject { ["type"] = "oauth", ["scopes"] = new JsonArray("flights:search") }),
                "confidential", null, null), Ct);
        Assert.True(oauth.IsSuccessStatusCode, await oauth.Content.ReadAsStringAsync(Ct));
        Assert.Equal("${secret:" + Application.Registry.ServerRegistryService.OAuthSecretName("oauth-mcp", "prod-like") + "}", (await oauth.Content.ReadFromJsonAsync<ServerEnvironmentDto>(Ct))!.Connection["auth"]!["refreshToken"]!.GetValue<string>());
        Assert.Equal("${secret:STOCK_TOKEN}", environment.Connection["auth"]!["token"]!.GetValue<string>());

        // Literal credentials, wrong transport fields, and production-likeness in the connection are refused.
        foreach (var bad in new[]
        {
            Connection("https://stock.test/mcp", new JsonObject { ["type"] = "bearer", ["token"] = "abc123" }),
            Connection("https://user:pw@stock.test/mcp", null),
            new JsonObject { ["transport"] = "stdio", ["url"] = "https://stock.test/mcp" },
            new JsonObject { ["transport"] = "streamable-http", ["url"] = "https://stock.test/mcp", ["isProductionLike"] = true },
            new JsonObject { ["transport"] = "carrier-pigeon" },
        })
        {
            var response = await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/stock-mcp/environments/prod-like", new PutServerEnvironmentRequest(bad, "internal", null, null), Ct);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{bad.ToJsonString()} → {(int)response.StatusCode}");
        }

        // Production-like environments block unknown tools by default; stdio is accepted with a command.
        var stdio = new JsonObject { ["transport"] = "stdio", ["command"] = "dotnet", ["args"] = new JsonArray("run", "--project", "src/Stock") };
        var prod = (await (await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/stock-mcp/environments/prod-like",
            new PutServerEnvironmentRequest(stdio, "internal", null, 2), Ct)).Content.ReadFromJsonAsync<ServerEnvironmentDto>(Ct))!;
        Assert.Equal(("block", "stdio:dotnet", "internal", 2), (prod.DefaultToolAction, prod.EndpointHost, prod.EffectiveClassification, prod.MaxParallelItems));
    }

    [Fact]
    public async Task Changing_the_endpoint_host_invalidates_secret_bindings()
    {
        var (owner, ownerUser) = await OwnerWithEnvironmentsAsync();
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("stock-mcp", "Stock MCP"), Ct);
        var first = await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/stock-mcp/environments/test",
            new PutServerEnvironmentRequest(Connection("https://stock.test/mcp", null), "internal", null, null), Ct);
        var etag = first.Headers.ETag!.Tag;

        await using (var db = Host.Db())
        {
            var environment = await db.ServerEnvironments.SingleAsync(Ct);
            db.SecretBindings.Add(SecretBinding.Bind("STOCK_TOKEN", SecretBindingTarget.ServerEnvironment, environment.Id, "stock.test", ownerUser.Id, DateTime.UtcNow));
            await db.SaveChangesAsync(Ct);
        }

        // Replacing without If-Match is refused; a new path on the same host keeps the binding.
        await AssertProblemAsync(owner.PutAsJsonAsync("/api/v1/projects/stock/servers/stock-mcp/environments/test",
            new PutServerEnvironmentRequest(Connection("https://stock.test/v2/mcp", null), "internal", null, null), Ct), 428, "precondition-required");
        etag = (await PutAsync(owner, etag, Connection("https://stock.test/v2/mcp", null))).Headers.ETag!.Tag;
        Assert.Null(Assert.Single(await BindingsAsync(owner)).InvalidatedUtc);

        // Another host (or port): the binding is invalidated, so the credential cannot follow the endpoint.
        var moved = await PutAsync(owner, etag, Connection("https://attacker.example/mcp", null));
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.NotNull(Assert.Single(await BindingsAsync(owner)).InvalidatedUtc);

        // Same host, but https → http: the credential would travel in clear text, so the binding does not follow either.
        await using (var db = Host.Db())
        {
            var environment = await db.ServerEnvironments.SingleAsync(Ct);
            db.SecretBindings.Add(SecretBinding.Bind("STOCK_TOKEN", SecretBindingTarget.ServerEnvironment, environment.Id, "attacker.example", ownerUser.Id, DateTime.UtcNow));
            await db.SaveChangesAsync(Ct);
        }

        var plain = await PutAsync(owner, moved.Headers.ETag!.Tag, Connection("http://attacker.example/mcp", null));
        Assert.True(plain.IsSuccessStatusCode, await plain.Content.ReadAsStringAsync(Ct));
        Assert.All(await BindingsAsync(owner), b => Assert.NotNull(b.InvalidatedUtc));
    }

    [Fact]
    public async Task Tool_policies_record_who_decided()
    {
        var (owner, ownerUser) = await OwnerWithEnvironmentsAsync();
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("stock-mcp", "Stock MCP"), Ct);
        await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/stock-mcp/environments/test", new PutServerEnvironmentRequest(Connection("https://stock.test/mcp", null), "internal", null, null), Ct);

        var path = "/api/v1/projects/stock/servers/stock-mcp/environments/test/tool-policies/";
        var policy = await (await owner.PutAsJsonAsync(path + "delete_order", new PutToolPolicyRequest("destructive", "stub", true), Ct)).Content.ReadFromJsonAsync<ToolPolicyDto>(Ct);
        Assert.Equal(("destructive", "stub", ownerUser.Id), (policy!.Classification, policy.Action, policy.ConfirmedByUserId!.Value));
        await owner.PutAsJsonAsync(path + "delete_order", new PutToolPolicyRequest("destructive", "block", true), Ct);
        await AssertProblemAsync(owner.PutAsJsonAsync(path + "delete_order", new PutToolPolicyRequest("dangerous", "block", true), Ct), 400, "invalid-classification");
        // A tool that reaches a person or another system (an SMS, a payment) has a class of its own (2026-12-22).
        var sms = await (await owner.PutAsJsonAsync(path + "send_pnr_sms", new PutToolPolicyRequest("external", "stub", true), Ct)).Content.ReadFromJsonAsync<ToolPolicyDto>(Ct);
        Assert.Equal("external", sms!.Classification);

        var list = await owner.GetFromJsonAsync<List<ToolPolicyDto>>(path.TrimEnd('/'), Ct);
        Assert.Equal([("delete_order", "block"), ("send_pnr_sms", "stub")], list!.OrderBy(x => x.ToolName, StringComparer.Ordinal).Select(x => (x.ToolName, x.Action)));

        // In a production-like environment a tool is allowed only after someone said what it does.
        await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/stock-mcp/environments/prod-like", new PutServerEnvironmentRequest(Connection("https://stock.prod/mcp", null), "internal", null, null), Ct);
        var prod = "/api/v1/projects/stock/servers/stock-mcp/environments/prod-like/tool-policies/";
        await AssertProblemAsync(owner.PutAsJsonAsync(prod + "mystery", new PutToolPolicyRequest("unknown", "allow", true), Ct), 400, "classify-before-allow");
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(prod + "mystery", new PutToolPolicyRequest("unknown", "block", true), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(prod + "mystery", new PutToolPolicyRequest("read-only", "allow", true), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(path + "mystery", new PutToolPolicyRequest("unknown", "allow", true), Ct)).StatusCode);   // "test" is not production-like
    }

    [Fact]
    public async Task An_unused_server_gets_a_new_key_and_a_taken_key_is_refused()
    {
        var (owner, _) = await OwnerWithEnvironmentsAsync();
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("test1", "Test MCP"), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("other", "Other"), Ct);
        async Task<HttpResponseMessage> PutAsync(string key, UpdateServerRequest body)
        {
            var etag = (await owner.GetFromJsonAsync<ServerDto>($"/api/v1/projects/stock/servers/{key}", Ct))!.ETag;
            var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/projects/stock/servers/{key}") { Content = JsonContent.Create(body) };
            request.Headers.IfMatch.ParseAdd(etag);
            return await owner.SendAsync(request, Ct);
        }

        await AssertProblemAsync(PutAsync("test1", new UpdateServerRequest("Test MCP", "other")), 409, "server-exists");
        await AssertProblemAsync(PutAsync("test1", new UpdateServerRequest("Test MCP", "Bad Key")), 400, "invalid-key");
        var renamed = await PutAsync("test1", new UpdateServerRequest("Stock MCP", "stock-mcp"));
        Assert.True(renamed.IsSuccessStatusCode, await renamed.Content.ReadAsStringAsync(Ct));
        Assert.Equal(("stock-mcp", "Stock MCP"), ((await renamed.Content.ReadFromJsonAsync<ServerDto>(Ct))!.Key, (await owner.GetFromJsonAsync<ServerDto>("/api/v1/projects/stock/servers/stock-mcp", Ct))!.Name));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/api/v1/projects/stock/servers/test1", Ct)).StatusCode);
        await using var db = Host.Db();
        Assert.Contains("\"previousKey\":\"test1\"", (await db.AuditEvents.Where(e => e.Action == "server.updated").Select(e => e.Changes).ToListAsync(Ct)).Single());
    }

    [Fact]
    public async Task A_server_is_not_deleted_while_its_discovery_waits_for_a_worker()
    {
        var (owner, ownerUser) = await OwnerWithEnvironmentsAsync();
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/worker-pools", new Contracts.Executions.CreateWorkerPoolRequest("reg-pool", "Registry", "local"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("stock-mcp", "Stock MCP"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/stock-mcp/environments/test",
            new PutServerEnvironmentRequest(Connection("https://mcp.stock.example/mcp", null), "internal", null, null, "reg-pool"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsync("/api/v1/projects/stock/servers/stock-mcp/environments/test/discoveries", null, Ct)).StatusCode);

        // Deleting is a change to the project's servers: a viewer (servers.read only) is refused.
        Domain.Workspace.Project project;
        await using (var db = Host.Db()) project = await db.Projects.SingleAsync(p => p.Key == "stock", Ct);
        var (viewer, _) = await Host.CallerWithRoleAsync("viewer", "viewer", project);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.DeleteAsync("/api/v1/projects/stock/servers/stock-mcp", Ct)).StatusCode);

        // No worker runs here: the discovery stays pending, and its result must have a server to come back to.
        await AssertProblemAsync(owner.DeleteAsync("/api/v1/projects/stock/servers/stock-mcp", Ct), 409, "discovery-running");
        await AssertProblemAsync(owner.DeleteAsync("/api/v1/projects/stock/servers/nope", Ct), 404, "server-not-found");

        // The same for a sign-in a worker is preparing or finishing: its job must find the sign-in when it reports back.
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("auth-mcp", "Auth MCP"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/auth-mcp/environments/test",
            new PutServerEnvironmentRequest(Connection("https://auth.stock.example/mcp", null), "internal", null, null, "reg-pool"), Ct)).StatusCode);
        await using (var db = Host.Db())
        {
            var environment = await db.ServerEnvironments.SingleAsync(e => e.EndpointConfig.Contains("auth.stock.example"), Ct);
            var pool = await db.WorkerPools.SingleAsync(Ct);
            var job = Domain.Execution.Job.ForOAuthSignIn(project.Id, pool.Id, DateTime.UtcNow);
            db.Jobs.Add(job);
            db.OAuthSignIns.Add(OAuthSignIn.Start(project.Id, environment.Id, ownerUser.Id, job.Id, "https://auth.stock.example/mcp", [], "https://sentinel/bff/oauth/callback", "OAUTH_X", DateTime.UtcNow));
            await db.SaveChangesAsync(Ct);
        }

        await AssertProblemAsync(owner.DeleteAsync("/api/v1/projects/stock/servers/auth-mcp", Ct), 409, "sign-in-running");
    }

    private async Task<(HttpClient Owner, Domain.Iam.User User)> OwnerWithEnvironmentsAsync()
    {
        var project = await Host.ProjectAsync("stock");
        var (owner, user) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/environments", new EnvironmentRequest("test", false), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/environments", new EnvironmentRequest("prod-like", true), Ct);
        await AssertProblemAsync(owner.PostAsJsonAsync("/api/v1/projects/stock/environments", new EnvironmentRequest("test", true), Ct), 400, "duplicate-environment");
        return (owner, user);
    }

    private static JsonObject Connection(string url, JsonObject? auth)
    {
        var connection = new JsonObject { ["transport"] = "streamable-http", ["url"] = url };
        if (auth is not null) connection["auth"] = auth;
        return connection;
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, string etag, JsonObject connection)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/projects/stock/servers/stock-mcp/environments/test")
        {
            Content = JsonContent.Create(new PutServerEnvironmentRequest(connection, "internal", null, null)),
        };
        request.Headers.IfMatch.ParseAdd(etag);
        return client.SendAsync(request, Ct);
    }

    private static async Task<List<SecretBindingDto>> BindingsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<SecretBindingDto>>("/api/v1/projects/stock/servers/stock-mcp/environments/test/secret-bindings", Ct))!;
}
