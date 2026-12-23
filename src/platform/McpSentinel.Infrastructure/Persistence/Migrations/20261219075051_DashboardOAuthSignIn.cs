using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DashboardOAuthSignIn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Jobs_Type",
                schema: "execution",
                table: "Jobs");

            migrationBuilder.CreateTable(
                name: "OAuthSignIns",
                schema: "registry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServerEnvironmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    JobId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Resource = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    Scopes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    RedirectUri = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    SecretName = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    AuthorizationUrl = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    StateHash = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: true),
                    ClientId = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Issuer = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    TokenEndpoint = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    IssuerInResponse = table.Column<bool>(type: "bit", nullable: false),
                    VerifierCiphertext = table.Column<byte[]>(type: "varbinary(4000)", maxLength: 4000, nullable: true),
                    CodeCiphertext = table.Column<byte[]>(type: "varbinary(8000)", maxLength: 8000, nullable: true),
                    ReturnedIssuer = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    Error = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    CompletedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OAuthSignIns", x => x.Id);
                    table.CheckConstraint("CK_OAuthSignIns_Status", "[Status] IN ('Preparing','AwaitingUser','CodeReceived','Exchanging','Completed','Failed')");
                    table.ForeignKey(
                        name: "FK_OAuthSignIns_Jobs_JobId",
                        column: x => x.JobId,
                        principalSchema: "execution",
                        principalTable: "Jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OAuthSignIns_ServerEnvironments_ServerEnvironmentId",
                        column: x => x.ServerEnvironmentId,
                        principalSchema: "registry",
                        principalTable: "ServerEnvironments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OAuthSignIns_Users_RequestedByUserId",
                        column: x => x.RequestedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Jobs_Type",
                schema: "execution",
                table: "Jobs",
                sql: "[Type] IN ('ExecutionBatch','Discovery','ScenarioGeneration','Rescore','JudgeBatch','Finalize','OAuthSignIn')");

            migrationBuilder.CreateIndex(
                name: "IX_OAuthSignIns_JobId",
                schema: "registry",
                table: "OAuthSignIns",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_OAuthSignIns_ProjectId_CreatedUtc",
                schema: "registry",
                table: "OAuthSignIns",
                columns: new[] { "ProjectId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OAuthSignIns_RequestedByUserId",
                schema: "registry",
                table: "OAuthSignIns",
                column: "RequestedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_OAuthSignIns_ServerEnvironmentId",
                schema: "registry",
                table: "OAuthSignIns",
                column: "ServerEnvironmentId");

            migrationBuilder.CreateIndex(
                name: "IX_OAuthSignIns_StateHash",
                schema: "registry",
                table: "OAuthSignIns",
                column: "StateHash",
                unique: true,
                filter: "[StateHash] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OAuthSignIns",
                schema: "registry");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Jobs_Type",
                schema: "execution",
                table: "Jobs");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Jobs_Type",
                schema: "execution",
                table: "Jobs",
                sql: "[Type] IN ('ExecutionBatch','Discovery','ScenarioGeneration','Rescore','JudgeBatch','Finalize')");
        }
    }
}
