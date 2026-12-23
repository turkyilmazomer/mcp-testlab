namespace McpSentinel.Infrastructure.Persistence.Migrations;

// The bodies of the stored procedures the migration ServerPurge creates. Part of that migration: a change is a new
// migration that alters the procedures. The application has no right to delete an approval or a release decision
// (10-roles.sql denies it); it may only execute these procedures, which delete a whole server, test set or project.

/// <summary>
/// Deletes a server and everything that names it: its runs with every result, its tests, suites and datasets, its
/// release decisions, AI requests, discoveries, catalog snapshots and connections. The audit log stays. Children go
/// first (every foreign key is RESTRICT). The session flag lets the immutability triggers allow these deletes, and only
/// deletes: an approved test or a published dataset still cannot change. Takes <c>@ServerId</c>.
/// </summary>
internal static class ServerPurgeProcedure
{
    public const string Text = RunPurgeParts.Begin + """
        DECLARE @env TABLE (Id uniqueidentifier PRIMARY KEY);
        INSERT @env SELECT Id FROM registry.ServerEnvironments WHERE ServerId = @ServerId;
        DECLARE @ds TABLE (Id uniqueidentifier PRIMARY KEY);
        INSERT @ds SELECT Id FROM datasets.GoldenDatasets WHERE ServerId = @ServerId;
        DECLARE @dv TABLE (Id uniqueidentifier PRIMARY KEY);
        INSERT @dv SELECT Id FROM datasets.DatasetVersions WHERE DatasetId IN (SELECT Id FROM @ds);
        DECLARE @sc TABLE (Id uniqueidentifier PRIMARY KEY);
        INSERT @sc SELECT Id FROM scenarios.Scenarios WHERE ServerId = @ServerId;
        DECLARE @sv TABLE (Id uniqueidentifier PRIMARY KEY);
        INSERT @sv SELECT Id FROM scenarios.ScenarioVersions WHERE ScenarioId IN (SELECT Id FROM @sc);
        DECLARE @snap TABLE (Id uniqueidentifier PRIMARY KEY);
        INSERT @snap SELECT Id FROM registry.ToolCatalogSnapshots WHERE ServerId = @ServerId;
        DECLARE @def TABLE (Hash binary(32) PRIMARY KEY);
        INSERT @def SELECT DISTINCT DefinitionHash FROM registry.SnapshotTools WHERE SnapshotId IN (SELECT Id FROM @snap);
        INSERT @ex SELECT Id FROM execution.Executions WHERE ServerEnvironmentId IN (SELECT Id FROM @env);
        INSERT @job SELECT JobId FROM registry.Discoveries WHERE JobId IS NOT NULL AND ServerEnvironmentId IN (SELECT Id FROM @env)
            UNION SELECT JobId FROM registry.OAuthSignIns WHERE JobId IS NOT NULL AND ServerEnvironmentId IN (SELECT Id FROM @env)
            UNION SELECT JobId FROM scenarios.GenerationRequests WHERE JobId IS NOT NULL AND ServerId = @ServerId;
        INSERT @bl SELECT Id FROM eval.Baselines WHERE DatasetId IN (SELECT Id FROM @ds);

        """ + RunPurgeParts.Results + """

        -- Tests, suites and datasets.
        DELETE FROM datasets.DatasetVersionEntries
            WHERE DatasetVersionId IN (SELECT Id FROM @dv) OR ScenarioId IN (SELECT Id FROM @sc) OR ScenarioVersionId IN (SELECT Id FROM @sv);
        DELETE FROM scenarios.TestSuiteEntries
            WHERE ScenarioId IN (SELECT Id FROM @sc) OR SuiteId IN (SELECT Id FROM scenarios.TestSuites WHERE ServerId = @ServerId);
        DELETE FROM scenarios.TestSuites WHERE ServerId = @ServerId;
        DELETE FROM scenarios.ScenarioApprovals WHERE ScenarioVersionId IN (SELECT Id FROM @sv);
        DELETE FROM scenarios.ScenarioReviews WHERE ScenarioVersionId IN (SELECT Id FROM @sv);
        DELETE FROM scenarios.ScenarioVersionTags WHERE ScenarioVersionId IN (SELECT Id FROM @sv);
        DELETE FROM scenarios.ScenarioVersionToolRefs WHERE ScenarioVersionId IN (SELECT Id FROM @sv);
        DELETE FROM scenarios.ScenarioVersions WHERE Id IN (SELECT Id FROM @sv);
        DELETE FROM scenarios.Scenarios WHERE Id IN (SELECT Id FROM @sc);
        DELETE FROM scenarios.GenerationRequests WHERE ServerId = @ServerId OR ServerEnvironmentId IN (SELECT Id FROM @env);
        DELETE FROM eval.ReleaseAssessments WHERE ServerId = @ServerId;
        DELETE FROM registry.Discoveries WHERE ServerEnvironmentId IN (SELECT Id FROM @env);
        DELETE FROM registry.OAuthSignIns WHERE ServerEnvironmentId IN (SELECT Id FROM @env);

        """ + RunPurgeParts.Runs + """

        DELETE FROM datasets.DatasetVersions WHERE Id IN (SELECT Id FROM @dv);
        DELETE FROM datasets.GoldenDatasets WHERE Id IN (SELECT Id FROM @ds);

        -- The server's catalog and connections.
        DELETE FROM registry.CatalogDiffs WHERE ServerId = @ServerId;
        DELETE FROM registry.ServerVersions WHERE ServerId = @ServerId;
        DELETE FROM registry.SnapshotTools WHERE SnapshotId IN (SELECT Id FROM @snap);
        DELETE FROM registry.ToolCatalogSnapshots WHERE Id IN (SELECT Id FROM @snap);
        DELETE FROM registry.ToolDefinitionContents
            WHERE DefinitionHash IN (SELECT Hash FROM @def) AND NOT EXISTS (SELECT 1 FROM registry.SnapshotTools t WHERE t.DefinitionHash = ToolDefinitionContents.DefinitionHash);
        DELETE FROM registry.OAuthTokenStates WHERE ServerEnvironmentId IN (SELECT Id FROM @env);
        DELETE FROM registry.ToolPolicies WHERE ServerEnvironmentId IN (SELECT Id FROM @env);
        DELETE FROM registry.SecretBindings WHERE TargetType = N'ServerEnvironment' AND TargetId IN (SELECT Id FROM @env);
        DELETE FROM registry.ServerEnvironments WHERE Id IN (SELECT Id FROM @env);
        DELETE FROM registry.McpServers WHERE Id = @ServerId;

        """ + RunPurgeParts.End;
}

