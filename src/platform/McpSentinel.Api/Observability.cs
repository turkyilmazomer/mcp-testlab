using System.Reflection;
using McpSentinel.Application.Audit;
using McpSentinel.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace McpSentinel.Api;

/// <summary>
/// Observability baseline (ADR-014, DEPLOYMENT §5): OpenTelemetry traces, metrics and logs, exported over OTLP when
/// <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set; JSON console logs outside Development; liveness and readiness endpoints.
/// Telemetry is operational only: no request bodies, no query values, no SQL text, no tokens (evaluation traces are
/// domain data and never go here).
/// </summary>
internal static class Observability
{
    public const string ServiceName = "mcp-sentinel-api";

    public static WebApplicationBuilder AddSentinelObservability(this WebApplicationBuilder builder)
    {
        var version = typeof(Observability).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";
        var telemetry = builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(ServiceName, serviceVersion: version))
            .WithTracing(t => t
                .AddAspNetCoreInstrumentation(o =>
                {
                    o.Filter = http => !IsNoise(http.Request.Path);
                    o.RecordException = false;   // exception messages can carry request data; the log has them, masked by our handlers
                })
                .AddHttpClientInstrumentation()
                .AddSqlClientInstrumentation())   // no statement text by default; EF parameterizes values anyway
            .WithMetrics(m => m
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter(AuditLog.MeterName))
            .WithLogging();
        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"])) telemetry.UseOtlpExporter();

        if (!builder.Environment.IsDevelopment())
        {
            builder.Logging.AddJsonConsole(o =>
            {
                o.UseUtcTimestamp = true;
                o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
                o.IncludeScopes = true;
            });
        }

        builder.Services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"])
            .AddCheck<KeyRingHealthCheck>("key-ring", tags: ["ready"]);
        return builder;
    }

    /// <summary>Liveness (process up) and readiness (SQL, schema version, key ring); anonymous, no details beyond status.</summary>
    public static WebApplication MapHealth(this WebApplication app)
    {
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = c => c.Tags.Contains("ready"),
            ResponseWriter = (http, report) => http.Response.WriteAsJsonAsync(new
            {
                status = report.Status.ToString(),
                checks = report.Entries.ToDictionary(e => e.Key, e => new { status = e.Value.Status.ToString(), description = e.Value.Description }),
            }),
        }).AllowAnonymous();
        return app;
    }

    private static bool IsNoise(PathString path) => path.StartsWithSegments("/health") || path.StartsWithSegments("/assets");
}

/// <summary>
/// SQL reachable and the schema at least as new as this release: the Api never migrates (DATABASE-DESIGN §11), so a
/// pending migration means "not ready" until the deployment applied the script. A newer schema (expand/contract) is fine.
/// </summary>
internal sealed class DatabaseHealthCheck(SentinelDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            if (!await db.Database.CanConnectAsync(ct)) return HealthCheckResult.Unhealthy("SQL Server is not reachable.");
            var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
            return pending.Count == 0
                ? HealthCheckResult.Healthy("Schema current.")
                : HealthCheckResult.Unhealthy($"Schema behind this release: {pending.Count} migration(s) not applied ({pending[^1]}).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("SQL Server check failed.");   // details go to the log, not to anonymous callers
        }
    }
}

/// <summary>The Data Protection key ring can protect and unprotect (certificate loaded, keys readable).</summary>
internal sealed class KeyRingHealthCheck(IDataProtectionProvider provider) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            var protector = provider.CreateProtector("McpSentinel.Health.v1");
            return Task.FromResult(protector.Unprotect(protector.Protect("ok")) == "ok"
                ? HealthCheckResult.Healthy("Key ring usable.")
                : HealthCheckResult.Unhealthy("Key ring round trip failed."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("Key ring unusable (certificate or keys)."));
        }
    }
}
