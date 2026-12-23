# MCP TestLab Api with the dashboard (DEPLOYMENT §2): chiseled .NET runtime, non-root, no shell.
# Build from the repository root:  docker build -f deployment/docker/api.Dockerfile -t mcp-sentinel/api .

FROM node:24-bookworm-slim AS dashboard
WORKDIR /src
COPY package.json package-lock.json ./
COPY packages/api-client/package.json packages/api-client/
COPY dashboard/package.json dashboard/
RUN npm ci --ignore-scripts --no-audit --no-fund
COPY packages/ packages/
COPY dashboard/ dashboard/
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS api
WORKDIR /src
# .editorconfig: the same analyzer settings as CI (a container build must not judge the code differently).
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/ src/
COPY schemas/ schemas/
RUN dotnet publish src/platform/McpSentinel.Api/McpSentinel.Api.csproj -c Release -o /app --no-self-contained -p:UseAppHost=false

# "extra" = ICU and time zones: Turkish culture rules and collation-aware text need ICU (InvariantGlobalization=false).
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra
WORKDIR /app
COPY --from=api /app .
COPY --from=dashboard /src/dashboard/dist ./wwwroot
ENV ASPNETCORE_HTTP_PORTS="" \
    DOTNET_CLI_TELEMETRY_OPTOUT=1
EXPOSE 8443
ENTRYPOINT ["dotnet", "McpSentinel.Api.dll"]
