using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ToolTryKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Executions_Kind",
                schema: "execution",
                table: "Executions");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Executions_Kind",
                schema: "execution",
                table: "Executions",
                sql: "[Kind] IN ('AdHoc','Suite','Dataset','Regression','Discovery','Protocol','ToolTry')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Executions_Kind",
                schema: "execution",
                table: "Executions");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Executions_Kind",
                schema: "execution",
                table: "Executions",
                sql: "[Kind] IN ('AdHoc','Suite','Dataset','Regression','Discovery','Protocol')");
        }
    }
}
