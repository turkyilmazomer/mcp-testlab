# MCP TestLab worker (DEPLOYMENT §2): runs the engine against MCP servers and model providers; no inbound ports.
# Chiseled .NET runtime, non-root, no shell. Never starts processes (stdio servers are refused centrally, ADR-009).
# Build from the repository root:  docker build -f deployment/docker/worker.Dockerfile -t mcp-sentinel/worker .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# .editorconfig: the same analyzer settings as CI (a container build must not judge the code differently).
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/ src/
COPY schemas/ schemas/
RUN dotnet publish src/hosts/McpSentinel.Worker/McpSentinel.Worker.csproj -c Release -o /app --no-self-contained -p:UseAppHost=false

# "extra" = ICU: assertions compare Turkish text culture-aware (InvariantGlobalization=false).
FROM mcr.microsoft.com/dotnet/runtime:10.0-noble-chiseled-extra
WORKDIR /app
COPY --from=build /app .
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1
ENTRYPOINT ["dotnet", "McpSentinel.Worker.dll"]
