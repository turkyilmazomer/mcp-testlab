using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExecutionSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "DatasetVersionId",
                schema: "execution",
                table: "Executions",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Executions_DatasetVersionId",
                schema: "execution",
                table: "Executions",
                column: "DatasetVersionId",
                filter: "[DatasetVersionId] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Executions_DatasetVersions_DatasetVersionId",
                schema: "execution",
                table: "Executions",
                column: "DatasetVersionId",
                principalSchema: "datasets",
                principalTable: "DatasetVersions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Executions_DatasetVersions_DatasetVersionId",
                schema: "execution",
                table: "Executions");

            migrationBuilder.DropIndex(
                name: "IX_Executions_DatasetVersionId",
                schema: "execution",
                table: "Executions");

            migrationBuilder.DropColumn(
                name: "DatasetVersionId",
                schema: "execution",
                table: "Executions");
        }
    }
}
