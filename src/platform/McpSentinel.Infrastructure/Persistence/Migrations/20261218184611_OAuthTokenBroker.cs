using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OAuthTokenBroker : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OAuthTokenStates",
                schema: "registry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServerEnvironmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SecretName = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    SecretVersion = table.Column<int>(type: "int", nullable: false),
                    AccessTokenCiphertext = table.Column<byte[]>(type: "varbinary(8000)", maxLength: 8000, nullable: true),
                    AccessTokenExpiresUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    GrantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    GrantUntilUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    InvalidReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    LastRefreshedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OAuthTokenStates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OAuthTokenStates_ServerEnvironments_ServerEnvironmentId",
                        column: x => x.ServerEnvironmentId,
                        principalSchema: "registry",
                        principalTable: "ServerEnvironments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OAuthTokenStates_ServerEnvironmentId_SecretName",
                schema: "registry",
                table: "OAuthTokenStates",
                columns: new[] { "ServerEnvironmentId", "SecretName" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OAuthTokenStates",
                schema: "registry");
        }
    }
}
