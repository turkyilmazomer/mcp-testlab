using System.Collections.Concurrent;
using System.Reflection;
using McpSentinel.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;
using Xunit.v3;

[assembly: AssemblyFixture(typeof(McpSentinel.Infrastructure.Tests.SqlServerFixture))]
[assembly: McpSentinel.Infrastructure.Tests.DropTestDatabases]

namespace McpSentinel.Infrastructure.Tests;

/// <summary>
/// One SQL Server 2022 container for the whole test assembly (the OQ-01 baseline); every test gets its own database.
/// Without Docker the tests are skipped with that reason, never silently passed.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    public const string Image = "mcr.microsoft.com/mssql/server:2022-latest";

    /// <summary>A finished test's databases are dropped this long after it ends, when its hosts have been disposed.</summary>
    private static readonly TimeSpan DropDelay = TimeSpan.FromSeconds(20);

    private static readonly ConcurrentDictionary<string, ConcurrentBag<string>> CreatedByTest = new();
    private static readonly ConcurrentQueue<(string Database, DateTime FinishedUtc)> Finished = new();
    private MsSqlContainer? _container;

    /// <summary>Called after every test: its databases are queued to be dropped (a CI runner's disk is small).</summary>
    internal static void TestFinished(string testId)
    {
        if (!CreatedByTest.TryRemove(testId, out var databases)) return;
        foreach (var database in databases) Finished.Enqueue((database, DateTime.UtcNow));
    }

    public string? Unavailable { get; private set; }

    public async ValueTask InitializeAsync()
    {
        try
        {
            _container = new MsSqlBuilder(Image).Build();
            await _container.StartAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Unavailable = $"SQL Server container unavailable (Docker needed): {ex.Message}";
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null) await _container.DisposeAsync();
    }

    /// <summary>A fresh, empty database; returns its connection string.</summary>
    public async Task<string> CreateDatabaseAsync(CancellationToken ct)
    {
        Assert.SkipWhen(Unavailable is not null, Unavailable ?? "");
        var name = "t_" + Guid.NewGuid().ToString("N")[..12];
        var master = new SqlConnectionStringBuilder(_container!.GetConnectionString()) { InitialCatalog = "master" };
        await using (var c = new SqlConnection(master.ConnectionString))
        {
            await c.OpenAsync(ct);
            await DropFinishedAsync(c, ct);
            await using var cmd = new SqlCommand($"CREATE DATABASE [{name}]", c);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        CreatedByTest.GetOrAdd(TestContext.Current.Test?.UniqueID ?? "", _ => []).Add(name);

        return new SqlConnectionStringBuilder(master.ConnectionString) { InitialCatalog = name }.ConnectionString;
    }

    /// <summary>
    /// Drops the databases of tests that finished at least <see cref="DropDelay"/> ago. Connections a host left open are
    /// rolled back; a database that cannot be dropped yet is tried again at the next call.
    /// </summary>
    private static async Task DropFinishedAsync(SqlConnection master, CancellationToken ct)
    {
        var retry = new List<(string, DateTime)>();
        while (Finished.TryPeek(out var next) && DateTime.UtcNow - next.FinishedUtc >= DropDelay && Finished.TryDequeue(out next))
        {
            try
            {
                await using var drop = new SqlCommand(
                    $"IF DB_ID(N'{next.Database}') IS NOT NULL BEGIN ALTER DATABASE [{next.Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{next.Database}]; END",
                    master) { CommandTimeout = 60 };
                await drop.ExecuteNonQueryAsync(ct);
            }
            catch (SqlException)
            {
                retry.Add(next);
            }
        }

        foreach (var item in retry) Finished.Enqueue(item);
    }

    /// <summary>A migrated database with the DBA scripts applied, as a deployment would leave it.</summary>
    public async Task<string> CreateMigratedDatabaseAsync(CancellationToken ct)
    {
        var cs = await CreateDatabaseAsync(ct);
        await Sql.RunScriptAsync(cs, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "sql", "00-database.sql")), ct);
        await using (var db = new SentinelDbContext(SentinelDatabase.Options(cs)))
            await Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.MigrateAsync(db.Database, ct);
        await Sql.RunScriptAsync(cs, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "sql", "10-roles.sql")), ct);
        return cs;
    }
}

internal static class Sql
{
    /// <summary>Runs a script split on GO batch separators (as sqlcmd would).</summary>
    public static async Task RunScriptAsync(string connectionString, string script, CancellationToken ct)
    {
        await using var c = new SqlConnection(connectionString);
        await c.OpenAsync(ct);
        foreach (var batch in System.Text.RegularExpressions.Regex.Split(script, @"^\s*GO\s*$", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(batch)) continue;
            await using var cmd = new SqlCommand(batch, c) { CommandTimeout = 120 };
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    public static async Task<List<string>> StringsAsync(string connectionString, string query, CancellationToken ct)
    {
        await using var c = new SqlConnection(connectionString);
        await c.OpenAsync(ct);
        await using var cmd = new SqlCommand(query, c);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<string>();
        while (await r.ReadAsync(ct)) list.Add(r.GetString(0));
        return list;
    }

    public static async Task<object?> ScalarAsync(string connectionString, string query, CancellationToken ct)
    {
        await using var c = new SqlConnection(connectionString);
        await c.OpenAsync(ct);
        await using var cmd = new SqlCommand(query, c);
        return await cmd.ExecuteScalarAsync(ct);
    }

    /// <summary>Runs a statement and returns the SQL Server error number (0 = success).</summary>
    public static async Task<int> ErrorOfAsync(string connectionString, string statement, CancellationToken ct)
    {
        try
        {
            await using var c = new SqlConnection(connectionString);
            await c.OpenAsync(ct);
            await using var cmd = new SqlCommand(statement, c);
            await cmd.ExecuteNonQueryAsync(ct);
            return 0;
        }
        catch (SqlException ex)
        {
            return ex.Number;
        }
    }
}

/// <summary>After each test, hands its databases to <see cref="SqlServerFixture"/> to be dropped.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class DropTestDatabasesAttribute : BeforeAfterTestAttribute
{
    public override void After(MethodInfo methodUnderTest, IXunitTest test) => SqlServerFixture.TestFinished(test.UniqueID);
}
