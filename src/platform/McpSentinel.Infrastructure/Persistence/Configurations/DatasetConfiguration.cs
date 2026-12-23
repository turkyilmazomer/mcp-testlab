using McpSentinel.Domain.Datasets;
using McpSentinel.Domain.Registry;
using McpSentinel.Domain.Scenarios;
using McpSentinel.Domain.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace McpSentinel.Infrastructure.Persistence.Configurations;

// Schema "datasets" (DATABASE-DESIGN §5.6).

internal sealed class GoldenDatasetConfiguration : IEntityTypeConfiguration<GoldenDataset>
{
    public void Configure(EntityTypeBuilder<GoldenDataset> e)
    {
        e.ToTable("GoldenDatasets", "datasets");
        e.Property(x => x.RowVersion).IsRowVersion();
        e.Property(x => x.Key).StableKey();
        e.Property(x => x.Name).HasMaxLength(200);
        e.Property(x => x.Description).HasMaxLength(2000);
        e.HasIndex(x => new { x.ProjectId, x.Key }).IsUnique();
        e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId);
        e.HasOne<McpServer>().WithMany().HasForeignKey(x => x.ServerId);
        e.HasOne<Domain.Execution.QualityGatePolicy>().WithMany().HasForeignKey(x => x.GatePolicyId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class DatasetVersionConfiguration : IEntityTypeConfiguration<DatasetVersion>
{
    public const string Trigger = "TR_DatasetVersions_Immutable";

    public void Configure(EntityTypeBuilder<DatasetVersion> e)
    {
        e.ToTable("DatasetVersions", "datasets", t =>
        {
            t.HasTrigger(Trigger);
            t.HasCheckConstraint("CK_DatasetVersions_Manifest", "[State] = 'Draft' OR ([ManifestHash] IS NOT NULL AND [PublishedUtc] IS NOT NULL)");
        });
        e.Property(x => x.RowVersion).IsRowVersion();
        e.Property(x => x.Label).HasMaxLength(100);
        e.Property(x => x.ManifestHash).HasColumnType("binary(32)");
        e.Property(x => x.RetirementReason).HasMaxLength(1000);
        e.HasIndex(x => new { x.DatasetId, x.VersionNumber }).IsUnique();
        // At most one draft per dataset, also under concurrent requests.
        e.HasIndex(x => x.DatasetId).IsUnique().HasFilter("[State] = 'Draft'").HasDatabaseName("UX_DatasetVersions_OneDraft");
        // A label names one version (CLI: --dataset key@label).
        e.HasIndex(x => new { x.DatasetId, x.Label }).IsUnique().HasFilter("[Label] IS NOT NULL");
        e.HasOne<GoldenDataset>().WithMany().HasForeignKey(x => x.DatasetId);
        e.HasOne<DatasetVersion>().WithMany().HasForeignKey(x => x.BasedOnVersionId);
        e.HasOne<Domain.Iam.User>().WithMany().HasForeignKey(x => x.CreatedByUserId);
        e.HasOne<Domain.Iam.User>().WithMany().HasForeignKey(x => x.PublishedByUserId);
        e.HasOne<Domain.Iam.User>().WithMany().HasForeignKey(x => x.RetiredByUserId);
        e.HasMany(x => x.Entries).WithOne().HasForeignKey(x => x.DatasetVersionId);
        e.Navigation(x => x.Entries).HasField("_entries");
    }
}

internal sealed class DatasetVersionEntryConfiguration : IEntityTypeConfiguration<DatasetVersionEntry>
{
    public const string Trigger = "TR_DatasetVersionEntries_Immutable";

    public void Configure(EntityTypeBuilder<DatasetVersionEntry> e)
    {
        e.ToTable("DatasetVersionEntries", "datasets", t => t.HasTrigger(Trigger));
        e.HasKey(x => new { x.DatasetVersionId, x.ScenarioId });   // one version per scenario
        e.Property(x => x.ContentHash).Sha256();
        e.HasIndex(x => x.ScenarioVersionId);                       // which datasets pin this version
        e.HasOne<Scenario>().WithMany().HasForeignKey(x => x.ScenarioId).OnDelete(DeleteBehavior.NoAction);
        e.HasOne<ScenarioVersion>().WithMany().HasForeignKey(x => x.ScenarioVersionId).OnDelete(DeleteBehavior.NoAction);
    }
}
