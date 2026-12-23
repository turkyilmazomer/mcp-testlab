using McpSentinel.Domain.Execution;
using McpSentinel.Domain.Iam;
using McpSentinel.Domain.Registry;
using McpSentinel.Domain.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace McpSentinel.Infrastructure.Persistence.Configurations;

// Tool catalogs and discoveries (DATABASE-DESIGN §5.3), M4.6.

internal sealed class ToolCatalogSnapshotConfiguration : IEntityTypeConfiguration<ToolCatalogSnapshot>
{
    public void Configure(EntityTypeBuilder<ToolCatalogSnapshot> e)
    {
        e.ToTable("ToolCatalogSnapshots", "registry");
        e.Property(x => x.ContentHash).Sha256();
        e.Property(x => x.ProtocolEra).HasMaxLength(30).IsUnicode(false);
        e.Property(x => x.ProtocolVersion).HasMaxLength(30).IsUnicode(false);
        e.Json(nameof(ToolCatalogSnapshot.ServerInfo));
        e.HasIndex(x => new { x.ServerId, x.ContentHash }).IsUnique();   // deduplication
        e.HasOne<McpServer>().WithMany().HasForeignKey(x => x.ServerId);
        e.HasMany(x => x.Tools).WithOne().HasForeignKey(t => t.SnapshotId);
        e.Navigation(x => x.Tools).HasField("_tools");
    }
}

internal sealed class SnapshotToolConfiguration : IEntityTypeConfiguration<SnapshotTool>
{
    public void Configure(EntityTypeBuilder<SnapshotTool> e)
    {
        e.ToTable("SnapshotTools", "registry");
        e.HasKey(x => new { x.SnapshotId, x.ToolName });
        e.Property(x => x.ToolName).HasMaxLength(128);
        e.Property(x => x.DefinitionHash).Sha256();
        e.HasIndex(x => x.DefinitionHash);
        e.HasOne<ToolDefinitionContent>().WithMany().HasForeignKey(x => x.DefinitionHash);
    }
}

internal sealed class ToolDefinitionContentConfiguration : IEntityTypeConfiguration<ToolDefinitionContent>
{
    public void Configure(EntityTypeBuilder<ToolDefinitionContent> e)
    {
        e.ToTable("ToolDefinitionContents", "registry");
        e.HasKey(x => x.DefinitionHash);
        e.Property(x => x.DefinitionHash).Sha256();
        e.Property(x => x.Name).HasMaxLength(128);
        e.Property(x => x.Title).HasMaxLength(500);
        e.Property(x => x.Description).HasColumnType("nvarchar(max)");
        e.Json(nameof(ToolDefinitionContent.Definition));
    }
}

internal sealed class CatalogDiffConfiguration : IEntityTypeConfiguration<CatalogDiffRecord>
{
    public void Configure(EntityTypeBuilder<CatalogDiffRecord> e)
    {
        e.ToTable("CatalogDiffs", "registry");
        e.Json(nameof(CatalogDiffRecord.Changes));
        e.HasIndex(x => new { x.FromSnapshotId, x.ToSnapshotId }).IsUnique();
        e.HasIndex(x => x.ToSnapshotId);
        e.HasOne<McpServer>().WithMany().HasForeignKey(x => x.ServerId);
        e.HasOne<ToolCatalogSnapshot>().WithMany().HasForeignKey(x => x.FromSnapshotId).OnDelete(DeleteBehavior.NoAction);
        e.HasOne<ToolCatalogSnapshot>().WithMany().HasForeignKey(x => x.ToSnapshotId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class ServerVersionConfiguration : IEntityTypeConfiguration<ServerVersion>
{
    public void Configure(EntityTypeBuilder<ServerVersion> e)
    {
        e.ToTable("ServerVersions", "registry");
        e.Property(x => x.Label).HasMaxLength(100);
        e.HasIndex(x => new { x.ServerId, x.Label, x.SnapshotId }).IsUnique();
        e.HasIndex(x => new { x.ServerId, x.FirstSeenUtc }).IsDescending(false, true);
        e.HasOne<McpServer>().WithMany().HasForeignKey(x => x.ServerId);
        e.HasOne<ToolCatalogSnapshot>().WithMany().HasForeignKey(x => x.SnapshotId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class DiscoveryConfiguration : IEntityTypeConfiguration<Discovery>
{
    public void Configure(EntityTypeBuilder<Discovery> e)
    {
        e.ToTable("Discoveries", "registry");
        e.Property(x => x.Error).HasMaxLength(2000);
        e.Json(nameof(Discovery.Findings), required: false);
        e.HasIndex(x => x.JobId).IsUnique();
        e.HasIndex(x => new { x.ServerEnvironmentId, x.CreatedUtc }).IsDescending(false, true);
        e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId);
        e.HasOne<ServerEnvironment>().WithMany().HasForeignKey(x => x.ServerEnvironmentId);
        e.HasOne<Job>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.NoAction);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.RequestedByUserId).OnDelete(DeleteBehavior.NoAction);
        e.HasOne<ToolCatalogSnapshot>().WithMany().HasForeignKey(x => x.SnapshotId).OnDelete(DeleteBehavior.NoAction);
        e.HasOne<ServerVersion>().WithMany().HasForeignKey(x => x.ServerVersionId).OnDelete(DeleteBehavior.NoAction);
    }
}
