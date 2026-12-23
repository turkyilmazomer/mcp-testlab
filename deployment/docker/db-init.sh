#!/usr/bin/env bash
# Idempotent: safe on every `docker compose up`.
set -euo pipefail
# -I: QUOTED_IDENTIFIER ON. sqlcmd defaults to OFF, and SQL Server refuses filtered indexes without it (error 1934).
: "${SQL_HOST:?}" "${SQL_SA_PASSWORD:?}" "${SENTINEL_DATABASE:?}" "${SENTINEL_APP_PASSWORD:?}"
sql() { /opt/mssql-tools18/bin/sqlcmd -C -b -I -S "$SQL_HOST" -U sa -P "$SQL_SA_PASSWORD" "$@"; }

for i in $(seq 1 60); do sql -Q "SELECT 1" >/dev/null 2>&1 && break; echo "waiting for SQL Server ($i)"; sleep 2; done
sql -Q "IF DB_ID(N'$SENTINEL_DATABASE') IS NULL CREATE DATABASE [$SENTINEL_DATABASE];"
sql -d "$SENTINEL_DATABASE" -i /deploy/00-database.sql
sql -d "$SENTINEL_DATABASE" -i /deploy/20-migrations.sql
sql -d "$SENTINEL_DATABASE" -i /deploy/10-roles.sql
# The Api runs as this login, with the application role only (no DDL, audit append-only).
sql -d "$SENTINEL_DATABASE" -v AppPassword="$SENTINEL_APP_PASSWORD" -Q "
IF SUSER_ID(N'sentinel_api') IS NULL EXEC(N'CREATE LOGIN [sentinel_api] WITH PASSWORD = N''\$(AppPassword)'', CHECK_POLICY = OFF');
ELSE EXEC(N'ALTER LOGIN [sentinel_api] WITH PASSWORD = N''\$(AppPassword)''');
IF DATABASE_PRINCIPAL_ID(N'sentinel_api') IS NULL CREATE USER [sentinel_api] FOR LOGIN [sentinel_api];
ALTER ROLE sentinel_app ADD MEMBER [sentinel_api];"
echo "database $SENTINEL_DATABASE ready"
