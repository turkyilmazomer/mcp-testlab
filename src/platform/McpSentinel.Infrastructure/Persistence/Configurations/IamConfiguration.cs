using McpSentinel.Domain.Iam;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace McpSentinel.Infrastructure.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> e)
    {
        e.ToTable("Users", "iam");
        e.Property(x => x.Issuer).HasMaxLength(512).IsUnicode(false).UseCollation("Latin1_General_100_BIN2");
        e.Property(x => x.Subject).HasMaxLength(256).IsUnicode(false).UseCollation("Latin1_General_100_BIN2");
        e.Property(x => x.DisplayName).HasMaxLength(200);
        e.Property(x => x.Email).HasMaxLength(320);
        e.HasIndex(x => new { x.Issuer, x.Subject }).IsUnique();
    }
}

internal sealed class TeamConfiguration : IEntityTypeConfiguration<Team>
{
    public void Configure(EntityTypeBuilder<Team> e)
    {
        e.ToTable("Teams", "iam");
        e.Property(x => x.Key).StableKey();
        e.Property(x => x.Name).HasMaxLength(200);
        e.Property(x => x.ExternalGroupId).HasMaxLength(256);
        e.HasIndex(x => x.Key).IsUnique();
        e.HasIndex(x => x.ExternalGroupId);
    }
}

internal sealed class TeamMemberConfiguration : IEntityTypeConfiguration<TeamMember>
{
    public void Configure(EntityTypeBuilder<TeamMember> e)
    {
        e.ToTable("TeamMembers", "iam");
        e.HasKey(x => new { x.TeamId, x.UserId });
        e.HasIndex(x => x.UserId);
        e.HasOne<Team>().WithMany().HasForeignKey(x => x.TeamId);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
    }
}

internal sealed class RoleConfiguration : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> e)
    {
        e.ToTable("Roles", "iam");
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property(x => x.Key).StableKey();
        e.Property(x => x.Name).HasMaxLength(100);
        e.HasIndex(x => x.Key).IsUnique();
        e.HasData(PermissionCatalog.SeedRoles());
    }
}

internal sealed class PermissionConfiguration : IEntityTypeConfiguration<Permission>
{
    public void Configure(EntityTypeBuilder<Permission> e)
    {
        e.ToTable("Permissions", "iam");
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property(x => x.Key).StableKey();
        e.HasIndex(x => x.Key).IsUnique();
        e.HasData(PermissionCatalog.SeedPermissions());
    }
}

internal sealed class RolePermissionConfiguration : IEntityTypeConfiguration<RolePermission>
{
    public void Configure(EntityTypeBuilder<RolePermission> e)
    {
        e.ToTable("RolePermissions", "iam");
        e.HasKey(x => new { x.RoleId, x.PermissionId });
        e.HasOne<Role>().WithMany().HasForeignKey(x => x.RoleId);
        e.HasOne<Permission>().WithMany().HasForeignKey(x => x.PermissionId);
        e.HasData(PermissionCatalog.SeedRolePermissions());
    }
}

internal sealed class RoleAssignmentConfiguration : IEntityTypeConfiguration<RoleAssignment>
{
    public void Configure(EntityTypeBuilder<RoleAssignment> e)
    {
        e.Temporal("RoleAssignments", "iam");
        e.ToTable(t => t.HasCheckConstraint("CK_RoleAssignments_OnePrincipal", "([UserId] IS NULL AND [TeamId] IS NOT NULL) OR ([UserId] IS NOT NULL AND [TeamId] IS NULL)"));
        // NULLs compare equal in this unique index on purpose: one global assignment of a role per principal.
        e.HasIndex(x => new { x.RoleId, x.UserId, x.TeamId, x.ProjectId }).IsUnique().HasFilter(null);
        e.HasIndex(x => new { x.UserId, x.ProjectId });
        e.HasIndex(x => new { x.TeamId, x.ProjectId });
        e.HasOne<Role>().WithMany().HasForeignKey(x => x.RoleId);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
        e.HasOne<Team>().WithMany().HasForeignKey(x => x.TeamId);
        e.HasOne<Domain.Workspace.Project>().WithMany().HasForeignKey(x => x.ProjectId);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.GrantedByUserId);
    }
}

internal sealed class LocalCredentialConfiguration : IEntityTypeConfiguration<LocalCredential>
{
    public void Configure(EntityTypeBuilder<LocalCredential> e)
    {
        e.ToTable("LocalCredentials", "iam");
        e.Property(x => x.PasswordHash).HasMaxLength(200).IsUnicode(false);
        e.HasIndex(x => x.UserId).IsUnique();
        e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
    }
}

internal sealed class ApiTokenConfiguration : IEntityTypeConfiguration<ApiToken>
{
    public void Configure(EntityTypeBuilder<ApiToken> e)
    {
        e.ToTable("ApiTokens", "iam");
        e.Property(x => x.Name).HasMaxLength(200);
        e.Property(x => x.TokenPrefix).HasColumnType("char(12)").IsUnicode(false).UseCollation("Latin1_General_100_BIN2");
        e.Property(x => x.TokenHash).Sha256();
        e.Json(nameof(ApiToken.Scopes));
        e.HasIndex(x => x.TokenPrefix).IsUnique();
        e.HasIndex(x => x.OwnerUserId);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.OwnerUserId);
        e.HasOne<Domain.Workspace.Project>().WithMany().HasForeignKey(x => x.ProjectId);
    }
}
