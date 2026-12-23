using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using McpSentinel.Api.Auth;
using McpSentinel.Contracts.Iam;
using McpSentinel.Domain.Common;
using McpSentinel.Domain.Iam;
using McpSentinel.Domain.Workspace;
using McpSentinel.Infrastructure.Persistence;
using McpSentinel.Infrastructure.Tests;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace McpSentinel.Api.Tests;

/// <summary>System time plus an adjustable offset: lets tests age Sentinel's own records (API token expiry).</summary>
public sealed class TestClock : TimeProvider
{
    public TimeSpan Offset { get; set; }

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
}

/// <summary>The Api with its real middleware, a migrated SQL Server database and the fake IdP as its identity provider.</summary>
public sealed class ApiHost : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly IReadOnlyDictionary<string, string> _settings;

    public ApiHost(string connectionString, FakeIdentityProvider idp, IReadOnlyDictionary<string, string>? settings = null)
    {
        _connectionString = connectionString;
        Idp = idp;
        _settings = settings ?? new Dictionary<string, string>();
    }

    public FakeIdentityProvider Idp { get; }

    public string ConnectionString => _connectionString;

    public TestClock Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Sentinel", _connectionString);
        builder.UseSetting("Sentinel:Authentication:Authority", FakeIdentityProvider.Issuer);
        builder.UseSetting("Sentinel:Authentication:ClientId", FakeIdentityProvider.DashboardClient);
        builder.UseSetting("Sentinel:Authentication:ClientSecret", FakeIdentityProvider.DashboardSecret);
        builder.UseSetting("Sentinel:Authentication:Audience", FakeIdentityProvider.Audience);
        builder.UseSetting("Sentinel:Authentication:BearerClientIds:0", FakeIdentityProvider.CliClient);
        builder.UseSetting("Sentinel:DataProtection:CertificatePath", TestCertificates.Default.Path);
        builder.UseSetting("Sentinel:DataProtection:CertificatePassword", TestCertificates.Default.Password);
        foreach (var (key, value) in _settings) builder.UseSetting(key, value);
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            // Back channel (discovery, JWKS, token endpoint) goes to the in-process IdP. Configure runs before the
            // handlers' PostConfigure, which builds the configuration manager from this handler.
            services.Configure<OpenIdConnectOptions>(Authentication.Oidc, o => o.BackchannelHttpHandler = Idp.Handler);
            services.Configure<JwtBearerOptions>(Authentication.Bearer, o => o.BackchannelHttpHandler = Idp.Handler);
            services.Configure<JwtBearerOptions>(Authentication.Worker, o => o.BackchannelHttpHandler = Idp.Handler);
        });
    }

    /// <summary>A "browser": cookies on, redirects off (each hop is checked), HTTPS so Secure/__Host- cookies are kept.</summary>
    public HttpClient Browser() =>
        CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = BaseAddress, AllowAutoRedirect = false, HandleCookies = true });

    /// <summary>The Kestrel address once <c>UseKestrel</c> + <c>StartServer</c> ran (set by the test); otherwise the in-memory server.</summary>
    public Uri? KestrelAddress { get; set; }

    private Uri BaseAddress => KestrelAddress ?? new Uri("https://localhost");

    public HttpClient WithBearer(string token)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = BaseAddress, AllowAutoRedirect = false, HandleCookies = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>Runs the dashboard login (code flow + PKCE, form_post callback with RFC 9207 iss) up to the callback response.</summary>
    public async Task<HttpResponseMessage> LoginAsync(HttpClient browser, IdpUser user, string? returnUrl = null, Func<Dictionary<string, string>, Dictionary<string, string>>? tamper = null)
    {
        var challenge = await browser.GetAsync("/bff/login" + (returnUrl is null ? "" : "?returnUrl=" + Uri.EscapeDataString(returnUrl)));
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        var authorize = challenge.Headers.Location!;
        Assert.StartsWith(FakeIdentityProvider.Issuer + "/authorize", authorize.ToString(), StringComparison.Ordinal);

        var query = QueryHelpers.ParseQuery(authorize.Query);
        var form = new Dictionary<string, string>
        {
            ["code"] = Idp.Authorize(authorize, user),
            ["state"] = query["state"]!,
            ["iss"] = FakeIdentityProvider.Issuer,
        };
        if (tamper is not null) form = tamper(form);
        return await browser.PostAsync(new Uri(query["redirect_uri"]!).PathAndQuery, new FormUrlEncodedContent(form));
    }

    public async Task<HttpClient> SignedInBrowserAsync(IdpUser user)
    {
        var browser = Browser();
        var callback = await LoginAsync(browser, user);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.DoesNotContain("login=failed", callback.Headers.Location!.ToString(), StringComparison.Ordinal);
        return browser;
    }

    /// <summary>Adds the anti-forgery header a SPA would send (token from /bff/antiforgery).</summary>
    public static async Task AddAntiforgeryAsync(HttpClient browser)
    {
        var token = await browser.GetFromJsonAsync<AntiforgeryToken>("/bff/antiforgery");
        browser.DefaultRequestHeaders.Remove(token!.HeaderName);
        browser.DefaultRequestHeaders.Add(token.HeaderName, token.RequestToken);
    }

    public SentinelDbContext Db() => new(SentinelDatabase.Options(_connectionString));

    public async Task<User> UserAsync(IdpUser user)
    {
        await using var db = Db();
        var existing = await db.Users.SingleOrDefaultAsync(u => u.Issuer == FakeIdentityProvider.Issuer && u.Subject == user.Subject);
        if (existing is not null) return existing;
        var created = User.FromIdentityProvider(FakeIdentityProvider.Issuer, user.Subject, user.Name, user.Email, DateTime.UtcNow);
        db.Users.Add(created);
        await db.SaveChangesAsync();
        return created;
    }

    public async Task<Project> ProjectAsync(string key)
    {
        await using var db = Db();
        var team = Team.Create("team-" + key, "Team " + key);
        db.Teams.Add(team);
        var project = Project.Create(key, "Project " + key, team.Id, DataClassification.Internal);
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        return project;
    }

    /// <summary>Gives a role to a user (project role when <paramref name="project"/> is set).</summary>
    public async Task GrantAsync(User user, string roleKey, Project? project = null)
    {
        await using var db = Db();
        var role = await db.Roles.SingleAsync(r => r.Key == roleKey);
        db.RoleAssignments.Add(RoleAssignment.Grant(role, user.Id, null, project?.Id, user.Id, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    /// <summary>A signed-in caller (bearer) holding <paramref name="roleKey"/> (in <paramref name="project"/> for project roles).</summary>
    public async Task<(HttpClient Client, User User)> CallerWithRoleAsync(string subject, string roleKey, Project? project = null)
    {
        var person = new IdpUser(subject, subject);
        var user = await UserAsync(person);
        await GrantAsync(user, roleKey, project);
        return (WithBearer(Idp.AccessToken(person)), user);
    }

    public async Task RevokeRolesAsync(User user)
    {
        await using var db = Db();
        db.RoleAssignments.RemoveRange(db.RoleAssignments.Where(a => a.UserId == user.Id));
        await db.SaveChangesAsync();
    }

    public async Task DisableAsync(User user)
    {
        await using var db = Db();
        var u = await db.Users.SingleAsync(x => x.Id == user.Id);
        u.Disable();
        await db.SaveChangesAsync();
    }
}

/// <summary>One migrated database and one IdP per test class.</summary>
public abstract class ApiTestBase(SqlServerFixture sql) : IAsyncLifetime
{
    private FakeIdentityProvider? _idp;
    private ApiHost? _host;

    protected ApiHost Host => _host!;

    protected FakeIdentityProvider Idp => _idp!;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var cs = await sql.CreateMigratedDatabaseAsync(Ct);
        _idp = await FakeIdentityProvider.StartAsync();
        _host = new ApiHost(cs, _idp);
    }

    public virtual async ValueTask DisposeAsync()
    {
        if (_host is not null) await _host.DisposeAsync();
        if (_idp is not null) await _idp.DisposeAsync();
    }
}
