using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ToolSuggestionSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SuggestionReason",
                schema: "registry",
                table: "ToolPolicies",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SuggestionSource",
                schema: "registry",
                table: "ToolPolicies",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SuggestionReason",
                schema: "registry",
                table: "ToolPolicies");

            migrationBuilder.DropColumn(
                name: "SuggestionSource",
                schema: "registry",
                table: "ToolPolicies");
        }
    }
}
