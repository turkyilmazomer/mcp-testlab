# SQL Server scripts (DBA-owned)

Applied by a DBA or the deployment pipeline, in order, **outside** EF migrations (DATABASE-DESIGN §11–12).

| Script | Login | When |
|---|---|---|
| `00-database.sql` | sysadmin / db owner | Once per database: `READ_COMMITTED_SNAPSHOT` |
| `10-roles.sql` | db owner | After every schema migration: database roles and grants (idempotent) |
| migrations | `sentinel_migrator` | Each release: `dotnet ef migrations script --idempotent` output (generated in CI, reviewed by a DBA) |

**Run every script with `QUOTED_IDENTIFIER ON`** — with `sqlcmd` pass `-I` (its default is OFF; SSMS defaults to ON).
The schema has filtered indexes, and SQL Server refuses to create them otherwise (error 1934; found with the Docker
Compose stack, M3.7).

Logins and users are environment-specific (Windows/AD or SQL logins, password policy): the DBA creates them and adds
them to the roles below. The Api never runs migrations on startup in production.

Baseline: SQL Server 2022, database compatibility level 160 — JSON columns are `nvarchar(max)` with `ISJSON` checks
(OQ-01 default). Moving to SQL Server 2025's native `json` type is a planned migration, not an accident.
