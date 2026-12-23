using McpSentinel.Domain.Iam;
using McpSentinel.Domain.Registry;
using McpSentinel.Domain.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace McpSentinel.Infrastructure.Persistence.Configurations;

internal sealed class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> e)
    {
        e.Temporal("Projects", "workspace");
        e.Property(x => x.Key).StableKey();
        e.Property(x => x.Name).HasMaxLength(200);
        e.Property(x => x.RowVersion).IsRowVersion();
        e.Json(nameof(Project.Settings));
        e.HasIndex(x => x.Key).IsUnique().HasFilter("[DeletedUtc] IS NULL");   // a deleted project's key is free
        e.HasOne<Team>().WithMany().HasForeignKey(x => x.TeamId);
        e.HasMany(x => x.Environments).WithOne().HasForeignKey(x => x.ProjectId);
        e.Navigation(x => x.Environments).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class ProjectEnvironmentConfiguration : IEntityTypeConfiguration<ProjectEnvironment>
{
    public void Configure(EntityTypeBuilder<ProjectEnvironment> e)
    {
        e.ToTable("ProjectEnvironments", "workspace");
        e.Property(x => x.Key).StableKey();
        e.HasIndex(x => new { x.ProjectId, x.Key }).IsUnique();
    }
}

internal sealed class McpServerConfiguration : IEntityTypeConfiguration<McpServer>
{
    public void Configure(EntityTypeBuilder<McpServer> e)
    {
        e.Temporal("McpServers", "registry");
        e.Property(x => x.Key).StableKey();
        e.Property(x => x.Name).HasMaxLength(200);
        e.Property(x => x.RowVersion).IsRowVersion();
        e.HasIndex(x => new { x.ProjectId, x.Key }).IsUnique().HasFilter("[DeletedUtc] IS NULL");   // a deleted server's key is free
        e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId);
    }
}

internal sealed class ServerEnvironmentConfiguration : IEntityTypeConfiguration<ServerEnvironment>
{
    public void Configure(EntityTypeBuilder<ServerEnvironment> e)
    {
        e.Temporal("ServerEnvironments", "registry");
        e.Property(x => x.RowVersion).IsRowVersion();
        e.Json(nameof(ServerEnvironment.EndpointConfig));
        e.Json(nameof(ServerEnvironment.AuthConfig));
        e.Ignore(x => x.EndpointHost);   // derived from EndpointConfig
        e.Ignore(x => x.Url);
        e.ToTable(t => t.HasCheckConstraint("CK_ServerEnvironments_MaxParallelItems", "[MaxParallelItems] BETWEEN 1 AND 64"));
        e.HasIndex(x => new { x.ServerId, x.ProjectEnvironmentId }).IsUnique();
        e.HasOne<McpServer>().WithMany().HasForeignKey(x => x.ServerId);
        e.HasOne<ProjectEnvironment>().WithMany().HasForeignKey(x => x.ProjectEnvironmentId);
        e.HasOne<Domain.Execution.WorkerPool>().WithMany().HasForeignKey(x => x.WorkerPoolId);
    }
}

internal sealed class ServerCheckConfiguration : IEntityTypeConfiguration<ServerCheck>
{
    public void Configure(EntityTypeBuilder<ServerCheck> e)
    {
        e.ToTable("ServerChecks", "registry");
        e.Property(x => x.Url).HasMaxLength(2048);
        e.Property(x => x.Error).HasMaxLength(500);
        e.HasIndex(x => x.ServerEnvironmentId).IsUnique();
        e.HasOne<ServerEnvironment>().WithMany().HasForeignKey(x => x.ServerEnvironmentId);
    }
}

