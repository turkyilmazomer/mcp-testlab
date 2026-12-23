using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Discovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SuggestedClassification",
                schema: "registry",
                table: "ToolPolicies",
                type: "varchar(30)",
                unicode: false,
                maxLength: 30,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ToolCatalogSnapshots",
                schema: "registry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContentHash = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    ProtocolEra = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    ProtocolVersion = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: true),
                    ServerInfo = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ToolCount = table.Column<int>(type: "int", nullable: false),
                    CapturedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ToolCatalogSnapshots", x => x.Id);
                    table.CheckConstraint("CK_ToolCatalogSnapshots_ServerInfo_Json", "ISJSON([ServerInfo]) = 1");
                    table.ForeignKey(
                        name: "FK_ToolCatalogSnapshots_McpServers_ServerId",
                        column: x => x.ServerId,
                        principalSchema: "registry",
                        principalTable: "McpServers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ToolDefinitionContents",
                schema: "registry",
                columns: table => new
                {
                    DefinitionHash = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Definition = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ToolDefinitionContents", x => x.DefinitionHash);
                    table.CheckConstraint("CK_ToolDefinitionContents_Definition_Json", "ISJSON([Definition]) = 1");
                });

            migrationBuilder.CreateTable(
                name: "CatalogDiffs",
                schema: "registry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FromSnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ToSnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Changes = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    HasBreakingChanges = table.Column<bool>(type: "bit", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CatalogDiffs", x => x.Id);
                    table.CheckConstraint("CK_CatalogDiffs_Changes_Json", "ISJSON([Changes]) = 1");
                    table.ForeignKey(
                        name: "FK_CatalogDiffs_McpServers_ServerId",
                        column: x => x.ServerId,
                        principalSchema: "registry",
                        principalTable: "McpServers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CatalogDiffs_ToolCatalogSnapshots_FromSnapshotId",
                        column: x => x.FromSnapshotId,
                        principalSchema: "registry",
                        principalTable: "ToolCatalogSnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CatalogDiffs_ToolCatalogSnapshots_ToSnapshotId",
                        column: x => x.ToSnapshotId,
                        principalSchema: "registry",
                        principalTable: "ToolCatalogSnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ServerVersions",
                schema: "registry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Label = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Source = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    SnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FirstSeenUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    LabelDrift = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServerVersions", x => x.Id);
                    table.CheckConstraint("CK_ServerVersions_Source", "[Source] IN ('Ci','Discovered','Manual')");
                    table.ForeignKey(
                        name: "FK_ServerVersions_McpServers_ServerId",
                        column: x => x.ServerId,
                        principalSchema: "registry",
                        principalTable: "McpServers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ServerVersions_ToolCatalogSnapshots_SnapshotId",
                        column: x => x.SnapshotId,
                        principalSchema: "registry",
                        principalTable: "ToolCatalogSnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SnapshotTools",
                schema: "registry",
                columns: table => new
                {
                    SnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ToolName = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    DefinitionHash = table.Column<byte[]>(type: "binary(32)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SnapshotTools", x => new { x.SnapshotId, x.ToolName });
                    table.ForeignKey(
                        name: "FK_SnapshotTools_ToolCatalogSnapshots_SnapshotId",
                        column: x => x.SnapshotId,
                        principalSchema: "registry",
                        principalTable: "ToolCatalogSnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SnapshotTools_ToolDefinitionContents_DefinitionHash",
                        column: x => x.DefinitionHash,
                        principalSchema: "registry",
                        principalTable: "ToolDefinitionContents",
                        principalColumn: "DefinitionHash",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Discoveries",
                schema: "registry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServerEnvironmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JobId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    CompletedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    SnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ServerVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CatalogChanged = table.Column<bool>(type: "bit", nullable: false),
                    Error = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    Findings = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Discoveries", x => x.Id);
                    table.CheckConstraint("CK_Discoveries_Findings_Json", "ISJSON([Findings]) = 1");
                    table.CheckConstraint("CK_Discoveries_Status", "[Status] IN ('Pending','Running','Completed','Failed')");
                    table.ForeignKey(
                        name: "FK_Discoveries_Jobs_JobId",
                        column: x => x.JobId,
                        principalSchema: "execution",
                        principalTable: "Jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Discoveries_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Discoveries_ServerEnvironments_ServerEnvironmentId",
                        column: x => x.ServerEnvironmentId,
                        principalSchema: "registry",
                        principalTable: "ServerEnvironments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Discoveries_ServerVersions_ServerVersionId",
                        column: x => x.ServerVersionId,
                        principalSchema: "registry",
                        principalTable: "ServerVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Discoveries_ToolCatalogSnapshots_SnapshotId",
                        column: x => x.SnapshotId,
                        principalSchema: "registry",
                        principalTable: "ToolCatalogSnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Discoveries_Users_RequestedByUserId",
                        column: x => x.RequestedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_ToolPolicies_SuggestedClassification",
                schema: "registry",
                table: "ToolPolicies",
                sql: "[SuggestedClassification] IN ('ReadOnly','Mutating','Destructive','Unknown')");

            migrationBuilder.CreateIndex(
                name: "IX_CatalogDiffs_FromSnapshotId_ToSnapshotId",
                schema: "registry",
                table: "CatalogDiffs",
                columns: new[] { "FromSnapshotId", "ToSnapshotId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CatalogDiffs_ServerId",
                schema: "registry",
                table: "CatalogDiffs",
                column: "ServerId");

            migrationBuilder.CreateIndex(
                name: "IX_CatalogDiffs_ToSnapshotId",
                schema: "registry",
                table: "CatalogDiffs",
                column: "ToSnapshotId");

            migrationBuilder.CreateIndex(
                name: "IX_Discoveries_JobId",
                schema: "registry",
                table: "Discoveries",
                column: "JobId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Discoveries_ProjectId",
                schema: "registry",
                table: "Discoveries",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_Discoveries_RequestedByUserId",
                schema: "registry",
                table: "Discoveries",
                column: "RequestedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Discoveries_ServerEnvironmentId_CreatedUtc",
                schema: "registry",
                table: "Discoveries",
                columns: new[] { "ServerEnvironmentId", "CreatedUtc" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_Discoveries_ServerVersionId",
                schema: "registry",
                table: "Discoveries",
                column: "ServerVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_Discoveries_SnapshotId",
                schema: "registry",
                table: "Discoveries",
                column: "SnapshotId");

            migrationBuilder.CreateIndex(
                name: "IX_ServerVersions_ServerId_FirstSeenUtc",
                schema: "registry",
                table: "ServerVersions",
                columns: new[] { "ServerId", "FirstSeenUtc" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_ServerVersions_ServerId_Label_SnapshotId",
                schema: "registry",
                table: "ServerVersions",
                columns: new[] { "ServerId", "Label", "SnapshotId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ServerVersions_SnapshotId",
                schema: "registry",
                table: "ServerVersions",
                column: "SnapshotId");

            migrationBuilder.CreateIndex(
                name: "IX_SnapshotTools_DefinitionHash",
                schema: "registry",
                table: "SnapshotTools",
                column: "DefinitionHash");

            migrationBuilder.CreateIndex(
                name: "IX_ToolCatalogSnapshots_ServerId_ContentHash",
                schema: "registry",
                table: "ToolCatalogSnapshots",
                columns: new[] { "ServerId", "ContentHash" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CatalogDiffs",
                schema: "registry");

            migrationBuilder.DropTable(
                name: "Discoveries",
                schema: "registry");

            migrationBuilder.DropTable(
                name: "SnapshotTools",
                schema: "registry");

            migrationBuilder.DropTable(
                name: "ServerVersions",
                schema: "registry");

            migrationBuilder.DropTable(
                name: "ToolDefinitionContents",
                schema: "registry");

            migrationBuilder.DropTable(
                name: "ToolCatalogSnapshots",
                schema: "registry");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ToolPolicies_SuggestedClassification",
                schema: "registry",
                table: "ToolPolicies");

            migrationBuilder.DropColumn(
                name: "SuggestedClassification",
                schema: "registry",
                table: "ToolPolicies");
        }
    }
}
