using System.Net.Http.Json;
using System.Text.Json.Nodes;
using McpSentinel.Cli.Remote;
using McpSentinel.Tests.Shared;

namespace McpSentinel.Cli.Tests;

/// <summary>
/// Delegated OAuth for MCP servers that need a person's account (ADR-022): <c>sentinel auth login</c>
/// with dynamic registration and the device code flow against the fixture's own authorization server, then discovery and
/// runs that refresh the token — which rotates on every use, so the spent one must never be presented again (the fixture
/// detects reuse and revokes the family, as OAuth 2.1 servers do).
/// </summary>
[Collection(CliProcess.Name)]
public sealed class OAuthCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sentinel-oauth-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Credentials => Path.Combine(_dir, "home", "oauth-credentials.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private async Task<(int Code, string Out, string Err)> Sentinel(params string[] args)
    {
        using var o = new StringWriter();
        using var e = new StringWriter();
        var code = await SentinelCli.InvokeAsync(args, o, e, new CliHost
        {
            Environment = name => name == "SENTINEL_OAUTH_CREDENTIALS" ? Credentials : null,
            OAuthDelay = (_, _) => Task.CompletedTask,   // the fixture approves on the second poll; no need to wait a second
            OpenBrowser = ActAsBrowserAsync,
        }, Ct);
        return (code, o.ToString(), e.ToString());
    }

    /// <summary>The person's browser: opens the sign-in page (the fixture approves at once) and follows the redirect home.</summary>
    private async Task ActAsBrowserAsync(Uri url)
    {
        Opened.Add(url);
        using var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var page = await browser.GetAsync(url, Ct);
        Assert.Equal(System.Net.HttpStatusCode.Redirect, page.StatusCode);
        Assert.StartsWith("http://127.0.0.1:", page.Headers.Location!.ToString(), StringComparison.Ordinal);   // back to this machine only
        // Browsers ask for other paths too (favicon): refused, and the sign-in still waits for its callback.
        using (var favicon = await browser.GetAsync(new Uri(page.Headers.Location!, "/favicon.ico"), Ct))
            Assert.Equal(System.Net.HttpStatusCode.NotFound, favicon.StatusCode);
        using var home = await browser.GetAsync(page.Headers.Location, Ct);   // the CLI is already listening
        Assert.Contains("You can close this window", await home.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    private List<Uri> Opened { get; } = [];

    private string Project(Uri url, string auth = "{ type: oauth, scopes: [flights:search] }")
    {
        var file = Path.Combine(_dir, "sentinel.yaml");
        File.WriteAllText(file, $$"""
            apiVersion: sentinel/v1
            kind: Project
            metadata: { project: oauth-test }
            servers:
              - key: inventory
                environments:
                  oauth: { transport: streamable-http, url: "{{url}}", auth: {{auth}} }
            defaults: { environment: oauth }
            """);
        File.WriteAllText(Path.Combine(_dir, "stock.yaml"), """
            apiVersion: sentinel/v1
            kind: Scenario
            metadata: { key: inventory.oauth-stock, title: get_stock behind OAuth, category: functional, type: functional }
            spec:
              server: inventory
              steps:
                - id: read
                  call: get_stock
                  arguments: { sku: AB-1234, warehouse: IST }
                  assertions:
                    - { id: ok, type: execution-succeeded }
            """);
        return file;
    }

    private static async Task<JsonObject> CountersAsync(Uri url)
    {
        using var http = new HttpClient();
        return (await http.GetFromJsonAsync<JsonObject>(new Uri(url, "/fixture/oauth"), Ct))!;
    }

    [Fact]
    public async Task Sign_in_once_then_discover_and_run_with_rotating_refresh_tokens_that_are_never_reused()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern, "--oauth");
        var project = Project(fixture.Url);

        // Not signed in: nothing connects, and the message says what to do.
        Assert.Equal(ExitCodes.AuthenticationFailed, (await Sentinel("auth", "status", "--project", project, "--server", "inventory")).Code);
        var before = await Sentinel("discover", "--project", project, "--server", "inventory");
        Assert.Equal(ExitCodes.InvalidInput, before.Code);
        Assert.Contains("sentinel auth login --server inventory", before.Err, StringComparison.Ordinal);

        // Sign-in in the browser: dynamic registration for this loopback redirect, PKCE, state and issuer checked.
        var login = await Sentinel("auth", "login", "--project", project, "--server", "inventory");
        Assert.True(login.Code == ExitCodes.Passed, login.Out + login.Err);
        var opened = Assert.Single(Opened);
        Assert.Contains("code_challenge_method=S256", opened.Query, StringComparison.Ordinal);
        Assert.Contains("resource=" + Uri.EscapeDataString(fixture.Url.ToString()), opened.Query, StringComparison.Ordinal);
        Assert.Contains("scope=flights%3Asearch", opened.Query, StringComparison.Ordinal);
        Assert.Contains(opened.ToString(), login.Out, StringComparison.Ordinal);   // printed too, for machines without a browser
        Assert.Contains("Signed in to " + fixture.Url, login.Out, StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Credentials));
        var stored = await File.ReadAllTextAsync(Credentials, Ct);
        Assert.Contains("refresh-", stored, StringComparison.Ordinal);
        Assert.DoesNotContain("access-", stored, StringComparison.Ordinal);   // access tokens are never stored
        var firstCredential = stored;
        Assert.Contains("flights:search", (await Sentinel("auth", "status", "--project", project, "--server", "inventory")).Out, StringComparison.Ordinal);

        // Discovery and a run: each obtains an access token with the refresh token, which rotates and is kept.
        var discover = await Sentinel("discover", "--project", project, "--server", "inventory", "--out", Path.Combine(_dir, "discovery.json"));
        Assert.True(discover.Code == ExitCodes.Passed, discover.Out + discover.Err);
        Assert.Contains("get_stock", await File.ReadAllTextAsync(Path.Combine(_dir, "discovery.json"), Ct), StringComparison.Ordinal);
        var run = await Sentinel("run", Path.Combine(_dir, "stock.yaml"), "--project", project, "--report", $"json:{Path.Combine(_dir, "run.json")}");
        Assert.True(run.Code == ExitCodes.Passed, run.Out + run.Err);
        var counters = await CountersAsync(fixture.Url);
        Assert.Equal((1, 2, 0), (counters["registrations"]!.GetValue<int>(), counters["refreshes"]!.GetValue<int>(), counters["reuseDetected"]!.GetValue<int>()));
        Assert.NotEqual(firstCredential, await File.ReadAllTextAsync(Credentials, Ct));   // the rotated token replaced the spent one
        var report = await File.ReadAllTextAsync(Path.Combine(_dir, "run.json"), Ct);
        Assert.DoesNotContain("refresh-", report, StringComparison.Ordinal);
        Assert.DoesNotContain("access-", report, StringComparison.Ordinal);

        // Both tokens are in the masking policy of the run, wherever a server or model might echo them.
        var resolver = new Orchestration.ProjectResolver(Scenarios.DocumentLoader.LoadProjectFile(project).Value!, new Orchestration.EnvironmentSecretResolver())
        {
            OAuthCredentials = new Orchestration.OAuth.FileOAuthCredentialStore(Credentials),
        };
        var (endpoint, _) = await resolver.ResolveServerAsync("inventory", "oauth", Ct);
        var bearer = endpoint.Headers["Authorization"]["Bearer ".Length..];
        var kept = (await new Orchestration.OAuth.FileOAuthCredentialStore(Credentials).GetAsync(fixture.Url.ToString(), Ct))!.RefreshToken;
        Assert.Contains(bearer, resolver.MaskingPolicy().SecretValues);
        Assert.Contains(kept, resolver.MaskingPolicy().SecretValues);

        // A copy of the spent credential (e.g. an old backup) is refused, and the server revokes the whole family.
        await File.WriteAllTextAsync(Credentials, firstCredential, Ct);
        var replay = await Sentinel("discover", "--project", project, "--server", "inventory");
        Assert.Equal(ExitCodes.InvalidInput, replay.Code);
        Assert.Contains("no longer valid", replay.Err, StringComparison.Ordinal);
        Assert.Equal(1, (await CountersAsync(fixture.Url))["reuseDetected"]!.GetValue<int>());

        // Signed in again: export for a CI secret, then logout forgets it.
        Assert.Equal(ExitCodes.Passed, (await Sentinel("auth", "login", "--project", project, "--server", "inventory")).Code);
        var export = await Sentinel("auth", "export", "--project", project, "--server", "inventory");
        Assert.Equal(ExitCodes.Passed, export.Code);
        Assert.Equal(fixture.Url.ToString(), JsonNode.Parse(export.Out)!["resource"]!.GetValue<string>());
        Assert.Contains("This is a secret", export.Err, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Passed, (await Sentinel("auth", "logout", "--project", project, "--server", "inventory")).Code);
        Assert.Equal(ExitCodes.AuthenticationFailed, (await Sentinel("auth", "status", "--project", project, "--server", "inventory")).Code);
    }

    [Fact]
    public async Task A_ci_secret_holds_the_exported_credential_and_a_rotation_is_reported_because_the_secret_is_now_spent()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern, "--oauth");
        var project = Project(fixture.Url);
        Assert.Equal(ExitCodes.Passed, (await Sentinel("auth", "login", "--project", project, "--server", "inventory")).Code);
        var exported = (await Sentinel("auth", "export", "--project", project, "--server", "inventory")).Out.Trim();
        Project(fixture.Url, "{ type: oauth, scopes: [flights:search], refreshToken: \"${secret:INVENTORY_OAUTH}\" }");

        Environment.SetEnvironmentVariable("SENTINEL_SECRET_INVENTORY_OAUTH", exported);
        try
        {
            var run = await Sentinel("run", Path.Combine(_dir, "stock.yaml"), "--project", project);
            Assert.True(run.Code == ExitCodes.Passed, run.Out + run.Err);
            Assert.Contains("that secret is now spent", run.Err, StringComparison.Ordinal);

            // A credential is bound to its server (RFC 8707): the same secret is refused for another server.
            await using var other = await Fixtures.StartHttpAsync(Fixtures.Modern, "--oauth");
            Project(other.Url, "{ type: oauth, scopes: [flights:search], refreshToken: \"${secret:INVENTORY_OAUTH}\" }");
            var elsewhere = await Sentinel("discover", "--project", project, "--server", "inventory");
            Assert.Equal(ExitCodes.InvalidInput, elsewhere.Code);
            Assert.Contains("bound to its server", elsewhere.Err, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SENTINEL_SECRET_INVENTORY_OAUTH", null);
        }
    }

    [Fact]
    public async Task A_server_registered_on_the_platform_is_signed_in_by_its_address_without_a_project_file()
    {
        // The dashboard's server page shows these commands: no sentinel.yaml on the person's machine is needed.
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern, "--oauth");
        var url = fixture.Url.ToString();
        Assert.Equal(ExitCodes.AuthenticationFailed, (await Sentinel("auth", "status", "--url", url)).Code);
        var login = await Sentinel("auth", "login", "--url", url, "--scope", "flights:search");
        Assert.True(login.Code == ExitCodes.Passed, login.Out + login.Err);
        Assert.Contains($"sentinel auth export --url {url}", login.Out, StringComparison.Ordinal);
        Assert.Contains("flights:search", (await Sentinel("auth", "status", "--url", url)).Out, StringComparison.Ordinal);
        var exported = await Sentinel("auth", "export", "--url", url);
        Assert.Equal(ExitCodes.Passed, exported.Code);

        // The exported sign-in works where the platform's workers use it: as the secret behind auth.refreshToken.
        var project = Project(fixture.Url, "{ type: oauth, scopes: [flights:search], refreshToken: \"${secret:INVENTORY_OAUTH}\" }");
        Environment.SetEnvironmentVariable("SENTINEL_SECRET_INVENTORY_OAUTH", exported.Out.Trim());
        try
        {
            var run = await Sentinel("run", Path.Combine(_dir, "stock.yaml"), "--project", project);
            Assert.True(run.Code == ExitCodes.Passed, run.Out + run.Err);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SENTINEL_SECRET_INVENTORY_OAUTH", null);
        }

        Assert.Equal(ExitCodes.Passed, (await Sentinel("auth", "logout", "--url", url)).Code);
        Assert.Equal(ExitCodes.AuthenticationFailed, (await Sentinel("auth", "status", "--url", url)).Code);
    }

    [Theory]
    [InlineData(new[] { "auth", "login" }, "Pass --url with its address")]
    [InlineData(new[] { "auth", "login", "--server", "test1", "--project", "/no/such/sentinel.yaml" }, "There is no sentinel.yaml here, so the server 'test1' cannot be looked up")]
    [InlineData(new[] { "auth", "export", "--server", "test1", "--project", "/no/such/sentinel.yaml" }, "sentinel auth export --url https://")]
    [InlineData(new[] { "auth", "login", "--url", "http://mcp.example.com/mcp" }, "OAuth needs https")]
    [InlineData(new[] { "auth", "login", "--url", "https://mcp.example.com/mcp", "--server", "inventory" }, "not both")]
    [InlineData(new[] { "auth", "login", "--url", "mcp.example.com" }, "is not an http(s) address")]
    public async Task A_sign_in_that_cannot_work_says_what_to_type_instead(string[] args, string advice)
    {
        var result = await Sentinel(args);
        Assert.Equal(ExitCodes.InvalidInput, result.Code);
        Assert.Contains(advice, result.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_server_missing_from_sentinel_yaml_names_the_ones_it_defines()
    {
        var project = Project(new Uri("https://mcp.example.com/mcp"));
        var result = await Sentinel("auth", "login", "--project", project, "--server", "test1");
        Assert.Equal(ExitCodes.InvalidInput, result.Code);
        Assert.Contains("(it defines: inventory)", result.Err, StringComparison.Ordinal);
        Assert.Contains("--url", result.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_device_code_flow_signs_in_without_a_browser_on_this_machine()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern, "--oauth");
        var project = Project(fixture.Url);
        var login = await Sentinel("auth", "login", "--project", project, "--server", "inventory", "--device");
        Assert.True(login.Code == ExitCodes.Passed, login.Out + login.Err);
        Assert.Matches("Open http://127\\.0\\.0\\.1:\\d+/device\\?user_code=[0-9A-F]{8}", login.Out);
        Assert.Empty(Opened);
        Assert.Equal(ExitCodes.Passed, (await Sentinel("discover", "--project", project, "--server", "inventory")).Code);
    }

    [Theory]
    [InlineData("{ type: oauth, token: \"${secret:X}\" }")]
    [InlineData("{ type: bearer, scopes: [a] }")]
    [InlineData("{ type: bearer }")]
    [InlineData("{ type: oauth, scopes: [\"has space\"] }")]
    public async Task Invalid_oauth_configuration_is_refused_by_the_schema(string auth)
    {
        var project = Project(new Uri("https://mcp.example.test/mcp"), auth);
        Assert.Equal(ExitCodes.InvalidInput, (await Sentinel("validate", "--project", project, Path.Combine(_dir, "stock.yaml"))).Code);
    }
}
