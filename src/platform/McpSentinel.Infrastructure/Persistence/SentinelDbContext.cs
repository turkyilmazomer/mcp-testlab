using McpSentinel.Domain.Audit;
using McpSentinel.Domain.Common;
using McpSentinel.Domain.Iam;
using McpSentinel.Domain.Models;
using McpSentinel.Domain.Ops;
using McpSentinel.Domain.Registry;
using McpSentinel.Domain.Workspace;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Persistence;

/// <summary>
/// The one DbContext for all platform schemas (ADR-002, DATABASE-DESIGN §2). Conventions of DATABASE-DESIGN §3 are
/// applied centrally here so individual mappings cannot forget them.
/// </summary>
public sealed class SentinelDbContext(DbContextOptions<SentinelDbContext> options) : DbContext(options), IDataProtectionKeyContext
{
    /// <summary>SQL Server 2022 baseline (OQ-01 default): JSON as nvarchar(max). Baked into the migrations (spike S3).</summary>
    public const int CompatibilityLevel = 160;

    public DbSet<User> Users => Set<User>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<RoleAssignment> RoleAssignments => Set<RoleAssignment>();
    public DbSet<ApiToken> ApiTokens => Set<ApiToken>();
    public DbSet<LocalCredential> LocalCredentials => Set<LocalCredential>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectEnvironment> ProjectEnvironments => Set<ProjectEnvironment>();
    public DbSet<McpServer> McpServers => Set<McpServer>();
    public DbSet<ServerEnvironment> ServerEnvironments => Set<ServerEnvironment>();
    public DbSet<ServerCheck> ServerChecks => Set<ServerCheck>();
    public DbSet<OAuthTokenState> OAuthTokenStates => Set<OAuthTokenState>();
    public DbSet<OAuthSignIn> OAuthSignIns => Set<OAuthSignIn>();
    public DbSet<ToolPolicy> ToolPolicies => Set<ToolPolicy>();
    public DbSet<SecretBinding> SecretBindings => Set<SecretBinding>();
    public DbSet<ModelProvider> ModelProviders => Set<ModelProvider>();
    public DbSet<AllowedModel> AllowedModels => Set<AllowedModel>();
    public DbSet<ModelConfiguration> ModelConfigurations => Set<ModelConfiguration>();
    public DbSet<ModelConfigurationVersion> ModelConfigurationVersions => Set<ModelConfigurationVersion>();
    public DbSet<AgentProfile> AgentProfiles => Set<AgentProfile>();
    public DbSet<AgentProfileVersion> AgentProfileVersions => Set<AgentProfileVersion>();
    public DbSet<JudgeRubric> JudgeRubrics => Set<JudgeRubric>();
    public DbSet<JudgeRubricVersion> JudgeRubricVersions => Set<JudgeRubricVersion>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<NetworkAllowRule> NetworkAllowRules => Set<NetworkAllowRule>();
    public DbSet<RetentionPolicy> RetentionPolicies => Set<RetentionPolicy>();
    public DbSet<Secret> Secrets => Set<Secret>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<Domain.Execution.WorkerPool> WorkerPools => Set<Domain.Execution.WorkerPool>();
    public DbSet<Domain.Execution.Execution> Executions => Set<Domain.Execution.Execution>();
    public DbSet<Domain.Execution.ExecutionTarget> ExecutionTargets => Set<Domain.Execution.ExecutionTarget>();
    public DbSet<Domain.Execution.ExecutionScenario> ExecutionScenarios => Set<Domain.Execution.ExecutionScenario>();
    public DbSet<Domain.Execution.ExecutionItem> ExecutionItems => Set<Domain.Execution.ExecutionItem>();
    public DbSet<Domain.Execution.Job> Jobs => Set<Domain.Execution.Job>();
    public DbSet<Domain.Execution.JobItem> JobItems => Set<Domain.Execution.JobItem>();
    public DbSet<Domain.Execution.OutboxMessage> OutboxMessages => Set<Domain.Execution.OutboxMessage>();
    public DbSet<Domain.Execution.Worker> Workers => Set<Domain.Execution.Worker>();
    public DbSet<Domain.Execution.WorkerKey> WorkerKeys => Set<Domain.Execution.WorkerKey>();
    public DbSet<Domain.Execution.Attempt> Attempts => Set<Domain.Execution.Attempt>();
    public DbSet<Domain.Execution.AssertionResult> AssertionResults => Set<Domain.Execution.AssertionResult>();
    public DbSet<Domain.Execution.ExecutionArtifact> ExecutionArtifacts => Set<Domain.Execution.ExecutionArtifact>();
    public DbSet<Domain.Execution.ScenarioResult> ScenarioResults => Set<Domain.Execution.ScenarioResult>();
    public DbSet<Domain.Execution.Baseline> Baselines => Set<Domain.Execution.Baseline>();
    public DbSet<Domain.Execution.RegressionComparison> RegressionComparisons => Set<Domain.Execution.RegressionComparison>();
    public DbSet<Domain.Execution.QualityGatePolicy> QualityGatePolicies => Set<Domain.Execution.QualityGatePolicy>();
    public DbSet<Domain.Execution.QualityGatePolicyVersion> QualityGatePolicyVersions => Set<Domain.Execution.QualityGatePolicyVersion>();
    public DbSet<Domain.Execution.GateEvaluation> GateEvaluations => Set<Domain.Execution.GateEvaluation>();
    public DbSet<Domain.Execution.FailureTriage> FailureTriage => Set<Domain.Execution.FailureTriage>();
    public DbSet<Domain.Execution.ReleaseAssessment> ReleaseAssessments => Set<Domain.Execution.ReleaseAssessment>();
    public DbSet<Domain.Execution.MetricValue> MetricValues => Set<Domain.Execution.MetricValue>();
    public DbSet<Domain.Registry.Discovery> Discoveries => Set<Domain.Registry.Discovery>();
    public DbSet<Domain.Registry.ToolCatalogSnapshot> ToolCatalogSnapshots => Set<Domain.Registry.ToolCatalogSnapshot>();
    public DbSet<Domain.Registry.SnapshotTool> SnapshotTools => Set<Domain.Registry.SnapshotTool>();
    public DbSet<Domain.Registry.ToolDefinitionContent> ToolDefinitionContents => Set<Domain.Registry.ToolDefinitionContent>();
    public DbSet<Domain.Registry.CatalogDiffRecord> CatalogDiffs => Set<Domain.Registry.CatalogDiffRecord>();
    public DbSet<Domain.Registry.ServerVersion> ServerVersions => Set<Domain.Registry.ServerVersion>();
    public DbSet<Domain.Scenarios.Scenario> Scenarios => Set<Domain.Scenarios.Scenario>();
    public DbSet<Domain.Scenarios.ScenarioVersion> ScenarioVersions => Set<Domain.Scenarios.ScenarioVersion>();
    public DbSet<Domain.Scenarios.ScenarioReview> ScenarioReviews => Set<Domain.Scenarios.ScenarioReview>();
    public DbSet<Domain.Scenarios.ScenarioApproval> ScenarioApprovals => Set<Domain.Scenarios.ScenarioApproval>();
    public DbSet<Domain.Scenarios.TestSuite> TestSuites => Set<Domain.Scenarios.TestSuite>();
    public DbSet<Domain.Scenarios.GenerationRequest> GenerationRequests => Set<Domain.Scenarios.GenerationRequest>();
    public DbSet<Domain.Datasets.GoldenDataset> GoldenDatasets => Set<Domain.Datasets.GoldenDataset>();
    public DbSet<Domain.Datasets.DatasetVersion> DatasetVersions => Set<Domain.Datasets.DatasetVersion>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // All timestamps are UTC (DATABASE-DESIGN §3); SQL Server does not store the kind, so it is restored on read.
        configurationBuilder.Properties<DateTime>().HaveColumnType("datetime2(3)").HaveConversion<UtcConverter>();
        configurationBuilder.Properties<DateTime?>().HaveColumnType("datetime2(3)").HaveConversion<UtcConverter>();
        // Status/enums: readable varchar(30), constrained by CHECK (added in OnModelCreating).
        foreach (var e in typeof(Entity).Assembly.GetTypes().Where(t => t.IsEnum))
        {
            configurationBuilder.Properties(e).HaveConversion<string>().HaveMaxLength(30).AreUnicode(false);
            configurationBuilder.Properties(typeof(Nullable<>).MakeGenericType(e)).HaveConversion<string>().HaveMaxLength(30).AreUnicode(false);
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SentinelDbContext).Assembly);
        modelBuilder.Entity<DataProtectionKey>().ToTable("DataProtectionKeys", "ops");

        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            // Evidence is never deleted through cascades; configuration is archived, not deleted.
            foreach (var fk in entity.GetForeignKeys()) fk.DeleteBehavior = DeleteBehavior.Restrict;

            foreach (var property in entity.GetProperties())
            {
                var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                if (!type.IsEnum) continue;
                var table = entity.GetTableName();
                var column = property.GetColumnName();
                var values = string.Join(",", Enum.GetNames(type).Select(n => $"'{n}'"));
                entity.AddCheckConstraint($"CK_{table}_{column}", $"[{column}] IN ({values})");
            }
        }
    }
}

/// <summary>Reads <c>datetime2</c> values as <see cref="DateTimeKind.Utc"/>; writes them unchanged.</summary>
internal sealed class UtcConverter() : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime>(
    v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
