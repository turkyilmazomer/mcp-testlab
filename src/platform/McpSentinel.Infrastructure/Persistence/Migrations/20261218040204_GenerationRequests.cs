using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GenerationRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "GenerationRequestId",
                schema: "scenarios",
                table: "ScenarioVersions",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "GenerationRequests",
                schema: "scenarios",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServerEnvironmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JobId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModelConfigurationVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Template = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    Parameters = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Requirements = table.Column<string>(type: "nvarchar(max)", maxLength: 20000, nullable: true),
                    InputHashes = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Error = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    DraftsCreated = table.Column<int>(type: "int", nullable: false),
                    DraftsDiscarded = table.Column<int>(type: "int", nullable: false),
                    Result = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    CompletedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GenerationRequests", x => x.Id);
                    table.CheckConstraint("CK_GenerationRequests_InputHashes_Json", "ISJSON([InputHashes]) = 1");
                    table.CheckConstraint("CK_GenerationRequests_Parameters_Json", "ISJSON([Parameters]) = 1");
                    table.CheckConstraint("CK_GenerationRequests_Result_Json", "ISJSON([Result]) = 1");
                    table.CheckConstraint("CK_GenerationRequests_Status", "[Status] IN ('Pending','Running','Completed','Failed')");
                    table.ForeignKey(
                        name: "FK_GenerationRequests_Jobs_JobId",
                        column: x => x.JobId,
                        principalSchema: "execution",
                        principalTable: "Jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GenerationRequests_McpServers_ServerId",
                        column: x => x.ServerId,
                        principalSchema: "registry",
                        principalTable: "McpServers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GenerationRequests_ModelConfigurationVersions_ModelConfigurationVersionId",
                        column: x => x.ModelConfigurationVersionId,
                        principalSchema: "models",
                        principalTable: "ModelConfigurationVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GenerationRequests_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GenerationRequests_ServerEnvironments_ServerEnvironmentId",
                        column: x => x.ServerEnvironmentId,
                        principalSchema: "registry",
                        principalTable: "ServerEnvironments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GenerationRequests_ToolCatalogSnapshots_SnapshotId",
                        column: x => x.SnapshotId,
                        principalSchema: "registry",
                        principalTable: "ToolCatalogSnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GenerationRequests_Users_RequestedByUserId",
                        column: x => x.RequestedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ScenarioVersions_GenerationRequestId",
                schema: "scenarios",
                table: "ScenarioVersions",
                column: "GenerationRequestId",
                filter: "[GenerationRequestId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_GenerationRequests_JobId",
                schema: "scenarios",
                table: "GenerationRequests",
                column: "JobId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GenerationRequests_ModelConfigurationVersionId",
                schema: "scenarios",
                table: "GenerationRequests",
                column: "ModelConfigurationVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_GenerationRequests_ProjectId_CreatedUtc",
                schema: "scenarios",
                table: "GenerationRequests",
                columns: new[] { "ProjectId", "CreatedUtc" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_GenerationRequests_RequestedByUserId",
                schema: "scenarios",
                table: "GenerationRequests",
                column: "RequestedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_GenerationRequests_ServerEnvironmentId",
                schema: "scenarios",
                table: "GenerationRequests",
                column: "ServerEnvironmentId");

            migrationBuilder.CreateIndex(
                name: "IX_GenerationRequests_ServerId",
                schema: "scenarios",
                table: "GenerationRequests",
                column: "ServerId");

            migrationBuilder.CreateIndex(
                name: "IX_GenerationRequests_SnapshotId",
                schema: "scenarios",
                table: "GenerationRequests",
                column: "SnapshotId");

            migrationBuilder.AddForeignKey(
                name: "FK_ScenarioVersions_GenerationRequests_GenerationRequestId",
                schema: "scenarios",
                table: "ScenarioVersions",
                column: "GenerationRequestId",
                principalSchema: "scenarios",
                principalTable: "GenerationRequests",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ScenarioVersions_GenerationRequests_GenerationRequestId",
                schema: "scenarios",
                table: "ScenarioVersions");

            migrationBuilder.DropTable(
                name: "GenerationRequests",
                schema: "scenarios");

            migrationBuilder.DropIndex(
                name: "IX_ScenarioVersions_GenerationRequestId",
                schema: "scenarios",
                table: "ScenarioVersions");

            migrationBuilder.DropColumn(
                name: "GenerationRequestId",
                schema: "scenarios",
                table: "ScenarioVersions");
        }
    }
}
