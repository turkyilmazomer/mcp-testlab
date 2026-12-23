using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Application.Secrets;
using McpSentinel.Contracts.Models;
using McpSentinel.Contracts.Secrets;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Infrastructure.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static McpSentinel.Api.Tests.ApiTokenTests;

namespace McpSentinel.Api.Tests;

/// <summary>Data Protection key ring and the built-in secret store (ADR-012, SECURITY §6, DEPLOYMENT §8).</summary>
public sealed class SecretTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private const string Value = "s3cr3t-Değer-🔑";

    private SqlServerFixture Sql { get; } = sql;

    [Fact]
    public async Task The_key_ring_is_in_sql_and_encrypted_with_the_certificate()
    {
        var (owner, _) = await ServerWithEnvironmentAsync();
        await owner.PutAsJsonAsync("/api/v1/projects/stock/secrets/STOCK_TOKEN", new PutSecretRequest(Value, null), Ct);

        await using var db = Host.Db();
        var keys = await db.DataProtectionKeys.AsNoTracking().ToListAsync(Ct);
        Assert.NotEmpty(keys);
        Assert.All(keys, k =>
        {
            Assert.Contains("EncryptedXmlDecryptor", k.Xml, StringComparison.Ordinal);   // key material encrypted with the certificate
            Assert.DoesNotContain("<value>", k.Xml, StringComparison.Ordinal);            // no plaintext master key
        });

        var secret = await db.Secrets.AsNoTracking().SingleAsync(Ct);
        Assert.Contains(keys, k => k.FriendlyName == "key-" + secret.KeyId);
        Assert.Equal(-1, secret.Ciphertext.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Value)));
    }

    [Fact]
    public async Task Secrets_are_write_only_and_rotation_creates_a_new_version()
    {
        var (owner, _) = await ServerWithEnvironmentAsync();
        var path = "/api/v1/projects/stock/secrets/STOCK_TOKEN";

        var created = await owner.PutAsJsonAsync(path, new PutSecretRequest(Value, "Stock API token"), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var rotated = await owner.PutAsJsonAsync(path, new PutSecretRequest("rotated-value", "Stock API token"), Ct);
        Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
        var dto = (await rotated.Content.ReadFromJsonAsync<SecretDto>(Ct))!;
        Assert.Equal((2, "project"), (dto.Version, dto.Scope));
        Assert.NotNull(dto.RotatedUtc);

        var bodies = await created.Content.ReadAsStringAsync(Ct) + await rotated.Content.ReadAsStringAsync(Ct)
                     + await owner.GetStringAsync("/api/v1/projects/stock/secrets", Ct);
        Assert.DoesNotContain(Value, bodies, StringComparison.Ordinal);
        Assert.DoesNotContain("rotated-value", bodies, StringComparison.Ordinal);

        await AssertProblemAsync(owner.PutAsJsonAsync("/api/v1/projects/stock/secrets/bad-name", new PutSecretRequest("x", null), Ct), 400, "invalid-secret-name");
        await AssertProblemAsync(owner.PutAsJsonAsync("/api/v1/projects/stock/secrets/EMPTY", new PutSecretRequest("", null), Ct), 400, "invalid-secret-value");
    }

    [Fact]
    public async Task A_secret_resolves_only_through_a_binding_to_the_current_host()
    {
        var (owner, environmentId) = await ServerWithEnvironmentAsync();
        await owner.PutAsJsonAsync("/api/v1/projects/stock/secrets/STOCK_TOKEN", new PutSecretRequest(Value, null), Ct);
        var bindings = "/api/v1/projects/stock/servers/stock-mcp/environments/test/secret-bindings";

        await AssertResolveRefusedAsync(environmentId, "secret-not-bound");

        await AssertProblemAsync(owner.PostAsJsonAsync(bindings, new BindSecretRequest("MISSING"), Ct), 404, "secret-not-found");
        var bound = await owner.PostAsJsonAsync(bindings, new BindSecretRequest("STOCK_TOKEN"), Ct);
        Assert.Equal(HttpStatusCode.Created, bound.StatusCode);
        Assert.Equal("stock.test", (await bound.Content.ReadFromJsonAsync<SecretBindingDto>(Ct))!.BoundHost);
        await AssertProblemAsync(owner.PostAsJsonAsync(bindings, new BindSecretRequest("STOCK_TOKEN"), Ct), 409, "already-bound");
        Assert.Equal(Value, await ResolveAsync(r => r.ResolveForServerEnvironmentAsync(environmentId, "STOCK_TOKEN", Ct)));

        // The endpoint moves to another host: the binding is invalidated and the value is no longer released.
        await MoveAsync(owner, "https://elsewhere.example/mcp");
        await AssertResolveRefusedAsync(environmentId, "secret-not-bound");

        // Re-binding (a secrets.bind decision) to the new host releases it again.
        Assert.Equal("elsewhere.example", (await (await owner.PostAsJsonAsync(bindings, new BindSecretRequest("STOCK_TOKEN"), Ct)).Content.ReadFromJsonAsync<SecretBindingDto>(Ct))!.BoundHost);
        Assert.Equal(Value, await ResolveAsync(r => r.ResolveForServerEnvironmentAsync(environmentId, "STOCK_TOKEN", Ct)));

        // A secret in use cannot be deleted; after unbinding it can.
        await AssertProblemAsync(owner.DeleteAsync("/api/v1/projects/stock/secrets/STOCK_TOKEN", Ct), 409, "secret-in-use");
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync(bindings + "/STOCK_TOKEN", Ct)).StatusCode);
        await AssertResolveRefusedAsync(environmentId, "secret-not-bound");
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync("/api/v1/projects/stock/secrets/STOCK_TOKEN", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_binding_whose_host_no_longer_matches_is_refused_even_if_still_active()
    {
        // Defence in depth: invalidation normally prevents this; a stale active binding (e.g. a missed invalidation or a
        // direct database edit) still must not release the value to another host.
        var (owner, environmentId) = await ServerWithEnvironmentAsync();
        await owner.PutAsJsonAsync("/api/v1/projects/stock/secrets/STOCK_TOKEN", new PutSecretRequest(Value, null), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers/stock-mcp/environments/test/secret-bindings", new BindSecretRequest("STOCK_TOKEN"), Ct);
        await using (var db = Host.Db())
            await db.Database.ExecuteSqlRawAsync("UPDATE registry.SecretBindings SET BoundHost = 'old-host.example'", Ct);
        await AssertResolveRefusedAsync(environmentId, "secret-host-mismatch");
    }

    [Fact]
    public async Task A_ciphertext_moved_to_another_secret_does_not_decrypt()
    {
        var (owner, environmentId) = await ServerWithEnvironmentAsync();
        await owner.PutAsJsonAsync("/api/v1/projects/stock/secrets/STOCK_TOKEN", new PutSecretRequest(Value, null), Ct);
        await owner.PutAsJsonAsync("/api/v1/projects/stock/secrets/OTHER", new PutSecretRequest("other", null), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers/stock-mcp/environments/test/secret-bindings", new BindSecretRequest("OTHER"), Ct);

        await using (var db = Host.Db())
            await db.Database.ExecuteSqlRawAsync("UPDATE ops.Secrets SET Ciphertext = (SELECT Ciphertext FROM ops.Secrets WHERE Name = 'STOCK_TOKEN') WHERE Name = 'OTHER'", Ct);

        await Assert.ThrowsAnyAsync<CryptographicException>(() => ResolveAsync(r => r.ResolveForServerEnvironmentAsync(environmentId, "OTHER", Ct)));
    }

    [Fact]
    public async Task Provider_credentials_are_global_secrets_bound_to_the_provider_host()
    {
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        Assert.Equal(HttpStatusCode.Created, (await admin.PutAsJsonAsync("/api/v1/secrets/ANTHROPIC_KEY", new PutSecretRequest(Value, null), Ct)).StatusCode);
        await admin.PostAsJsonAsync("/api/v1/model-providers", new CreateProviderRequest("cloud", "anthropic", null, "ANTHROPIC_KEY", "external", "internal"), Ct);
        await admin.PostAsJsonAsync("/api/v1/model-providers", new CreateProviderRequest("local", "ollama", null, null, "on-prem", "restricted"), Ct);
        await AssertProblemAsync(admin.PostAsync("/api/v1/model-providers/local/credential-binding", null, Ct), 400, "no-credential");

        var binding = (await (await admin.PostAsync("/api/v1/model-providers/cloud/credential-binding", null, Ct)).Content.ReadFromJsonAsync<SecretBindingDto>(Ct))!;
        Assert.Equal(("ANTHROPIC_KEY", "api.anthropic.com"), (binding.SecretName, binding.BoundHost));
        Guid providerId;
        await using (var db = Host.Db())
            providerId = (await db.ModelProviders.SingleAsync(p => p.Key == "cloud", Ct)).Id;
        Assert.Equal(Value, await ResolveAsync(r => r.ResolveProviderCredentialAsync(providerId, Ct)));

        // Pointing the provider at another URL host invalidates the binding.
        await admin.PutAsJsonAsync("/api/v1/model-providers/cloud", new UpdateProviderRequest("https://gateway.example/anthropic", "ANTHROPIC_KEY", "external", "internal", true), Ct);
        await Assert.ThrowsAsync<AccessDeniedException>(() => ResolveAsync(r => r.ResolveProviderCredentialAsync(providerId, Ct)));
        var history = await admin.GetFromJsonAsync<List<SecretBindingDto>>("/api/v1/model-providers/cloud/credential-binding", Ct);
        Assert.NotNull(Assert.Single(history!).InvalidatedUtc);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/v1/secrets/ANTHROPIC_KEY", Ct)).StatusCode);   // no active binding left
    }

    [Fact]
    public async Task Another_api_node_with_the_certificate_shares_sessions_and_secrets()
    {
        var person = new IdpUser("ayse", "Ayşe");
        var callback = await Host.LoginAsync(Host.Browser(), person);
        var cookie = SessionCookie(callback);
        var (owner, environmentId) = await ServerWithEnvironmentAsync();
        await owner.PutAsJsonAsync("/api/v1/projects/stock/secrets/STOCK_TOKEN", new PutSecretRequest(Value, null), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers/stock-mcp/environments/test/secret-bindings", new BindSecretRequest("STOCK_TOKEN"), Ct);

        await using var second = new ApiHost(Host.ConnectionString, Idp);
        Assert.Equal(HttpStatusCode.OK, (await WithCookie(second, cookie).GetAsync("/api/v1/me", Ct)).StatusCode);
        Assert.Equal(Value, await ResolveAsync(r => r.ResolveForServerEnvironmentAsync(environmentId, "STOCK_TOKEN", Ct), second));

        // After a certificate rotation the old certificate is kept as "previous": old keys still open.
        var rotated = TestCertificates.Create("rotated");
        await using var afterRotation = new ApiHost(Host.ConnectionString, Idp, new Dictionary<string, string>
        {
            ["Sentinel:DataProtection:CertificatePath"] = rotated.Path,
            ["Sentinel:DataProtection:CertificatePassword"] = rotated.Password,
            ["Sentinel:DataProtection:PreviousCertificates:0:Path"] = TestCertificates.Default.Path,
            ["Sentinel:DataProtection:PreviousCertificates:0:Password"] = TestCertificates.Default.Password,
        });
        Assert.Equal(HttpStatusCode.OK, (await WithCookie(afterRotation, cookie).GetAsync("/api/v1/me", Ct)).StatusCode);
        Assert.Equal(Value, await ResolveAsync(r => r.ResolveForServerEnvironmentAsync(environmentId, "STOCK_TOKEN", Ct), afterRotation));
    }

    [Fact]
    public async Task A_database_copy_without_the_certificate_reveals_neither_sessions_nor_secrets()
    {
        var cookie = SessionCookie(await Host.LoginAsync(Host.Browser(), new IdpUser("ayse", "Ayşe")));
        var (owner, environmentId) = await ServerWithEnvironmentAsync();
        await owner.PutAsJsonAsync("/api/v1/projects/stock/secrets/STOCK_TOKEN", new PutSecretRequest(Value, null), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers/stock-mcp/environments/test/secret-bindings", new BindSecretRequest("STOCK_TOKEN"), Ct);

        var other = TestCertificates.Create("attacker");
        await using var thief = new ApiHost(Host.ConnectionString, Idp, new Dictionary<string, string>
        {
            ["Sentinel:DataProtection:CertificatePath"] = other.Path,
            ["Sentinel:DataProtection:CertificatePassword"] = other.Password,
        });
        Assert.Equal(HttpStatusCode.Unauthorized, (await WithCookie(thief, cookie).GetAsync("/api/v1/me", Ct)).StatusCode);
        await Assert.ThrowsAnyAsync<CryptographicException>(() => ResolveAsync(r => r.ResolveForServerEnvironmentAsync(environmentId, "STOCK_TOKEN", Ct), thief));
    }

    [Theory]
    [InlineData("", "", "CertificatePath is required")]
    [InlineData("missing.pfx", "x", "cannot be loaded")]
    [InlineData("expired", "", "expired")]
    public async Task The_api_does_not_start_without_a_usable_certificate(string path, string password, string message)
    {
        if (path == "expired")
            (path, password) = TestCertificates.Create("expired", DateTimeOffset.UtcNow.AddDays(-1));
        await using var host = new ApiHost(await Sql.CreateDatabaseAsync(Ct), Idp, new Dictionary<string, string>
        {
            ["Sentinel:DataProtection:CertificatePath"] = path,
            ["Sentinel:DataProtection:CertificatePassword"] = password,
            ["Sentinel:DataProtection:AllowUnprotectedKeys"] = "true",   // ignored outside Development
        });
        var error = Assert.ThrowsAny<InvalidOperationException>(() => host.Server);
        Assert.Contains(message, error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Sentinel:Retention:RawArtifactDays", "0", "RawArtifactDays must be at least 1")]
    [InlineData("Sentinel:Retention:TraceDetailDays", "10", "TraceDetailDays must not be shorter")]
    [InlineData("Sentinel:Retention:BatchSize", "10", "BatchSize must be")]
    [InlineData("Sentinel:RateLimits:RequestsPerSecond", "0", "RequestsPerSecond must be")]
    [InlineData("Sentinel:RateLimits:Burst", "5", "Burst must be at least RequestsPerSecond")]
    public async Task The_api_does_not_start_with_invalid_retention_or_rate_limit_settings(string key, string value, string message)
    {
        await using var host = new ApiHost(await Sql.CreateDatabaseAsync(Ct), Idp, new Dictionary<string, string> { [key] = value });
        var error = Assert.ThrowsAny<InvalidOperationException>(() => host.Server);
        Assert.Contains(message, error.ToString(), StringComparison.Ordinal);
    }

    private async Task<(HttpClient Owner, Guid EnvironmentId)> ServerWithEnvironmentAsync()
    {
        var project = await Host.ProjectAsync("stock");
        var (owner, _) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/environments", new EnvironmentRequest("test", false), Ct);
        await owner.PostAsJsonAsync("/api/v1/projects/stock/servers", new RegisterServerRequest("stock-mcp", "Stock MCP"), Ct);
        await owner.PutAsJsonAsync("/api/v1/projects/stock/servers/stock-mcp/environments/test", new PutServerEnvironmentRequest(
            new JsonObject { ["transport"] = "streamable-http", ["url"] = "https://stock.test/mcp", ["auth"] = new JsonObject { ["type"] = "bearer", ["token"] = "${secret:STOCK_TOKEN}" } },
            "internal", null, null), Ct);
        await using var db = Host.Db();
        return (owner, (await db.ServerEnvironments.SingleAsync(Ct)).Id);
    }

    private static async Task MoveAsync(HttpClient owner, string url)
    {
        var path = "/api/v1/projects/stock/servers/stock-mcp";
        var environment = (await owner.GetFromJsonAsync<ServerDto>(path, Ct))!.Environments.Single();
        var request = new HttpRequestMessage(HttpMethod.Put, path + "/environments/test")
        {
            Content = JsonContent.Create(new PutServerEnvironmentRequest(new JsonObject { ["transport"] = "streamable-http", ["url"] = url }, "internal", null, null)),
        };
        request.Headers.IfMatch.ParseAdd(environment.ETag);
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(request, Ct)).StatusCode);
    }

    private async Task<string> ResolveAsync(Func<SecretResolver, Task<string>> resolve, ApiHost? host = null)
    {
        using var scope = (host ?? Host).Services.CreateScope();
        return await resolve(scope.ServiceProvider.GetRequiredService<SecretResolver>());
    }

    private async Task AssertResolveRefusedAsync(Guid environmentId, string code)
    {
        var error = await Assert.ThrowsAsync<AccessDeniedException>(() => ResolveAsync(r => r.ResolveForServerEnvironmentAsync(environmentId, "STOCK_TOKEN", Ct)));
        Assert.Equal(code, error.Code);
    }

    private static string SessionCookie(HttpResponseMessage callback) =>
        callback.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-sentinel=", StringComparison.Ordinal)).Split(';')[0];

    private static HttpClient WithCookie(ApiHost host, string cookie)
    {
        var client = host.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = false,
        });
        client.DefaultRequestHeaders.Add("Cookie", cookie);
        return client;
    }
}
