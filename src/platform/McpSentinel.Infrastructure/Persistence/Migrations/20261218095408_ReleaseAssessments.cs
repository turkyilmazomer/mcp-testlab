using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReleaseAssessments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReleaseAssessments",
                schema: "eval",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionLabel = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Decision = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Justification = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    Waivers = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Evidence = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    EvidenceHash = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: false),
                    DecidedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DecidedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseAssessments", x => x.Id);
                    table.CheckConstraint("CK_ReleaseAssessments_Decision", "[Decision] IN ('Approved','Rejected','ApprovedWithWaiver')");
                    table.CheckConstraint("CK_ReleaseAssessments_Evidence_Json", "ISJSON([Evidence]) = 1");
                    table.CheckConstraint("CK_ReleaseAssessments_Waivers_Json", "ISJSON([Waivers]) = 1");
                    table.ForeignKey(
                        name: "FK_ReleaseAssessments_McpServers_ServerId",
                        column: x => x.ServerId,
                        principalSchema: "registry",
                        principalTable: "McpServers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReleaseAssessments_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReleaseAssessments_Users_DecidedByUserId",
                        column: x => x.DecidedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseAssessments_DecidedByUserId",
                schema: "eval",
                table: "ReleaseAssessments",
                column: "DecidedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseAssessments_ProjectId_ServerId_VersionLabel_DecidedUtc",
                schema: "eval",
                table: "ReleaseAssessments",
                columns: new[] { "ProjectId", "ServerId", "VersionLabel", "DecidedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseAssessments_ServerId",
                schema: "eval",
                table: "ReleaseAssessments",
                column: "ServerId");

            // A sign-off is evidence: it is never changed or deleted (a later decision is a new row).
            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER [eval].[TR_ReleaseAssessments_AppendOnly] ON [eval].[ReleaseAssessments] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; " +
                "THROW 51000, ''eval.ReleaseAssessments: a release assessment cannot change or be deleted; record a new decision.'', 1; END')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [eval].[TR_ReleaseAssessments_AppendOnly]");
            migrationBuilder.DropTable(
                name: "ReleaseAssessments",
                schema: "eval");
        }
    }
}
