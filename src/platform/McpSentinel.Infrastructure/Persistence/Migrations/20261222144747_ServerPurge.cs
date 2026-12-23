using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ServerPurge : Migration
    {
        /// <summary>A procedure takes the settings it was created with; the deletes need QUOTED_IDENTIFIER ON (filtered indexes).</summary>
        private static string Procedure(string name, string parameter, string body) =>
            $"SET QUOTED_IDENTIFIER ON; EXEC(N'CREATE OR ALTER PROCEDURE {name} {parameter} uniqueidentifier AS BEGIN {body.Replace("'", "''", System.StringComparison.Ordinal)} END')";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Deleting a server or a project takes its approved tests, published datasets and release decisions with it: the
            // immutability triggers let a delete through when the server purge has set its session flag, and only a delete.
            migrationBuilder.Sql("EXEC(N'CREATE OR ALTER TRIGGER [scenarios].[TR_ScenarioVersions_Immutable] ON [scenarios].[ScenarioVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF CAST(SESSION_CONTEXT(N''sentinel.purge'') AS int) = 1 AND NOT EXISTS (SELECT 1 FROM inserted) RETURN; " +
                "IF EXISTS (SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id = d.Id WHERE d.[State] <> ''Draft'' AND (i.Id IS NULL OR i.ContentHash <> d.ContentHash OR i.Content <> d.Content)) " +
                "THROW 51000, ''scenarios.ScenarioVersions: only draft content can change or be deleted; create a new version instead.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE OR ALTER TRIGGER [datasets].[TR_DatasetVersions_Immutable] ON [datasets].[DatasetVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF CAST(SESSION_CONTEXT(N''sentinel.purge'') AS int) = 1 AND NOT EXISTS (SELECT 1 FROM inserted) RETURN; " +
                "IF EXISTS (SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id = d.Id WHERE d.[State] <> ''Draft'' AND (i.Id IS NULL OR i.[State] = ''Draft'' " +
                "OR (d.[State] = ''Retired'' AND i.[State] <> ''Retired'') OR i.ManifestHash IS NULL OR i.ManifestHash <> d.ManifestHash OR i.DatasetId <> d.DatasetId " +
                "OR i.VersionNumber <> d.VersionNumber OR ISNULL(i.Label, N'''') <> ISNULL(d.Label, N'''') OR i.PublishedByUserId <> d.PublishedByUserId OR i.PublishedUtc <> d.PublishedUtc)) " +
                "THROW 51000, ''datasets.DatasetVersions: a published version cannot change or be deleted; it can only be retired.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE OR ALTER TRIGGER [datasets].[TR_DatasetVersionEntries_Immutable] ON [datasets].[DatasetVersionEntries] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF CAST(SESSION_CONTEXT(N''sentinel.purge'') AS int) = 1 AND NOT EXISTS (SELECT 1 FROM inserted) RETURN; " +
                "IF EXISTS (SELECT 1 FROM (SELECT DatasetVersionId FROM inserted UNION ALL SELECT DatasetVersionId FROM deleted) x " +
                "JOIN [datasets].[DatasetVersions] v ON v.Id = x.DatasetVersionId WHERE v.[State] <> ''Draft'') " +
                "THROW 51000, ''datasets.DatasetVersionEntries: the entries of a published version cannot change; start a new version.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE OR ALTER TRIGGER [eval].[TR_ReleaseAssessments_AppendOnly] ON [eval].[ReleaseAssessments] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF CAST(SESSION_CONTEXT(N''sentinel.purge'') AS int) = 1 AND NOT EXISTS (SELECT 1 FROM inserted) RETURN; " +
                "THROW 51000, ''eval.ReleaseAssessments: a release assessment cannot change or be deleted; record a new decision.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE OR ALTER TRIGGER [models].[TR_ModelConfigurationVersions_Immutable] ON [models].[ModelConfigurationVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF CAST(SESSION_CONTEXT(N''sentinel.purge'') AS int) = 1 AND NOT EXISTS (SELECT 1 FROM inserted) RETURN; IF EXISTS (SELECT 1 FROM deleted) THROW 51000, ''models.ModelConfigurationVersions rows are immutable: create a new version instead.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE OR ALTER TRIGGER [models].[TR_AgentProfileVersions_Immutable] ON [models].[AgentProfileVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF CAST(SESSION_CONTEXT(N''sentinel.purge'') AS int) = 1 AND NOT EXISTS (SELECT 1 FROM inserted) RETURN; IF EXISTS (SELECT 1 FROM deleted) THROW 51000, ''models.AgentProfileVersions rows are immutable: create a new version instead.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE OR ALTER TRIGGER [models].[TR_JudgeRubricVersions_Immutable] ON [models].[JudgeRubricVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF CAST(SESSION_CONTEXT(N''sentinel.purge'') AS int) = 1 AND NOT EXISTS (SELECT 1 FROM inserted) RETURN; IF EXISTS (SELECT 1 FROM deleted) THROW 51000, ''models.JudgeRubricVersions rows are immutable: create a new version instead.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE OR ALTER TRIGGER [eval].[TR_QualityGatePolicyVersions_Immutable] ON [eval].[QualityGatePolicyVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF CAST(SESSION_CONTEXT(N''sentinel.purge'') AS int) = 1 AND NOT EXISTS (SELECT 1 FROM inserted) RETURN; " +
                "THROW 51000, ''eval.QualityGatePolicyVersions: a policy version cannot change or be deleted; add a new version.'', 1; END')");
            // The application may not delete an approval or a release decision (DENY in 10-roles.sql). It executes these
            // procedures instead, which delete a whole server, test set or project and nothing smaller.
            migrationBuilder.Sql(Procedure("registry.PurgeServer", "@ServerId", ServerPurgeProcedure.Text));
            migrationBuilder.Sql(Procedure("datasets.PurgeDataset", "@DatasetId", DatasetPurgeProcedure.Text));
            migrationBuilder.Sql(Procedure("workspace.PurgeProject", "@ProjectId", ProjectPurgeProcedure.Text));
            // Servers and projects deleted before this change were only marked deleted: purge them now.
            migrationBuilder.Sql("EXEC(N'DECLARE @id uniqueidentifier; " +
                "DECLARE marked CURSOR LOCAL FAST_FORWARD FOR SELECT Id FROM registry.McpServers WHERE DeletedUtc IS NOT NULL; " +
                "OPEN marked; FETCH NEXT FROM marked INTO @id; " +
                "WHILE @@FETCH_STATUS = 0 BEGIN EXEC registry.PurgeServer @ServerId = @id; FETCH NEXT FROM marked INTO @id; END; " +
                "CLOSE marked; DEALLOCATE marked;')");
            migrationBuilder.Sql("EXEC(N'DECLARE @id uniqueidentifier; " +
                "DECLARE marked CURSOR LOCAL FAST_FORWARD FOR SELECT Id FROM workspace.Projects WHERE DeletedUtc IS NOT NULL; " +
                "OPEN marked; FETCH NEXT FROM marked INTO @id; " +
                "WHILE @@FETCH_STATUS = 0 BEGIN EXEC workspace.PurgeProject @ProjectId = @id; FETCH NEXT FROM marked INTO @id; END; " +
                "CLOSE marked; DEALLOCATE marked;')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP PROCEDURE IF EXISTS workspace.PurgeProject");
            migrationBuilder.Sql("DROP PROCEDURE IF EXISTS datasets.PurgeDataset");
            migrationBuilder.Sql("DROP PROCEDURE IF EXISTS registry.PurgeServer");
            migrationBuilder.Sql("EXEC(N'CREATE OR ALTER TRIGGER [scenarios].[TR_ScenarioVersions_Immutable] ON [scenarios].[ScenarioVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; " +
                "IF EXISTS (SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id = d.Id WHERE d.[State] <> ''Draft'' AND (i.Id IS NULL OR i.ContentHash <> d.ContentHash OR i.Content <> d.Content)) " +
                "THROW 51000, ''scenarios.ScenarioVersions: only draft content can change or be deleted; create a new version instead.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE OR ALTER TRIGGER [datasets].[TR_DatasetVersions_Immutable] ON [datasets].[DatasetVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; " +
                "IF EXISTS (SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id = d.Id WHERE d.[State] <> ''Draft'' AND (i.Id IS NULL OR i.[State] = ''Draft'' " +
                "OR (d.[State] = ''Retired'' AND i.[State] <> ''Retired'') OR i.ManifestHash IS NULL OR i.ManifestHash <> d.ManifestHash OR i.DatasetId <> d.DatasetId " +
                "OR i.VersionNumber <> d.VersionNumber OR ISNULL(i.Label, N'''') <> ISNULL(d.Label, N'''') OR i.PublishedByUserId <> d.PublishedByUserId OR i.PublishedUtc <> d.PublishedUtc)) " +
                "THROW 51000, ''datasets.DatasetVersions: a published version cannot change or be deleted; it can only be retired.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE OR ALTER TRIGGER [datasets].[TR_DatasetVersionEntries_Immutable] ON [datasets].[DatasetVersionEntries] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; " +
                "IF EXISTS (SELECT 1 FROM (SELECT DatasetVersionId FROM inserted UNION ALL SELECT DatasetVersionId FROM deleted) x " +
                "JOIN [datasets].[DatasetVersions] v ON v.Id = x.DatasetVersionId WHERE v.[State] <> ''Draft'') " +
                "THROW 51000, ''datasets.DatasetVersionEntries: the entries of a published version cannot change; start a new version.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE OR ALTER TRIGGER [eval].[TR_ReleaseAssessments_AppendOnly] ON [eval].[ReleaseAssessments] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; " +
                "THROW 51000, ''eval.ReleaseAssessments: a release assessment cannot change or be deleted; record a new decision.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE OR ALTER TRIGGER [models].[TR_ModelConfigurationVersions_Immutable] ON [models].[ModelConfigurationVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM deleted) THROW 51000, ''models.ModelConfigurationVersions rows are immutable: create a new version instead.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE OR ALTER TRIGGER [models].[TR_AgentProfileVersions_Immutable] ON [models].[AgentProfileVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM deleted) THROW 51000, ''models.AgentProfileVersions rows are immutable: create a new version instead.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE OR ALTER TRIGGER [models].[TR_JudgeRubricVersions_Immutable] ON [models].[JudgeRubricVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM deleted) THROW 51000, ''models.JudgeRubricVersions rows are immutable: create a new version instead.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE OR ALTER TRIGGER [eval].[TR_QualityGatePolicyVersions_Immutable] ON [eval].[QualityGatePolicyVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; " +
                "THROW 51000, ''eval.QualityGatePolicyVersions: a policy version cannot change or be deleted; add a new version.'', 1; END')");
        }
    }
}
