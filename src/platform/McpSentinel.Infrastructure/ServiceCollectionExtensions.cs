using McpSentinel.Application.Iam;
using McpSentinel.Application.Audit;
using McpSentinel.Application.Common;
using McpSentinel.Application.Models;
using McpSentinel.Application.Registry;
using McpSentinel.Application.Secrets;
using McpSentinel.Application.Workspace;
using McpSentinel.Infrastructure.Stores;
using McpSentinel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace McpSentinel.Infrastructure;

public static class ServiceCollectionExtensions
{
    /// <summary>SQL Server persistence and the ports implemented on it. Never migrates: schema changes are deployed as
    /// reviewed scripts (DATABASE-DESIGN §11).</summary>
    public static IServiceCollection AddSentinelPersistence(this IServiceCollection services, string connectionString)
    {
        services.AddDbContext<SentinelDbContext>(o => SentinelDatabase.Configure(o, connectionString));
        services.AddScoped<PlatformStore>();
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<IIamStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<IProjectDirectory>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<IWorkspaceStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<IRegistryStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<ICatalogStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<IOAuthSignInStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<Application.Scenarios.IScenarioStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<Application.Scenarios.ISuiteStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<Application.Datasets.IDatasetStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<Application.Scenarios.IGenerationStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<Application.Executions.IRegressionStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<Application.Executions.IGateStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<Application.Executions.ITriageStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<Application.Executions.IReleaseStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<Application.Executions.IRetentionStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<Application.Workers.IOAuthTokenStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<IModelStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<ISecretRepository>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<IAuditStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<Application.Executions.IExecutionStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<Application.Executions.IResultStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<Application.Dispatch.ISchedulingStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddScoped<Application.Workers.IWorkerStore>(sp => sp.GetRequiredService<PlatformStore>());
        services.AddSingleton<Application.Dispatch.ILeaderLock>(new Dispatch.SqlLeaderLock(connectionString, Environment.MachineName));
        return services;
    }
}
