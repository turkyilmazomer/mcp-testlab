using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// <c>scenarios.PurgeScenario</c>: deletes one test with its versions, reviews and approvals (/// everything added can be deleted). As with the purges of ServerPurge, the application may execute it and is still
    /// denied deleting an approval itself (10-roles.sql).
    /// </summary>
    public partial class ScenarioPurge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Dataset entries go before the session flag is set: the trigger then still refuses to touch a published
            // version, also when one was published after the application had looked, and the whole deletion rolls back.
            migrationBuilder.Sql("""
                SET QUOTED_IDENTIFIER ON; EXEC(N'CREATE OR ALTER PROCEDURE scenarios.PurgeScenario @ScenarioId uniqueidentifier AS BEGIN
                    SET NOCOUNT ON;
                    SET XACT_ABORT ON;
                    DELETE FROM datasets.DatasetVersionEntries WHERE ScenarioId = @ScenarioId;
                    DELETE FROM scenarios.TestSuiteEntries WHERE ScenarioId = @ScenarioId;
                    EXEC sp_set_session_context @key = N''sentinel.purge'', @value = 1;
                    DECLARE @sv TABLE (Id uniqueidentifier PRIMARY KEY);
                    INSERT @sv SELECT Id FROM scenarios.ScenarioVersions WHERE ScenarioId = @ScenarioId;
                    DELETE FROM scenarios.ScenarioApprovals WHERE ScenarioVersionId IN (SELECT Id FROM @sv);
                    DELETE FROM scenarios.ScenarioReviews WHERE ScenarioVersionId IN (SELECT Id FROM @sv);
                    DELETE FROM scenarios.ScenarioVersionTags WHERE ScenarioVersionId IN (SELECT Id FROM @sv);
                    DELETE FROM scenarios.ScenarioVersionToolRefs WHERE ScenarioVersionId IN (SELECT Id FROM @sv);
                    DELETE FROM scenarios.ScenarioVersions WHERE Id IN (SELECT Id FROM @sv);
                    DELETE FROM scenarios.Scenarios WHERE Id = @ScenarioId;
                    EXEC sp_set_session_context @key = N''sentinel.purge'', @value = NULL;
                END')
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("DROP PROCEDURE IF EXISTS scenarios.PurgeScenario");
    }
}