/// <summary>
/// Deletes a test set (golden dataset) with its versions, its baselines and the runs made from it, with every result of
/// theirs. The audit log stays. Takes <c>@DatasetId</c>.
/// </summary>
internal static class DatasetPurgeProcedure
{
    public const string Text = RunPurgeParts.Begin + """
        DECLARE @dv TABLE (Id uniqueidentifier PRIMARY KEY);
        INSERT @dv SELECT Id FROM datasets.DatasetVersions WHERE DatasetId = @DatasetId;
        INSERT @ex SELECT Id FROM execution.Executions WHERE DatasetVersionId IN (SELECT Id FROM @dv);
        INSERT @bl SELECT Id FROM eval.Baselines WHERE DatasetId = @DatasetId;

        """ + RunPurgeParts.Results + """

        DELETE FROM datasets.DatasetVersionEntries WHERE DatasetVersionId IN (SELECT Id FROM @dv);

        """ + RunPurgeParts.Runs + """

        DELETE FROM datasets.DatasetVersions WHERE Id IN (SELECT Id FROM @dv);
        DELETE FROM datasets.GoldenDatasets WHERE Id = @DatasetId;

        """ + RunPurgeParts.End;
}

/// <summary>
/// The parts every purge shares: the run tables a purge fills (<c>@ex</c> with the runs, <c>@job</c> with worker jobs
/// beyond theirs, <c>@bl</c> with baselines beyond theirs), the deletion of every result of those runs, and of the runs
/// themselves with their jobs.
/// </summary>
internal static class RunPurgeParts
{
    public const string Begin = """
        SET NOCOUNT ON;
        SET XACT_ABORT ON;
        EXEC sp_set_session_context @key = N'sentinel.purge', @value = 1;
        DECLARE @ex TABLE (Id uniqueidentifier PRIMARY KEY);
        DECLARE @job TABLE (Id uniqueidentifier PRIMARY KEY);
        DECLARE @bl TABLE (Id uniqueidentifier PRIMARY KEY);
        DECLARE @item TABLE (Id bigint PRIMARY KEY);
        DECLARE @att TABLE (Id bigint PRIMARY KEY);
        DECLARE @cmp TABLE (Id uniqueidentifier PRIMARY KEY);
        DECLARE @gate TABLE (Id uniqueidentifier PRIMARY KEY);

        """;

