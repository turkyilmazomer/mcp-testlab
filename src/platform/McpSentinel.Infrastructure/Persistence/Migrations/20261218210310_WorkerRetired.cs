using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WorkerRetired : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Workers_Status",
                schema: "execution",
                table: "Workers");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Workers_Status",
                schema: "execution",
                table: "Workers",
                sql: "[Status] IN ('Active','Draining','Disabled','Retired')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Workers_Status",
                schema: "execution",
                table: "Workers");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Workers_Status",
                schema: "execution",
                table: "Workers",
                sql: "[Status] IN ('Active','Draining','Disabled')");
        }
    }
}
