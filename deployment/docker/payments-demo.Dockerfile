# The demonstration payments MCP server (samples/demo-mcp-server-payments) for the development stack: made-up customers and payments
# with fixed answers, served over Streamable HTTP at :8080/mcp. Development and tests only.
# Build from the repository root:  docker build -f deployment/docker/payments-demo.Dockerfile -t mcp-sentinel/payments-demo .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# .editorconfig: the same analyzer settings as CI (a container build must not judge the code differently).
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY samples/demo-mcp-server-payments/ samples/demo-mcp-server-payments/
RUN dotnet publish samples/demo-mcp-server-payments/McpSentinel.Samples.PaymentsServer.csproj -c Release -o /app --no-self-contained -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080
ENTRYPOINT ["dotnet", "McpSentinel.Samples.PaymentsServer.dll", "--port", "8080", "--bind", "0.0.0.0"]