    public const string Results = """
        -- Runs and their results.
        INSERT @item SELECT Id FROM execution.ExecutionItems WHERE ExecutionId IN (SELECT Id FROM @ex);
        INSERT @job SELECT Id FROM execution.Jobs WHERE ExecutionId IN (SELECT Id FROM @ex) AND Id NOT IN (SELECT Id FROM @job);
        INSERT @att SELECT Id FROM execution.Attempts WHERE ExecutionItemId IN (SELECT Id FROM @item) OR JobId IN (SELECT Id FROM @job);
        INSERT @bl SELECT Id FROM eval.Baselines WHERE ExecutionId IN (SELECT Id FROM @ex) AND Id NOT IN (SELECT Id FROM @bl);
        INSERT @cmp SELECT Id FROM eval.RegressionComparisons
            WHERE ExecutionId IN (SELECT Id FROM @ex) OR BaselineExecutionId IN (SELECT Id FROM @ex) OR BaselineId IN (SELECT Id FROM @bl);
        INSERT @gate SELECT Id FROM eval.QualityGateEvaluations WHERE ExecutionId IN (SELECT Id FROM @ex) OR ComparisonId IN (SELECT Id FROM @cmp);
        DELETE FROM execution.ExecutionArtifacts WHERE AttemptId IN (SELECT Id FROM @att);
        DELETE FROM eval.AssertionResults WHERE AttemptId IN (SELECT Id FROM @att) OR ExecutionItemId IN (SELECT Id FROM @item);
        DELETE FROM execution.JobItems WHERE JobId IN (SELECT Id FROM @job) OR ExecutionItemId IN (SELECT Id FROM @item);
        DELETE FROM execution.Attempts WHERE Id IN (SELECT Id FROM @att);
        DELETE FROM eval.FailureTriage WHERE ExecutionId IN (SELECT Id FROM @ex) OR ExecutionItemId IN (SELECT Id FROM @item);
        DELETE FROM eval.QualityGateRuleResults WHERE EvaluationId IN (SELECT Id FROM @gate);
        DELETE FROM eval.QualityGateEvaluations WHERE Id IN (SELECT Id FROM @gate);
        DELETE FROM eval.RegressionFindings WHERE ComparisonId IN (SELECT Id FROM @cmp);
        DELETE FROM eval.RegressionComparisons WHERE Id IN (SELECT Id FROM @cmp);
        DELETE FROM eval.Baselines WHERE Id IN (SELECT Id FROM @bl);
        DELETE FROM eval.MetricValues WHERE ExecutionId IN (SELECT Id FROM @ex);
        DELETE FROM eval.ScenarioResults WHERE ExecutionId IN (SELECT Id FROM @ex);
        DELETE FROM execution.ExecutionItems WHERE Id IN (SELECT Id FROM @item);
        DELETE FROM execution.ExecutionScenarios WHERE ExecutionId IN (SELECT Id FROM @ex);
        DELETE FROM execution.ExecutionTargets WHERE ExecutionId IN (SELECT Id FROM @ex);
        """;

