using McpSentinel.Api.Auth;
using McpSentinel.Api.Endpoints;
using McpSentinel.Application.Audit;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Models;
using McpSentinel.Application.Registry;
using McpSentinel.Application.Workspace;
using McpSentinel.Application.Secrets;
using McpSentinel.Infrastructure;
using McpSentinel.Infrastructure.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace McpSentinel.Api;

public static class SentinelApi
{
    public static WebApplicationBuilder AddSentinelApi(this WebApplicationBuilder builder)
    {
        var auth = builder.Configuration.GetSection(SentinelAuthOptions.Section).Get<SentinelAuthOptions>() ?? new SentinelAuthOptions();
        var connectionString = builder.Configuration.GetConnectionString("Sentinel");
        var local = builder.Configuration.GetSection(LocalAccountOptions.Section).Get<LocalAccountOptions>() ?? new LocalAccountOptions();
        var problems = auth.Problems(local.Enabled).Select(p => $"{SentinelAuthOptions.Section}: {p}").ToList();
        problems.AddRange(local.Problems().Select(p => $"{LocalAccountOptions.Section}: {p}"));
        if (string.IsNullOrWhiteSpace(connectionString)) problems.Add("ConnectionStrings:Sentinel is required.");
        var proxy = builder.Configuration.GetSection(ReverseProxyOptions.Section).Get<ReverseProxyOptions>() ?? new ReverseProxyOptions();
        problems.AddRange(proxy.Problems().Select(p => $"{ReverseProxyOptions.Section}: {p}"));
        var retention = builder.Configuration.GetSection(Application.Executions.RetentionOptions.Section).Get<Application.Executions.RetentionOptions>()
                        ?? new Application.Executions.RetentionOptions();
        problems.AddRange(retention.Problems().Select(p => $"{Application.Executions.RetentionOptions.Section}: {p}"));
        var rateLimits = builder.Configuration.GetSection(RateLimitOptions.Section).Get<RateLimitOptions>() ?? new RateLimitOptions();
        problems.AddRange(rateLimits.Problems().Select(p => $"{RateLimitOptions.Section}: {p}"));
        if (problems.Count > 0) throw new InvalidOperationException("Invalid configuration:\n- " + string.Join("\n- ", problems));

        builder.AddSentinelObservability();
        var services = builder.Services;
        services.AddSingleton(auth);
        services.AddDashboardRouting();
        services.AddSingleton(proxy);
        services.AddSentinelRateLimits(rateLimits);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(builder.Configuration.GetSection("Sentinel:Tokens").Get<TokenPolicy>() ?? new TokenPolicy());
        services.AddSentinelPersistence(connectionString!);
        services.AddSentinelKeyRing(builder.Configuration.GetSection(KeyRingOptions.Section).Get<KeyRingOptions>() ?? new KeyRingOptions(),
            builder.Environment.IsDevelopment());
        services.AddScoped<AccessEvaluator>();
        services.AddSingleton(builder.Configuration.GetSection("Sentinel:Bootstrap").Get<BootstrapOptions>() ?? new BootstrapOptions());
        services.AddScoped<UserSignIn>();
        services.AddSingleton(local);
        services.AddScoped<LocalAccountService>();
        services.AddScoped<Application.Workers.WorkerKeyService>();
        services.AddScoped<IamQueries>();
        services.AddScoped<ApiTokenService>();
        services.AddScoped<DirectoryService>();
        services.AddScoped<ProjectService>();
        services.AddScoped<ServerRegistryService>();
        services.AddScoped<DiscoveryService>();
        services.AddScoped<OAuthSignInService>();
        services.AddScoped<Application.Scenarios.ScenarioService>();
        services.AddScoped<Application.Scenarios.SuiteService>();
        services.AddScoped<Application.Scenarios.ScenarioFileExport>();
        services.AddScoped<Application.Scenarios.GenerationService>();
        services.AddScoped<Application.Scenarios.CoverageService>();
        services.AddScoped<Application.Scenarios.CatalogImpactService>();
        services.AddScoped<Application.Datasets.DatasetService>();
        services.AddSingleton(builder.Configuration.GetSection("Sentinel:Scenarios").Get<Application.Scenarios.ScenarioOptions>() ?? new Application.Scenarios.ScenarioOptions());
        services.AddScoped<ModelRegistryService>();
        services.AddScoped<SecretService>();
        services.AddScoped<SecretResolver>();
        services.AddHttpContextAccessor();
        services.AddScoped<IAuditContext, HttpAuditContext>();
        services.AddScoped<AuditLog>();
        services.AddScoped<AuditQueries>();
        services.AddSingleton(builder.Configuration.GetSection("Sentinel:Executions").Get<Application.Executions.ExecutionLimits>() ?? new Application.Executions.ExecutionLimits());
        services.AddScoped<Application.Executions.ExecutionService>();
        services.AddScoped<Application.Executions.WorkerPoolService>();
        services.AddScoped<Application.Executions.NetworkRuleService>();
        AddDispatch(builder);

        var workers = builder.Configuration.GetSection("Sentinel:Workers").Get<Application.Workers.WorkerProtocolOptions>() ?? new Application.Workers.WorkerProtocolOptions();
        services.AddSingleton(workers);
        services.AddScoped<Application.Workers.WorkerProtocolService>();
        services.AddSentinelAuthentication(auth, [.. workers.Clients.Select(c => c.ClientId)]);
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());   // deny by default
        services.AddProblemDetails();
        services.AddSentinelOpenApi();
        // Numbers are numbers: no "123" accepted for an integer (the web default), which also keeps the contract exact.
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict);
        services.AddExceptionHandler<Problems.Handler>();
        return builder;
    }

    /// <summary>Scheduler, reaper and outbox publisher (ARCHITECTURE §8). Without a configured broker nothing is dispatched.</summary>
    private static void AddDispatch(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var dispatch = builder.Configuration.GetSection("Sentinel:Dispatch").Get<Application.Dispatch.DispatchOptions>() ?? new Application.Dispatch.DispatchOptions();
        services.AddSingleton(dispatch);
        services.AddScoped<Application.Dispatch.JobScheduler>();
        services.AddScoped<Application.Dispatch.Reaper>();
        services.AddScoped<Application.Executions.ExecutionFinalizer>();
        services.AddScoped<Application.Executions.ComparableRuns>();
        services.AddScoped<Application.Executions.RegressionService>();
        services.AddScoped<Application.Executions.ExecutionAssessment>();
        services.AddScoped<Application.Executions.GateService>();
        services.AddScoped<Application.Executions.TriageService>();
        services.AddScoped<Application.Executions.ReleaseService>();
        services.AddSingleton(builder.Configuration.GetSection(Application.Executions.RetentionOptions.Section).Get<Application.Executions.RetentionOptions>()
                              ?? new Application.Executions.RetentionOptions());
        services.AddSingleton<Application.Executions.RetentionSchedule>();
        services.AddScoped<Application.Executions.RetentionService>();

        var rabbit = builder.Configuration.GetSection(Infrastructure.Dispatch.RabbitMqOptions.Section).Get<Infrastructure.Dispatch.RabbitMqOptions>()
                     ?? new Infrastructure.Dispatch.RabbitMqOptions();
        if (string.IsNullOrWhiteSpace(rabbit.Uri)) return;
        services.AddSingleton(rabbit);
        services.AddSingleton<Infrastructure.Dispatch.RabbitMqDispatcher>();
        services.AddSingleton<Application.Dispatch.IJobDispatcher>(sp => sp.GetRequiredService<Infrastructure.Dispatch.RabbitMqDispatcher>());
        services.AddScoped<Application.Dispatch.OutboxPublisher>();
        services.AddHealthChecks().AddCheck<MessageBrokerHealthCheck>("message-broker", tags: ["ready"]);
        if (dispatch.LoopsEnabled) services.AddHostedService<PlatformLoops>();
    }

    public static WebApplication UseSentinelApi(this WebApplication app)
    {
        var auth = app.Services.GetRequiredService<SentinelAuthOptions>();

        // First: scheme (HTTPS behind a TLS-terminating proxy) and client address, from trusted proxies only.
        var proxy = app.Services.GetRequiredService<ReverseProxyOptions>();
        if (proxy.TrustedProxies.Count > 0) app.UseForwardedHeaders(proxy.ToMiddlewareOptions());

        app.UseExceptionHandler();
        app.UseStatusCodePages();
        if (!app.Environment.IsDevelopment()) app.UseHsts();
        app.Use((http, next) =>
        {
            var headers = http.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            // ZAP baseline (M8, D7): no powerful browser features; isolated from other origins (Spectre, cross-window access).
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=(), serial=(), bluetooth=(), browsing-topics=()";
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            headers["Cross-Origin-Resource-Policy"] = "same-origin";
            headers["Cross-Origin-Embedder-Policy"] = "require-corp";
            headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'";
            return next(http);
        });

        app.UseDashboardAssets();
        app.UseAuthentication();
        app.UseRateLimiter();   // after authentication: limits are per person or token (SECURITY §5)
        app.UseSessionAntiforgery();
        app.UseAuthorization();

        app.MapHealth();
        app.MapBff(auth);
        app.MapOpenApi("/openapi/{documentName}.json");   // authenticated (fallback policy)
        app.MapWorkerProtocol(auth);
        var api = app.MapGroup("/api/v1").WithProblemResponses();
        api.MapIam();
        api.MapDirectory();
        api.MapProjects();
        api.MapModelRegistry();
        api.MapSecrets();
        api.MapAudit();
        api.MapExecutions();
        api.MapScenarios();
        api.MapSuitesAndDatasets();
        app.MapDashboard();
        return app;
    }
}
