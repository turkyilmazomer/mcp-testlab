using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class QualityGates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "GatePolicyId",
                schema: "datasets",
                table: "GoldenDatasets",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GateVerdict",
                schema: "execution",
                table: "Executions",
                type: "varchar(30)",
                unicode: false,
                maxLength: 30,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "QualityGatePolicies",
                schema: "eval",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    LatestVersionNumber = table.Column<int>(type: "int", nullable: false),
                    IsProjectDefault = table.Column<bool>(type: "bit", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualityGatePolicies", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QualityGatePolicies_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "QualityGatePolicyVersions",
                schema: "eval",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionNumber = table.Column<int>(type: "int", nullable: false),
                    Content = table.Column<string>(type: "nvarchar(max)", maxLength: 100000, nullable: false),
                    ContentHash = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualityGatePolicyVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QualityGatePolicyVersions_QualityGatePolicies_PolicyId",
                        column: x => x.PolicyId,
                        principalSchema: "eval",
                        principalTable: "QualityGatePolicies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QualityGatePolicyVersions_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "QualityGateEvaluations",
                schema: "eval",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExecutionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EvaluationRevision = table.Column<int>(type: "int", nullable: false),
                    PolicyVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ComparisonId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Verdict = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualityGateEvaluations", x => x.Id);
                    table.CheckConstraint("CK_QualityGateEvaluations_Verdict", "[Verdict] IN ('Passed','Failed','Inconclusive')");
                    table.ForeignKey(
                        name: "FK_QualityGateEvaluations_Executions_ExecutionId",
                        column: x => x.ExecutionId,
                        principalSchema: "execution",
                        principalTable: "Executions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QualityGateEvaluations_QualityGatePolicyVersions_PolicyVersionId",
                        column: x => x.PolicyVersionId,
                        principalSchema: "eval",
                        principalTable: "QualityGatePolicyVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QualityGateEvaluations_RegressionComparisons_ComparisonId",
                        column: x => x.ComparisonId,
                        principalSchema: "eval",
                        principalTable: "RegressionComparisons",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "QualityGateRuleResults",
                schema: "eval",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EvaluationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    RuleId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Metric = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    Condition = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Scope = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Blocking = table.Column<bool>(type: "bit", nullable: false),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Actual = table.Column<double>(type: "float", nullable: true),
                    Detail = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualityGateRuleResults", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QualityGateRuleResults_QualityGateEvaluations_EvaluationId",
                        column: x => x.EvaluationId,
                        principalSchema: "eval",
                        principalTable: "QualityGateEvaluations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GoldenDatasets_GatePolicyId",
                schema: "datasets",
                table: "GoldenDatasets",
                column: "GatePolicyId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Executions_GateVerdict",
                schema: "execution",
                table: "Executions",
                sql: "[GateVerdict] IN ('Passed','Failed','Inconclusive')");

            migrationBuilder.CreateIndex(
                name: "IX_QualityGateEvaluations_ComparisonId",
                schema: "eval",
                table: "QualityGateEvaluations",
                column: "ComparisonId");

            migrationBuilder.CreateIndex(
                name: "IX_QualityGateEvaluations_ExecutionId_EvaluationRevision",
                schema: "eval",
                table: "QualityGateEvaluations",
                columns: new[] { "ExecutionId", "EvaluationRevision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QualityGateEvaluations_PolicyVersionId",
                schema: "eval",
                table: "QualityGateEvaluations",
                column: "PolicyVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_QualityGatePolicies_ProjectId_Key",
                schema: "eval",
                table: "QualityGatePolicies",
                columns: new[] { "ProjectId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_QualityGatePolicies_ProjectDefault",
                schema: "eval",
                table: "QualityGatePolicies",
                column: "ProjectId",
                unique: true,
                filter: "[IsProjectDefault] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_QualityGatePolicyVersions_CreatedByUserId",
                schema: "eval",
                table: "QualityGatePolicyVersions",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_QualityGatePolicyVersions_PolicyId_VersionNumber",
                schema: "eval",
                table: "QualityGatePolicyVersions",
                columns: new[] { "PolicyId", "VersionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QualityGateRuleResults_EvaluationId_Ordinal",
                schema: "eval",
                table: "QualityGateRuleResults",
                columns: new[] { "EvaluationId", "Ordinal" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_GoldenDatasets_QualityGatePolicies_GatePolicyId",
                schema: "datasets",
                table: "GoldenDatasets",
                column: "GatePolicyId",
                principalSchema: "eval",
                principalTable: "QualityGatePolicies",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Executions pin a policy version by number and content hash: a version never changes and is never deleted.
            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER [eval].[TR_QualityGatePolicyVersions_Immutable] ON [eval].[QualityGatePolicyVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; " +
                "THROW 51000, ''eval.QualityGatePolicyVersions: a policy version cannot change or be deleted; add a new version.'', 1; END')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [eval].[TR_QualityGatePolicyVersions_Immutable]");
            migrationBuilder.DropForeignKey(
                name: "FK_GoldenDatasets_QualityGatePolicies_GatePolicyId",
                schema: "datasets",
                table: "GoldenDatasets");

            migrationBuilder.DropTable(
                name: "QualityGateRuleResults",
                schema: "eval");

            migrationBuilder.DropTable(
                name: "QualityGateEvaluations",
                schema: "eval");

            migrationBuilder.DropTable(
                name: "QualityGatePolicyVersions",
                schema: "eval");

            migrationBuilder.DropTable(
                name: "QualityGatePolicies",
                schema: "eval");

            migrationBuilder.DropIndex(
                name: "IX_GoldenDatasets_GatePolicyId",
                schema: "datasets",
                table: "GoldenDatasets");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Executions_GateVerdict",
                schema: "execution",
                table: "Executions");

            migrationBuilder.DropColumn(
                name: "GatePolicyId",
                schema: "datasets",
                table: "GoldenDatasets");

            migrationBuilder.DropColumn(
                name: "GateVerdict",
                schema: "execution",
                table: "Executions");
        }
    }
}
