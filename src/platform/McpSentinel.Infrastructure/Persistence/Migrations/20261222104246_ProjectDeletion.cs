using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProjectDeletion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Projects_Key",
                schema: "workspace",
                table: "Projects");

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedUtc",
                schema: "workspace",
                table: "Projects",
                type: "datetime2(3)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Projects_Key",
                schema: "workspace",
                table: "Projects",
                column: "Key",
                unique: true,
                filter: "[DeletedUtc] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Projects_Key",
                schema: "workspace",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "DeletedUtc",
                schema: "workspace",
                table: "Projects");

            migrationBuilder.CreateIndex(
                name: "IX_Projects_Key",
                schema: "workspace",
                table: "Projects",
                column: "Key",
                unique: true);
        }
    }
}
