using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace McpSentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialPlatformSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "models");

            migrationBuilder.EnsureSchema(
                name: "iam");

            migrationBuilder.EnsureSchema(
                name: "audit");

            migrationBuilder.EnsureSchema(
                name: "ops");

            migrationBuilder.EnsureSchema(
                name: "registry");

            migrationBuilder.EnsureSchema(
                name: "workspace");

            migrationBuilder.CreateTable(
                name: "AuditEvents",
                schema: "audit",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OccurredUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    ActorType = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    ActorDisplay = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    OnBehalfOfUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Action = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    EntityType = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    EntityId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Outcome = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    CorrelationId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    SourceAddress = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    Changes = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    PrevHash = table.Column<byte[]>(type: "binary(32)", nullable: true),
                    Hash = table.Column<byte[]>(type: "binary(32)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditEvents", x => x.Id);
                    table.CheckConstraint("CK_AuditEvents_ActorType", "[ActorType] IN ('User','Token','Worker','System')");
                    table.CheckConstraint("CK_AuditEvents_Changes_Json", "ISJSON([Changes]) = 1");
                    table.CheckConstraint("CK_AuditEvents_Outcome", "[Outcome] IN ('Success','Denied','Failed')");
                });

            migrationBuilder.CreateTable(
                name: "DataProtectionKeys",
                schema: "ops",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    FriendlyName = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Xml = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DataProtectionKeys", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ModelProviders",
                schema: "models",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Type = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    BaseUrl = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    CredentialSecretName = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    NetworkLocation = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    MaxDataClassification = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    RateLimits = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    ValidFromUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodStartColumn", true),
                    ValidToUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodEndColumn", true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModelProviders", x => x.Id);
                    table.CheckConstraint("CK_ModelProviders_MaxDataClassification", "[MaxDataClassification] IN ('Public','Internal','Confidential','Restricted')");
                    table.CheckConstraint("CK_ModelProviders_NetworkLocation", "[NetworkLocation] IN ('OnPrem','External')");
                    table.CheckConstraint("CK_ModelProviders_RateLimits_Json", "ISJSON([RateLimits]) = 1");
                    table.CheckConstraint("CK_ModelProviders_Type", "[Type] IN ('OpenAi','Anthropic','Gemini','Ollama','OpenAiCompatible')");
                })
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "ModelProvidersHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "models")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.CreateTable(
                name: "NetworkAllowRules",
                schema: "ops",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkerPoolId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Purpose = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    HostPattern = table.Column<string>(type: "varchar(253)", unicode: false, maxLength: 253, nullable: true),
                    Cidr = table.Column<string>(type: "varchar(49)", unicode: false, maxLength: 49, nullable: true),
                    Ports = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    ValidFromUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodStartColumn", true),
                    ValidToUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodEndColumn", true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NetworkAllowRules", x => x.Id);
                    table.CheckConstraint("CK_NetworkAllowRules_OneTarget", "([HostPattern] IS NULL AND [Cidr] IS NOT NULL) OR ([HostPattern] IS NOT NULL AND [Cidr] IS NULL)");
                    table.CheckConstraint("CK_NetworkAllowRules_Purpose", "[Purpose] IN ('Mcp','Llm')");
                })
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "NetworkAllowRulesHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "ops")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.CreateTable(
                name: "Permissions",
                schema: "iam",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Scope = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Permissions", x => x.Id);
                    table.CheckConstraint("CK_Permissions_Scope", "[Scope] IN ('Global','Project')");
                });

            migrationBuilder.CreateTable(
                name: "Roles",
                schema: "iam",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Scope = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    IsSystem = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Roles", x => x.Id);
                    table.CheckConstraint("CK_Roles_Scope", "[Scope] IN ('Global','Project')");
                });

            migrationBuilder.CreateTable(
                name: "SystemSettings",
                schema: "ops",
                columns: table => new
                {
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Value = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ValidFromUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodStartColumn", true),
                    ValidToUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodEndColumn", true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SystemSettings", x => x.Key);
                    table.CheckConstraint("CK_SystemSettings_Value_Json", "ISJSON([Value]) = 1");
                })
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "SystemSettingsHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "ops")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.CreateTable(
                name: "Teams",
                schema: "iam",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ExternalGroupId = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Teams", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Users",
                schema: "iam",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Issuer = table.Column<string>(type: "varchar(512)", unicode: false, maxLength: 512, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Subject = table.Column<string>(type: "varchar(256)", unicode: false, maxLength: 256, nullable: false, collation: "Latin1_General_100_BIN2"),
                    DisplayName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Email = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: true),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    IsServiceAccount = table.Column<bool>(type: "bit", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    LastLoginUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Users", x => x.Id);
                    table.CheckConstraint("CK_Users_Status", "[Status] IN ('Active','Disabled')");
                });

            migrationBuilder.CreateTable(
                name: "AllowedModels",
                schema: "models",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProviderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModelId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    VerifiedCapabilities = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CapabilitiesVerifiedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    ResolvedModelIdentity = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: true),
                    CapabilityOverrides = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Pricing = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    ValidFromUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodStartColumn", true),
                    ValidToUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodEndColumn", true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AllowedModels", x => x.Id);
                    table.CheckConstraint("CK_AllowedModels_CapabilityOverrides_Json", "ISJSON([CapabilityOverrides]) = 1");
                    table.CheckConstraint("CK_AllowedModels_Pricing_Json", "ISJSON([Pricing]) = 1");
                    table.CheckConstraint("CK_AllowedModels_VerifiedCapabilities_Json", "ISJSON([VerifiedCapabilities]) = 1");
                    table.ForeignKey(
                        name: "FK_AllowedModels_ModelProviders_ProviderId",
                        column: x => x.ProviderId,
                        principalSchema: "models",
                        principalTable: "ModelProviders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "AllowedModelsHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "models")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.CreateTable(
                name: "RolePermissions",
                schema: "iam",
                columns: table => new
                {
                    RoleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PermissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RolePermissions", x => new { x.RoleId, x.PermissionId });
                    table.ForeignKey(
                        name: "FK_RolePermissions_Permissions_PermissionId",
                        column: x => x.PermissionId,
                        principalSchema: "iam",
                        principalTable: "Permissions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RolePermissions_Roles_RoleId",
                        column: x => x.RoleId,
                        principalSchema: "iam",
                        principalTable: "Roles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Projects",
                schema: "workspace",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    TeamId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DataClassification = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Settings = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    ValidFromUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodStartColumn", true),
                    ValidToUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodEndColumn", true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Projects", x => x.Id);
                    table.CheckConstraint("CK_Projects_DataClassification", "[DataClassification] IN ('Public','Internal','Confidential','Restricted')");
                    table.CheckConstraint("CK_Projects_Settings_Json", "ISJSON([Settings]) = 1");
                    table.CheckConstraint("CK_Projects_Status", "[Status] IN ('Active','Archived')");
                    table.ForeignKey(
                        name: "FK_Projects_Teams_TeamId",
                        column: x => x.TeamId,
                        principalSchema: "iam",
                        principalTable: "Teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "ProjectsHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "workspace")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.CreateTable(
                name: "SecretBindings",
                schema: "registry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SecretName = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    TargetType = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    TargetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BoundHost = table.Column<string>(type: "varchar(253)", unicode: false, maxLength: 253, nullable: false),
                    BoundByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BoundUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    InvalidatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SecretBindings", x => x.Id);
                    table.CheckConstraint("CK_SecretBindings_TargetType", "[TargetType] IN ('ServerEnvironment','ModelProvider')");
                    table.ForeignKey(
                        name: "FK_SecretBindings_Users_BoundByUserId",
                        column: x => x.BoundByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TeamMembers",
                schema: "iam",
                columns: table => new
                {
                    TeamId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MembershipRole = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeamMembers", x => new { x.TeamId, x.UserId });
                    table.CheckConstraint("CK_TeamMembers_MembershipRole", "[MembershipRole] IN ('Member','Maintainer')");
                    table.ForeignKey(
                        name: "FK_TeamMembers_Teams_TeamId",
                        column: x => x.TeamId,
                        principalSchema: "iam",
                        principalTable: "Teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TeamMembers_Users_UserId",
                        column: x => x.UserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AgentProfiles",
                schema: "models",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    CurrentVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgentProfiles", x => x.Id);
                    table.CheckConstraint("CK_AgentProfiles_Status", "[Status] IN ('Active','Archived')");
                    table.ForeignKey(
                        name: "FK_AgentProfiles_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ApiTokens",
                schema: "iam",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    OwnerUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    TokenPrefix = table.Column<string>(type: "char(12)", unicode: false, nullable: false, collation: "Latin1_General_100_BIN2"),
                    TokenHash = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    Scopes = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    RevokedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    LastUsedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApiTokens", x => x.Id);
                    table.CheckConstraint("CK_ApiTokens_Kind", "[Kind] IN ('Personal','Ci')");
                    table.CheckConstraint("CK_ApiTokens_Scopes_Json", "ISJSON([Scopes]) = 1");
                    table.ForeignKey(
                        name: "FK_ApiTokens_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ApiTokens_Users_OwnerUserId",
                        column: x => x.OwnerUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "JudgeRubrics",
                schema: "models",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    CurrentVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JudgeRubrics", x => x.Id);
                    table.CheckConstraint("CK_JudgeRubrics_Status", "[Status] IN ('Active','Archived')");
                    table.ForeignKey(
                        name: "FK_JudgeRubrics_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "McpServers",
                schema: "registry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    ValidFromUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodStartColumn", true),
                    ValidToUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodEndColumn", true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_McpServers", x => x.Id);
                    table.CheckConstraint("CK_McpServers_Status", "[Status] IN ('Active','Archived')");
                    table.ForeignKey(
                        name: "FK_McpServers_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "McpServersHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "registry")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.CreateTable(
                name: "ModelConfigurations",
                schema: "models",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    CurrentVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Status = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModelConfigurations", x => x.Id);
                    table.CheckConstraint("CK_ModelConfigurations_Status", "[Status] IN ('Active','Archived')");
                    table.ForeignKey(
                        name: "FK_ModelConfigurations_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProjectEnvironments",
                schema: "workspace",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    IsProductionLike = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectEnvironments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProjectEnvironments_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RetentionPolicies",
                schema: "ops",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DataClass = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    RetainDays = table.Column<int>(type: "int", nullable: false),
                    ValidFromUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodStartColumn", true),
                    ValidToUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodEndColumn", true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RetentionPolicies", x => x.Id);
                    table.CheckConstraint("CK_RetentionPolicies_RetainDays", "[RetainDays] >= 1");
                    table.ForeignKey(
                        name: "FK_RetentionPolicies_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "RetentionPoliciesHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "ops")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.CreateTable(
                name: "RoleAssignments",
                schema: "iam",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RoleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TeamId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    GrantedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GrantedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    ValidFromUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodStartColumn", true),
                    ValidToUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodEndColumn", true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RoleAssignments", x => x.Id);
                    table.CheckConstraint("CK_RoleAssignments_OnePrincipal", "([UserId] IS NULL AND [TeamId] IS NOT NULL) OR ([UserId] IS NOT NULL AND [TeamId] IS NULL)");
                    table.ForeignKey(
                        name: "FK_RoleAssignments_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RoleAssignments_Roles_RoleId",
                        column: x => x.RoleId,
                        principalSchema: "iam",
                        principalTable: "Roles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RoleAssignments_Teams_TeamId",
                        column: x => x.TeamId,
                        principalSchema: "iam",
                        principalTable: "Teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RoleAssignments_Users_GrantedByUserId",
                        column: x => x.GrantedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RoleAssignments_Users_UserId",
                        column: x => x.UserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "RoleAssignmentsHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "iam")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.CreateTable(
                name: "Secrets",
                schema: "ops",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Scope = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Name = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Ciphertext = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    KeyId = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false),
                    RotatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Secrets", x => x.Id);
                    table.CheckConstraint("CK_Secrets_ProjectScope", "([Scope] = 'Project' AND [ProjectId] IS NOT NULL) OR ([Scope] = 'Global' AND [ProjectId] IS NULL)");
                    table.CheckConstraint("CK_Secrets_Scope", "[Scope] IN ('Global','Project')");
                    table.ForeignKey(
                        name: "FK_Secrets_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalSchema: "workspace",
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AgentProfileVersions",
                schema: "models",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgentProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionNumber = table.Column<int>(type: "int", nullable: false),
                    Content = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ContentHash = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgentProfileVersions", x => x.Id);
                    table.CheckConstraint("CK_AgentProfileVersions_Content_Json", "ISJSON([Content]) = 1");
                    table.ForeignKey(
                        name: "FK_AgentProfileVersions_AgentProfiles_AgentProfileId",
                        column: x => x.AgentProfileId,
                        principalSchema: "models",
                        principalTable: "AgentProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AgentProfileVersions_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "JudgeRubricVersions",
                schema: "models",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JudgeRubricId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionNumber = table.Column<int>(type: "int", nullable: false),
                    Content = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ContentHash = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JudgeRubricVersions", x => x.Id);
                    table.CheckConstraint("CK_JudgeRubricVersions_Content_Json", "ISJSON([Content]) = 1");
                    table.ForeignKey(
                        name: "FK_JudgeRubricVersions_JudgeRubrics_JudgeRubricId",
                        column: x => x.JudgeRubricId,
                        principalSchema: "models",
                        principalTable: "JudgeRubrics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_JudgeRubricVersions_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ModelConfigurationVersions",
                schema: "models",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModelConfigurationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AllowedModelId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionNumber = table.Column<int>(type: "int", nullable: false),
                    Content = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ContentHash = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModelConfigurationVersions", x => x.Id);
                    table.CheckConstraint("CK_ModelConfigurationVersions_Content_Json", "ISJSON([Content]) = 1");
                    table.ForeignKey(
                        name: "FK_ModelConfigurationVersions_AllowedModels_AllowedModelId",
                        column: x => x.AllowedModelId,
                        principalSchema: "models",
                        principalTable: "AllowedModels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ModelConfigurationVersions_ModelConfigurations_ModelConfigurationId",
                        column: x => x.ModelConfigurationId,
                        principalSchema: "models",
                        principalTable: "ModelConfigurations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ModelConfigurationVersions_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ServerEnvironments",
                schema: "registry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectEnvironmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Transport = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    EndpointConfig = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    AuthConfig = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    WorkerPoolId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DataClassification = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    MaxParallelItems = table.Column<int>(type: "int", nullable: false),
                    DefaultToolAction = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    ValidFromUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodStartColumn", true),
                    ValidToUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodEndColumn", true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServerEnvironments", x => x.Id);
                    table.CheckConstraint("CK_ServerEnvironments_AuthConfig_Json", "ISJSON([AuthConfig]) = 1");
                    table.CheckConstraint("CK_ServerEnvironments_DataClassification", "[DataClassification] IN ('Public','Internal','Confidential','Restricted')");
                    table.CheckConstraint("CK_ServerEnvironments_DefaultToolAction", "[DefaultToolAction] IN ('Allow','Stub','Block')");
                    table.CheckConstraint("CK_ServerEnvironments_EndpointConfig_Json", "ISJSON([EndpointConfig]) = 1");
                    table.CheckConstraint("CK_ServerEnvironments_MaxParallelItems", "[MaxParallelItems] BETWEEN 1 AND 64");
                    table.CheckConstraint("CK_ServerEnvironments_Transport", "[Transport] IN ('Stdio','StreamableHttp','LegacySse')");
                    table.ForeignKey(
                        name: "FK_ServerEnvironments_McpServers_ServerId",
                        column: x => x.ServerId,
                        principalSchema: "registry",
                        principalTable: "McpServers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ServerEnvironments_ProjectEnvironments_ProjectEnvironmentId",
                        column: x => x.ProjectEnvironmentId,
                        principalSchema: "workspace",
                        principalTable: "ProjectEnvironments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "ServerEnvironmentsHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "registry")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.CreateTable(
                name: "ToolPolicies",
                schema: "registry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServerEnvironmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ToolName = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Classification = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Action = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    BlockInvalidArguments = table.Column<bool>(type: "bit", nullable: false),
                    ConfirmedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ConfirmedUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    ValidFromUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodStartColumn", true),
                    ValidToUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                        .Annotation("SqlServer:TemporalIsPeriodEndColumn", true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ToolPolicies", x => x.Id);
                    table.CheckConstraint("CK_ToolPolicies_Action", "[Action] IN ('Allow','Stub','Block')");
                    table.CheckConstraint("CK_ToolPolicies_Classification", "[Classification] IN ('ReadOnly','Mutating','Destructive','Unknown')");
                    table.ForeignKey(
                        name: "FK_ToolPolicies_ServerEnvironments_ServerEnvironmentId",
                        column: x => x.ServerEnvironmentId,
                        principalSchema: "registry",
                        principalTable: "ServerEnvironments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ToolPolicies_Users_ConfirmedByUserId",
                        column: x => x.ConfirmedByUserId,
                        principalSchema: "iam",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "ToolPoliciesHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "registry")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.InsertData(
                schema: "iam",
                table: "Permissions",
                columns: new[] { "Id", "Key", "Scope" },
                values: new object[,]
                {
                    { new Guid("036f3b46-6702-9354-90fa-9af9cc26a0a1"), "servers.manage", "Project" },
                    { new Guid("13d878cd-76fb-255e-b9ee-6614d5f08b11"), "judge.calibrate", "Project" },
                    { new Guid("182d5862-0cee-9c52-b584-c06a7d4ff994"), "results.read", "Project" },
                    { new Guid("1c5dc9a2-f7a9-4254-ba63-633357eddcd6"), "discovery.run", "Project" },
                    { new Guid("1e3da891-43e3-275b-ae59-10509ed3dc64"), "results.read-raw", "Project" },
                    { new Guid("2a2f0cbe-8307-1e5e-82e7-663b56ef6aba"), "gates.manage", "Project" },
                    { new Guid("2a49cbcf-0e50-7658-a8f7-e50e49e86a0e"), "servers.read", "Project" },
                    { new Guid("2b032d69-c102-7959-9966-a3a4ca97c0f4"), "secrets.bind", "Project" },
                    { new Guid("34ae8058-39a5-c45e-9513-edb390377969"), "baselines.promote", "Project" },
                    { new Guid("3a0013e8-2939-135f-b0dd-f824d45a6218"), "release.assess", "Project" },
                    { new Guid("3d06946b-1ab5-e254-9aca-712e642139d2"), "scenarios.approve", "Project" },
                    { new Guid("544eff4b-92a4-035c-aaf9-4baa75daba4e"), "executions.cancel", "Project" },
                    { new Guid("5c72b387-b0d4-3a57-a53b-a9c528b01328"), "users.manage", "Global" },
                    { new Guid("5e138ae7-4701-c956-8d81-e063b1e31d95"), "members.manage", "Project" },
                    { new Guid("72f2f267-c128-995c-bf6a-4e3ca53b35d8"), "datasets.publish", "Project" },
                    { new Guid("73a13c7e-6d91-ba51-88db-724930b10032"), "scenarios.edit", "Project" },
                    { new Guid("7b154471-770c-d452-a774-dd31223ab2d8"), "scenarios.read", "Project" },
                    { new Guid("82dcc152-5f51-4953-a295-a695c87faf24"), "datasets.manage", "Project" },
                    { new Guid("8e7335a2-c84b-7551-a031-2f86fe9c1a9f"), "executions.run-live-mutating", "Project" },
                    { new Guid("8e9010ca-c664-f153-99c6-52d829e074d2"), "retention.manage", "Global" },
                    { new Guid("94f7933f-a76b-3b5d-a1b6-8bbdc3353fca"), "settings.manage", "Global" },
                    { new Guid("9e1a6676-b138-b05f-a94e-e3787a173aa0"), "project.read", "Project" },
                    { new Guid("a0bbf042-0835-5456-a8d5-fa66b1cd9f78"), "scenarios.submit", "Project" },
                    { new Guid("a52e68c0-9b7a-3d5c-a889-4987a5eea16c"), "providers.manage", "Global" },
                    { new Guid("a7da8e0f-4215-7553-9e74-90dc5dfca19e"), "scenarios.deprecate", "Project" },
                    { new Guid("c131e6f5-e807-3258-a47c-cf316965c787"), "results.triage", "Project" },
                    { new Guid("cecb1589-da41-a55f-ac97-e8c9f0a70e72"), "teams.manage", "Global" },
                    { new Guid("d343391b-af26-0958-a5c0-adc5d9c9acf6"), "project.manage", "Project" },
                    { new Guid("d97b6440-a781-3056-8de4-7cb69a85573b"), "toolpolicy.manage", "Project" },
                    { new Guid("e114d971-a814-1a5e-9c62-578562440e19"), "scenarios.generate", "Project" },
                    { new Guid("ebf83d60-73bb-4b57-93fc-fa4f689d905c"), "executions.run", "Project" },
                    { new Guid("eeccbf80-221c-c65a-8852-7ce172afbd68"), "workers.manage", "Global" },
                    { new Guid("f2aa7232-7c05-715c-8f2a-32a0ace45463"), "platform.admin", "Global" },
                    { new Guid("f44b96fa-7525-8a54-8aeb-0718ff97ed8c"), "audit.read", "Global" },
                    { new Guid("f906e25b-76c1-4b57-9ec4-3781c5730a4e"), "network.manage", "Global" },
                    { new Guid("fbfdd107-0360-2d5f-b525-4974d3f73344"), "export.data", "Project" }
                });

            migrationBuilder.InsertData(
                schema: "iam",
                table: "Roles",
                columns: new[] { "Id", "IsSystem", "Key", "Name", "Scope" },
                values: new object[,]
                {
                    { new Guid("19262c1e-04c0-425a-9792-1f97900335f9"), true, "developer", "Developer", "Project" },
                    { new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a"), true, "qa-lead", "QA Lead", "Project" },
                    { new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913"), true, "project-owner", "Project Owner", "Project" },
                    { new Guid("69b528dd-e248-d150-8f9d-1873ed76e1a9"), true, "tester", "Tester", "Project" },
                    { new Guid("7a971292-cc49-b45a-b448-6a3e3d6e70df"), true, "platform-admin", "Platform Admin", "Global" },
                    { new Guid("809ebb1c-0c2a-3256-8efc-e96131a60c31"), true, "viewer", "Viewer", "Project" },
                    { new Guid("c4ceafe3-1406-7e52-87cd-cbfc8e047245"), true, "auditor", "Auditor", "Global" },
                    { new Guid("ef461960-fcf4-f952-b319-e54030567519"), true, "ci-service", "CI Service", "Project" }
                });

            migrationBuilder.InsertData(
                schema: "iam",
                table: "RolePermissions",
                columns: new[] { "PermissionId", "RoleId" },
                values: new object[,]
                {
                    { new Guid("036f3b46-6702-9354-90fa-9af9cc26a0a1"), new Guid("19262c1e-04c0-425a-9792-1f97900335f9") },
                    { new Guid("13d878cd-76fb-255e-b9ee-6614d5f08b11"), new Guid("19262c1e-04c0-425a-9792-1f97900335f9") },
                    { new Guid("182d5862-0cee-9c52-b584-c06a7d4ff994"), new Guid("19262c1e-04c0-425a-9792-1f97900335f9") },
                    { new Guid("1c5dc9a2-f7a9-4254-ba63-633357eddcd6"), new Guid("19262c1e-04c0-425a-9792-1f97900335f9") },
                    { new Guid("1e3da891-43e3-275b-ae59-10509ed3dc64"), new Guid("19262c1e-04c0-425a-9792-1f97900335f9") },
                    { new Guid("2a49cbcf-0e50-7658-a8f7-e50e49e86a0e"), new Guid("19262c1e-04c0-425a-9792-1f97900335f9") },
                    { new Guid("544eff4b-92a4-035c-aaf9-4baa75daba4e"), new Guid("19262c1e-04c0-425a-9792-1f97900335f9") },
                    { new Guid("73a13c7e-6d91-ba51-88db-724930b10032"), new Guid("19262c1e-04c0-425a-9792-1f97900335f9") },
                    { new Guid("7b154471-770c-d452-a774-dd31223ab2d8"), new Guid("19262c1e-04c0-425a-9792-1f97900335f9") },
                    { new Guid("9e1a6676-b138-b05f-a94e-e3787a173aa0"), new Guid("19262c1e-04c0-425a-9792-1f97900335f9") },
                    { new Guid("a0bbf042-0835-5456-a8d5-fa66b1cd9f78"), new Guid("19262c1e-04c0-425a-9792-1f97900335f9") },
                    { new Guid("c131e6f5-e807-3258-a47c-cf316965c787"), new Guid("19262c1e-04c0-425a-9792-1f97900335f9") },
                    { new Guid("e114d971-a814-1a5e-9c62-578562440e19"), new Guid("19262c1e-04c0-425a-9792-1f97900335f9") },
                    { new Guid("ebf83d60-73bb-4b57-93fc-fa4f689d905c"), new Guid("19262c1e-04c0-425a-9792-1f97900335f9") },
                    { new Guid("fbfdd107-0360-2d5f-b525-4974d3f73344"), new Guid("19262c1e-04c0-425a-9792-1f97900335f9") },
                    { new Guid("13d878cd-76fb-255e-b9ee-6614d5f08b11"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("182d5862-0cee-9c52-b584-c06a7d4ff994"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("1e3da891-43e3-275b-ae59-10509ed3dc64"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("2a2f0cbe-8307-1e5e-82e7-663b56ef6aba"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("2a49cbcf-0e50-7658-a8f7-e50e49e86a0e"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("34ae8058-39a5-c45e-9513-edb390377969"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("3a0013e8-2939-135f-b0dd-f824d45a6218"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("3d06946b-1ab5-e254-9aca-712e642139d2"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("544eff4b-92a4-035c-aaf9-4baa75daba4e"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("72f2f267-c128-995c-bf6a-4e3ca53b35d8"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("73a13c7e-6d91-ba51-88db-724930b10032"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("7b154471-770c-d452-a774-dd31223ab2d8"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("82dcc152-5f51-4953-a295-a695c87faf24"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("9e1a6676-b138-b05f-a94e-e3787a173aa0"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("a0bbf042-0835-5456-a8d5-fa66b1cd9f78"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("a7da8e0f-4215-7553-9e74-90dc5dfca19e"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("c131e6f5-e807-3258-a47c-cf316965c787"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("e114d971-a814-1a5e-9c62-578562440e19"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("ebf83d60-73bb-4b57-93fc-fa4f689d905c"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("fbfdd107-0360-2d5f-b525-4974d3f73344"), new Guid("2aa70f2c-25ac-c75f-9ee4-4aaabb05553a") },
                    { new Guid("036f3b46-6702-9354-90fa-9af9cc26a0a1"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("13d878cd-76fb-255e-b9ee-6614d5f08b11"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("182d5862-0cee-9c52-b584-c06a7d4ff994"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("1c5dc9a2-f7a9-4254-ba63-633357eddcd6"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("1e3da891-43e3-275b-ae59-10509ed3dc64"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("2a2f0cbe-8307-1e5e-82e7-663b56ef6aba"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("2a49cbcf-0e50-7658-a8f7-e50e49e86a0e"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("2b032d69-c102-7959-9966-a3a4ca97c0f4"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("34ae8058-39a5-c45e-9513-edb390377969"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("3a0013e8-2939-135f-b0dd-f824d45a6218"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("3d06946b-1ab5-e254-9aca-712e642139d2"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("544eff4b-92a4-035c-aaf9-4baa75daba4e"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("5e138ae7-4701-c956-8d81-e063b1e31d95"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("72f2f267-c128-995c-bf6a-4e3ca53b35d8"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("73a13c7e-6d91-ba51-88db-724930b10032"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("7b154471-770c-d452-a774-dd31223ab2d8"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("82dcc152-5f51-4953-a295-a695c87faf24"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("8e7335a2-c84b-7551-a031-2f86fe9c1a9f"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("9e1a6676-b138-b05f-a94e-e3787a173aa0"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("a0bbf042-0835-5456-a8d5-fa66b1cd9f78"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("a7da8e0f-4215-7553-9e74-90dc5dfca19e"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("c131e6f5-e807-3258-a47c-cf316965c787"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("d343391b-af26-0958-a5c0-adc5d9c9acf6"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("d97b6440-a781-3056-8de4-7cb69a85573b"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("e114d971-a814-1a5e-9c62-578562440e19"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("ebf83d60-73bb-4b57-93fc-fa4f689d905c"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("fbfdd107-0360-2d5f-b525-4974d3f73344"), new Guid("2c8fef8b-ceb9-1e57-a203-a73beb387913") },
                    { new Guid("13d878cd-76fb-255e-b9ee-6614d5f08b11"), new Guid("69b528dd-e248-d150-8f9d-1873ed76e1a9") },
                    { new Guid("182d5862-0cee-9c52-b584-c06a7d4ff994"), new Guid("69b528dd-e248-d150-8f9d-1873ed76e1a9") },
                    { new Guid("2a49cbcf-0e50-7658-a8f7-e50e49e86a0e"), new Guid("69b528dd-e248-d150-8f9d-1873ed76e1a9") },
                    { new Guid("3d06946b-1ab5-e254-9aca-712e642139d2"), new Guid("69b528dd-e248-d150-8f9d-1873ed76e1a9") },
                    { new Guid("544eff4b-92a4-035c-aaf9-4baa75daba4e"), new Guid("69b528dd-e248-d150-8f9d-1873ed76e1a9") },
                    { new Guid("73a13c7e-6d91-ba51-88db-724930b10032"), new Guid("69b528dd-e248-d150-8f9d-1873ed76e1a9") },
                    { new Guid("7b154471-770c-d452-a774-dd31223ab2d8"), new Guid("69b528dd-e248-d150-8f9d-1873ed76e1a9") },
                    { new Guid("82dcc152-5f51-4953-a295-a695c87faf24"), new Guid("69b528dd-e248-d150-8f9d-1873ed76e1a9") },
                    { new Guid("9e1a6676-b138-b05f-a94e-e3787a173aa0"), new Guid("69b528dd-e248-d150-8f9d-1873ed76e1a9") },
                    { new Guid("a0bbf042-0835-5456-a8d5-fa66b1cd9f78"), new Guid("69b528dd-e248-d150-8f9d-1873ed76e1a9") },
                    { new Guid("c131e6f5-e807-3258-a47c-cf316965c787"), new Guid("69b528dd-e248-d150-8f9d-1873ed76e1a9") },
                    { new Guid("e114d971-a814-1a5e-9c62-578562440e19"), new Guid("69b528dd-e248-d150-8f9d-1873ed76e1a9") },
                    { new Guid("ebf83d60-73bb-4b57-93fc-fa4f689d905c"), new Guid("69b528dd-e248-d150-8f9d-1873ed76e1a9") },
                    { new Guid("fbfdd107-0360-2d5f-b525-4974d3f73344"), new Guid("69b528dd-e248-d150-8f9d-1873ed76e1a9") },
                    { new Guid("5c72b387-b0d4-3a57-a53b-a9c528b01328"), new Guid("7a971292-cc49-b45a-b448-6a3e3d6e70df") },
                    { new Guid("8e9010ca-c664-f153-99c6-52d829e074d2"), new Guid("7a971292-cc49-b45a-b448-6a3e3d6e70df") },
                    { new Guid("94f7933f-a76b-3b5d-a1b6-8bbdc3353fca"), new Guid("7a971292-cc49-b45a-b448-6a3e3d6e70df") },
                    { new Guid("a52e68c0-9b7a-3d5c-a889-4987a5eea16c"), new Guid("7a971292-cc49-b45a-b448-6a3e3d6e70df") },
                    { new Guid("cecb1589-da41-a55f-ac97-e8c9f0a70e72"), new Guid("7a971292-cc49-b45a-b448-6a3e3d6e70df") },
                    { new Guid("eeccbf80-221c-c65a-8852-7ce172afbd68"), new Guid("7a971292-cc49-b45a-b448-6a3e3d6e70df") },
                    { new Guid("f2aa7232-7c05-715c-8f2a-32a0ace45463"), new Guid("7a971292-cc49-b45a-b448-6a3e3d6e70df") },
                    { new Guid("f44b96fa-7525-8a54-8aeb-0718ff97ed8c"), new Guid("7a971292-cc49-b45a-b448-6a3e3d6e70df") },
                    { new Guid("f906e25b-76c1-4b57-9ec4-3781c5730a4e"), new Guid("7a971292-cc49-b45a-b448-6a3e3d6e70df") },
                    { new Guid("182d5862-0cee-9c52-b584-c06a7d4ff994"), new Guid("809ebb1c-0c2a-3256-8efc-e96131a60c31") },
                    { new Guid("2a49cbcf-0e50-7658-a8f7-e50e49e86a0e"), new Guid("809ebb1c-0c2a-3256-8efc-e96131a60c31") },
                    { new Guid("7b154471-770c-d452-a774-dd31223ab2d8"), new Guid("809ebb1c-0c2a-3256-8efc-e96131a60c31") },
                    { new Guid("9e1a6676-b138-b05f-a94e-e3787a173aa0"), new Guid("809ebb1c-0c2a-3256-8efc-e96131a60c31") },
                    { new Guid("f44b96fa-7525-8a54-8aeb-0718ff97ed8c"), new Guid("c4ceafe3-1406-7e52-87cd-cbfc8e047245") },
                    { new Guid("182d5862-0cee-9c52-b584-c06a7d4ff994"), new Guid("ef461960-fcf4-f952-b319-e54030567519") },
                    { new Guid("2a49cbcf-0e50-7658-a8f7-e50e49e86a0e"), new Guid("ef461960-fcf4-f952-b319-e54030567519") },
                    { new Guid("7b154471-770c-d452-a774-dd31223ab2d8"), new Guid("ef461960-fcf4-f952-b319-e54030567519") },
                    { new Guid("9e1a6676-b138-b05f-a94e-e3787a173aa0"), new Guid("ef461960-fcf4-f952-b319-e54030567519") },
                    { new Guid("ebf83d60-73bb-4b57-93fc-fa4f689d905c"), new Guid("ef461960-fcf4-f952-b319-e54030567519") },
                    { new Guid("fbfdd107-0360-2d5f-b525-4974d3f73344"), new Guid("ef461960-fcf4-f952-b319-e54030567519") }
                });

            migrationBuilder.CreateIndex(
                name: "IX_AgentProfiles_ProjectId_Key",
                schema: "models",
                table: "AgentProfiles",
                columns: new[] { "ProjectId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AgentProfileVersions_AgentProfileId_VersionNumber",
                schema: "models",
                table: "AgentProfileVersions",
                columns: new[] { "AgentProfileId", "VersionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AgentProfileVersions_CreatedByUserId",
                schema: "models",
                table: "AgentProfileVersions",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_AllowedModels_ProviderId_ModelId",
                schema: "models",
                table: "AllowedModels",
                columns: new[] { "ProviderId", "ModelId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ApiTokens_OwnerUserId",
                schema: "iam",
                table: "ApiTokens",
                column: "OwnerUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ApiTokens_ProjectId",
                schema: "iam",
                table: "ApiTokens",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_ApiTokens_TokenPrefix",
                schema: "iam",
                table: "ApiTokens",
                column: "TokenPrefix",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvents_Action_OccurredUtc",
                schema: "audit",
                table: "AuditEvents",
                columns: new[] { "Action", "OccurredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvents_ActorId_OccurredUtc",
                schema: "audit",
                table: "AuditEvents",
                columns: new[] { "ActorId", "OccurredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvents_EntityType_EntityId_OccurredUtc",
                schema: "audit",
                table: "AuditEvents",
                columns: new[] { "EntityType", "EntityId", "OccurredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvents_ProjectId_OccurredUtc",
                schema: "audit",
                table: "AuditEvents",
                columns: new[] { "ProjectId", "OccurredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_JudgeRubrics_ProjectId_Key",
                schema: "models",
                table: "JudgeRubrics",
                columns: new[] { "ProjectId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JudgeRubricVersions_CreatedByUserId",
                schema: "models",
                table: "JudgeRubricVersions",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_JudgeRubricVersions_JudgeRubricId_VersionNumber",
                schema: "models",
                table: "JudgeRubricVersions",
                columns: new[] { "JudgeRubricId", "VersionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_McpServers_ProjectId_Key",
                schema: "registry",
                table: "McpServers",
                columns: new[] { "ProjectId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ModelConfigurations_ProjectId_Key",
                schema: "models",
                table: "ModelConfigurations",
                columns: new[] { "ProjectId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ModelConfigurationVersions_AllowedModelId",
                schema: "models",
                table: "ModelConfigurationVersions",
                column: "AllowedModelId");

            migrationBuilder.CreateIndex(
                name: "IX_ModelConfigurationVersions_CreatedByUserId",
                schema: "models",
                table: "ModelConfigurationVersions",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ModelConfigurationVersions_ModelConfigurationId_VersionNumber",
                schema: "models",
                table: "ModelConfigurationVersions",
                columns: new[] { "ModelConfigurationId", "VersionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ModelProviders_Key",
                schema: "models",
                table: "ModelProviders",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Permissions_Key",
                schema: "iam",
                table: "Permissions",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectEnvironments_ProjectId_Key",
                schema: "workspace",
                table: "ProjectEnvironments",
                columns: new[] { "ProjectId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Projects_Key",
                schema: "workspace",
                table: "Projects",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Projects_TeamId",
                schema: "workspace",
                table: "Projects",
                column: "TeamId");

            migrationBuilder.CreateIndex(
                name: "IX_RetentionPolicies_ProjectId_DataClass",
                schema: "ops",
                table: "RetentionPolicies",
                columns: new[] { "ProjectId", "DataClass" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RoleAssignments_GrantedByUserId",
                schema: "iam",
                table: "RoleAssignments",
                column: "GrantedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_RoleAssignments_ProjectId",
                schema: "iam",
                table: "RoleAssignments",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_RoleAssignments_RoleId_UserId_TeamId_ProjectId",
                schema: "iam",
                table: "RoleAssignments",
                columns: new[] { "RoleId", "UserId", "TeamId", "ProjectId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RoleAssignments_TeamId_ProjectId",
                schema: "iam",
                table: "RoleAssignments",
                columns: new[] { "TeamId", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_RoleAssignments_UserId_ProjectId",
                schema: "iam",
                table: "RoleAssignments",
                columns: new[] { "UserId", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_RolePermissions_PermissionId",
                schema: "iam",
                table: "RolePermissions",
                column: "PermissionId");

            migrationBuilder.CreateIndex(
                name: "IX_Roles_Key",
                schema: "iam",
                table: "Roles",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SecretBindings_BoundByUserId",
                schema: "registry",
                table: "SecretBindings",
                column: "BoundByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_SecretBindings_SecretName_TargetType_TargetId",
                schema: "registry",
                table: "SecretBindings",
                columns: new[] { "SecretName", "TargetType", "TargetId" },
                unique: true,
                filter: "[InvalidatedUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Secrets_ProjectId",
                schema: "ops",
                table: "Secrets",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_Secrets_Scope_ProjectId_Name",
                schema: "ops",
                table: "Secrets",
                columns: new[] { "Scope", "ProjectId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ServerEnvironments_ProjectEnvironmentId",
                schema: "registry",
                table: "ServerEnvironments",
                column: "ProjectEnvironmentId");

            migrationBuilder.CreateIndex(
                name: "IX_ServerEnvironments_ServerId_ProjectEnvironmentId",
                schema: "registry",
                table: "ServerEnvironments",
                columns: new[] { "ServerId", "ProjectEnvironmentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TeamMembers_UserId",
                schema: "iam",
                table: "TeamMembers",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_Teams_ExternalGroupId",
                schema: "iam",
                table: "Teams",
                column: "ExternalGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_Teams_Key",
                schema: "iam",
                table: "Teams",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ToolPolicies_ConfirmedByUserId",
                schema: "registry",
                table: "ToolPolicies",
                column: "ConfirmedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ToolPolicies_ServerEnvironmentId_ToolName",
                schema: "registry",
                table: "ToolPolicies",
                columns: new[] { "ServerEnvironmentId", "ToolName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Users_Issuer_Subject",
                schema: "iam",
                table: "Users",
                columns: new[] { "Issuer", "Subject" },
                unique: true);

            // Evidence immutability (DATABASE-DESIGN §1.4, §7). Wrapped in EXEC so the idempotent script stays valid (spike S3).
            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER [models].[TR_ModelConfigurationVersions_Immutable] ON [models].[ModelConfigurationVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM deleted) THROW 51000, ''models.ModelConfigurationVersions rows are immutable: create a new version instead.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER [models].[TR_AgentProfileVersions_Immutable] ON [models].[AgentProfileVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM deleted) THROW 51000, ''models.AgentProfileVersions rows are immutable: create a new version instead.'', 1; END')");
            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER [models].[TR_JudgeRubricVersions_Immutable] ON [models].[JudgeRubricVersions] AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM deleted) THROW 51000, ''models.JudgeRubricVersions rows are immutable: create a new version instead.'', 1; END')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [models].[TR_ModelConfigurationVersions_Immutable]");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [models].[TR_AgentProfileVersions_Immutable]");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [models].[TR_JudgeRubricVersions_Immutable]");

            migrationBuilder.DropTable(
                name: "AgentProfileVersions",
                schema: "models");

            migrationBuilder.DropTable(
                name: "ApiTokens",
                schema: "iam");

            migrationBuilder.DropTable(
                name: "AuditEvents",
                schema: "audit");

            migrationBuilder.DropTable(
                name: "DataProtectionKeys",
                schema: "ops");

            migrationBuilder.DropTable(
                name: "JudgeRubricVersions",
                schema: "models");

            migrationBuilder.DropTable(
                name: "ModelConfigurationVersions",
                schema: "models");

            migrationBuilder.DropTable(
                name: "NetworkAllowRules",
                schema: "ops")
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "NetworkAllowRulesHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "ops")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.DropTable(
                name: "RetentionPolicies",
                schema: "ops")
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "RetentionPoliciesHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "ops")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.DropTable(
                name: "RoleAssignments",
                schema: "iam")
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "RoleAssignmentsHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "iam")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.DropTable(
                name: "RolePermissions",
                schema: "iam");

            migrationBuilder.DropTable(
                name: "SecretBindings",
                schema: "registry");

            migrationBuilder.DropTable(
                name: "Secrets",
                schema: "ops");

            migrationBuilder.DropTable(
                name: "SystemSettings",
                schema: "ops")
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "SystemSettingsHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "ops")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.DropTable(
                name: "TeamMembers",
                schema: "iam");

            migrationBuilder.DropTable(
                name: "ToolPolicies",
                schema: "registry")
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "ToolPoliciesHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "registry")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.DropTable(
                name: "AgentProfiles",
                schema: "models");

            migrationBuilder.DropTable(
                name: "JudgeRubrics",
                schema: "models");

            migrationBuilder.DropTable(
                name: "AllowedModels",
                schema: "models")
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "AllowedModelsHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "models")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.DropTable(
                name: "ModelConfigurations",
                schema: "models");

            migrationBuilder.DropTable(
                name: "Permissions",
                schema: "iam");

            migrationBuilder.DropTable(
                name: "Roles",
                schema: "iam");

            migrationBuilder.DropTable(
                name: "ServerEnvironments",
                schema: "registry")
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "ServerEnvironmentsHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "registry")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.DropTable(
                name: "Users",
                schema: "iam");

            migrationBuilder.DropTable(
                name: "ModelProviders",
                schema: "models")
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "ModelProvidersHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "models")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.DropTable(
                name: "McpServers",
                schema: "registry")
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "McpServersHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "registry")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.DropTable(
                name: "ProjectEnvironments",
                schema: "workspace");

            migrationBuilder.DropTable(
                name: "Projects",
                schema: "workspace")
                .Annotation("SqlServer:IsTemporal", true)
                .Annotation("SqlServer:TemporalHistoryTableName", "ProjectsHistory")
                .Annotation("SqlServer:TemporalHistoryTableSchema", "workspace")
                .Annotation("SqlServer:TemporalPeriodEndColumnName", "ValidToUtc")
                .Annotation("SqlServer:TemporalPeriodStartColumnName", "ValidFromUtc");

            migrationBuilder.DropTable(
                name: "Teams",
                schema: "iam");
        }
    }
}
