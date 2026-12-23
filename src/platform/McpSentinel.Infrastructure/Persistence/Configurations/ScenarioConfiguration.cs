using McpSentinel.Domain.Registry;
using McpSentinel.Domain.Scenarios;
using McpSentinel.Domain.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace McpSentinel.Infrastructure.Persistence.Configurations;

// Schema "scenarios" (DATABASE-DESIGN §5.5).

internal sealed class ScenarioEntityConfiguration : IEntityTypeConfiguration<Scenario>
{
    public void Configure(EntityTypeBuilder<Scenario> e)
    {
        e.ToTable("Scenarios", "scenarios");
        e.Property(x => x.RowVersion).IsRowVersion();
        e.Property(x => x.Key).StableKey();
        e.Property(x => x.DeprecationReason).HasMaxLength(1000);
        e.HasIndex(x => new { x.ProjectId, x.Key }).IsUnique();
        e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId);
        e.HasOne<McpServer>().WithMany().HasForeignKey(x => x.ServerId);
    }
}

internal sealed class ScenarioVersionConfiguration : IEntityTypeConfiguration<ScenarioVersion>
{
    public const string Trigger = "TR_ScenarioVersions_Immutable";

    public void Configure(EntityTypeBuilder<ScenarioVersion> e)
    {
        e.ToTable("ScenarioVersions", "scenarios", t => t.HasTrigger(Trigger));
        e.Property(x => x.RowVersion).IsRowVersion();
        e.Property(x => x.FormatVersion).HasMaxLength(30).IsUnicode(false);
        e.Property(x => x.Category).HasMaxLength(30).IsUnicode(false);
        e.Property(x => x.Type).HasMaxLength(50).IsUnicode(false);
        e.Property(x => x.Priority).HasMaxLength(20).IsUnicode(false);
        e.Property(x => x.Title).HasMaxLength(300);
        e.Json(nameof(ScenarioVersion.Content));
        e.Property(x => x.ContentHash).Sha256();
        e.HasIndex(x => new { x.ScenarioId, x.VersionNumber }).IsUnique();
        // Invariant 1: at most one draft per scenario, also under concurrent requests.
        e.HasIndex(x => x.ScenarioId).IsUnique().HasFilter("[State] = 'Draft'").HasDatabaseName("UX_ScenarioVersions_OneDraft");
        e.HasIndex(x => x.ContentHash);
        e.HasIndex(x => new { x.State, x.ScenarioId });   // review queues
        e.HasOne<Scenario>().WithMany().HasForeignKey(x => x.ScenarioId);
        e.HasOne<ScenarioVersion>().WithMany().HasForeignKey(x => x.BasedOnVersionId);
        e.HasOne<GenerationRequest>().WithMany().HasForeignKey(x => x.GenerationRequestId);
        e.HasIndex(x => x.GenerationRequestId).HasFilter("[GenerationRequestId] IS NOT NULL");
        e.HasOne<Domain.Iam.User>().WithMany().HasForeignKey(x => x.CreatedByUserId);
        e.HasOne<Domain.Iam.User>().WithMany().HasForeignKey(x => x.LastEditedByUserId);
        e.HasMany(x => x.Tags).WithOne().HasForeignKey(x => x.ScenarioVersionId);
        e.HasMany(x => x.ToolRefs).WithOne().HasForeignKey(x => x.ScenarioVersionId);
        e.Navigation(x => x.Tags).HasField("_tags");
        e.Navigation(x => x.ToolRefs).HasField("_toolRefs");
    }
}

internal sealed class ScenarioVersionTagConfiguration : IEntityTypeConfiguration<ScenarioVersionTag>
{
    public void Configure(EntityTypeBuilder<ScenarioVersionTag> e)
    {
        e.ToTable("ScenarioVersionTags", "scenarios");
        e.HasKey(x => new { x.ScenarioVersionId, x.Tag });
        e.Property(x => x.Tag).HasMaxLength(100);
        e.HasIndex(x => x.Tag);
    }
}

internal sealed class ScenarioVersionToolRefConfiguration : IEntityTypeConfiguration<ScenarioVersionToolRef>
{
    public void Configure(EntityTypeBuilder<ScenarioVersionToolRef> e)
    {
        e.ToTable("ScenarioVersionToolRefs", "scenarios",
            t => t.HasCheckConstraint("CK_ScenarioVersionToolRefs_RefKind", "[RefKind] IN ('expected','forbidden','allowed','stubbed','step','exposed')"));
        e.HasKey(x => new { x.ScenarioVersionId, x.ToolName, x.RefKind });
        e.Property(x => x.ToolName).HasMaxLength(128);
        e.Property(x => x.RefKind).HasMaxLength(30).IsUnicode(false);
        e.HasIndex(x => x.ToolName);   // impact analysis: which versions use this tool
    }
}

