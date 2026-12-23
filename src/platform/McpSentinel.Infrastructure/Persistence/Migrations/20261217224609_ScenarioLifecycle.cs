using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ScenarioLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "scenarios");

            migrationBuilder.CreateTable(
                name: "Scenarios",
                schema: "scenarios",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    ServerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    CurrentVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LatestApprovedVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LatestVersionNumber = table.Column<int>(type: "int", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    DeprecationReason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Scenarios", x => x.Id);
                    table.CheckConstraint("CK_Scenarios_Status", "[Status] IN ('Active','Deprecated')");
                    table.ForeignKey(
                        name: "FK_Scenarios_McpServers_ServerId",
                        column: x => x.ServerId,
                        principalSchema: "registry",
                        principalTable: "McpServers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Scenarios_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ScenarioVersions",
                schema: "scenarios",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ScenarioId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionNumber = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Origin = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    FormatVersion = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Category = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Type = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: false),
                    Priority = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Content = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ContentHash = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    BasedOnVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LastEditedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EditedByHuman = table.Column<bool>(type: "bit", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    SubmittedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    DecidedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScenarioVersions", x => x.Id);
                    table.CheckConstraint("CK_ScenarioVersions_Content_Json", "ISJSON([Content]) = 1");
                    table.CheckConstraint("CK_ScenarioVersions_Origin", "[Origin] IN ('Manual','Generated','Imported','Cloned')");
                    table.CheckConstraint("CK_ScenarioVersions_State", "[State] IN ('Draft','InReview','Approved','Rejected','Superseded')");
                    table.ForeignKey(
                        name: "FK_ScenarioVersions_ScenarioVersions_BasedOnVersionId",
                        column: x => x.BasedOnVersionId,
                        principalSchema: "scenarios",
                        principalTable: "ScenarioVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScenarioVersions_Scenarios_ScenarioId",
                        column: x => x.ScenarioId,
                        principalSchema: "scenarios",
                        principalTable: "Scenarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScenarioVersions_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScenarioVersions_Users_LastEditedByUserId",
                        column: x => x.LastEditedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ScenarioApprovals",
                schema: "scenarios",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ScenarioVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Decision = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    DecidedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DecidedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    ApprovedContentHash = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    Justification = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScenarioApprovals", x => x.Id);
                    table.CheckConstraint("CK_ScenarioApprovals_Decision", "[Decision] IN ('Approved','Rejected')");
                    table.ForeignKey(
                        name: "FK_ScenarioApprovals_ScenarioVersions_ScenarioVersionId",
                        column: x => x.ScenarioVersionId,
                        principalSchema: "scenarios",
                        principalTable: "ScenarioVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScenarioApprovals_Users_DecidedByUserId",
                        column: x => x.DecidedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ScenarioReviews",
                schema: "scenarios",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ScenarioVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReviewerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Decision = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Comment = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScenarioReviews", x => x.Id);
                    table.CheckConstraint("CK_ScenarioReviews_Decision", "[Decision] IN ('Comment','ChangesRequested')");
                    table.ForeignKey(
                        name: "FK_ScenarioReviews_ScenarioVersions_ScenarioVersionId",
                        column: x => x.ScenarioVersionId,
                        principalSchema: "scenarios",
                        principalTable: "ScenarioVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScenarioReviews_Users_ReviewerId",
                        column: x => x.ReviewerId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ScenarioVersionTags",
                schema: "scenarios",
                columns: table => new
                {
                    ScenarioVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Tag = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScenarioVersionTags", x => new { x.ScenarioVersionId, x.Tag });
                    table.ForeignKey(
                        name: "FK_ScenarioVersionTags_ScenarioVersions_ScenarioVersionId",
                        column: x => x.ScenarioVersionId,
                        principalSchema: "scenarios",
                        principalTable: "ScenarioVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ScenarioVersionToolRefs",
                schema: "scenarios",
                columns: table => new
                {
                    ScenarioVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ToolName = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    RefKind = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScenarioVersionToolRefs", x => new { x.ScenarioVersionId, x.ToolName, x.RefKind });
                    table.CheckConstraint("CK_ScenarioVersionToolRefs_RefKind", "[RefKind] IN ('expected','forbidden','allowed','stubbed','step','exposed')");
                    table.ForeignKey(
                        name: "FK_ScenarioVersionToolRefs_ScenarioVersions_ScenarioVersionId",
                        column: x => x.ScenarioVersionId,
                        principalSchema: "scenarios",
                        principalTable: "ScenarioVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ScenarioApprovals_DecidedByUserId",
                schema: "scenarios",
                table: "ScenarioApprovals",
                column: "DecidedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ScenarioApprovals_ScenarioVersionId",
                schema: "scenarios",
                table: "ScenarioApprovals",
                column: "ScenarioVersionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScenarioReviews_ReviewerId",
                schema: "scenarios",
                table: "ScenarioReviews",
                column: "ReviewerId");

            migrationBuilder.CreateIndex(
                name: "IX_ScenarioReviews_ScenarioVersionId_CreatedUtc",
                schema: "scenarios",
                table: "ScenarioReviews",
                columns: new[] { "ScenarioVersionId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Scenarios_ProjectId_Key",
                schema: "scenarios",
                table: "Scenarios",
                columns: new[] { "ProjectId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Scenarios_ServerId",
                schema: "scenarios",
                table: "Scenarios",
                column: "ServerId");

            migrationBuilder.CreateIndex(
                name: "IX_ScenarioVersions_BasedOnVersionId",
                schema: "scenarios",
                table: "ScenarioVersions",
                column: "BasedOnVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_ScenarioVersions_ContentHash",
                schema: "scenarios",
                table: "ScenarioVersions",
                column: "ContentHash");

            migrationBuilder.CreateIndex(
                name: "IX_ScenarioVersions_CreatedByUserId",
                schema: "scenarios",
                table: "ScenarioVersions",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ScenarioVersions_LastEditedByUserId",
                schema: "scenarios",
                table: "ScenarioVersions",
                column: "LastEditedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ScenarioVersions_ScenarioId_VersionNumber",
                schema: "scenarios",
                table: "ScenarioVersions",
                columns: new[] { "ScenarioId", "VersionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScenarioVersions_State_ScenarioId",
                schema: "scenarios",
                table: "ScenarioVersions",
                columns: new[] { "State", "ScenarioId" });

            migrationBuilder.CreateIndex(
                name: "UX_ScenarioVersions_OneDraft",
                schema: "scenarios",
                table: "ScenarioVersions",
                column: "ScenarioId",
                unique: true,
                filter: "[State] = 'Draft'");

            migrationBuilder.CreateIndex(
                name: "IX_ScenarioVersionTags_Tag",
                schema: "scenarios",
                table: "ScenarioVersionTags",
                column: "Tag");

            migrationBuilder.CreateIndex(
                name: "IX_ScenarioVersionToolRefs_ToolName",
                schema: "scenarios",
                table: "ScenarioVersionToolRefs",
                column: "ToolName");

            // Invariant 1 (DOMAIN-MODEL §5) in the database too: only a Draft's content changes, and only a Draft can be
            // deleted. State transitions of other versions (e.g. Approved → Superseded) stay possible.
            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER [scenarios].[TR_ScenarioVersions_Immutable] ON [scenarios].[ScenarioVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; " +
                "IF EXISTS (SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id = d.Id WHERE d.[State] <> ''Draft'' AND (i.Id IS NULL OR i.ContentHash <> d.ContentHash OR i.Content <> d.Content)) " +
                "THROW 51000, ''scenarios.ScenarioVersions: only draft content can change or be deleted; create a new version instead.'', 1; END')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [scenarios].[TR_ScenarioVersions_Immutable]");
            migrationBuilder.DropTable(
                name: "ScenarioApprovals",
                schema: "scenarios");

            migrationBuilder.DropTable(
                name: "ScenarioReviews",
                schema: "scenarios");

            migrationBuilder.DropTable(
                name: "ScenarioVersionTags",
                schema: "scenarios");

            migrationBuilder.DropTable(
                name: "ScenarioVersionToolRefs",
                schema: "scenarios");

            migrationBuilder.DropTable(
                name: "ScenarioVersions",
                schema: "scenarios");

            migrationBuilder.DropTable(
                name: "Scenarios",
                schema: "scenarios");
        }
    }
}
