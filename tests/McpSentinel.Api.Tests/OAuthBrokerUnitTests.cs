using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Workers;
using McpSentinel.Domain.Common;
using McpSentinel.Domain.Registry;
using McpSentinel.Orchestration;
using McpSentinel.Orchestration.OAuth;
using McpSentinel.Worker;

namespace McpSentinel.Api.Tests;

/// <summary>
/// The token broker's rules without timing (ADR-022, M9.2): the domain state's invariants, and the worker's side — it
/// waits while another worker refreshes, reports a rotation and a refusal, and never refreshes without a grant.
/// </summary>
public sealed class OAuthBrokerUnitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_state_grants_one_refresh_at_a_time_remembers_a_refusal_and_starts_over_for_a_new_credential()
    {
        var state = OAuthTokenState.Create(Guid.NewGuid(), "PILOT_OAUTH", secretVersion: 1);
        var grant = state.Grant(Now, TimeSpan.FromSeconds(60));
        Assert.Equal("token-refresh-in-progress", Assert.Throws<DomainException>(() => state.Grant(Now.AddSeconds(59), TimeSpan.FromSeconds(60))).Code);
        var late = state.Grant(Now.AddSeconds(61), TimeSpan.FromSeconds(60));   // the first holder died: its grant lapsed
        Assert.Equal("oauth-grant-stale", Assert.Throws<DomainException>(() => state.Refreshed(grant, [1], Now.AddMinutes(5), 1, Now)).Code);

        state.Refreshed(late, [1], Now.AddMinutes(5), 2, Now.AddSeconds(62));
        Assert.True(state.HasAccessToken(Now.AddMinutes(3)));
        Assert.False(state.HasAccessToken(Now.AddMinutes(4).AddSeconds(30)));   // under a minute left: refresh instead

        var refused = state.Grant(Now.AddMinutes(10), TimeSpan.FromSeconds(60));
        state.Invalidate(refused, "invalid_grant");
        Assert.Equal("oauth-sign-in-invalid", Assert.Throws<DomainException>(() => state.Grant(Now.AddMinutes(11), TimeSpan.FromSeconds(60))).Code);
        state.Track(2);
        Assert.Equal("invalid_grant", state.InvalidReason);   // the same credential: still refused
        state.Track(3);
        Assert.Null(state.InvalidReason);                      // a new sign-in
        state.Grant(Now.AddMinutes(12), TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task The_worker_waits_while_another_refreshes_then_uses_the_shared_token_without_refreshing()
    {
        var platform = new FakePlatform(
            _ => Problem(409, "token-refresh-in-progress"), _ => Problem(409, "token-refresh-in-progress"),
            _ => Json(new OAuthTokenResponse("shared", Now.AddMinutes(5), null, null)));
        var waits = 0;
        var broker = new PlatformOAuthBroker(platform.Client, Package, (_, _) => { waits++; return Task.CompletedTask; });
        var token = await broker.AccessTokenAsync("PILOT_OAUTH", (_, _) => throw new InvalidOperationException("must not refresh"), Ct);
        Assert.Equal(("shared", 2), (token, waits));
    }

    [Fact]
    public async Task A_granted_refresh_reports_the_rotated_credential_and_a_refused_one_reports_the_error()
    {
        var credential = new OAuthCredential { Resource = "https://mcp.example/mcp", Issuer = "https://as/", TokenEndpoint = "https://as/token", ClientId = "c", RefreshToken = "old" };
        var grantId = Guid.NewGuid();
        var platform = new FakePlatform(_ => Json(new OAuthTokenResponse(null, null, grantId, OAuthCredentialJson.Serialize(credential))), _ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var broker = new PlatformOAuthBroker(platform.Client, Package);
        var token = await broker.AccessTokenAsync("PILOT_OAUTH",
            (c, _) => Task.FromResult(new AccessGrant("fresh", DateTimeOffset.UtcNow.AddMinutes(5), c with { RefreshToken = "new" }, Rotated: true)), Ct);
        Assert.Equal("fresh", token);
        var completion = JsonNode.Parse(platform.Bodies[1])!;
        Assert.Equal((grantId.ToString(), "fresh"), (completion["grantId"]!.GetValue<string>(), completion["accessToken"]!.GetValue<string>()));
        Assert.Equal("new", OAuthCredentialJson.TryParse(completion["rotatedCredential"]!.GetValue<string>())!.RefreshToken);

        var refusing = new FakePlatform(_ => Json(new OAuthTokenResponse(null, null, grantId, OAuthCredentialJson.Serialize(credential))), _ => new HttpResponseMessage(HttpStatusCode.NoContent));
        await Assert.ThrowsAsync<ConfigurationException>(() => new PlatformOAuthBroker(refusing.Client, Package).AccessTokenAsync("PILOT_OAUTH",
            (_, _) => throw new OAuthException("invalid_grant", "refused"), Ct));
        Assert.Equal("invalid_grant", JsonNode.Parse(refusing.Bodies[1])!["error"]!.GetValue<string>());

        var invalid = new FakePlatform(_ => Problem(409, "oauth-sign-in-invalid"));
        await Assert.ThrowsAsync<ConfigurationException>(() => new PlatformOAuthBroker(invalid.Client, Package).AccessTokenAsync("PILOT_OAUTH",
            (_, _) => throw new InvalidOperationException("must not refresh"), Ct));
    }

    private static readonly JobPackage Package = new(Guid.NewGuid(), Guid.NewGuid(), 1, Guid.NewGuid(), DateTime.UtcNow.AddMinutes(1), "test", new JsonObject(), [], [], [],
        new JobToolPolicies("block", []));

    private static HttpResponseMessage Json(object body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Problem(int status, string code) =>
        new((HttpStatusCode)status) { Content = new StringContent($$"""{"type":"urn:mcp-sentinel:problem:{{code}}","status":{{status}}}""", Encoding.UTF8, "application/problem+json") };

    /// <summary>Answers the worker's platform calls in order and records the bodies.</summary>
    private sealed class FakePlatform(params Func<HttpRequestMessage, HttpResponseMessage>[] answers) : HttpMessageHandler
    {
        private int _next;

        public List<string> Bodies { get; } = [];

        public PlatformClient Client => new(new HttpClient(this) { BaseAddress = new Uri("https://platform.test") }, _ => Task.FromResult("token"));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            return answers[Math.Min(_next++, answers.Length - 1)](request);
        }
    }
}
