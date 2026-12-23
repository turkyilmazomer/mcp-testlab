using McpSentinel.Domain.Execution;
using McpSentinel.Domain.Registry;
using McpSentinel.Domain.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace McpSentinel.Infrastructure.Persistence.Configurations;

// Schema "execution" (DATABASE-DESIGN §5.7; "exec" is a reserved word — spike S3).

internal sealed class WorkerPoolConfiguration : IEntityTypeConfiguration<WorkerPool>
{
    public void Configure(EntityTypeBuilder<WorkerPool> e)
    {
        e.ToTable("WorkerPools", "execution");
        e.Property(x => x.Key).StableKey();
        e.Property(x => x.Name).HasMaxLength(200);
        e.Property(x => x.NetworkZone).HasMaxLength(100);
        e.HasIndex(x => x.Key).IsUnique();
    }
}

internal sealed class ExecutionEntityConfiguration : IEntityTypeConfiguration<Execution>
{
    public void Configure(EntityTypeBuilder<Execution> e)
    {
        e.ToTable("Executions", "execution");
        e.Property(x => x.RowVersion).IsRowVersion();
        e.Json(nameof(Execution.Manifest));
        e.Json(nameof(Execution.CiContext), required: false);
        e.Property(x => x.ManifestHash).Sha256();
        e.Property(x => x.RequestHash).HasColumnType("binary(32)");
        e.Property(x => x.IdempotencyKey).HasMaxLength(128).IsUnicode(false).UseCollation("Latin1_General_100_BIN2");
        e.Property(x => x.VerdictReason).HasMaxLength(500);
        e.Property(x => x.CancelReason).HasMaxLength(100).IsUnicode(false);
        e.HasIndex(x => new { x.ProjectId, x.CreatedUtc }).IsDescending(false, true).IncludeProperties(x => new { x.Status, x.Verdict });
        e.HasIndex(x => x.Status).HasFilter("[Status] IN ('Pending','Running','Finalizing')").HasDatabaseName("IX_Executions_Active");
        e.HasIndex(x => new { x.ProjectId, x.IdempotencyKey }).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL");
        e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId);
        e.HasOne<ServerEnvironment>().WithMany().HasForeignKey(x => x.ServerEnvironmentId);
        e.HasOne<Domain.Iam.User>().WithMany().HasForeignKey(x => x.RequestedByUserId);
        e.HasOne<Domain.Datasets.DatasetVersion>().WithMany().HasForeignKey(x => x.DatasetVersionId);
        e.HasIndex(x => x.DatasetVersionId).HasFilter("[DatasetVersionId] IS NOT NULL");   // executions of a dataset version (baselines, M6)
    }
}

internal sealed class ExecutionTargetConfiguration : IEntityTypeConfiguration<ExecutionTarget>
{
    public void Configure(EntityTypeBuilder<ExecutionTarget> e)
    {
        e.ToTable("ExecutionTargets", "execution");
        e.HasIndex(x => new { x.ExecutionId, x.Ordinal }).IsUnique();
        e.HasOne<Execution>().WithMany().HasForeignKey(x => x.ExecutionId);
        e.HasOne<Domain.Models.ModelConfigurationVersion>().WithMany().HasForeignKey(x => x.ModelConfigurationVersionId);
        e.HasOne<Domain.Models.AgentProfileVersion>().WithMany().HasForeignKey(x => x.AgentProfileVersionId);
    }
}

internal sealed class ExecutionScenarioConfiguration : IEntityTypeConfiguration<ExecutionScenario>
{
    public void Configure(EntityTypeBuilder<ExecutionScenario> e)
    {
        e.ToTable("ExecutionScenarios", "execution");
        e.Property(x => x.Key).StableKey();
        e.Property(x => x.Title).HasMaxLength(300);
        e.Property(x => x.Category).HasMaxLength(30).IsUnicode(false);
        e.Json(nameof(ExecutionScenario.Content));
        e.Property(x => x.ContentHash).Sha256();
        e.HasIndex(x => new { x.ExecutionId, x.Key }).IsUnique();
        e.HasIndex(x => x.ContentHash);
        e.HasOne<Execution>().WithMany().HasForeignKey(x => x.ExecutionId);
    }
}

