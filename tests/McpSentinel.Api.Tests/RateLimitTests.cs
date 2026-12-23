using System.Net;
using System.Net.Http.Json;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Iam;
using McpSentinel.Contracts.Workers;
using McpSentinel.Infrastructure.Tests;
using McpSentinel.Tests.Shared;
using static McpSentinel.Api.Tests.ApiTokenTests;

namespace McpSentinel.Api.Tests;

/// <summary>Rate limits per principal (SECURITY §5): a person or a token, expensive operations, anonymous callers; workers never.</summary>
public sealed class RateLimitTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private SqlServerFixture Sql { get; } = sql;

    private async Task<ApiHost> HostWithAsync(Dictionary<string, string> limits) =>
        new(await Sql.CreateMigratedDatabaseAsync(Ct), Idp, new Dictionary<string, string>(limits)
        {
            ["Sentinel:Workers:Clients:0:ClientId"] = "sentinel-worker",
            ["Sentinel:Workers:Clients:0:Pools:0"] = "*",
        });

    [Fact]
    public async Task A_person_over_the_limit_gets_429_with_retry_after_while_others_their_tokens_and_workers_go_on()
    {
        // A low anonymous limit too: health checks and workers (not Sentinel users) would hit it if they were limited.
        await using var host = await HostWithAsync(new()
        {
            ["Sentinel:RateLimits:RequestsPerSecond"] = "1", ["Sentinel:RateLimits:Burst"] = "4", ["Sentinel:RateLimits:AnonymousPerMinute"] = "3",
        });
        var (ayse, _) = await host.CallerWithRoleAsync("ayse", "platform-admin");
        var (mehmet, _) = await host.CallerWithRoleAsync("mehmet", "auditor");
        var issued = await ayse.PostAsJsonAsync("/api/v1/me/tokens", new CreateTokenRequest("laptop", ["audit.read"], 1), Ct);
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        var token = await issued.Content.ReadFromJsonAsync<CreatedToken>(Ct);
        await ayse.PostAsJsonAsync("/api/v1/worker-pools", new CreateWorkerPoolRequest("general", "General", "dmz"), Ct);

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++) statuses.Add((await ayse.GetAsync("/api/v1/me", Ct)).StatusCode);
        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);   // two requests above spent part of the burst
        var refused = await ayse.GetAsync("/api/v1/me", Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.True(int.Parse(refused.Headers.RetryAfter!.ToString(), System.Globalization.CultureInfo.InvariantCulture) >= 1);
        await AssertProblemAsync(Task.FromResult(refused), 429, "rate-limited");

        Assert.Equal(HttpStatusCode.OK, (await mehmet.GetAsync("/api/v1/me", Ct)).StatusCode);                         // another person
        Assert.Equal(HttpStatusCode.OK, (await host.WithBearer(token!.Token).GetAsync("/api/v1/me", Ct)).StatusCode);  // her token is its own principal
        for (var i = 0; i < 10; i++) Assert.Equal(HttpStatusCode.OK, (await host.CreateClient().GetAsync("/health/live", Ct)).StatusCode);
        var worker = host.WithBearer(Idp.AccessToken(new IdpUser("service-account-sentinel-worker", "worker"), client: "sentinel-worker", roles: ["sentinel-worker"]));
        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.Created, (await worker.PostAsJsonAsync("/internal/v1/workers/register", new RegisterWorkerRequest("general", $"w{i}", "1.0", null), Ct)).StatusCode);

        await Task.Delay(2100, Ct);   // the bucket refills at the sustained rate
        Assert.Equal(HttpStatusCode.OK, (await ayse.GetAsync("/api/v1/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Expensive_operations_have_their_own_tighter_limit_and_anonymous_callers_are_limited_by_address()
    {
        await using var host = await HostWithAsync(new() { ["Sentinel:RateLimits:ExpensivePerMinute"] = "2", ["Sentinel:RateLimits:AnonymousPerMinute"] = "3" });
        var (ayse, _) = await host.CallerWithRoleAsync("ayse", "auditor");
        Assert.Equal(HttpStatusCode.OK, (await ayse.PostAsync("/api/v1/audit-events/verify", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ayse.PostAsync("/api/v1/audit-events/verify", null, Ct)).StatusCode);
        await AssertProblemAsync(ayse.PostAsync("/api/v1/audit-events/verify", null, Ct), 429, "rate-limited");
        Assert.Equal(HttpStatusCode.OK, (await ayse.GetAsync("/api/v1/audit-events", Ct)).StatusCode);   // ordinary reads go on

        var anonymous = host.CreateClient();
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await anonymous.GetAsync("/api/v1/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Switched_off_nothing_is_limited()
    {
        await using var host = await HostWithAsync(new() { ["Sentinel:RateLimits:Enabled"] = "false", ["Sentinel:RateLimits:RequestsPerSecond"] = "1", ["Sentinel:RateLimits:Burst"] = "1" });
        var (ayse, _) = await host.CallerWithRoleAsync("ayse", "auditor");
        for (var i = 0; i < 15; i++) Assert.Equal(HttpStatusCode.OK, (await ayse.GetAsync("/api/v1/me", Ct)).StatusCode);
    }
}
