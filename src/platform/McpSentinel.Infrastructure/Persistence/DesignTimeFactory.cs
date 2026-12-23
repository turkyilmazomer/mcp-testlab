using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace McpSentinel.Infrastructure.Persistence;

/// <summary>For `dotnet ef` only: migrations are generated without a database and without the Api host.</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<SentinelDbContext>
{
    public SentinelDbContext CreateDbContext(string[] args) => new(SentinelDatabase.Options("Server=design-time;Database=Sentinel;Integrated Security=true"));
}
