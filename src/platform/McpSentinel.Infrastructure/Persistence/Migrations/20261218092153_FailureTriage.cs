using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FailureTriage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FailureTriage",
                schema: "eval",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ScenarioKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    TargetKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Label = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    DefectRef = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    Note = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    ExecutionItemId = table.Column<long>(type: "bigint", nullable: false),
                    ExecutionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TriagedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TriagedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    Active = table.Column<bool>(type: "bit", nullable: false),
                    ResolvedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ResolvedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    Resolution = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FailureTriage", x => x.Id);
                    table.CheckConstraint("CK_FailureTriage_Label", "[Label] IN ('ServerDefect','TestDefect','ModelLimitation','EnvironmentIssue','KnownIssue','Flaky')");
                    table.ForeignKey(
                        name: "FK_FailureTriage_ExecutionItems_ExecutionItemId",
                        column: x => x.ExecutionItemId,
                        principalSchema: "execution",
                        principalTable: "ExecutionItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FailureTriage_Executions_ExecutionId",
                        column: x => x.ExecutionId,
                        principalSchema: "execution",
                        principalTable: "Executions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FailureTriage_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FailureTriage_Users_ResolvedByUserId",
                        column: x => x.ResolvedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FailureTriage_Users_TriagedByUserId",
                        column: x => x.TriagedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FailureTriage_ExecutionId",
                schema: "eval",
                table: "FailureTriage",
                column: "ExecutionId");

            migrationBuilder.CreateIndex(
                name: "IX_FailureTriage_ExecutionItemId",
                schema: "eval",
                table: "FailureTriage",
                column: "ExecutionItemId");

            migrationBuilder.CreateIndex(
                name: "IX_FailureTriage_ProjectId_Active",
                schema: "eval",
                table: "FailureTriage",
                columns: new[] { "ProjectId", "Active" });

            migrationBuilder.CreateIndex(
                name: "IX_FailureTriage_ResolvedByUserId",
                schema: "eval",
                table: "FailureTriage",
                column: "ResolvedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_FailureTriage_TriagedByUserId",
                schema: "eval",
                table: "FailureTriage",
                column: "TriagedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_FailureTriage_Active",
                schema: "eval",
                table: "FailureTriage",
                columns: new[] { "ProjectId", "ScenarioKey", "TargetKey" },
                unique: true,
                filter: "[Active] = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FailureTriage",
                schema: "eval");
        }
    }
}
