using McpSentinel.Domain.Common;
using McpSentinel.Domain.Iam;
using McpSentinel.Domain.Models;
using McpSentinel.Domain.Registry;
using McpSentinel.Domain.Workspace;
using McpSentinel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace McpSentinel.Infrastructure.Tests;

/// <summary>Migrations (DATABASE-DESIGN §11) and the database-side invariants (§1.4) on SQL Server 2022.</summary>
public sealed class MigrationTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SentinelDbContext Db(string cs) => new(SentinelDatabase.Options(cs));

    [Fact]
    public void The_model_has_no_changes_missing_from_the_migrations()
    {
        using var db = new SentinelDbContext(SentinelDatabase.Options("Server=unused;Database=unused"));
        Assert.False(db.Database.HasPendingModelChanges(), "Run `dotnet ef migrations add` — the model and the migrations differ.");
    }

    [Fact]
    public async Task The_idempotent_script_applies_twice_to_an_empty_database()
    {
        // Spike S3 rule 3: production gets the idempotent script; it must survive being applied again.
        var cs = await sql.CreateDatabaseAsync(Ct);
        await using var db = Db(cs);
        var script = db.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
        await Sql.RunScriptAsync(cs, script, Ct);
        await Sql.RunScriptAsync(cs, script, Ct);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(Ct));
    }

    [Fact]
    public async Task Database_triggers_and_temporal_tables_match_the_model()
    {
        var cs = await sql.CreateMigratedDatabaseAsync(Ct);
        await using var db = Db(cs);

        // Spike S3 rule 2: an undeclared trigger breaks every EF insert (error 334).
        var modelTriggers = db.Model.GetEntityTypes().SelectMany(e => e.GetDeclaredTriggers()).Select(t => t.GetDatabaseName()).OfType<string>().Order().ToList();
        var dbTriggers = await Sql.StringsAsync(cs, "SELECT name FROM sys.triggers WHERE parent_class = 1 ORDER BY name", Ct);
        Assert.Equal(modelTriggers, dbTriggers);
        Assert.Equal(8, dbTriggers.Count);

        var modelTemporal = db.Model.GetEntityTypes().Where(e => e.IsTemporal()).Select(e => $"{e.GetSchema()}.{e.GetTableName()}").Order(StringComparer.Ordinal).ToList();
        var dbTemporal = await Sql.StringsAsync(cs, "SELECT SCHEMA_NAME(schema_id) + '.' + name FROM sys.tables WHERE temporal_type = 2", Ct);
        Assert.Equal(modelTemporal, dbTemporal.Order(StringComparer.Ordinal));
        Assert.Contains("workspace.Projects", dbTemporal);

        Assert.Equal(true, await Sql.ScalarAsync(cs, "SELECT is_read_committed_snapshot_on FROM sys.databases WHERE name = DB_NAME()", Ct));
        Assert.Equal("nvarchar", await Sql.ScalarAsync(cs,
            "SELECT TYPE_NAME(system_type_id) FROM sys.columns WHERE object_id = OBJECT_ID('workspace.Projects') AND name = 'Settings'", Ct));   // OQ-01 baseline
    }

    [Fact]
    public async Task The_permission_model_is_seeded_exactly_as_the_catalogue()
    {
        var cs = await sql.CreateMigratedDatabaseAsync(Ct);
        await using var db = Db(cs);
        Assert.Equal(PermissionCatalog.GlobalPermissions.Length + PermissionCatalog.ProjectPermissions.Length, await db.Permissions.CountAsync(Ct));
        var pairs = await (from rp in db.RolePermissions
                           join r in db.Roles on rp.RoleId equals r.Id
                           join p in db.Permissions on rp.PermissionId equals p.Id
                           select r.Key + ":" + p.Key).ToListAsync(Ct);
        var expected = PermissionCatalog.Roles.SelectMany(r => r.Value.Permissions.Distinct().Select(p => r.Key + ":" + p));
        Assert.Equal(expected.Order(StringComparer.Ordinal), pairs.Order(StringComparer.Ordinal));
        Assert.Contains("tester:scenarios.approve", pairs);                               // SECURITY §4.2: Testers approve (four-eyes)
        Assert.DoesNotContain("developer:secrets.bind", pairs);                            // only the Project Owner binds secrets
        Assert.DoesNotContain(pairs, p => p.StartsWith("platform-admin:project.", StringComparison.Ordinal));   // no implicit project access
    }

    [Fact]
    public async Task Constraints_reject_what_the_domain_would_never_write()
    {
        var cs = await sql.CreateMigratedDatabaseAsync(Ct);
        const int checkViolation = 547, duplicateKey = 2601;
        var team = Guid.NewGuid();
        Assert.Equal(0, await Sql.ErrorOfAsync(cs, $"INSERT iam.Teams (Id, [Key], Name) VALUES ('{team}', 'team-a', N'Team A')", Ct));
        Assert.Equal(checkViolation, await Sql.ErrorOfAsync(cs,
            $"INSERT workspace.Projects (Id, [Key], Name, TeamId, DataClassification, Settings, Status) VALUES (NEWID(), 'p-1', N'P', '{team}', 'Secret', N'{{}}', 'Active')", Ct));   // enum CHECK
        Assert.Equal(checkViolation, await Sql.ErrorOfAsync(cs,
            $"INSERT workspace.Projects (Id, [Key], Name, TeamId, DataClassification, Settings, Status) VALUES (NEWID(), 'p-2', N'P', '{team}', 'Internal', N'not json', 'Active')", Ct));   // ISJSON
        Assert.Equal(0, await Sql.ErrorOfAsync(cs,
            $"INSERT workspace.Projects (Id, [Key], Name, TeamId, DataClassification, Settings, Status) VALUES (NEWID(), 'P-3', N'P', '{team}', 'Internal', N'{{}}', 'Active')", Ct));
        Assert.Equal(duplicateKey, await Sql.ErrorOfAsync(cs,
            $"INSERT workspace.Projects (Id, [Key], Name, TeamId, DataClassification, Settings, Status) VALUES (NEWID(), 'P-3', N'P', '{team}', 'Internal', N'{{}}', 'Active')", Ct));
        // Binary collation: 'P-3' and 'p-3' are different keys (no case folding, no Turkish I surprises).
        Assert.Equal(0, await Sql.ErrorOfAsync(cs,
            $"INSERT workspace.Projects (Id, [Key], Name, TeamId, DataClassification, Settings, Status) VALUES (NEWID(), 'p-3', N'P', '{team}', 'Internal', N'{{}}', 'Active')", Ct));

        var user = Guid.NewGuid();
        await Sql.ErrorOfAsync(cs, $"INSERT iam.Users (Id, Issuer, Subject, DisplayName, Status, IsServiceAccount, CreatedUtc) VALUES ('{user}', 'iss', 'sub', N'U', 'Active', 0, SYSUTCDATETIME())", Ct);
        var viewer = PermissionCatalog.StableId("role:viewer");
        Assert.Equal(checkViolation, await Sql.ErrorOfAsync(cs,
            $"INSERT iam.RoleAssignments (Id, RoleId, UserId, TeamId, GrantedByUserId, GrantedUtc) VALUES (NEWID(), '{viewer}', '{user}', '{team}', '{user}', SYSUTCDATETIME())", Ct));   // one principal
        var auditor = PermissionCatalog.StableId("role:auditor");
        var grant = $"INSERT iam.RoleAssignments (Id, RoleId, UserId, GrantedByUserId, GrantedUtc) VALUES (NEWID(), '{auditor}', '{user}', '{user}', SYSUTCDATETIME())";
        Assert.Equal(0, await Sql.ErrorOfAsync(cs, grant, Ct));
        Assert.Equal(duplicateKey, await Sql.ErrorOfAsync(cs, grant, Ct));                // NULL project/team compare equal: granted once

        var binding = $"INSERT registry.SecretBindings (Id, SecretName, TargetType, TargetId, BoundHost, BoundByUserId, BoundUtc, InvalidatedUtc) VALUES (NEWID(), N'tok', 'ServerEnvironment', '{team}', 'api.example', '{user}', SYSUTCDATETIME(), ";
        Assert.Equal(0, await Sql.ErrorOfAsync(cs, binding + "SYSUTCDATETIME())", Ct));      // invalidated history row
        Assert.Equal(0, await Sql.ErrorOfAsync(cs, binding + "NULL)", Ct));
        Assert.Equal(duplicateKey, await Sql.ErrorOfAsync(cs, binding + "NULL)", Ct));    // one live binding
    }

    [Fact]
    public async Task Versions_are_immutable_and_configuration_keeps_its_history()
    {
        var cs = await sql.CreateMigratedDatabaseAsync(Ct);
        var now = DateTime.UtcNow;
        Guid projectId, versionId;
        await using (var db = Db(cs))
        {
            var team = Team.Create("team-a", "Team A");
            var user = User.FromIdentityProvider("https://idp.example", "u1", "Ayşe Yılmaz", "ayse@example.com", now);
            db.AddRange(team, user);
            await db.SaveChangesAsync(Ct);
            var project = Project.Create("inventory", "Inventory", team.Id, DataClassification.Internal);
            project.AddEnvironment("test", false);
            project.AddEnvironment("prod-like", true);
            var provider = ModelProvider.Create("onprem-gateway", ProviderType.OpenAiCompatible, "http://llm.internal/v1", "LLM_KEY", NetworkLocation.OnPrem, DataClassification.Confidential);
            db.AddRange(project, provider);
            await db.SaveChangesAsync(Ct);
            var model = AllowedModel.Allow(provider.Id, "qwen3:8b");
            var configuration = ModelConfiguration.Create(project.Id, "qwen-default");
            db.AddRange(model, configuration);
            await db.SaveChangesAsync(Ct);
            var version = configuration.AddVersion(1, model.Id, """{"temperature":0}""", user.Id, now);
            db.Add(version);
            configuration.MakeCurrent(version);
            await db.SaveChangesAsync(Ct);
            Assert.NotEqual(Guid.Empty, version.Id);
            Assert.Equal(version.Id, (await db.ModelConfigurations.AsNoTracking().SingleAsync(c => c.Id == configuration.Id, Ct)).CurrentVersionId);
            projectId = project.Id;
            versionId = version.Id;
        }

        // Defence in depth: even raw SQL cannot change evidence (trigger → error 51000).
        Assert.Equal(51000, await Sql.ErrorOfAsync(cs, $"UPDATE models.ModelConfigurationVersions SET Content = N'{{\"temperature\":1}}' WHERE Id = '{versionId}'", Ct));
        Assert.Equal(51000, await Sql.ErrorOfAsync(cs, $"DELETE models.ModelConfigurationVersions WHERE Id = '{versionId}'", Ct));

        // Temporal history and optimistic concurrency on an editable aggregate.
        await using (var db = Db(cs))
        {
            var p = await db.Projects.Include(x => x.Environments).SingleAsync(x => x.Id == projectId, Ct);
            Assert.Equal(2, p.Environments.Count);
            p.Rename("Inventory Service");
            await db.SaveChangesAsync(Ct);
            var history = await db.Projects.TemporalAll().Where(x => x.Id == projectId).Select(x => x.Name).ToListAsync(Ct);
            Assert.Equal(["Inventory", "Inventory Service"], history.Order(StringComparer.Ordinal));
        }

        await using var first = Db(cs);
        await using var second = Db(cs);
        var a = await first.Projects.SingleAsync(x => x.Id == projectId, Ct);
        var b = await second.Projects.SingleAsync(x => x.Id == projectId, Ct);
        a.Rename("A");
        await first.SaveChangesAsync(Ct);
        b.Rename("B");
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync(Ct));   // lost update prevented

        await using var check = Db(cs);
        Assert.Equal("Ayşe Yılmaz", (await check.Users.SingleAsync(Ct)).DisplayName);       // Turkish text round-trips
    }

    [Fact]
    public async Task The_application_role_cannot_rewrite_audit_history()
    {
        var cs = await sql.CreateMigratedDatabaseAsync(Ct);
        const string asApp = "CREATE USER sentinel_test_app WITHOUT LOGIN; ALTER ROLE sentinel_app ADD MEMBER sentinel_test_app;";
        await Sql.RunScriptAsync(cs, asApp, Ct);
        string As(string statement) => $"EXECUTE AS USER = 'sentinel_test_app'; {statement}; REVERT;";
        const string columns = "INSERT audit.AuditEvents (OccurredUtc, ActorType, ActorId, ActorDisplay, Action, EntityType, Outcome, ChainSequence, Hash) VALUES (SYSUTCDATETIME(), 'System', 'test', N'Test', 'test.event', 'test', 'Success', ";
        Assert.Equal(547, await Sql.ErrorOfAsync(cs, As(
            "INSERT audit.AuditEvents (OccurredUtc, ActorType, ActorId, ActorDisplay, Action, EntityType, Outcome) VALUES (SYSUTCDATETIME(), 'System', 'test', N'Test', 'test.event', 'test', 'Success')"), Ct));   // unsealed (M3.5 CHECK)
        Assert.Equal(0, await Sql.ErrorOfAsync(cs, As(columns + "1, 0x" + new string('A', 64) + ")"), Ct));
        Assert.Equal(2601, await Sql.ErrorOfAsync(cs, As(columns + "1, 0x" + new string('B', 64) + ")"), Ct));                  // one event per chain position
        Assert.Equal(229, await Sql.ErrorOfAsync(cs, As("UPDATE audit.AuditEvents SET Action = 'forged'"), Ct));   // permission denied
        Assert.Equal(229, await Sql.ErrorOfAsync(cs, As("DELETE audit.AuditEvents"), Ct));
        Assert.Equal(229, await Sql.ErrorOfAsync(cs, As("UPDATE scenarios.ScenarioApprovals SET Justification = N'forged'"), Ct));   // decisions too (M5.1)
        Assert.Equal(229, await Sql.ErrorOfAsync(cs, As("DELETE scenarios.ScenarioApprovals"), Ct));
        Assert.Equal(0, await Sql.ErrorOfAsync(cs, As("SELECT TOP 1 * FROM scenarios.ScenarioApprovals"), Ct));
        Assert.Equal(229, await Sql.ErrorOfAsync(cs, As("UPDATE eval.ReleaseAssessments SET Justification = N'forged'"), Ct));   // sign-offs too (M6.4)
        Assert.Equal(229, await Sql.ErrorOfAsync(cs, As("DELETE eval.ReleaseAssessments"), Ct));
        Assert.Equal(0, await Sql.ErrorOfAsync(cs, As("SELECT TOP 1 * FROM eval.ReleaseAssessments"), Ct));
        // Deleting a whole test, server, test set or project is allowed, through the procedures only (2026-12-22): they delete
        // approvals and decisions although the login itself may not. Everything has one owner, or the DENY would apply inside.
        foreach (var purge in new[] { "registry.PurgeServer", "datasets.PurgeDataset", "workspace.PurgeProject", "scenarios.PurgeScenario" })
            Assert.Equal(0, await Sql.ErrorOfAsync(cs, As($"DECLARE @id uniqueidentifier = NEWID(); EXEC {purge} @id"), Ct));
        Assert.Equal(0, await Sql.ErrorOfAsync(cs, As("UPDATE scenarios.ScenarioVersions SET Title = Title"), Ct));   // the scenarios schema is granted
        Assert.Equal(0, await Sql.ErrorOfAsync(cs, As("UPDATE datasets.DatasetVersions SET Label = Label WHERE State = 'Draft'"), Ct));   // and datasets (M5.2)
        Assert.Equal(0, await Sql.ErrorOfAsync(cs, As("UPDATE iam.Teams SET Name = Name"), Ct));                     // ordinary DML works
        Assert.NotEqual(0, await Sql.ErrorOfAsync(cs, As("CREATE TABLE ops.Evil (Id int)"), Ct));                  // no DDL
    }
}
