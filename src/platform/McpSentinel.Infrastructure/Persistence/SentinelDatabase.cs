using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Persistence;

public static class SentinelDatabase
{
    /// <summary>
    /// The one way to configure the context: SQL Server, compatibility level 160 (2022 baseline, JSON as nvarchar(max)),
    /// migrations in this assembly, retries for transient faults.
    /// </summary>
    public static DbContextOptions<SentinelDbContext> Options(string connectionString) =>
        Configure(new DbContextOptionsBuilder<SentinelDbContext>(), connectionString).Options;

    public static DbContextOptionsBuilder<SentinelDbContext> Configure(DbContextOptionsBuilder<SentinelDbContext> builder, string connectionString)
    {
        Configure((DbContextOptionsBuilder)builder, connectionString);
        return builder;
    }

    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder builder, string connectionString) =>
        builder.UseSqlServer(connectionString, sql =>
        {
            sql.UseCompatibilityLevel(SentinelDbContext.CompatibilityLevel);
            sql.MigrationsHistoryTable("__EFMigrationsHistory", "ops");
            sql.EnableRetryOnFailure(3);
        });
}
