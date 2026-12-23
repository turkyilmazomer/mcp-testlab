using McpSentinel.Domain.Audit;
using McpSentinel.Domain.Ops;
using McpSentinel.Domain.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace McpSentinel.Infrastructure.Persistence.Configurations;

internal sealed class AuditEventConfiguration : IEntityTypeConfiguration<AuditEvent>
{
    public void Configure(EntityTypeBuilder<AuditEvent> e)
    {
        // Append-only: DENY UPDATE, DELETE for the application login (deployment/sql), not a trigger, so that the
        // maintenance login can still purge by retention (DATABASE-DESIGN §7, §12).
        e.ToTable("AuditEvents", "audit");
        e.Property(x => x.Id).UseIdentityColumn();
        e.Property(x => x.ActorId).HasMaxLength(256);
        e.Property(x => x.ActorDisplay).HasMaxLength(200);
        e.Property(x => x.Action).HasMaxLength(100).IsUnicode(false);
        e.Property(x => x.EntityType).HasMaxLength(100).IsUnicode(false);
        e.Property(x => x.EntityId).HasMaxLength(128).IsUnicode(false);
        e.Property(x => x.CorrelationId).HasMaxLength(64).IsUnicode(false);
        e.Property(x => x.SourceAddress).HasMaxLength(64).IsUnicode(false);
        e.Json(nameof(AuditEvent.Changes), required: false);
        e.Property(x => x.PrevHash).HasColumnType("binary(32)");
        e.Property(x => x.Hash).HasColumnType("binary(32)");
        // The chain order; one event per position (a fork or a duplicate position is impossible, not just detectable).
        e.HasIndex(x => x.ChainSequence).IsUnique();
        e.ToTable(t => t.HasCheckConstraint("CK_AuditEvents_ChainSequence", "[ChainSequence] >= 1 AND [Hash] IS NOT NULL"));
        e.HasIndex(x => new { x.EntityType, x.EntityId, x.OccurredUtc });
        e.HasIndex(x => new { x.ActorId, x.OccurredUtc });
        e.HasIndex(x => new { x.ProjectId, x.OccurredUtc });
        e.HasIndex(x => new { x.Action, x.OccurredUtc });
    }
}

internal sealed class SystemSettingConfiguration : IEntityTypeConfiguration<SystemSetting>
{
    public void Configure(EntityTypeBuilder<SystemSetting> e)
    {
        e.Temporal("SystemSettings", "ops");
        e.HasKey(x => x.Key);
        e.Property(x => x.Key).StableKey();
        e.Json(nameof(SystemSetting.Value));
    }
}

internal sealed class NetworkAllowRuleConfiguration : IEntityTypeConfiguration<NetworkAllowRule>
{
    public void Configure(EntityTypeBuilder<NetworkAllowRule> e)
    {
        e.Temporal("NetworkAllowRules", "ops");
        e.Property(x => x.HostPattern).HasMaxLength(253).IsUnicode(false);
        e.Property(x => x.Cidr).HasMaxLength(49).IsUnicode(false);
        e.Property(x => x.Ports).HasMaxLength(100).IsUnicode(false);
        e.HasOne<Domain.Execution.WorkerPool>().WithMany().HasForeignKey(x => x.WorkerPoolId);
        e.HasIndex(x => new { x.WorkerPoolId, x.Purpose });
        e.ToTable(t => t.HasCheckConstraint("CK_NetworkAllowRules_OneTarget", "([HostPattern] IS NULL AND [Cidr] IS NOT NULL) OR ([HostPattern] IS NOT NULL AND [Cidr] IS NULL)"));
    }
}

internal sealed class RetentionPolicyConfiguration : IEntityTypeConfiguration<RetentionPolicy>
{
    public void Configure(EntityTypeBuilder<RetentionPolicy> e)
    {
        e.Temporal("RetentionPolicies", "ops");
        e.Property(x => x.DataClass).StableKey();
        e.ToTable(t => t.HasCheckConstraint("CK_RetentionPolicies_RetainDays", "[RetainDays] >= 1"));
        e.HasIndex(x => new { x.ProjectId, x.DataClass }).IsUnique().HasFilter(null);
        e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId);
    }
}

internal sealed class SecretConfiguration : IEntityTypeConfiguration<Secret>
{
    public void Configure(EntityTypeBuilder<Secret> e)
    {
        e.ToTable("Secrets", "ops");
        e.Property(x => x.Name).HasMaxLength(128);
        e.Property(x => x.KeyId).HasMaxLength(100).IsUnicode(false);
        e.Property(x => x.Description).HasMaxLength(500);
        e.ToTable(t => t.HasCheckConstraint("CK_Secrets_ProjectScope", "([Scope] = 'Project' AND [ProjectId] IS NOT NULL) OR ([Scope] = 'Global' AND [ProjectId] IS NULL)"));
        e.HasIndex(x => new { x.Scope, x.ProjectId, x.Name }).IsUnique().HasFilter(null);
        e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId);
    }
}
