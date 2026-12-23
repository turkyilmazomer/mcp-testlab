# Development database setup (DEPLOYMENT §6 steps 1–2, automated for Docker Compose): creates the database, applies
# 00-database.sql, the idempotent migration script generated here from the EF migrations, 10-roles.sql, and an
# application login in the sentinel_app role. Production: the same scripts, run by the DBA / deployment pipeline.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS script
WORKDIR /src
# .editorconfig: the same analyzer settings as CI (a container build must not judge the code differently).
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY .config/ .config/
COPY src/ src/
COPY schemas/ schemas/
RUN dotnet tool restore \
 && dotnet restore src/platform/McpSentinel.Infrastructure/McpSentinel.Infrastructure.csproj \
 && dotnet ef migrations script --idempotent --project src/platform/McpSentinel.Infrastructure --output /out/migrations.sql

# The SQL Server image is used only for its sqlcmd; nothing runs a server in this container.
FROM --platform=linux/amd64 mcr.microsoft.com/mssql/server:2022-latest
COPY --from=script /out/migrations.sql /deploy/20-migrations.sql
COPY deployment/sql/00-database.sql deployment/sql/10-roles.sql deployment/docker/db-init.sh /deploy/
ENTRYPOINT ["/bin/bash", "/deploy/db-init.sh"]
