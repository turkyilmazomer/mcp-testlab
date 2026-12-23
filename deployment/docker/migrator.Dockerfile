# Schema migrator (DEPLOYMENT §2 "migration bundle", §6 step 2): the EF Core migrations as a self-contained bundle in a
# chiseled image, non-root, no shell. It only migrates an existing database (the DBA creates it, its logins and roles —
# deployment/sql) and should run under the sentinel_migrator login:
#   docker run --rm mcp-sentinel/migrator --connection "Server=…;Database=Sentinel;User ID=…;Password=…;Encrypt=True"
# Build from the repository root:  docker build -f deployment/docker/migrator.Dockerfile -t mcp-sentinel/migrator .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS bundle
ARG TARGETARCH
WORKDIR /src
# .editorconfig: the same analyzer settings as CI (a container build must not judge the code differently).
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY .config/ .config/
COPY src/ src/
COPY schemas/ schemas/
RUN dotnet tool restore \
 && rid=$([ "$TARGETARCH" = "arm64" ] && echo linux-arm64 || echo linux-x64) \
 && dotnet restore src/platform/McpSentinel.Infrastructure/McpSentinel.Infrastructure.csproj -r "$rid" \
 && dotnet ef migrations bundle --project src/platform/McpSentinel.Infrastructure --self-contained -r "$rid" --output /out/efbundle

# "extra" = ICU: the model builder uses culture-aware collation names, like the Api.
FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-noble-chiseled-extra
WORKDIR /app
COPY --from=bundle /out/efbundle .
USER app
ENTRYPOINT ["/app/efbundle"]
