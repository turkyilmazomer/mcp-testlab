using System.Net;
using System.Text;
using McpSentinel.Orchestration.OAuth;

namespace McpSentinel.Cli.Tests;

/// <summary>The protections of the OAuth client that a well-behaved fixture never exercises (ADR-022).</summary>
public sealed class OAuthClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly AuthorizationServer Server = new("https://as.example.test/", "https://as.example.test/token", null, null, [])
    {
        AuthorizationEndpoint = "https://as.example.test/authorize", IssuerInResponse = true,
    };

    private static readonly Uri Resource = new("https://mcp.example.test/mcp");

    private static BrowserAuthorization Started() =>
        DelegatedOAuthClient.StartBrowserAuthorization(Server, "client-1", ["flights:search"], Resource, new Uri("http://127.0.0.1:5000/callback"));

    [Fact]
    public void The_sign_in_url_carries_pkce_s256_state_and_the_resource_and_a_fresh_verifier_each_time()
    {
        var a = Started();
        var b = Started();
        var query = a.Url.Query;
        Assert.StartsWith("https://as.example.test/authorize?response_type=code&client_id=client-1", a.Url.ToString(), StringComparison.Ordinal);
        Assert.Contains("code_challenge_method=S256", query, StringComparison.Ordinal);
        Assert.Contains("resource=https%3A%2F%2Fmcp.example.test%2Fmcp", query, StringComparison.Ordinal);
        Assert.DoesNotContain(a.CodeVerifier, query, StringComparison.Ordinal);   // only the challenge travels
        Assert.True(a.CodeVerifier.Length >= 43);
        Assert.NotEqual((a.State, a.CodeVerifier), (b.State, b.CodeVerifier));
    }

    [Theory]
    [InlineData("wrong-state", true, "invalid_state")]
    [InlineData(null, false, "invalid_issuer")]
    [InlineData(null, true, "access_denied")]
    public async Task A_forged_mixed_up_or_refused_sign_in_response_is_rejected_before_any_token_request(string? state, bool issuerRight, string error)
    {
        var started = Started();
        var response = new Dictionary<string, string> { ["code"] = "c", ["state"] = state ?? started.State, ["iss"] = issuerRight ? "https://as.example.test/" : "https://evil.example/" };
        if (error == "access_denied") response["error"] = "access_denied";
        var calls = 0;
        using var client = new DelegatedOAuthClient(new Stub(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK); }));
        var refused = await Assert.ThrowsAsync<OAuthException>(() => client.CompleteBrowserAuthorizationAsync(Server, "client-1", started, response, Resource, [], Ct));
        Assert.Equal(error, refused.Error);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Tokens_never_travel_to_a_plain_http_endpoint_except_on_loopback()
    {
        using var client = new DelegatedOAuthClient(new Stub(_ => new HttpResponseMessage(HttpStatusCode.OK)));
        var credential = new OAuthCredential
        {
            Resource = Resource.ToString(), Issuer = "http://as.example.test/", TokenEndpoint = "http://as.example.test/token", ClientId = "c", RefreshToken = "r",
        };
        Assert.Equal("insecure_endpoint", (await Assert.ThrowsAsync<OAuthException>(() => client.RefreshAsync(credential, Ct))).Error);
    }

    [Fact]
    public async Task Metadata_that_names_another_issuer_is_refused()
    {
        using var client = new DelegatedOAuthClient(new Stub(request => request.RequestUri!.AbsolutePath switch
        {
            "/.well-known/oauth-protected-resource/mcp" => Json("""{"resource":"https://mcp.example.test/mcp","authorization_servers":["https://as.example.test/"]}"""),
            "/.well-known/oauth-authorization-server" => Json("""{"issuer":"https://evil.example/","token_endpoint":"https://evil.example/token"}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        }));
        Assert.Equal("issuer_mismatch", (await Assert.ThrowsAsync<OAuthException>(() => client.DiscoverAsync(Resource, Ct))).Error);
    }

    [Fact]
    public async Task A_rotated_refresh_token_is_returned_to_keep_and_a_non_bearer_token_is_refused()
    {
        var credential = new OAuthCredential
        {
            Resource = Resource.ToString(), Issuer = "https://as.example.test/", TokenEndpoint = "https://as.example.test/token", ClientId = "c", RefreshToken = "old",
        };
        string? sent = null;
        using (var client = new DelegatedOAuthClient(new Stub(request =>
               {
                   sent = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                   return Json("""{"access_token":"a","token_type":"Bearer","expires_in":60,"refresh_token":"new"}""");
               })))
        {
            var grant = await client.RefreshAsync(credential, Ct);
            Assert.Equal(("a", "new", true), (grant.AccessToken, grant.Credential.RefreshToken, grant.Rotated));
            Assert.Contains("resource=https%3A%2F%2Fmcp.example.test%2Fmcp", sent, StringComparison.Ordinal);
        }

        using var dpop = new DelegatedOAuthClient(new Stub(_ => Json("""{"access_token":"a","token_type":"DPoP"}""")));
        Assert.Equal("unsupported_token_type", (await Assert.ThrowsAsync<OAuthException>(() => dpop.RefreshAsync(credential, Ct))).Error);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer(request));
    }
}
