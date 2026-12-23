using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuditChainSequence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // No release wrote audit events before this migration (the writer arrives with it), so the table is empty
            // and the default never reaches a row; the CHECK rejects 0 and unsealed rows from now on.
            migrationBuilder.AddColumn<long>(
                name: "ChainSequence",
                schema: "audit",
                table: "AuditEvents",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvents_ChainSequence",
                schema: "audit",
                table: "AuditEvents",
                column: "ChainSequence",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_AuditEvents_ChainSequence",
                schema: "audit",
                table: "AuditEvents",
                sql: "[ChainSequence] >= 1 AND [Hash] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AuditEvents_ChainSequence",
                schema: "audit",
                table: "AuditEvents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AuditEvents_ChainSequence",
                schema: "audit",
                table: "AuditEvents");

            migrationBuilder.DropColumn(
                name: "ChainSequence",
                schema: "audit",
                table: "AuditEvents");
        }
    }
}
