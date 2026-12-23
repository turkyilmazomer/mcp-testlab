-- Database roles and grants (DATABASE-DESIGN §12). Idempotent: safe to run after every migration.
-- Logins/users are created by the DBA and added to these roles, e.g.:
--   CREATE USER [sentinel_app_user] FOR LOGIN [sentinel_app_login];  ALTER ROLE sentinel_app ADD MEMBER [sentinel_app_user];

IF DATABASE_PRINCIPAL_ID(N'sentinel_app') IS NULL CREATE ROLE sentinel_app;
IF DATABASE_PRINCIPAL_ID(N'sentinel_migrator') IS NULL CREATE ROLE sentinel_migrator;
IF DATABASE_PRINCIPAL_ID(N'sentinel_maintenance') IS NULL CREATE ROLE sentinel_maintenance;
IF DATABASE_PRINCIPAL_ID(N'sentinel_reporting') IS NULL CREATE ROLE sentinel_reporting;

-- Application: DML on the application schemas, no DDL.
DECLARE @schema sysname;
DECLARE schemas CURSOR LOCAL FAST_FORWARD FOR
    SELECT name FROM sys.schemas WHERE name IN (N'iam', N'workspace', N'registry', N'models', N'audit', N'ops', N'execution', N'eval', N'scenarios', N'datasets');
OPEN schemas;
FETCH NEXT FROM schemas INTO @schema;
WHILE @@FETCH_STATUS = 0
BEGIN
    EXEC (N'GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::' + @schema + N' TO sentinel_app;');
    FETCH NEXT FROM schemas INTO @schema;
END;
CLOSE schemas;
DEALLOCATE schemas;

-- Evidence the application may add to but never change (DATABASE-DESIGN §7, §12).
IF OBJECT_ID(N'audit.AuditEvents') IS NOT NULL DENY UPDATE, DELETE ON audit.AuditEvents TO sentinel_app;
IF OBJECT_ID(N'scenarios.ScenarioApprovals') IS NOT NULL DENY UPDATE, DELETE ON scenarios.ScenarioApprovals TO sentinel_app;
IF OBJECT_ID(N'eval.ReleaseAssessments') IS NOT NULL DENY UPDATE, DELETE ON eval.ReleaseAssessments TO sentinel_app;

-- Deleting a whole test, server, test set or project takes its approvals and release decisions with it. The DENY above stays: the application may only execute these procedures, never delete such a row itself.
IF OBJECT_ID(N'registry.PurgeServer') IS NOT NULL GRANT EXECUTE ON registry.PurgeServer TO sentinel_app;
IF OBJECT_ID(N'datasets.PurgeDataset') IS NOT NULL GRANT EXECUTE ON datasets.PurgeDataset TO sentinel_app;
IF OBJECT_ID(N'scenarios.PurgeScenario') IS NOT NULL GRANT EXECUTE ON scenarios.PurgeScenario TO sentinel_app;
IF OBJECT_ID(N'workspace.PurgeProject') IS NOT NULL GRANT EXECUTE ON workspace.PurgeProject TO sentinel_app;

-- Migrator: schema changes during deployments only.
ALTER ROLE db_ddladmin ADD MEMBER sentinel_migrator;
ALTER ROLE db_datareader ADD MEMBER sentinel_migrator;
ALTER ROLE db_datawriter ADD MEMBER sentinel_migrator;

-- Maintenance: retention purges of evidence (the app cannot delete audit rows).
IF OBJECT_ID(N'audit.AuditEvents') IS NOT NULL GRANT SELECT, DELETE ON audit.AuditEvents TO sentinel_maintenance;

-- Reporting: curated views are added later; nothing by default.