internal sealed class OAuthTokenStateConfiguration : IEntityTypeConfiguration<OAuthTokenState>
{
    public void Configure(EntityTypeBuilder<OAuthTokenState> e)
    {
        e.ToTable("OAuthTokenStates", "registry");
        e.Property(x => x.RowVersion).IsRowVersion();
        e.Property(x => x.SecretName).HasMaxLength(128).UseCollation("Latin1_General_100_BIN2");
        e.Property(x => x.AccessTokenCiphertext).HasMaxLength(8000);
        e.Property(x => x.InvalidReason).HasMaxLength(200);
        e.HasIndex(x => new { x.ServerEnvironmentId, x.SecretName }).IsUnique();
        e.HasOne<ServerEnvironment>().WithMany().HasForeignKey(x => x.ServerEnvironmentId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class OAuthSignInConfiguration : IEntityTypeConfiguration<OAuthSignIn>
{
    public void Configure(EntityTypeBuilder<OAuthSignIn> e)
    {
        e.ToTable("OAuthSignIns", "registry");
        e.Property(x => x.RowVersion).IsRowVersion();
        e.Property(x => x.Resource).HasMaxLength(2048);
        e.Property(x => x.Scopes).HasMaxLength(1000);
        e.Property(x => x.RedirectUri).HasMaxLength(2048);
        e.Property(x => x.SecretName).HasMaxLength(128).UseCollation("Latin1_General_100_BIN2");
        e.Property(x => x.AuthorizationUrl).HasMaxLength(4000);
        e.Property(x => x.StateHash).HasMaxLength(32);
        e.Property(x => x.ClientId).HasMaxLength(500);
        e.Property(x => x.Issuer).HasMaxLength(2048);
        e.Property(x => x.TokenEndpoint).HasMaxLength(2048);
        e.Property(x => x.VerifierCiphertext).HasMaxLength(4000);
        e.Property(x => x.CodeCiphertext).HasMaxLength(8000);
        e.Property(x => x.ReturnedIssuer).HasMaxLength(2048);
        e.Property(x => x.Error).HasMaxLength(1000);
        e.Ignore(x => x.ScopeList);
        e.Ignore(x => x.IsFinished);
        e.HasIndex(x => x.StateHash).IsUnique().HasFilter("[StateHash] IS NOT NULL");
        e.HasIndex(x => x.JobId);
        e.HasIndex(x => new { x.ProjectId, x.CreatedUtc });
        e.HasOne<ServerEnvironment>().WithMany().HasForeignKey(x => x.ServerEnvironmentId);
        e.HasOne<Domain.Execution.Job>().WithMany().HasForeignKey(x => x.JobId);
        e.HasOne<Domain.Iam.User>().WithMany().HasForeignKey(x => x.RequestedByUserId);
    }
}

internal sealed class ToolPolicyConfiguration : IEntityTypeConfiguration<ToolPolicy>
{
    public void Configure(EntityTypeBuilder<ToolPolicy> e)
    {
        e.Temporal("ToolPolicies", "registry");
        e.Property(x => x.ToolName).HasMaxLength(128);
        e.Property(x => x.SuggestionReason).HasMaxLength(500);
        e.Property(x => x.SuggestionSource).HasMaxLength(200);
        e.HasIndex(x => new { x.ServerEnvironmentId, x.ToolName }).IsUnique();
        e.HasOne<ServerEnvironment>().WithMany().HasForeignKey(x => x.ServerEnvironmentId);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.ConfirmedByUserId);
    }
}

internal sealed class SecretBindingConfiguration : IEntityTypeConfiguration<SecretBinding>
{
    public void Configure(EntityTypeBuilder<SecretBinding> e)
    {
        e.ToTable("SecretBindings", "registry");
        e.Property(x => x.SecretName).HasMaxLength(128);
        e.Property(x => x.BoundHost).HasMaxLength(253).IsUnicode(false);
        // One live binding per secret and target; invalidated bindings stay as history.
        e.HasIndex(x => new { x.SecretName, x.TargetType, x.TargetId }).IsUnique().HasFilter("[InvalidatedUtc] IS NULL");
        e.HasOne<User>().WithMany().HasForeignKey(x => x.BoundByUserId);
    }
}