internal sealed class ScenarioReviewConfiguration : IEntityTypeConfiguration<ScenarioReview>
{
    public void Configure(EntityTypeBuilder<ScenarioReview> e)
    {
        e.ToTable("ScenarioReviews", "scenarios");
        e.Property(x => x.Comment).HasMaxLength(4000);
        e.HasIndex(x => new { x.ScenarioVersionId, x.CreatedUtc });
        e.HasOne<ScenarioVersion>().WithMany().HasForeignKey(x => x.ScenarioVersionId);
        e.HasOne<Domain.Iam.User>().WithMany().HasForeignKey(x => x.ReviewerId);
    }
}

internal sealed class ScenarioApprovalConfiguration : IEntityTypeConfiguration<ScenarioApproval>
{
    public void Configure(EntityTypeBuilder<ScenarioApproval> e)
    {
        e.ToTable("ScenarioApprovals", "scenarios");   // append-only: DENY UPDATE, DELETE to sentinel_app (10-roles.sql)
        e.Property(x => x.ApprovedContentHash).Sha256();
        e.Property(x => x.Justification).HasMaxLength(2000);
        e.HasIndex(x => x.ScenarioVersionId).IsUnique();
        e.HasOne<ScenarioVersion>().WithMany().HasForeignKey(x => x.ScenarioVersionId);
        e.HasOne<Domain.Iam.User>().WithMany().HasForeignKey(x => x.DecidedByUserId);
    }
}

internal sealed class TestSuiteConfiguration : IEntityTypeConfiguration<TestSuite>
{
    public void Configure(EntityTypeBuilder<TestSuite> e)
    {
        e.ToTable("TestSuites", "scenarios");
        e.Property(x => x.RowVersion).IsRowVersion();
        e.Property(x => x.Key).StableKey();
        e.Property(x => x.Name).HasMaxLength(200);
        e.Property(x => x.Description).HasMaxLength(2000);
        e.HasIndex(x => new { x.ProjectId, x.Key }).IsUnique();
        e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId);
        e.HasOne<McpServer>().WithMany().HasForeignKey(x => x.ServerId);
        e.HasMany(x => x.Entries).WithOne().HasForeignKey(x => x.SuiteId).OnDelete(DeleteBehavior.Cascade);
        e.Navigation(x => x.Entries).HasField("_entries");
    }
}

internal sealed class TestSuiteEntryConfiguration : IEntityTypeConfiguration<TestSuiteEntry>
{
    public void Configure(EntityTypeBuilder<TestSuiteEntry> e)
    {
        e.ToTable("TestSuiteEntries", "scenarios");
        e.HasKey(x => new { x.SuiteId, x.ScenarioId });
        e.HasIndex(x => x.ScenarioId);
        e.HasOne<Scenario>().WithMany().HasForeignKey(x => x.ScenarioId).OnDelete(DeleteBehavior.NoAction);
        e.HasOne<ScenarioVersion>().WithMany().HasForeignKey(x => x.PinnedVersionId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class GenerationRequestConfiguration : IEntityTypeConfiguration<GenerationRequest>
{
    public void Configure(EntityTypeBuilder<GenerationRequest> e)
    {
        e.ToTable("GenerationRequests", "scenarios");
        e.Property(x => x.Template).HasMaxLength(100).IsUnicode(false);
        e.Json(nameof(GenerationRequest.Parameters));
        e.Json(nameof(GenerationRequest.InputHashes));
        e.Json(nameof(GenerationRequest.Result), required: false);
        e.Property(x => x.Requirements).HasMaxLength(GenerationRequest.MaxRequirements);
        e.Property(x => x.Error).HasMaxLength(2000);
        e.HasIndex(x => x.JobId).IsUnique();
        e.HasIndex(x => new { x.ProjectId, x.CreatedUtc }).IsDescending(false, true);
        e.HasOne<Domain.Workspace.Project>().WithMany().HasForeignKey(x => x.ProjectId);
        e.HasOne<Domain.Registry.McpServer>().WithMany().HasForeignKey(x => x.ServerId);
        e.HasOne<Domain.Registry.ServerEnvironment>().WithMany().HasForeignKey(x => x.ServerEnvironmentId);
        e.HasOne<Domain.Registry.ToolCatalogSnapshot>().WithMany().HasForeignKey(x => x.SnapshotId);
        e.HasOne<Domain.Execution.Job>().WithMany().HasForeignKey(x => x.JobId);
        e.HasOne<Domain.Iam.User>().WithMany().HasForeignKey(x => x.RequestedByUserId);
        e.HasOne<Domain.Models.ModelConfigurationVersion>().WithMany().HasForeignKey(x => x.ModelConfigurationVersionId);
    }
}
