# The .NET fixture MCP server (samples/fixture-mcp-server-dotnet) for the development stack: a known system under
# test with deterministic tools, served over Streamable HTTP at :8080/mcp. Development and tests only.
# Build from the repository root:  docker build -f deployment/docker/fixture-mcp.Dockerfile -t mcp-sentinel/fixture-mcp .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# .editorconfig: the same analyzer settings as CI (a container build must not judge the code differently).
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY samples/fixture-mcp-server-dotnet/ samples/fixture-mcp-server-dotnet/
RUN dotnet publish samples/fixture-mcp-server-dotnet/McpSentinel.Fixtures.McpServer/McpSentinel.Fixtures.McpServer.csproj -c Release -o /app --no-self-contained -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080
ENTRYPOINT ["dotnet", "McpSentinel.Fixtures.McpServer.dll", "--http", "--port", "8080", "--bind", "0.0.0.0"]
