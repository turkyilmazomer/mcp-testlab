using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WorkerProtocol : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "eval");

            migrationBuilder.CreateTable(
                name: "Workers",
                schema: "execution",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PoolId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClientId = table.Column<string>(type: "varchar(200)", unicode: false, maxLength: 200, nullable: false),
                    InstanceName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Version = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: false),
                    Capabilities = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    RegisteredUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    LastHeartbeatUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    CurrentLoad = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Workers", x => x.Id);
                    table.CheckConstraint("CK_Workers_Capabilities_Json", "ISJSON([Capabilities]) = 1");
                    table.CheckConstraint("CK_Workers_Status", "[Status] IN ('Active','Draining','Disabled')");
                    table.ForeignKey(
                        name: "FK_Workers_WorkerPools_PoolId",
                        column: x => x.PoolId,
                        principalSchema: "execution",
                        principalTable: "WorkerPools",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Attempts",
                schema: "execution",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ExecutionItemId = table.Column<long>(type: "bigint", nullable: false),
                    JobId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AttemptNumber = table.Column<int>(type: "int", nullable: false),
                    WorkerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    TerminationReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ObservedCatalogHash = table.Column<string>(type: "varchar(80)", unicode: false, maxLength: 80, nullable: true),
                    StartedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    EndedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Attempts", x => x.Id);
                    table.CheckConstraint("CK_Attempts_Status", "[Status] IN ('Running','Completed','Abandoned')");
                    table.ForeignKey(
                        name: "FK_Attempts_ExecutionItems_ExecutionItemId",
                        column: x => x.ExecutionItemId,
                        principalSchema: "execution",
                        principalTable: "ExecutionItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Attempts_Jobs_JobId",
                        column: x => x.JobId,
                        principalSchema: "execution",
                        principalTable: "Jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Attempts_Workers_WorkerId",
                        column: x => x.WorkerId,
                        principalSchema: "execution",
                        principalTable: "Workers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AssertionResults",
                schema: "eval",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AttemptId = table.Column<long>(type: "bigint", nullable: false),
                    ExecutionItemId = table.Column<long>(type: "bigint", nullable: false),
                    AssertionKey = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Type = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: false),
                    Blocking = table.Column<bool>(type: "bit", nullable: false),
                    Outcome = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Message = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssertionResults", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AssertionResults_Attempts_AttemptId",
                        column: x => x.AttemptId,
                        principalSchema: "execution",
                        principalTable: "Attempts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AssertionResults_ExecutionItems_ExecutionItemId",
                        column: x => x.ExecutionItemId,
                        principalSchema: "execution",
                        principalTable: "ExecutionItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExecutionArtifacts",
                schema: "execution",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AttemptId = table.Column<long>(type: "bigint", nullable: false),
                    Kind = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Encoding = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    Content = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    SizeBytes = table.Column<int>(type: "int", nullable: false),
                    Sha256 = table.Column<byte[]>(type: "binary(32)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExecutionArtifacts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExecutionArtifacts_Attempts_AttemptId",
                        column: x => x.AttemptId,
                        principalSchema: "execution",
                        principalTable: "Attempts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AssertionResults_AttemptId_AssertionKey",
                schema: "eval",
                table: "AssertionResults",
                columns: new[] { "AttemptId", "AssertionKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AssertionResults_ExecutionItemId",
                schema: "eval",
                table: "AssertionResults",
                column: "ExecutionItemId");

            migrationBuilder.CreateIndex(
                name: "IX_Attempts_ExecutionItemId_AttemptNumber",
                schema: "execution",
                table: "Attempts",
                columns: new[] { "ExecutionItemId", "AttemptNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Attempts_JobId",
                schema: "execution",
                table: "Attempts",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_Attempts_WorkerId",
                schema: "execution",
                table: "Attempts",
                column: "WorkerId");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionArtifacts_AttemptId_Kind",
                schema: "execution",
                table: "ExecutionArtifacts",
                columns: new[] { "AttemptId", "Kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Workers_PoolId_Status",
                schema: "execution",
                table: "Workers",
                columns: new[] { "PoolId", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AssertionResults",
                schema: "eval");

            migrationBuilder.DropTable(
                name: "ExecutionArtifacts",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "Attempts",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "Workers",
                schema: "execution");
        }
    }
}
