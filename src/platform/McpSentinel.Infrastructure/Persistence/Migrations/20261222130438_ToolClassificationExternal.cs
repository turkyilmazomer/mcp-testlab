using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ToolClassificationExternal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ToolPolicies_Classification",
                schema: "registry",
                table: "ToolPolicies");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ToolPolicies_SuggestedClassification",
                schema: "registry",
                table: "ToolPolicies");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ToolPolicies_Classification",
                schema: "registry",
                table: "ToolPolicies",
                sql: "[Classification] IN ('ReadOnly','Mutating','Destructive','Unknown','External')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ToolPolicies_SuggestedClassification",
                schema: "registry",
                table: "ToolPolicies",
                sql: "[SuggestedClassification] IN ('ReadOnly','Mutating','Destructive','Unknown','External')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ToolPolicies_Classification",
                schema: "registry",
                table: "ToolPolicies");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ToolPolicies_SuggestedClassification",
                schema: "registry",
                table: "ToolPolicies");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ToolPolicies_Classification",
                schema: "registry",
                table: "ToolPolicies",
                sql: "[Classification] IN ('ReadOnly','Mutating','Destructive','Unknown')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ToolPolicies_SuggestedClassification",
                schema: "registry",
                table: "ToolPolicies",
                sql: "[SuggestedClassification] IN ('ReadOnly','Mutating','Destructive','Unknown')");
        }
    }
}
