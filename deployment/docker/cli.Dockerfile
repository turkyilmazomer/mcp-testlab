# MCP TestLab CLI for CI agents (ARCHITECTURE §13): `sentinel run --remote --wait …` and `sentinel report export …`.
# Not chiseled: CI systems run their job scripts with a shell inside the container (Azure DevOps container jobs, GitLab).
# Build from the repository root:  docker build -f deployment/docker/cli.Dockerfile -t mcp-sentinel/cli .
# An enterprise CA is added at build time (COPY your-ca.crt /usr/local/share/ca-certificates/ && update-ca-certificates)
# or mounted at run time; the CLI refuses to send a token over plain http.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/ src/
COPY schemas/ schemas/
RUN dotnet publish src/hosts/McpSentinel.Cli/McpSentinel.Cli.csproj -c Release -o /opt/sentinel --no-self-contained -p:UseAppHost=false

# The runtime image has ICU (Turkish text is compared culture-aware) and a shell.
FROM mcr.microsoft.com/dotnet/runtime:10.0-noble
COPY --from=build /opt/sentinel /opt/sentinel
RUN printf '#!/bin/sh\nexec dotnet /opt/sentinel/sentinel.dll "$@"\n' > /usr/local/bin/sentinel && chmod 0755 /usr/local/bin/sentinel
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1
USER app
WORKDIR /workspace
# No ENTRYPOINT: CI systems start the container with their own shell and call `sentinel`.