internal sealed class ExecutionItemConfiguration : IEntityTypeConfiguration<ExecutionItem>
{
    public void Configure(EntityTypeBuilder<ExecutionItem> e)
    {
        e.ToTable("ExecutionItems", "execution");
        e.Property(x => x.Id).UseIdentityColumn();
        e.Property(x => x.FailureCategory).HasMaxLength(50).IsUnicode(false);
        e.Property(x => x.OutcomeReason).HasMaxLength(ExecutionItem.MaxReasonLength);
        e.HasIndex(x => new { x.ExecutionId, x.TargetId, x.ScenarioId, x.TrialIndex }).IsUnique();
        e.HasIndex(x => new { x.ExecutionId, x.Status });
        e.HasOne<Execution>().WithMany().HasForeignKey(x => x.ExecutionId);
        e.HasOne<ExecutionTarget>().WithMany().HasForeignKey(x => x.TargetId);
        e.HasOne<ExecutionScenario>().WithMany().HasForeignKey(x => x.ScenarioId);
    }
}

internal sealed class JobConfiguration : IEntityTypeConfiguration<Job>
{
    public void Configure(EntityTypeBuilder<Job> e)
    {
        e.ToTable("Jobs", "execution");
        e.Property(x => x.RowVersion).IsRowVersion();
        e.Json(nameof(Job.Payload));
        e.Property(x => x.LastError).HasMaxLength(2000);
        // Scheduler: what can be queued next, per pool. Reaper: running jobs by lease expiry (ARCHITECTURE §8.3).
        e.HasIndex(x => new { x.PoolId, x.Priority, x.CreatedUtc }).HasFilter("[Status] IN ('Pending','Queued')").HasDatabaseName("IX_Jobs_Schedulable");
        e.HasIndex(x => x.LeaseExpiresUtc).HasFilter("[Status] = 'Running'").HasDatabaseName("IX_Jobs_Leases");
        e.HasIndex(x => new { x.ExecutionId, x.Status });
        e.ToTable(t => t.HasCheckConstraint("CK_Jobs_Attempts", "[Attempt] >= 0 AND [Attempt] <= [MaxAttempts]"));
        e.HasMany(x => x.Items).WithOne(x => x.Job).HasForeignKey(x => x.JobId);
        e.Navigation(x => x.Items).UsePropertyAccessMode(PropertyAccessMode.Field);
        e.HasOne<WorkerPool>().WithMany().HasForeignKey(x => x.PoolId);
        e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId);
        e.HasOne<Execution>().WithMany().HasForeignKey(x => x.ExecutionId);
    }
}

internal sealed class JobItemConfiguration : IEntityTypeConfiguration<JobItem>
{
    public void Configure(EntityTypeBuilder<JobItem> e)
    {
        e.ToTable("JobItems", "execution");
        e.HasKey(x => new { x.JobId, x.ExecutionItemId });
        e.HasOne(x => x.Item).WithMany().HasForeignKey(x => x.ExecutionItemId);
        e.HasIndex(x => x.ExecutionItemId);
    }
}

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> e)
    {
        e.ToTable("OutboxMessages", "execution");
        e.Property(x => x.Id).UseIdentityColumn();
        e.Property(x => x.Type).HasMaxLength(50).IsUnicode(false);
        e.Property(x => x.Destination).HasMaxLength(128).IsUnicode(false);
        e.Json(nameof(OutboxMessage.Payload));
        e.Property(x => x.LastError).HasMaxLength(1000);
        e.HasIndex(x => x.CreatedUtc).HasFilter("[SentUtc] IS NULL").HasDatabaseName("IX_OutboxMessages_Unsent");
        e.HasIndex(x => x.JobId).HasFilter("[SentUtc] IS NULL").HasDatabaseName("IX_OutboxMessages_UnsentJob");
    }
}

