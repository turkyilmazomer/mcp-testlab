using McpSentinel.Application.Dispatch;
using Microsoft.Data.SqlClient;

namespace McpSentinel.Infrastructure.Dispatch;

/// <summary>
/// Leader election with <c>sp_getapplock</c> (ARCHITECTURE §8.3): a session-owned lock on a dedicated connection opened
/// with <c>Pooling=false</c>. Spike S3: on a pooled connection the lock survives <c>Dispose()</c> (the connection goes
/// back to the pool still holding it) and no other instance could ever take over.
/// </summary>
public sealed class SqlLeaderLock(string connectionString, string? instance = null) : ILeaderLock
{
    public async Task<ILeadership?> TryAcquireAsync(string name, CancellationToken ct)
    {
        var builder = new SqlConnectionStringBuilder(connectionString) { Pooling = false, ApplicationName = "mcp-sentinel-leader" + (instance is null ? "" : "/" + instance) };
        var connection = new SqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            await using var command = new SqlCommand(
                "DECLARE @r int; EXEC @r = sp_getapplock @Resource = @name, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0; SELECT @r;",
                connection);
            command.Parameters.AddWithValue("@name", name);
            var result = (int)(await command.ExecuteScalarAsync(ct))!;
            if (result >= 0) return new Leadership(connection, name);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        await connection.DisposeAsync();
        return null;
    }

    private sealed class Leadership(SqlConnection connection, string name) : ILeadership
    {
        public async Task<bool> IsHeldAsync(CancellationToken ct)
        {
            if (connection.State != System.Data.ConnectionState.Open) return false;
            try
            {
                await using var command = new SqlCommand("SELECT APPLOCK_MODE('public', @name, 'Session');", connection);
                command.Parameters.AddWithValue("@name", name);
                return (string?)await command.ExecuteScalarAsync(ct) == "Exclusive";
            }
            catch (SqlException)
            {
                return false;   // connection lost: the server released the lock with the session
            }
        }

        public async ValueTask DisposeAsync() => await connection.DisposeAsync();   // closing the session releases the lock
    }
}
