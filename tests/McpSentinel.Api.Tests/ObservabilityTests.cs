using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Secrets;
using McpSentinel.Infrastructure.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;

namespace McpSentinel.Api.Tests;

/// <summary>Health endpoints and operational telemetry (ADR-014, DEPLOYMENT §5).</summary>
public sealed class ObservabilityTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private SqlServerFixture Sql { get; } = sql;

    [Fact]
    public async Task Liveness_and_readiness_are_anonymous_and_report_the_checks()
    {
        Assert.Equal(HttpStatusCode.OK, (await Host.Browser().GetAsync("/health/live", Ct)).StatusCode);
        var ready = await Host.Browser().GetAsync("/health/ready", Ct);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        var body = JsonNode.Parse(await ready.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal("Healthy", body["status"]!.GetValue<string>());
        Assert.Equal("Healthy", body["checks"]!["database"]!["status"]!.GetValue<string>());
        Assert.Equal("Healthy", body["checks"]!["key-ring"]!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_database_behind_this_release_is_not_ready_and_the_api_does_not_migrate_it()
    {
        await using var host = new ApiHost(await Sql.CreateDatabaseAsync(Ct), Idp);   // empty: no migrations applied
        Assert.Equal(HttpStatusCode.OK, (await host.Browser().GetAsync("/health/live", Ct)).StatusCode);
        var ready = await host.Browser().GetAsync("/health/ready", Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        var database = JsonNode.Parse(await ready.Content.ReadAsStringAsync(Ct))!["checks"]!["database"]!;
        Assert.Equal("Unhealthy", database["status"]!.GetValue<string>());
        Assert.Contains("migration(s) not applied", database["description"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Traces_carry_routes_but_no_tokens_query_values_or_secret_values()
    {
        var spans = new SpanCollection();
        await using var host = Host.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.ConfigureOpenTelemetryTracerProvider(t => t.AddInMemoryExporter(spans))));
        var project = await Host.ProjectAsync("stock");
        var (_, owner) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        var bearer = Idp.AccessToken(new IdpUser("owner", "owner"));
        var client = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        client.DefaultRequestHeaders.Authorization = new("Bearer", bearer);

        const string secretValue = "telemetry-must-not-see-this";
        await client.GetAsync("/api/v1/me?probe=query-value-123", Ct);
        await client.PutAsJsonAsync("/api/v1/projects/stock/secrets/TOKEN", new PutSecretRequest(secretValue, null), Ct);
        await client.GetAsync("/health/ready", Ct);

        // A server span ends after the response has been sent: wait for both request spans instead of racing them.
        static bool Route(Activity s, string route) => s.Kind == ActivityKind.Server && ((string?)s.GetTagItem("http.route"))?.TrimStart('/') == route;
        for (var i = 0; i < 100 && !(spans.Snapshot().Any(s => Route(s, "api/v1/me")) && spans.Snapshot().Any(s => Route(s, "api/v1/projects/{projectKey}/secrets/{name}"))); i++)
        {
            host.Services.GetRequiredService<TracerProvider>().ForceFlush();
            await Task.Delay(50, Ct);
        }

        var all = spans.Snapshot();
        var server = all.Where(s => s.Kind == ActivityKind.Server).ToList();
        Assert.Contains(server, s => Route(s, "api/v1/me"));
        Assert.Contains(server, s => Route(s, "api/v1/projects/{projectKey}/secrets/{name}"));
        Assert.DoesNotContain(server, s => s.DisplayName.Contains("health", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(all, s => s.Source.Name.Contains("SqlClient", StringComparison.Ordinal) || s.GetTagItem("db.system") is not null || s.GetTagItem("db.system.name") is not null);

        var everything = string.Join("\n", all.SelectMany(s => s.TagObjects.Select(t => $"{t.Key}={t.Value}").Append(s.DisplayName)));
        Assert.DoesNotContain(bearer, everything, StringComparison.Ordinal);
        Assert.DoesNotContain("query-value-123", everything, StringComparison.Ordinal);
        Assert.DoesNotContain(secretValue, everything, StringComparison.Ordinal);
        Assert.DoesNotContain(owner.Id.ToString(), everything, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Audit_events_are_counted_by_action_and_outcome()
    {
        var measurements = new List<(long Value, string? Action, string? Outcome)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) => { if (instrument.Name == "sentinel.audit.events") l.EnableMeasurementEvents(instrument); };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            string? action = null, outcome = null;
            foreach (var t in tags)
            {
                if (t.Key == "action") action = t.Value as string;
                else if (t.Key == "outcome") outcome = t.Value as string;
            }

            lock (measurements) measurements.Add((value, action, outcome));
        });
        listener.Start();

        var project = await Host.ProjectAsync("stock");
        var (developer, _) = await Host.CallerWithRoleAsync("dev", "developer", project);
        await developer.PostAsync("/api/v1/projects/stock/archive", null, Ct);   // denied
        await Host.SignedInBrowserAsync(new IdpUser("ayse", "Ayşe"));           // sign-in

        lock (measurements)
        {
            Assert.Contains(measurements, m => m is { Action: "authorization.denied", Outcome: "denied", Value: 1 });
            Assert.Contains(measurements, m => m is { Action: "auth.sign-in", Outcome: "success" });
        }
    }
}

/// <summary>The in-memory exporter adds from request threads; the test reads snapshots under the same lock.</summary>
internal sealed class SpanCollection : System.Collections.ObjectModel.Collection<Activity>
{
    private readonly object _gate = new();

    protected override void InsertItem(int index, Activity item)
    {
        lock (_gate) base.InsertItem(index, item);
    }

    public Activity[] Snapshot()
    {
        lock (_gate) return [.. Items];
    }
}
