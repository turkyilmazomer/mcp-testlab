using McpSentinel.Domain.Iam;
using McpSentinel.Domain.Models;
using McpSentinel.Domain.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace McpSentinel.Infrastructure.Persistence.Configurations;

internal sealed class ModelProviderConfiguration : IEntityTypeConfiguration<ModelProvider>
{
    public void Configure(EntityTypeBuilder<ModelProvider> e)
    {
        e.Ignore(x => x.EndpointHost);   // derived from Type and BaseUrl
        e.Temporal("ModelProviders", "models");
        e.Property(x => x.Key).StableKey();
        e.Property(x => x.BaseUrl).HasMaxLength(2048);
        e.Property(x => x.CredentialSecretName).HasMaxLength(128);
        e.Json(nameof(ModelProvider.RateLimits));
        // A deleted provider keeps its row for the history that names it; its key is free again.
        e.HasIndex(x => x.Key).IsUnique().HasFilter("[DeletedUtc] IS NULL");
    }
}

internal sealed class AllowedModelConfiguration : IEntityTypeConfiguration<AllowedModel>
{
    public void Configure(EntityTypeBuilder<AllowedModel> e)
    {
        e.Temporal("AllowedModels", "models");
        e.Property(x => x.ModelId).HasMaxLength(200);
        e.Property(x => x.ResolvedModelIdentity).HasMaxLength(400);
        e.Json(nameof(AllowedModel.VerifiedCapabilities));
        e.Json(nameof(AllowedModel.CapabilityOverrides));
        e.Json(nameof(AllowedModel.Pricing));
        e.HasIndex(x => new { x.ProviderId, x.ModelId }).IsUnique().HasFilter("[DeletedUtc] IS NULL");
        e.HasOne<ModelProvider>().WithMany().HasForeignKey(x => x.ProviderId);
    }
}

/// <summary>Header + immutable versions (DATABASE-DESIGN §5.4). Versions are protected by a trigger, not only by the domain.</summary>
internal static class VersionedMapping
{
    public static void Header<T>(EntityTypeBuilder<T> e, string table) where T : class
    {
        e.ToTable(table, "models");
        e.Property<string>("Key").StableKey();
        // NULL project = global (judge rubrics): NULLs compare equal, so global keys are unique too.
        e.HasIndex("ProjectId", "Key").IsUnique().HasFilter(null);
        e.HasOne<Project>().WithMany().HasForeignKey("ProjectId");
        // CurrentVersionId has no foreign key: header and version would form a cycle; the application keeps it consistent.
    }

    public static void Version<T>(EntityTypeBuilder<T> e, string table, string headerKey) where T : class
    {
        var trigger = $"TR_{table}_Immutable";
        e.ToTable(table, "models", t => t.HasTrigger(trigger));
        e.Json("Content");
        e.Property<byte[]>("ContentHash").Sha256();
        e.HasIndex(headerKey, "VersionNumber").IsUnique();
        e.HasOne<User>().WithMany().HasForeignKey("CreatedByUserId");
    }
}

internal sealed class ModelConfigurationConfiguration : IEntityTypeConfiguration<ModelConfiguration>
{
    public void Configure(EntityTypeBuilder<ModelConfiguration> e) => VersionedMapping.Header(e, "ModelConfigurations");
}

internal sealed class ModelConfigurationVersionConfiguration : IEntityTypeConfiguration<ModelConfigurationVersion>
{
    public void Configure(EntityTypeBuilder<ModelConfigurationVersion> e)
    {
        VersionedMapping.Version(e, "ModelConfigurationVersions", nameof(ModelConfigurationVersion.ModelConfigurationId));
        e.HasOne<ModelConfiguration>().WithMany().HasForeignKey(x => x.ModelConfigurationId);
        e.HasOne<AllowedModel>().WithMany().HasForeignKey(x => x.AllowedModelId);
    }
}

internal sealed class AgentProfileConfiguration : IEntityTypeConfiguration<AgentProfile>
{
    public void Configure(EntityTypeBuilder<AgentProfile> e) => VersionedMapping.Header(e, "AgentProfiles");
}

internal sealed class AgentProfileVersionConfiguration : IEntityTypeConfiguration<AgentProfileVersion>
{
    public void Configure(EntityTypeBuilder<AgentProfileVersion> e)
    {
        VersionedMapping.Version(e, "AgentProfileVersions", nameof(AgentProfileVersion.AgentProfileId));
        e.HasOne<AgentProfile>().WithMany().HasForeignKey(x => x.AgentProfileId);
    }
}

internal sealed class JudgeRubricConfiguration : IEntityTypeConfiguration<JudgeRubric>
{
    public void Configure(EntityTypeBuilder<JudgeRubric> e) => VersionedMapping.Header(e, "JudgeRubrics");
}

internal sealed class JudgeRubricVersionConfiguration : IEntityTypeConfiguration<JudgeRubricVersion>
{
    public void Configure(EntityTypeBuilder<JudgeRubricVersion> e)
    {
        VersionedMapping.Version(e, "JudgeRubricVersions", nameof(JudgeRubricVersion.JudgeRubricId));
        e.HasOne<JudgeRubric>().WithMany().HasForeignKey(x => x.JudgeRubricId);
    }
}