    /// <summary>After whatever else names the jobs (discoveries, sign-ins, AI requests) is gone.</summary>
    public const string Runs = """
        -- Worker jobs, then the runs themselves.
        DELETE FROM execution.OutboxMessages WHERE JobId IN (SELECT Id FROM @job);
        DELETE FROM execution.Jobs WHERE Id IN (SELECT Id FROM @job);
        DELETE FROM execution.Executions WHERE Id IN (SELECT Id FROM @ex);
        """;

    public const string End = """
        EXEC sp_set_session_context @key = N'sentinel.purge', @value = NULL;
        """;
}

/// <summary>
/// Deletes a project: each of its servers through <c>registry.PurgeServer</c>, then its model
/// settings, agent profiles, judge rubrics, gate policies, secrets, tokens, role assignments, retention policies and
/// environments, then the project. The audit log stays. Takes <c>@ProjectId</c>.
/// </summary>
internal static class ProjectPurgeProcedure
{
    public const string Text = """
        SET NOCOUNT ON;
        SET XACT_ABORT ON;
        DECLARE @server uniqueidentifier;
        DECLARE servers CURSOR LOCAL FAST_FORWARD FOR SELECT Id FROM registry.McpServers WHERE ProjectId = @ProjectId;
        OPEN servers;
        FETCH NEXT FROM servers INTO @server;
        WHILE @@FETCH_STATUS = 0
        BEGIN
            EXEC registry.PurgeServer @ServerId = @server;
            FETCH NEXT FROM servers INTO @server;
        END;
        CLOSE servers;
        DEALLOCATE servers;
        EXEC sp_set_session_context @key = N'sentinel.purge', @value = 1;
        DELETE FROM eval.FailureTriage WHERE ProjectId = @ProjectId;
        DELETE FROM eval.ReleaseAssessments WHERE ProjectId = @ProjectId;
        DELETE FROM scenarios.GenerationRequests WHERE ProjectId = @ProjectId;
        DELETE FROM registry.Discoveries WHERE ProjectId = @ProjectId;
        DELETE FROM registry.OAuthSignIns WHERE ProjectId = @ProjectId;
        DELETE FROM execution.OutboxMessages WHERE JobId IN (SELECT Id FROM execution.Jobs WHERE ProjectId = @ProjectId);
        DELETE FROM execution.Jobs WHERE ProjectId = @ProjectId;
        DELETE FROM models.ModelConfigurationVersions WHERE ModelConfigurationId IN (SELECT Id FROM models.ModelConfigurations WHERE ProjectId = @ProjectId);
        DELETE FROM models.ModelConfigurations WHERE ProjectId = @ProjectId;
        DELETE FROM models.AgentProfileVersions WHERE AgentProfileId IN (SELECT Id FROM models.AgentProfiles WHERE ProjectId = @ProjectId);
        DELETE FROM models.AgentProfiles WHERE ProjectId = @ProjectId;
        DELETE FROM models.JudgeRubricVersions WHERE JudgeRubricId IN (SELECT Id FROM models.JudgeRubrics WHERE ProjectId = @ProjectId);
        DELETE FROM models.JudgeRubrics WHERE ProjectId = @ProjectId;
        DELETE FROM eval.QualityGatePolicyVersions WHERE PolicyId IN (SELECT Id FROM eval.QualityGatePolicies WHERE ProjectId = @ProjectId);
        DELETE FROM eval.QualityGatePolicies WHERE ProjectId = @ProjectId;
        DELETE FROM iam.ApiTokens WHERE ProjectId = @ProjectId;
        DELETE FROM iam.RoleAssignments WHERE ProjectId = @ProjectId;
        DELETE FROM ops.RetentionPolicies WHERE ProjectId = @ProjectId;
        DELETE FROM ops.Secrets WHERE ProjectId = @ProjectId;
        DELETE FROM workspace.ProjectEnvironments WHERE ProjectId = @ProjectId;
        DELETE FROM workspace.Projects WHERE Id = @ProjectId;
        EXEC sp_set_session_context @key = N'sentinel.purge', @value = NULL;
        """;
}
