#!/usr/bin/env bash
# Engine and CLI gate: build with warnings as errors, then every test of McpSentinel.Cli.slnf. See scripts/ci-cli.cs.
set -euo pipefail
export DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
cd "$(dirname "$0")/.."
exec dotnet run scripts/ci-cli.cs