internal sealed class WorkerConfiguration : IEntityTypeConfiguration<Worker>
{
    public void Configure(EntityTypeBuilder<Worker> e)
    {
        e.ToTable("Workers", "execution");
        e.Property(x => x.ClientId).HasMaxLength(200).IsUnicode(false);
        e.Property(x => x.InstanceName).HasMaxLength(200);
        e.Property(x => x.Version).HasMaxLength(50).IsUnicode(false);
        e.Json(nameof(Worker.Capabilities));
        e.HasIndex(x => new { x.PoolId, x.Status });
        e.HasOne<WorkerPool>().WithMany().HasForeignKey(x => x.PoolId);
    }
}

internal sealed class WorkerKeyConfiguration : IEntityTypeConfiguration<WorkerKey>
{
    public void Configure(EntityTypeBuilder<WorkerKey> e)
    {
        e.ToTable("WorkerKeys", "execution");
        e.Property(x => x.Name).StableKey();
        e.Property(x => x.KeyPrefix).HasColumnType("char(12)").IsUnicode(false).UseCollation("Latin1_General_100_BIN2");
        e.Property(x => x.KeyHash).Sha256();
        e.Property(x => x.Pools).HasMaxLength(2000).IsUnicode(false);
        e.Ignore(x => x.PoolList);
        e.HasIndex(x => x.KeyPrefix).IsUnique();
        e.HasIndex(x => x.Name).IsUnique();
        e.HasOne<Domain.Iam.User>().WithMany().HasForeignKey(x => x.CreatedByUserId);
    }
}

internal sealed class AttemptConfiguration : IEntityTypeConfiguration<Attempt>
{
    public void Configure(EntityTypeBuilder<Attempt> e)
    {
        e.ToTable("Attempts", "execution");
        e.Property(x => x.Id).UseIdentityColumn();
        e.Property(x => x.TerminationReason).HasMaxLength(200);
        e.Property(x => x.ObservedCatalogHash).HasMaxLength(80).IsUnicode(false);
        e.HasIndex(x => new { x.ExecutionItemId, x.AttemptNumber }).IsUnique();
        e.HasIndex(x => x.JobId);
        e.HasOne<ExecutionItem>().WithMany().HasForeignKey(x => x.ExecutionItemId);
        e.HasOne<Job>().WithMany().HasForeignKey(x => x.JobId);
        e.HasOne<Worker>().WithMany().HasForeignKey(x => x.WorkerId);
    }
}

internal sealed class AssertionResultConfiguration : IEntityTypeConfiguration<AssertionResult>
{
    public void Configure(EntityTypeBuilder<AssertionResult> e)
    {
        e.ToTable("AssertionResults", "eval");
        e.Property(x => x.Id).UseIdentityColumn();
        e.Property(x => x.AssertionKey).HasMaxLength(128).IsUnicode(false).UseCollation("Latin1_General_100_BIN2");
        e.Property(x => x.Type).HasMaxLength(50).IsUnicode(false);
        e.Property(x => x.Outcome).HasMaxLength(30).IsUnicode(false);
        e.Property(x => x.Message).HasMaxLength(2000);
        e.HasIndex(x => x.ExecutionItemId);
        e.HasIndex(x => new { x.AttemptId, x.AssertionKey }).IsUnique();
        e.HasOne<Attempt>().WithMany().HasForeignKey(x => x.AttemptId);
        e.HasOne<ExecutionItem>().WithMany().HasForeignKey(x => x.ExecutionItemId);
    }
}

internal sealed class ExecutionArtifactConfiguration : IEntityTypeConfiguration<ExecutionArtifact>
{
    public void Configure(EntityTypeBuilder<ExecutionArtifact> e)
    {
        e.ToTable("ExecutionArtifacts", "execution");
        e.Property(x => x.Id).UseIdentityColumn();
        e.Property(x => x.Kind).HasMaxLength(30).IsUnicode(false);
        e.Property(x => x.Encoding).HasMaxLength(10).IsUnicode(false);
        e.Property(x => x.Sha256).Sha256();
        e.HasIndex(x => new { x.AttemptId, x.Kind }).IsUnique();
        e.HasOne<Attempt>().WithMany().HasForeignKey(x => x.AttemptId);
    }
}

