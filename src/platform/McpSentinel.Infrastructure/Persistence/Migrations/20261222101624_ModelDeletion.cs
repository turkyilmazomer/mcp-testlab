using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ModelDeletion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ModelProviders_Key",
                schema: "models",
                table: "ModelProviders");

            migrationBuilder.DropIndex(
                name: "IX_AllowedModels_ProviderId_ModelId",
                schema: "models",
                table: "AllowedModels");

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedUtc",
                schema: "models",
                table: "ModelProviders",
                type: "datetime2(3)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedUtc",
                schema: "models",
                table: "AllowedModels",
                type: "datetime2(3)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ModelProviders_Key",
                schema: "models",
                table: "ModelProviders",
                column: "Key",
                unique: true,
                filter: "[DeletedUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AllowedModels_ProviderId_ModelId",
                schema: "models",
                table: "AllowedModels",
                columns: new[] { "ProviderId", "ModelId" },
                unique: true,
                filter: "[DeletedUtc] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ModelProviders_Key",
                schema: "models",
                table: "ModelProviders");

            migrationBuilder.DropIndex(
                name: "IX_AllowedModels_ProviderId_ModelId",
                schema: "models",
                table: "AllowedModels");

            migrationBuilder.DropColumn(
                name: "DeletedUtc",
                schema: "models",
                table: "ModelProviders");

            migrationBuilder.DropColumn(
                name: "DeletedUtc",
                schema: "models",
                table: "AllowedModels");

            migrationBuilder.CreateIndex(
                name: "IX_ModelProviders_Key",
                schema: "models",
                table: "ModelProviders",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AllowedModels_ProviderId_ModelId",
                schema: "models",
                table: "AllowedModels",
                columns: new[] { "ProviderId", "ModelId" },
                unique: true);
        }
    }
}
