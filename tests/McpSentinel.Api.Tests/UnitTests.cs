using System.Net;
using McpSentinel.Api.Auth;
using McpSentinel.Api.Endpoints;
using McpSentinel.Application.Iam;
using McpSentinel.Domain.Iam;
using Microsoft.AspNetCore.Http;

namespace McpSentinel.Api.Tests;

/// <summary>Pure parts of identity handling; no database or IdP needed.</summary>
public sealed class UnitTests
{
    [Fact]
    public void Token_strings_round_trip_and_reject_lookalikes()
    {
        var (token, prefix, hash) = ApiTokenFormat.New(TokenKind.Ci);
        Assert.Equal(ApiTokenFormat.Length, token.Length);
        Assert.True(ApiTokenFormat.TryParse(token, out var kind, out var parsed));
        Assert.Equal(TokenKind.Ci, kind);
        Assert.Equal(prefix, parsed);
        Assert.Equal(hash, ApiTokenFormat.Hash(token));

        Assert.False(ApiTokenFormat.TryParse(token + "x", out _, out _));
        Assert.False(ApiTokenFormat.TryParse("sntx_" + token[5..], out _, out _));
        Assert.False(ApiTokenFormat.TryParse(token[..5] + "ABCDEFGHIJKL" + token[17..], out _, out _));   // prefix is lower-case base32
        Assert.False(ApiTokenFormat.TryParse(token[..^1] + "=", out _, out _));
        Assert.NotEqual(ApiTokenFormat.New(TokenKind.Ci).Prefix, prefix);
    }

    [Theory]
    [InlineData(null, "/")]
    [InlineData("/projects/inventory", "/projects/inventory")]
    [InlineData("/projects/x?tab=runs#top", "/projects/x?tab=runs#top")]
    [InlineData("https://evil.example/", "/")]
    [InlineData("//evil.example", "/")]
    [InlineData("/\\evil.example", "/")]
    [InlineData("/API/v1/me", "/")]
    [InlineData("/bff", "/")]
    [InlineData("/internal/v1/jobs", "/")]
    [InlineData("/apiary", "/apiary")]
    [InlineData("/x\r\nSet-Cookie: a=b", "/")]
    public void Return_paths(string? input, string expected) => Assert.Equal(expected, IamEndpoints.SafeReturnPath(input, "/"));

    [Theory]
    [InlineData(null, Authentication.Cookie)]
    [InlineData("Basic abc", Authentication.Cookie)]
    [InlineData("Bearer eyJhbGciOi.x.y", Authentication.Bearer)]
    [InlineData("Bearer sntp_abc", Authentication.ApiToken)]
    [InlineData("bearer sntc_abc", Authentication.ApiToken)]
    [InlineData("Bearer sntw_abc", Authentication.Bearer)]   // a worker key is no person: JwtBearer refuses it
    public void Scheme_selection(string? header, string expected)
    {
        var http = new DefaultHttpContext();
        if (header is not null) http.Request.Headers.Authorization = header;
        Assert.Equal(expected, Authentication.SelectScheme(http));
    }

    [Theory]
    [InlineData("/internal/v1/workers/register", "Bearer sntw_abc", true, Authentication.WorkerKey)]
    [InlineData("/internal/v1/workers/register", "Bearer eyJ.x.y", true, Authentication.Worker)]
    [InlineData("/internal/v1/workers/register", "Bearer eyJ.x.y", false, Authentication.WorkerKey)]
    [InlineData("/api/v1/me", "Bearer eyJ.x.y", false, Authentication.ApiToken)]   // no IdP: only Sentinel tokens
    [InlineData("/api/v1/me", null, false, Authentication.Cookie)]
    public void Scheme_selection_with_worker_keys_and_without_an_identity_provider(string path, string? header, bool oidc, string expected)
    {
        var http = new DefaultHttpContext();
        http.Request.Path = path;
        if (header is not null) http.Request.Headers.Authorization = header;
        Assert.Equal(expected, Authentication.SelectScheme(http, oidc));
    }

