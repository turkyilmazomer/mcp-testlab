using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// <c>registry.ServerChecks</c>: whether each server environment answered when a worker last looked. Deleting a server
    /// (<c>registry.PurgeServer</c>) deletes its checks with it.
    /// </summary>
    public partial class ServerChecks : Migration
    {
        private const string Environments = "DELETE FROM registry.ServerEnvironments WHERE Id IN (SELECT Id FROM @env);";

        /// <summary>The procedure as ServerPurge created it, with or without the new table.</summary>
        private static string PurgeServer(bool withChecks)
        {
            var body = withChecks
                ? ServerPurgeProcedure.Text.Replace(Environments, "DELETE FROM registry.ServerChecks WHERE ServerEnvironmentId IN (SELECT Id FROM @env);\n" + Environments, StringComparison.Ordinal)
                : ServerPurgeProcedure.Text;
            return $"SET QUOTED_IDENTIFIER ON; EXEC(N'CREATE OR ALTER PROCEDURE registry.PurgeServer @ServerId uniqueidentifier AS BEGIN {body.Replace("'", "''", StringComparison.Ordinal)} END')";
        }

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ServerChecks",
                schema: "registry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServerEnvironmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Url = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    Reachable = table.Column<bool>(type: "bit", nullable: false),
                    CheckedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    SinceUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    Error = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServerChecks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ServerChecks_ServerEnvironments_ServerEnvironmentId",
                        column: x => x.ServerEnvironmentId,
                        principalSchema: "registry",
                        principalTable: "ServerEnvironments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ServerChecks_ServerEnvironmentId",
                schema: "registry",
                table: "ServerChecks",
                column: "ServerEnvironmentId",
                unique: true);

            migrationBuilder.Sql(PurgeServer(withChecks: true));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(PurgeServer(withChecks: false));

            migrationBuilder.DropTable(
                name: "ServerChecks",
                schema: "registry");
        }
    }
}
