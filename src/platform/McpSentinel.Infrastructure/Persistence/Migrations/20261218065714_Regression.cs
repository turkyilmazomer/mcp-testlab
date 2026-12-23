using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Regression : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Baselines",
                schema: "eval",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DatasetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExecutionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Tag = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    PromotedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PromotedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    Active = table.Column<bool>(type: "bit", nullable: false),
                    ReplacedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Baselines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Baselines_Executions_ExecutionId",
                        column: x => x.ExecutionId,
                        principalSchema: "execution",
                        principalTable: "Executions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Baselines_GoldenDatasets_DatasetId",
                        column: x => x.DatasetId,
                        principalSchema: "datasets",
                        principalTable: "GoldenDatasets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Baselines_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Baselines_Users_PromotedByUserId",
                        column: x => x.PromotedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RegressionComparisons",
                schema: "eval",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExecutionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BaselineExecutionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EvaluationRevision = table.Column<int>(type: "int", nullable: false),
                    BaselineId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IntendedDimension = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: true),
                    Confounded = table.Column<bool>(type: "bit", nullable: false),
                    Statement = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    NewFailures = table.Column<int>(type: "int", nullable: false),
                    SignificantNewFailures = table.Column<int>(type: "int", nullable: false),
                    Matched = table.Column<int>(type: "int", nullable: false),
                    Result = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegressionComparisons", x => x.Id);
                    table.CheckConstraint("CK_RegressionComparisons_Result_Json", "ISJSON([Result]) = 1");
                    table.ForeignKey(
                        name: "FK_RegressionComparisons_Baselines_BaselineId",
                        column: x => x.BaselineId,
                        principalSchema: "eval",
                        principalTable: "Baselines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RegressionComparisons_Executions_BaselineExecutionId",
                        column: x => x.BaselineExecutionId,
                        principalSchema: "execution",
                        principalTable: "Executions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RegressionComparisons_Executions_ExecutionId",
                        column: x => x.ExecutionId,
                        principalSchema: "execution",
                        principalTable: "Executions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RegressionFindings",
                schema: "eval",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ComparisonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    Degradation = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegressionFindings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RegressionFindings_RegressionComparisons_ComparisonId",
                        column: x => x.ComparisonId,
                        principalSchema: "eval",
                        principalTable: "RegressionComparisons",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Baselines_ExecutionId",
                schema: "eval",
                table: "Baselines",
                column: "ExecutionId");

            migrationBuilder.CreateIndex(
                name: "IX_Baselines_ProjectId",
                schema: "eval",
                table: "Baselines",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_Baselines_PromotedByUserId",
                schema: "eval",
                table: "Baselines",
                column: "PromotedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_Baselines_Active",
                schema: "eval",
                table: "Baselines",
                columns: new[] { "DatasetId", "Tag" },
                unique: true,
                filter: "[Active] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_RegressionComparisons_BaselineExecutionId",
                schema: "eval",
                table: "RegressionComparisons",
                column: "BaselineExecutionId");

            migrationBuilder.CreateIndex(
                name: "IX_RegressionComparisons_BaselineId",
                schema: "eval",
                table: "RegressionComparisons",
                column: "BaselineId");

            migrationBuilder.CreateIndex(
                name: "IX_RegressionComparisons_ExecutionId_BaselineExecutionId_EvaluationRevision",
                schema: "eval",
                table: "RegressionComparisons",
                columns: new[] { "ExecutionId", "BaselineExecutionId", "EvaluationRevision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RegressionFindings_ComparisonId_Kind",
                schema: "eval",
                table: "RegressionFindings",
                columns: new[] { "ComparisonId", "Kind" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RegressionFindings",
                schema: "eval");

            migrationBuilder.DropTable(
                name: "RegressionComparisons",
                schema: "eval");

            migrationBuilder.DropTable(
                name: "Baselines",
                schema: "eval");
        }
    }
}