internal sealed class ScenarioResultConfiguration : IEntityTypeConfiguration<ScenarioResult>
{
    public void Configure(EntityTypeBuilder<ScenarioResult> e)
    {
        e.ToTable("ScenarioResults", "eval", t => t.HasCheckConstraint("CK_ScenarioResults_Trials", "[Passed] + [Failed] + [Errored] + [Skipped] = [Trials]"));
        e.Property(x => x.Id).UseIdentityColumn();
        e.Property(x => x.Policy).HasMaxLength(50).IsUnicode(false);
        e.HasIndex(x => new { x.ExecutionId, x.EvaluationRevision, x.ScenarioId, x.TargetId }).IsUnique();
        e.HasOne<Execution>().WithMany().HasForeignKey(x => x.ExecutionId);
        e.HasOne<ExecutionScenario>().WithMany().HasForeignKey(x => x.ScenarioId).OnDelete(DeleteBehavior.NoAction);
        e.HasOne<ExecutionTarget>().WithMany().HasForeignKey(x => x.TargetId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class MetricValueConfiguration : IEntityTypeConfiguration<MetricValue>
{
    public void Configure(EntityTypeBuilder<MetricValue> e)
    {
        e.ToTable("MetricValues", "eval", t => t.HasCheckConstraint("CK_MetricValues_Scope",
            "([ScopeType] = 'Execution' AND [TargetId] IS NULL AND [ScenarioId] IS NULL) OR ([ScopeType] = 'Target' AND [TargetId] IS NOT NULL AND [ScenarioId] IS NULL)"
            + " OR ([ScopeType] = 'Scenario' AND [TargetId] IS NOT NULL AND [ScenarioId] IS NOT NULL)"));
        e.Property(x => x.Id).UseIdentityColumn();
        e.Property(x => x.MetricKey).StableKey();
        e.HasIndex(x => new { x.ExecutionId, x.EvaluationRevision, x.MetricKey, x.ScopeType }).IncludeProperties(x => x.Value);
        e.HasIndex(x => new { x.MetricKey, x.ScenarioId });
        e.HasOne<Execution>().WithMany().HasForeignKey(x => x.ExecutionId);
        e.HasOne<ExecutionScenario>().WithMany().HasForeignKey(x => x.ScenarioId).OnDelete(DeleteBehavior.NoAction);
        e.HasOne<ExecutionTarget>().WithMany().HasForeignKey(x => x.TargetId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class BaselineConfiguration : IEntityTypeConfiguration<Baseline>
{
    public void Configure(EntityTypeBuilder<Baseline> e)
    {
        e.ToTable("Baselines", "eval");
        e.Property(x => x.Tag).StableKey();
        // One active baseline per dataset and tag (DATABASE-DESIGN §5.8), also under concurrent promotions.
        e.HasIndex(x => new { x.DatasetId, x.Tag }).IsUnique().HasFilter("[Active] = 1").HasDatabaseName("UX_Baselines_Active");
        e.HasIndex(x => x.ExecutionId);
        e.HasOne<Domain.Workspace.Project>().WithMany().HasForeignKey(x => x.ProjectId);
        e.HasOne<Domain.Datasets.GoldenDataset>().WithMany().HasForeignKey(x => x.DatasetId);
        e.HasOne<Execution>().WithMany().HasForeignKey(x => x.ExecutionId);
        e.HasOne<Domain.Iam.User>().WithMany().HasForeignKey(x => x.PromotedByUserId);
    }
}

internal sealed class RegressionComparisonConfiguration : IEntityTypeConfiguration<RegressionComparison>
{
    public void Configure(EntityTypeBuilder<RegressionComparison> e)
    {
        e.ToTable("RegressionComparisons", "eval");
        e.Property(x => x.IntendedDimension).HasMaxLength(30).IsUnicode(false);
        e.Property(x => x.Statement).HasMaxLength(1000);
        e.Json(nameof(RegressionComparison.Result));
        e.HasIndex(x => new { x.ExecutionId, x.BaselineExecutionId, x.EvaluationRevision }).IsUnique();
        e.HasOne<Execution>().WithMany().HasForeignKey(x => x.ExecutionId);
        e.HasOne<Execution>().WithMany().HasForeignKey(x => x.BaselineExecutionId).OnDelete(DeleteBehavior.NoAction);
        e.HasOne<Baseline>().WithMany().HasForeignKey(x => x.BaselineId).OnDelete(DeleteBehavior.NoAction);
        e.HasMany(x => x.Findings).WithOne().HasForeignKey(x => x.ComparisonId);
        e.Navigation(x => x.Findings).HasField("_findings");
    }
}

internal sealed class RegressionFindingConfiguration : IEntityTypeConfiguration<RegressionFindingRecord>
{
    public void Configure(EntityTypeBuilder<RegressionFindingRecord> e)
    {
        e.ToTable("RegressionFindings", "eval");
        e.Property(x => x.Id).UseIdentityColumn();
        e.Property(x => x.Kind).HasMaxLength(50).IsUnicode(false);
        e.Property(x => x.Subject).HasMaxLength(500);
        e.Property(x => x.Description).HasMaxLength(2000);
        e.HasIndex(x => new { x.ComparisonId, x.Kind });
    }
}

internal sealed class QualityGatePolicyConfiguration : IEntityTypeConfiguration<QualityGatePolicy>
{
    public void Configure(EntityTypeBuilder<QualityGatePolicy> e)
    {
        e.ToTable("QualityGatePolicies", "eval");
        e.Property(x => x.Key).StableKey();
        e.Property(x => x.Title).HasMaxLength(200);
        e.Property(x => x.RowVersion).IsRowVersion();
        e.HasIndex(x => new { x.ProjectId, x.Key }).IsUnique();
        // At most one project default (EVALUATION-SPEC §13), also under concurrent requests.
        e.HasIndex(x => x.ProjectId).IsUnique().HasFilter("[IsProjectDefault] = 1").HasDatabaseName("UX_QualityGatePolicies_ProjectDefault");
        e.HasOne<Domain.Workspace.Project>().WithMany().HasForeignKey(x => x.ProjectId);
    }
}

internal sealed class QualityGatePolicyVersionConfiguration : IEntityTypeConfiguration<QualityGatePolicyVersion>
{
    public void Configure(EntityTypeBuilder<QualityGatePolicyVersion> e)
    {
        e.ToTable("QualityGatePolicyVersions", "eval", t => t.HasTrigger("TR_QualityGatePolicyVersions_Immutable"));
        e.Property(x => x.Content).HasMaxLength(100_000);
        e.Property(x => x.ContentHash).HasMaxLength(32).IsFixedLength();
        e.HasIndex(x => new { x.PolicyId, x.VersionNumber }).IsUnique();
        e.HasOne<QualityGatePolicy>().WithMany().HasForeignKey(x => x.PolicyId);
        e.HasOne<Domain.Iam.User>().WithMany().HasForeignKey(x => x.CreatedByUserId);
    }
}

internal sealed class GateEvaluationConfiguration : IEntityTypeConfiguration<GateEvaluation>
{
    public void Configure(EntityTypeBuilder<GateEvaluation> e)
    {
        e.ToTable("QualityGateEvaluations", "eval");
        e.Property(x => x.Reason).HasMaxLength(1000);
        e.HasIndex(x => new { x.ExecutionId, x.EvaluationRevision }).IsUnique();
        e.HasOne<Execution>().WithMany().HasForeignKey(x => x.ExecutionId);
        e.HasOne<QualityGatePolicyVersion>().WithMany().HasForeignKey(x => x.PolicyVersionId);
        e.HasOne<RegressionComparison>().WithMany().HasForeignKey(x => x.ComparisonId).OnDelete(DeleteBehavior.NoAction);
        e.HasMany(x => x.Rules).WithOne().HasForeignKey(x => x.EvaluationId);
        e.Navigation(x => x.Rules).HasField("_rules");
    }
}

internal sealed class GateRuleResultConfiguration : IEntityTypeConfiguration<GateRuleResultRecord>
{
    public void Configure(EntityTypeBuilder<GateRuleResultRecord> e)
    {
        e.ToTable("QualityGateRuleResults", "eval");
        e.Property(x => x.Id).UseIdentityColumn();
        e.Property(x => x.RuleId).HasMaxLength(100);
        e.Property(x => x.Metric).HasMaxLength(100).IsUnicode(false);
        e.Property(x => x.Condition).HasMaxLength(300);
        e.Property(x => x.Scope).HasMaxLength(50);
        e.Property(x => x.Status).HasMaxLength(20).IsUnicode(false);
        e.Property(x => x.Detail).HasMaxLength(2000);
        e.HasIndex(x => new { x.EvaluationId, x.Ordinal }).IsUnique();
    }
}

internal sealed class FailureTriageConfiguration : IEntityTypeConfiguration<FailureTriage>
{
    public void Configure(EntityTypeBuilder<FailureTriage> e)
    {
        e.ToTable("FailureTriage", "eval");
        e.Property(x => x.ScenarioKey).HasMaxLength(200);
        e.Property(x => x.TargetKey).HasMaxLength(100);
        e.Property(x => x.DefectRef).HasMaxLength(300);
        e.Property(x => x.Note).HasMaxLength(2000);
        e.Property(x => x.Resolution).HasMaxLength(500);
        // One active triage per scenario and target (NULL = every target counts as one value in a SQL Server unique index).
        e.HasIndex(x => new { x.ProjectId, x.ScenarioKey, x.TargetKey }).IsUnique().HasFilter("[Active] = 1").HasDatabaseName("UX_FailureTriage_Active");
        e.HasIndex(x => new { x.ProjectId, x.Active });
        e.HasOne<Domain.Workspace.Project>().WithMany().HasForeignKey(x => x.ProjectId);
        e.HasOne<Execution>().WithMany().HasForeignKey(x => x.ExecutionId).OnDelete(DeleteBehavior.NoAction);
        e.HasOne<ExecutionItem>().WithMany().HasForeignKey(x => x.ExecutionItemId).OnDelete(DeleteBehavior.NoAction);
        e.HasOne<Domain.Iam.User>().WithMany().HasForeignKey(x => x.TriagedByUserId).OnDelete(DeleteBehavior.NoAction);
        e.HasOne<Domain.Iam.User>().WithMany().HasForeignKey(x => x.ResolvedByUserId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class ReleaseAssessmentConfiguration : IEntityTypeConfiguration<ReleaseAssessment>
{
    public void Configure(EntityTypeBuilder<ReleaseAssessment> e)
    {
        e.ToTable("ReleaseAssessments", "eval", t => t.HasTrigger("TR_ReleaseAssessments_AppendOnly"));
        e.Property(x => x.VersionLabel).HasMaxLength(100);
        e.Property(x => x.Justification).HasMaxLength(4000);
        e.Json(nameof(ReleaseAssessment.Waivers));
        e.Json(nameof(ReleaseAssessment.Evidence));
        e.Property(x => x.EvidenceHash).HasMaxLength(32).IsFixedLength();
        e.HasIndex(x => new { x.ProjectId, x.ServerId, x.VersionLabel, x.DecidedUtc });
        e.HasOne<Domain.Workspace.Project>().WithMany().HasForeignKey(x => x.ProjectId);
        e.HasOne<Domain.Registry.McpServer>().WithMany().HasForeignKey(x => x.ServerId).OnDelete(DeleteBehavior.NoAction);
        e.HasOne<Domain.Iam.User>().WithMany().HasForeignKey(x => x.DecidedByUserId).OnDelete(DeleteBehavior.NoAction);
    }
}
