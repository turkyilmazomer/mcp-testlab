using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SuitesAndDatasets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "datasets");

            migrationBuilder.CreateTable(
                name: "GoldenDatasets",
                schema: "datasets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    ServerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LatestVersionNumber = table.Column<int>(type: "int", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GoldenDatasets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GoldenDatasets_McpServers_ServerId",
                        column: x => x.ServerId,
                        principalSchema: "registry",
                        principalTable: "McpServers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GoldenDatasets_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TestSuites",
                schema: "scenarios",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    ServerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestSuites", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TestSuites_McpServers_ServerId",
                        column: x => x.ServerId,
                        principalSchema: "registry",
                        principalTable: "McpServers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TestSuites_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DatasetVersions",
                schema: "datasets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DatasetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionNumber = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Label = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    BasedOnVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ManifestHash = table.Column<byte[]>(type: "binary(32)", nullable: true),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    PublishedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PublishedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    RetiredByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RetiredUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    RetirementReason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DatasetVersions", x => x.Id);
                    table.CheckConstraint("CK_DatasetVersions_Manifest", "[State] = 'Draft' OR ([ManifestHash] IS NOT NULL AND [PublishedUtc] IS NOT NULL)");
                    table.CheckConstraint("CK_DatasetVersions_State", "[State] IN ('Draft','Published','Retired')");
                    table.ForeignKey(
                        name: "FK_DatasetVersions_DatasetVersions_BasedOnVersionId",
                        column: x => x.BasedOnVersionId,
                        principalSchema: "datasets",
                        principalTable: "DatasetVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DatasetVersions_GoldenDatasets_DatasetId",
                        column: x => x.DatasetId,
                        principalSchema: "datasets",
                        principalTable: "GoldenDatasets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DatasetVersions_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DatasetVersions_Users_PublishedByUserId",
                        column: x => x.PublishedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DatasetVersions_Users_RetiredByUserId",
                        column: x => x.RetiredByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TestSuiteEntries",
                schema: "scenarios",
                columns: table => new
                {
                    SuiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ScenarioId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PinnedVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestSuiteEntries", x => new { x.SuiteId, x.ScenarioId });
                    table.ForeignKey(
                        name: "FK_TestSuiteEntries_ScenarioVersions_PinnedVersionId",
                        column: x => x.PinnedVersionId,
                        principalSchema: "scenarios",
                        principalTable: "ScenarioVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TestSuiteEntries_Scenarios_ScenarioId",
                        column: x => x.ScenarioId,
                        principalSchema: "scenarios",
                        principalTable: "Scenarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TestSuiteEntries_TestSuites_SuiteId",
                        column: x => x.SuiteId,
                        principalSchema: "scenarios",
                        principalTable: "TestSuites",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DatasetVersionEntries",
                schema: "datasets",
                columns: table => new
                {
                    DatasetVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ScenarioId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ScenarioVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContentHash = table.Column<byte[]>(type: "binary(32)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DatasetVersionEntries", x => new { x.DatasetVersionId, x.ScenarioId });
                    table.ForeignKey(
                        name: "FK_DatasetVersionEntries_DatasetVersions_DatasetVersionId",
                        column: x => x.DatasetVersionId,
                        principalSchema: "datasets",
                        principalTable: "DatasetVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DatasetVersionEntries_ScenarioVersions_ScenarioVersionId",
                        column: x => x.ScenarioVersionId,
                        principalSchema: "scenarios",
                        principalTable: "ScenarioVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DatasetVersionEntries_Scenarios_ScenarioId",
                        column: x => x.ScenarioId,
                        principalSchema: "scenarios",
                        principalTable: "Scenarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DatasetVersionEntries_ScenarioId",
                schema: "datasets",
                table: "DatasetVersionEntries",
                column: "ScenarioId");

            migrationBuilder.CreateIndex(
                name: "IX_DatasetVersionEntries_ScenarioVersionId",
                schema: "datasets",
                table: "DatasetVersionEntries",
                column: "ScenarioVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_DatasetVersions_BasedOnVersionId",
                schema: "datasets",
                table: "DatasetVersions",
                column: "BasedOnVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_DatasetVersions_CreatedByUserId",
                schema: "datasets",
                table: "DatasetVersions",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_DatasetVersions_DatasetId_Label",
                schema: "datasets",
                table: "DatasetVersions",
                columns: new[] { "DatasetId", "Label" },
                unique: true,
                filter: "[Label] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DatasetVersions_DatasetId_VersionNumber",
                schema: "datasets",
                table: "DatasetVersions",
                columns: new[] { "DatasetId", "VersionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DatasetVersions_PublishedByUserId",
                schema: "datasets",
                table: "DatasetVersions",
                column: "PublishedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_DatasetVersions_RetiredByUserId",
                schema: "datasets",
                table: "DatasetVersions",
                column: "RetiredByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_DatasetVersions_OneDraft",
                schema: "datasets",
                table: "DatasetVersions",
                column: "DatasetId",
                unique: true,
                filter: "[State] = 'Draft'");

            migrationBuilder.CreateIndex(
                name: "IX_GoldenDatasets_ProjectId_Key",
                schema: "datasets",
                table: "GoldenDatasets",
                columns: new[] { "ProjectId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GoldenDatasets_ServerId",
                schema: "datasets",
                table: "GoldenDatasets",
                column: "ServerId");

            migrationBuilder.CreateIndex(
                name: "IX_TestSuiteEntries_PinnedVersionId",
                schema: "scenarios",
                table: "TestSuiteEntries",
                column: "PinnedVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_TestSuiteEntries_ScenarioId",
                schema: "scenarios",
                table: "TestSuiteEntries",
                column: "ScenarioId");

            migrationBuilder.CreateIndex(
                name: "IX_TestSuites_ProjectId_Key",
                schema: "scenarios",
                table: "TestSuites",
                columns: new[] { "ProjectId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TestSuites_ServerId",
                schema: "scenarios",
                table: "TestSuites",
                column: "ServerId");

            // DOMAIN-MODEL §6: a published version never changes (only Published -> Retired), and its entries are frozen.
            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER [datasets].[TR_DatasetVersions_Immutable] ON [datasets].[DatasetVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; " +
                "IF EXISTS (SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Id = d.Id WHERE d.[State] <> ''Draft'' AND (i.Id IS NULL OR i.[State] = ''Draft'' " +
                "OR (d.[State] = ''Retired'' AND i.[State] <> ''Retired'') OR i.ManifestHash IS NULL OR i.ManifestHash <> d.ManifestHash OR i.DatasetId <> d.DatasetId " +
                "OR i.VersionNumber <> d.VersionNumber OR ISNULL(i.Label, N'''') <> ISNULL(d.Label, N'''') OR i.PublishedByUserId <> d.PublishedByUserId OR i.PublishedUtc <> d.PublishedUtc)) " +
                "THROW 51000, ''datasets.DatasetVersions: a published version cannot change or be deleted; it can only be retired.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER [datasets].[TR_DatasetVersionEntries_Immutable] ON [datasets].[DatasetVersionEntries] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; " +
                "IF EXISTS (SELECT 1 FROM (SELECT DatasetVersionId FROM inserted UNION ALL SELECT DatasetVersionId FROM deleted) x " +
                "JOIN [datasets].[DatasetVersions] v ON v.Id = x.DatasetVersionId WHERE v.[State] <> ''Draft'') " +
                "THROW 51000, ''datasets.DatasetVersionEntries: the entries of a published version cannot change; start a new version.'', 1; END')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [datasets].[TR_DatasetVersionEntries_Immutable]");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [datasets].[TR_DatasetVersions_Immutable]");
            migrationBuilder.DropTable(
                name: "DatasetVersionEntries",
                schema: "datasets");

            migrationBuilder.DropTable(
                name: "TestSuiteEntries",
                schema: "scenarios");

            migrationBuilder.DropTable(
                name: "DatasetVersions",
                schema: "datasets");

            migrationBuilder.DropTable(
                name: "TestSuites",
                schema: "scenarios");

            migrationBuilder.DropTable(
                name: "GoldenDatasets",
                schema: "datasets");
        }
    }
}
