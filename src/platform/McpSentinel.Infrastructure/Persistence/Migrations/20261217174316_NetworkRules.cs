using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NetworkRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AllowHttp",
                schema: "ops",
                table: "NetworkAllowRules",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_NetworkAllowRules_WorkerPoolId_Purpose",
                schema: "ops",
                table: "NetworkAllowRules",
                columns: new[] { "WorkerPoolId", "Purpose" });

            migrationBuilder.AddForeignKey(
                name: "FK_NetworkAllowRules_WorkerPools_WorkerPoolId",
                schema: "ops",
                table: "NetworkAllowRules",
                column: "WorkerPoolId",
                principalSchema: "execution",
                principalTable: "WorkerPools",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_NetworkAllowRules_WorkerPools_WorkerPoolId",
                schema: "ops",
                table: "NetworkAllowRules");

            migrationBuilder.DropIndex(
                name: "IX_NetworkAllowRules_WorkerPoolId_Purpose",
                schema: "ops",
                table: "NetworkAllowRules");

            migrationBuilder.DropColumn(
                name: "AllowHttp",
                schema: "ops",
                table: "NetworkAllowRules");
        }
    }
}
