using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Finalization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Executions_ProjectId_CreatedUtc",
                schema: "execution",
                table: "Executions");

            migrationBuilder.AddColumn<int>(
                name: "EvaluationRevision",
                schema: "execution",
                table: "Executions",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Verdict",
                schema: "execution",
                table: "Executions",
                type: "varchar(30)",
                unicode: false,
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VerdictReason",
                schema: "execution",
                table: "Executions",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MetricValues",
                schema: "eval",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ExecutionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EvaluationRevision = table.Column<int>(type: "int", nullable: false),
                    ScopeType = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    TargetId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ScenarioId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    MetricKey = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Value = table.Column<double>(type: "float", nullable: false),
                    Numerator = table.Column<int>(type: "int", nullable: true),
                    Denominator = table.Column<int>(type: "int", nullable: true),
                    SampleCount = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MetricValues", x => x.Id);
                    table.CheckConstraint("CK_MetricValues_Scope", "([ScopeType] = 'Execution' AND [TargetId] IS NULL AND [ScenarioId] IS NULL) OR ([ScopeType] = 'Target' AND [TargetId] IS NOT NULL AND [ScenarioId] IS NULL) OR ([ScopeType] = 'Scenario' AND [TargetId] IS NOT NULL AND [ScenarioId] IS NOT NULL)");
                    table.CheckConstraint("CK_MetricValues_ScopeType", "[ScopeType] IN ('Execution','Target','Scenario')");
                    table.ForeignKey(
                        name: "FK_MetricValues_ExecutionScenarios_ScenarioId",
                        column: x => x.ScenarioId,
                        principalSchema: "execution",
                        principalTable: "ExecutionScenarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MetricValues_ExecutionTargets_TargetId",
                        column: x => x.TargetId,
                        principalSchema: "execution",
                        principalTable: "ExecutionTargets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MetricValues_Executions_ExecutionId",
                        column: x => x.ExecutionId,
                        principalSchema: "execution",
                        principalTable: "Executions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ScenarioResults",
                schema: "eval",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ExecutionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EvaluationRevision = table.Column<int>(type: "int", nullable: false),
                    ScenarioId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TargetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Verdict = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Trials = table.Column<int>(type: "int", nullable: false),
                    Passed = table.Column<int>(type: "int", nullable: false),
                    Failed = table.Column<int>(type: "int", nullable: false),
                    Errored = table.Column<int>(type: "int", nullable: false),
                    Skipped = table.Column<int>(type: "int", nullable: false),
                    PassRate = table.Column<double>(type: "float", nullable: true),
                    WilsonLow = table.Column<double>(type: "float", nullable: true),
                    WilsonHigh = table.Column<double>(type: "float", nullable: true),
                    Flaky = table.Column<bool>(type: "bit", nullable: false),
                    Policy = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScenarioResults", x => x.Id);
                    table.CheckConstraint("CK_ScenarioResults_Trials", "[Passed] + [Failed] + [Errored] + [Skipped] = [Trials]");
                    table.CheckConstraint("CK_ScenarioResults_Verdict", "[Verdict] IN ('Passed','Failed','Errored','Skipped','Cancelled')");
                    table.ForeignKey(
                        name: "FK_ScenarioResults_ExecutionScenarios_ScenarioId",
                        column: x => x.ScenarioId,
                        principalSchema: "execution",
                        principalTable: "ExecutionScenarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScenarioResults_ExecutionTargets_TargetId",
                        column: x => x.TargetId,
                        principalSchema: "execution",
                        principalTable: "ExecutionTargets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScenarioResults_Executions_ExecutionId",
                        column: x => x.ExecutionId,
                        principalSchema: "execution",
                        principalTable: "Executions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Executions_ProjectId_CreatedUtc",
                schema: "execution",
                table: "Executions",
                columns: new[] { "ProjectId", "CreatedUtc" },
                descending: new[] { false, true })
                .Annotation("SqlServer:Include", new[] { "Status", "Verdict" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Executions_Verdict",
                schema: "execution",
                table: "Executions",
                sql: "[Verdict] IN ('Passed','Failed','Errored')");

            migrationBuilder.CreateIndex(
                name: "IX_MetricValues_ExecutionId_EvaluationRevision_MetricKey_ScopeType",
                schema: "eval",
                table: "MetricValues",
                columns: new[] { "ExecutionId", "EvaluationRevision", "MetricKey", "ScopeType" })
                .Annotation("SqlServer:Include", new[] { "Value" });

            migrationBuilder.CreateIndex(
                name: "IX_MetricValues_MetricKey_ScenarioId",
                schema: "eval",
                table: "MetricValues",
                columns: new[] { "MetricKey", "ScenarioId" });

            migrationBuilder.CreateIndex(
                name: "IX_MetricValues_ScenarioId",
                schema: "eval",
                table: "MetricValues",
                column: "ScenarioId");

            migrationBuilder.CreateIndex(
                name: "IX_MetricValues_TargetId",
                schema: "eval",
                table: "MetricValues",
                column: "TargetId");

            migrationBuilder.CreateIndex(
                name: "IX_ScenarioResults_ExecutionId_EvaluationRevision_ScenarioId_TargetId",
                schema: "eval",
                table: "ScenarioResults",
                columns: new[] { "ExecutionId", "EvaluationRevision", "ScenarioId", "TargetId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScenarioResults_ScenarioId",
                schema: "eval",
                table: "ScenarioResults",
                column: "ScenarioId");

            migrationBuilder.CreateIndex(
                name: "IX_ScenarioResults_TargetId",
                schema: "eval",
                table: "ScenarioResults",
                column: "TargetId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MetricValues",
                schema: "eval");

            migrationBuilder.DropTable(
                name: "ScenarioResults",
                schema: "eval");

            migrationBuilder.DropIndex(
                name: "IX_Executions_ProjectId_CreatedUtc",
                schema: "execution",
                table: "Executions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Executions_Verdict",
                schema: "execution",
                table: "Executions");

            migrationBuilder.DropColumn(
                name: "EvaluationRevision",
                schema: "execution",
                table: "Executions");

            migrationBuilder.DropColumn(
                name: "Verdict",
                schema: "execution",
                table: "Executions");

            migrationBuilder.DropColumn(
                name: "VerdictReason",
                schema: "execution",
                table: "Executions");

            migrationBuilder.CreateIndex(
                name: "IX_Executions_ProjectId_CreatedUtc",
                schema: "execution",
                table: "Executions",
                columns: new[] { "ProjectId", "CreatedUtc" },
                descending: new[] { false, true })
                .Annotation("SqlServer:Include", new[] { "Status" });
        }
    }
}
