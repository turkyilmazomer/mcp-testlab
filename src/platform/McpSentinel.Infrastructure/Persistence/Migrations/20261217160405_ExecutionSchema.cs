using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExecutionSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "execution");

            migrationBuilder.CreateTable(
                name: "Executions",
                schema: "execution",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServerEnvironmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Origin = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Trigger = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Manifest = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ManifestHash = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedByTokenId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IdempotencyKey = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true, collation: "Latin1_General_100_BIN2"),
                    RequestHash = table.Column<byte[]>(type: "binary(32)", nullable: true),
                    CiContext = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TotalItems = table.Column<int>(type: "int", nullable: false),
                    CompletedItems = table.Column<int>(type: "int", nullable: false),
                    PassedItems = table.Column<int>(type: "int", nullable: false),
                    FailedItems = table.Column<int>(type: "int", nullable: false),
                    ErroredItems = table.Column<int>(type: "int", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    CompletedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    CancelRequestedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Executions", x => x.Id);
                    table.CheckConstraint("CK_Executions_CiContext_Json", "ISJSON([CiContext]) = 1");
                    table.CheckConstraint("CK_Executions_Kind", "[Kind] IN ('AdHoc','Suite','Dataset','Regression','Discovery','Protocol')");
                    table.CheckConstraint("CK_Executions_Manifest_Json", "ISJSON([Manifest]) = 1");
                    table.CheckConstraint("CK_Executions_Origin", "[Origin] IN ('Central','LocalUpload')");
                    table.CheckConstraint("CK_Executions_Status", "[Status] IN ('Pending','Running','Finalizing','Completed','Failed','Cancelled')");
                    table.CheckConstraint("CK_Executions_Trigger", "[Trigger] IN ('Ui','Cli','Ci','Schedule','Api')");
                    table.ForeignKey(
                        name: "FK_Executions_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Executions_ServerEnvironments_ServerEnvironmentId",
                        column: x => x.ServerEnvironmentId,
                        principalSchema: "registry",
                        principalTable: "ServerEnvironments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Executions_Users_RequestedByUserId",
                        column: x => x.RequestedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WorkerPools",
                schema: "execution",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    NetworkZone = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkerPools", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ExecutionScenarios",
                schema: "execution",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExecutionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Category = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Content = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ContentHash = table.Column<byte[]>(type: "binary(32)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExecutionScenarios", x => x.Id);
                    table.CheckConstraint("CK_ExecutionScenarios_Content_Json", "ISJSON([Content]) = 1");
                    table.ForeignKey(
                        name: "FK_ExecutionScenarios_Executions_ExecutionId",
                        column: x => x.ExecutionId,
                        principalSchema: "execution",
                        principalTable: "Executions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExecutionTargets",
                schema: "execution",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExecutionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    ModelConfigurationVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AgentProfileVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExecutionTargets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExecutionTargets_AgentProfileVersions_AgentProfileVersionId",
                        column: x => x.AgentProfileVersionId,
                        principalSchema: "models",
                        principalTable: "AgentProfileVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExecutionTargets_Executions_ExecutionId",
                        column: x => x.ExecutionId,
                        principalSchema: "execution",
                        principalTable: "Executions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExecutionTargets_ModelConfigurationVersions_ModelConfigurationVersionId",
                        column: x => x.ModelConfigurationVersionId,
                        principalSchema: "models",
                        principalTable: "ModelConfigurationVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Jobs",
                schema: "execution",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Type = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExecutionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PoolId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Priority = table.Column<int>(type: "int", nullable: false),
                    Payload = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Attempt = table.Column<int>(type: "int", nullable: false),
                    MaxAttempts = table.Column<int>(type: "int", nullable: false),
                    LeaseWorkerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LeaseToken = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LeaseExpiresUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    QueuedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    StartedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    CompletedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Jobs", x => x.Id);
                    table.CheckConstraint("CK_Jobs_Attempts", "[Attempt] >= 0 AND [Attempt] <= [MaxAttempts]");
                    table.CheckConstraint("CK_Jobs_Payload_Json", "ISJSON([Payload]) = 1");
                    table.CheckConstraint("CK_Jobs_Status", "[Status] IN ('Pending','Queued','Running','Completed','Failed','Cancelled','Dead')");
                    table.CheckConstraint("CK_Jobs_Type", "[Type] IN ('ExecutionBatch','Discovery','ScenarioGeneration','Rescore','JudgeBatch','Finalize')");
                    table.ForeignKey(
                        name: "FK_Jobs_Executions_ExecutionId",
                        column: x => x.ExecutionId,
                        principalSchema: "execution",
                        principalTable: "Executions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Jobs_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Jobs_WorkerPools_PoolId",
                        column: x => x.PoolId,
                        principalSchema: "execution",
                        principalTable: "WorkerPools",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExecutionItems",
                schema: "execution",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ExecutionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TargetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ScenarioId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TrialIndex = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Outcome = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: true),
                    FailureCategory = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: true),
                    DurationMs = table.Column<int>(type: "int", nullable: true),
                    CompletedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExecutionItems", x => x.Id);
                    table.CheckConstraint("CK_ExecutionItems_Outcome", "[Outcome] IN ('Passed','Failed','Errored','Skipped','Cancelled')");
                    table.CheckConstraint("CK_ExecutionItems_Status", "[Status] IN ('Pending','Running','Completed','Cancelled')");
                    table.ForeignKey(
                        name: "FK_ExecutionItems_ExecutionScenarios_ScenarioId",
                        column: x => x.ScenarioId,
                        principalSchema: "execution",
                        principalTable: "ExecutionScenarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExecutionItems_ExecutionTargets_TargetId",
                        column: x => x.TargetId,
                        principalSchema: "execution",
                        principalTable: "ExecutionTargets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExecutionItems_Executions_ExecutionId",
                        column: x => x.ExecutionId,
                        principalSchema: "execution",
                        principalTable: "Executions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "JobItems",
                schema: "execution",
                columns: table => new
                {
                    JobId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExecutionItemId = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JobItems", x => new { x.JobId, x.ExecutionItemId });
                    table.ForeignKey(
                        name: "FK_JobItems_ExecutionItems_ExecutionItemId",
                        column: x => x.ExecutionItemId,
                        principalSchema: "execution",
                        principalTable: "ExecutionItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_JobItems_Jobs_JobId",
                        column: x => x.JobId,
                        principalSchema: "execution",
                        principalTable: "Jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ServerEnvironments_WorkerPoolId",
                schema: "registry",
                table: "ServerEnvironments",
                column: "WorkerPoolId");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionItems_ExecutionId_Status",
                schema: "execution",
                table: "ExecutionItems",
                columns: new[] { "ExecutionId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionItems_ExecutionId_TargetId_ScenarioId_TrialIndex",
                schema: "execution",
                table: "ExecutionItems",
                columns: new[] { "ExecutionId", "TargetId", "ScenarioId", "TrialIndex" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionItems_ScenarioId",
                schema: "execution",
                table: "ExecutionItems",
                column: "ScenarioId");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionItems_TargetId",
                schema: "execution",
                table: "ExecutionItems",
                column: "TargetId");

            migrationBuilder.CreateIndex(
                name: "IX_Executions_Active",
                schema: "execution",
                table: "Executions",
                column: "Status",
                filter: "[Status] IN ('Pending','Running','Finalizing')");

            migrationBuilder.CreateIndex(
                name: "IX_Executions_ProjectId_CreatedUtc",
                schema: "execution",
                table: "Executions",
                columns: new[] { "ProjectId", "CreatedUtc" },
                descending: new[] { false, true })
                .Annotation("SqlServer:Include", new[] { "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Executions_ProjectId_IdempotencyKey",
                schema: "execution",
                table: "Executions",
                columns: new[] { "ProjectId", "IdempotencyKey" },
                unique: true,
                filter: "[IdempotencyKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Executions_RequestedByUserId",
                schema: "execution",
                table: "Executions",
                column: "RequestedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Executions_ServerEnvironmentId",
                schema: "execution",
                table: "Executions",
                column: "ServerEnvironmentId");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionScenarios_ContentHash",
                schema: "execution",
                table: "ExecutionScenarios",
                column: "ContentHash");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionScenarios_ExecutionId_Key",
                schema: "execution",
                table: "ExecutionScenarios",
                columns: new[] { "ExecutionId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionTargets_AgentProfileVersionId",
                schema: "execution",
                table: "ExecutionTargets",
                column: "AgentProfileVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionTargets_ExecutionId_Ordinal",
                schema: "execution",
                table: "ExecutionTargets",
                columns: new[] { "ExecutionId", "Ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionTargets_ModelConfigurationVersionId",
                schema: "execution",
                table: "ExecutionTargets",
                column: "ModelConfigurationVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_JobItems_ExecutionItemId",
                schema: "execution",
                table: "JobItems",
                column: "ExecutionItemId");

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_ExecutionId_Status",
                schema: "execution",
                table: "Jobs",
                columns: new[] { "ExecutionId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_Leases",
                schema: "execution",
                table: "Jobs",
                column: "LeaseExpiresUtc",
                filter: "[Status] = 'Running'");

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_ProjectId",
                schema: "execution",
                table: "Jobs",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_Schedulable",
                schema: "execution",
                table: "Jobs",
                columns: new[] { "PoolId", "Priority", "CreatedUtc" },
                filter: "[Status] IN ('Pending','Queued')");

            migrationBuilder.CreateIndex(
                name: "IX_WorkerPools_Key",
                schema: "execution",
                table: "WorkerPools",
                column: "Key",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_ServerEnvironments_WorkerPools_WorkerPoolId",
                schema: "registry",
                table: "ServerEnvironments",
                column: "WorkerPoolId",
                principalSchema: "execution",
                principalTable: "WorkerPools",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ServerEnvironments_WorkerPools_WorkerPoolId",
                schema: "registry",
                table: "ServerEnvironments");

            migrationBuilder.DropTable(
                name: "JobItems",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "ExecutionItems",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "Jobs",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "ExecutionScenarios",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "ExecutionTargets",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "WorkerPools",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "Executions",
                schema: "execution");

            migrationBuilder.DropIndex(
                name: "IX_ServerEnvironments_WorkerPoolId",
                schema: "registry",
                table: "ServerEnvironments");
        }
    }
}
