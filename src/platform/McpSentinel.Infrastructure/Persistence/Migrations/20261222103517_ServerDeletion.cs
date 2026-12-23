using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ServerDeletion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_McpServers_ProjectId_Key",
                schema: "registry",
                table: "McpServers");

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedUtc",
                schema: "registry",
                table: "McpServers",
                type: "datetime2(3)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_McpServers_ProjectId_Key",
                schema: "registry",
                table: "McpServers",
                columns: new[] { "ProjectId", "Key" },
                unique: true,
                filter: "[DeletedUtc] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_McpServers_ProjectId_Key",
                schema: "registry",
                table: "McpServers");

            migrationBuilder.DropColumn(
                name: "DeletedUtc",
                schema: "registry",
                table: "McpServers");

            migrationBuilder.CreateIndex(
                name: "IX_McpServers_ProjectId_Key",
                schema: "registry",
                table: "McpServers",
                columns: new[] { "ProjectId", "Key" },
                unique: true);
        }
    }
}