    [Fact]
    public void Platform_admins_get_no_project_permissions_and_tokens_are_intersected()
    {
        var project = Guid.NewGuid();
        var permissions = EffectivePermissions.From([new("platform.admin", null), new("project.read", project), new("executions.run", project)]);
        Assert.True(permissions.Has("platform.admin", null));
        Assert.False(permissions.Has("platform.admin", project));
        Assert.False(permissions.Has("project.read", null));
        Assert.False(permissions.Has("project.read", Guid.NewGuid()));

        var limited = permissions.LimitTo(new HashSet<string> { "project.read", "results.read" });
        Assert.True(limited.Has("project.read", project));
        Assert.False(limited.Has("executions.run", project));
        Assert.False(limited.Has("results.read", project));   // a scope adds nothing the owner lacks
        Assert.False(limited.Has("platform.admin", null));
    }

    [Fact]
    public void Configuration_problems_are_reported()
    {
        var problems = new SentinelAuthOptions { Authority = "http://idp", ClientSecret = "", SameSite = SameSiteMode.None, ClockSkewSeconds = 600 }.Problems();
        Assert.Contains(problems, p => p.Contains("HTTPS", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("ClientSecret", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("SameSite", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("ClockSkew", StringComparison.Ordinal));
        Assert.Empty(new SentinelAuthOptions { Authority = "https://idp", ClientSecret = "s" }.Problems());
        Assert.Contains(new SentinelAuthOptions().Problems(), p => p.Contains("enable local accounts", StringComparison.Ordinal));
        Assert.Empty(new SentinelAuthOptions().Problems(localAccounts: true));
    }

    [Fact]
    public void Only_a_draft_scenario_version_can_be_edited_and_only_a_version_in_review_decided()
    {
        var hash = new byte[32];
        var content = new Domain.Scenarios.ScenarioContent("demo.edit", "inventory", "T", "functional", "functional", "medium", "{}", hash, [], []);
        var scenario = Domain.Scenarios.Scenario.Create(Guid.NewGuid(), "demo.edit", Guid.NewGuid(), DateTime.UtcNow);
        var author = Guid.NewGuid();
        var version = scenario.NewVersion(content, Domain.Scenarios.ScenarioOrigin.Manual, null, author, DateTime.UtcNow);
        Assert.Throws<Domain.Common.DomainException>(() => version.Decide(Domain.Scenarios.ApprovalDecision.Approved, Guid.NewGuid(), hash, true, DateTime.UtcNow));
        version.Submit(DateTime.UtcNow);
        Assert.Equal("invalid-state", Assert.Throws<Domain.Common.DomainException>(() => version.Edit(content, "demo.edit", author)).Code);
        version.Decide(Domain.Scenarios.ApprovalDecision.Approved, Guid.NewGuid(), hash, true, DateTime.UtcNow);
        Assert.Equal("invalid-state", Assert.Throws<Domain.Common.DomainException>(() => version.Edit(content, "demo.edit", author)).Code);
        Assert.Equal("invalid-state", Assert.Throws<Domain.Common.DomainException>(() => version.Submit(DateTime.UtcNow)).Code);
    }

    [Fact]
    public void Only_approved_versions_join_a_dataset_draft_and_a_published_version_is_final()
    {
        var hash = new byte[32];
        var content = new Domain.Scenarios.ScenarioContent("demo.gold", "inventory", "T", "functional", "functional", "medium", "{}", hash, [], []);
        var (projectId, serverId, user) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var scenario = Domain.Scenarios.Scenario.Create(projectId, "demo.gold", serverId, DateTime.UtcNow);
        var version = scenario.NewVersion(content, Domain.Scenarios.ScenarioOrigin.Manual, null, user, DateTime.UtcNow);
        var dataset = Domain.Datasets.GoldenDataset.Create(projectId, "gold", "Gold", null, serverId, DateTime.UtcNow);
        var draft = dataset.NewVersion(null, user, DateTime.UtcNow);
        Assert.Equal("not-approved", Assert.Throws<Domain.Common.DomainException>(() => draft.Put(dataset, scenario, version, DateTime.UtcNow)).Code);
        Assert.Equal("empty-dataset", Assert.Throws<Domain.Common.DomainException>(() => draft.Publish(hash, hash, null, user, DateTime.UtcNow)).Code);
        version.Submit(DateTime.UtcNow);
        version.Decide(Domain.Scenarios.ApprovalDecision.Approved, Guid.NewGuid(), hash, true, DateTime.UtcNow);
        draft.Put(dataset, scenario, version, DateTime.UtcNow);
        Assert.Equal("manifest-changed", Assert.Throws<Domain.Common.DomainException>(() => draft.Publish(hash, [.. Enumerable.Repeat((byte)1, 32)], null, user, DateTime.UtcNow)).Code);
        Assert.Equal("invalid-state", Assert.Throws<Domain.Common.DomainException>(() => draft.Retire("x", user, DateTime.UtcNow)).Code);
        draft.Publish(hash, hash, "v1", user, DateTime.UtcNow);
        Assert.Equal("invalid-state", Assert.Throws<Domain.Common.DomainException>(() => draft.Remove(scenario.Id, DateTime.UtcNow)).Code);
        Assert.Equal("invalid-state", Assert.Throws<Domain.Common.DomainException>(() => draft.Put(dataset, scenario, version, DateTime.UtcNow)).Code);
        Assert.Equal("invalid-state", Assert.Throws<Domain.Common.DomainException>(() => draft.Publish(hash, hash, null, user, DateTime.UtcNow)).Code);
        var next = dataset.NewVersion(draft, user, DateTime.UtcNow);
        Assert.Equal((2, version.Id), (next.VersionNumber, next.Entries.Single().ScenarioVersionId));   // starts from the published entries
    }

    [Fact]
    public void Generated_versions_keep_their_request_through_revisions_and_a_finished_generation_stays_finished()
    {
        var hash = new byte[32];
        var content = new Domain.Scenarios.ScenarioContent("gen.demo", "inventory", "T", "functional", "functional", "medium", "{}", hash, [], []);
        var (projectId, serverId, user, requestId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var scenario = Domain.Scenarios.Scenario.Create(projectId, "gen.demo", serverId, DateTime.UtcNow);
        Assert.Equal("invalid-origin", Assert.Throws<Domain.Common.DomainException>(() =>
            scenario.NewVersion(content, Domain.Scenarios.ScenarioOrigin.Manual, null, user, DateTime.UtcNow, requestId)).Code);
        var v1 = scenario.NewVersion(content, Domain.Scenarios.ScenarioOrigin.Generated, null, user, DateTime.UtcNow, requestId);
        v1.Submit(DateTime.UtcNow);
        v1.Decide(Domain.Scenarios.ApprovalDecision.Approved, Guid.NewGuid(), hash, true, DateTime.UtcNow);
        var v2 = scenario.Revise(v1, content, user, DateTime.UtcNow);
        Assert.Equal((Domain.Scenarios.ScenarioOrigin.Generated, (Guid?)requestId), (v2.Origin, v2.GenerationRequestId));

        var request = Domain.Scenarios.GenerationRequest.Request(projectId, serverId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), user, null, "scenario-gen@1",
            "{}", null, "{}", DateTime.UtcNow);
        request.Start("""{"existing":0}""");
        request.Complete(1, 0, "{}", DateTime.UtcNow);
        request.Fail("late", DateTime.UtcNow);   // a late failure (job completion, reaper) changes nothing
        Assert.Equal((Domain.Scenarios.GenerationStatus.Completed, (string?)null), (request.Status, request.Error));
        Assert.Equal("generation-finished", Assert.Throws<Domain.Common.DomainException>(() => request.Complete(2, 0, "{}", DateTime.UtcNow)).Code);
        Assert.Equal("generation-finished", Assert.Throws<Domain.Common.DomainException>(() => request.Start("{}")).Code);
    }
}

/// <summary>A dashboard OAuth sign-in (ADR-022) is single-use and short-lived.</summary>
public sealed class ResultDeliveryUnitTests
{
    [Fact]
    public async Task A_result_is_handed_over_again_after_a_connection_error_a_timeout_or_a_server_error()
    {
        Worker.JobRunner.DeliveryWaits = [TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1)];
        var failures = new Queue<Exception>([new HttpRequestException("connection reset"), new TaskCanceledException("timeout"),
            new Worker.PlatformException(HttpStatusCode.ServiceUnavailable, null, "starting")]);
        var calls = 0;
        await Worker.JobRunner.DeliverAsync(() => { calls++; return failures.TryDequeue(out var ex) ? Task.FromException(ex) : Task.CompletedTask; }, CancellationToken.None);
        Assert.Equal(4, calls);

        // Out of attempts: the last failure is reported, the job fails as before.
        calls = 0;
        await Assert.ThrowsAsync<HttpRequestException>(() => Worker.JobRunner.DeliverAsync(() => { calls++; return Task.FromException(new HttpRequestException("down")); }, CancellationToken.None));
        Assert.Equal(4, calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]      // the lease was lost: another worker owns the job
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_refusal_is_final(HttpStatusCode status)
    {
        Worker.JobRunner.DeliveryWaits = [TimeSpan.FromMilliseconds(1)];
        var calls = 0;
        await Assert.ThrowsAsync<Worker.PlatformException>(() =>
            Worker.JobRunner.DeliverAsync(() => { calls++; return Task.FromException(new Worker.PlatformException(status, "lease-lost", "no")); }, CancellationToken.None));
        Assert.Equal(1, calls);
    }
}

public sealed class SecretNameUnitTests
{
    [Fact]
    public void A_provider_credential_never_replaces_a_server_secret_of_the_same_name()
    {
        // The worker finds secrets by name: the model provider's key would have gone to the MCP server as its bearer.
        var values = new Dictionary<string, string> { ["OPENAI_API_KEY"] = "the-projects-own-server-token" };
        var ex = Assert.Throws<Application.Common.ConflictException>(() =>
            Application.Workers.WorkerProtocolService.AddProviderCredential(values, "OPENAI_API_KEY", "the-providers-global-key"));
        Assert.Equal("secret-name-collision", ex.Code);
        Assert.Equal("the-projects-own-server-token", values["OPENAI_API_KEY"]);

        Application.Workers.WorkerProtocolService.AddProviderCredential(values, "ANTHROPIC_KEY", "k");
        Application.Workers.WorkerProtocolService.AddProviderCredential(values, "ANTHROPIC_KEY", "k");   // two models of one provider
        Assert.Equal("k", values["ANTHROPIC_KEY"]);
    }

    [Fact]
    public void The_default_oauth_secret_name_is_readable_and_differs_for_every_server_and_environment()
    {
        var name = Application.Registry.ServerRegistryService.OAuthSecretName("inventory", "test");
        Assert.Matches("^OAUTH_INVENTORY_TEST_[0-9A-F]{6}$", name);
        Assert.Equal(name, Application.Registry.ServerRegistryService.OAuthSecretName("inventory", "test"));
        // These pairs used to share one name, so signing in to one replaced the other's credential.
        Assert.NotEqual(Application.Registry.ServerRegistryService.OAuthSecretName("my-server", "dev"), Application.Registry.ServerRegistryService.OAuthSecretName("my_server", "dev"));
        Assert.NotEqual(Application.Registry.ServerRegistryService.OAuthSecretName("a", "b-c"), Application.Registry.ServerRegistryService.OAuthSecretName("a-b", "c"));
        var longName = Application.Registry.ServerRegistryService.OAuthSecretName(new string('s', 60), new string('e', 30));
        Assert.True(longName.Length <= 64, longName);
        Assert.Matches("^[A-Z0-9_]+$", longName);
    }
}

public sealed class OAuthSignInUnitTests
{
    private static readonly DateTime Now = new(2026, 12, 19, 10, 0, 0, DateTimeKind.Utc);

    private static Domain.Registry.OAuthSignIn Started() =>
        Domain.Registry.OAuthSignIn.Start(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "https://mcp.example/mcp", ["a"],
            "https://sentinel/bff/oauth/callback", "OAUTH_X_TEST", Now);

    [Fact]
    public void A_sign_in_expires_after_fifteen_minutes()
    {
        var signIn = Started();
        Assert.False(signIn.IsExpired(Now.AddMinutes(14)));
        Assert.True(signIn.IsExpired(Now.AddMinutes(16)));
    }

    [Fact]
    public void Only_the_starter_exchanges_and_nothing_reusable_stays_afterwards()
    {
        var signIn = Started();
        signIn.Prepared("https://login.example/authorize", "state-1", [1], "client", "https://login.example", "https://login.example/token", true);
        Assert.Equal(Domain.Registry.OAuthSignIn.HashState("state-1"), signIn.StateHash);
        signIn.CodeReturned([2], "https://login.example");
        Assert.Equal("not-your-sign-in", Assert.Throws<Domain.Common.DomainException>(() => signIn.Exchange(Guid.NewGuid(), Guid.NewGuid())).Code);
        signIn.Exchange(signIn.RequestedByUserId, Guid.NewGuid());
        signIn.Complete(Now.AddMinutes(1));
        Assert.Equal(((byte[]?)null, (byte[]?)null), (signIn.CodeCiphertext, signIn.VerifierCiphertext));
        Assert.Throws<Domain.Common.DomainException>(() => signIn.CodeReturned([3], null));   // a replayed return changes nothing
    }
}
