#!/usr/bin/env bash
# CI entry point — runnable on any agent (Azure DevOps, GitLab, Jenkins, GitHub Actions) and locally.
# Gates: warnings-as-errors build, NuGet vulnerability audit (Directory.Build.props), licence gates for NuGet and npm
# (ADR-018), npm audit, generated API client up to date, TypeScript typecheck and tests, dashboard build, all .NET tests.
set -euo pipefail

# On-prem / air-gap friendly: no telemetry from the .NET CLI, the test platform or npm.
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export TESTINGPLATFORM_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export npm_config_fund=false
export npm_config_update_notifier=false

cd "$(dirname "$0")/.."
CONFIG="${CONFIG:-Release}"

echo "==> npm ci";              npm ci --ignore-scripts          # no install scripts: supply-chain hygiene
echo "==> npm licence gate";    node scripts/check-npm-licenses.mjs
echo "==> npm audit";           npm audit --audit-level=low
echo "==> API client current";  npx --no openapi-typescript packages/api-client/openapi.json --output "${TMPDIR:-/tmp}/sentinel-schema.d.ts" >/dev/null \
                                  && diff -q "${TMPDIR:-/tmp}/sentinel-schema.d.ts" packages/api-client/src/schema.d.ts   # run scripts/update-api-client.sh
echo "==> typecheck";           npm run typecheck --silent
echo "==> TypeScript tests";    npm test --silent
echo "==> dashboard build";     npm run build --silent           # the .NET tests serve this build (incl. a Chrome run)
echo "==> restore";             dotnet restore McpSentinel.slnx
echo "==> build";               dotnet build McpSentinel.slnx --no-restore -c "$CONFIG"
echo "==> VS Code extension against the engine"   # ADR-013: the extension's client drives the CLI just built
SENTINEL_CLI_DLL="$PWD/src/hosts/McpSentinel.Cli/bin/$CONFIG/net10.0/sentinel.dll" SENTINEL_REQUIRE_ENGINE=1 \
                                npm test --silent -w mcp-sentinel-vscode -- test/engine.test.ts
echo "==> NuGet licence gate";  dotnet run scripts/check-licenses.cs
echo "==> standalone installer"   # deployment/standalone: the two programs must build with the code they install
                                dotnet build deployment/standalone/setup.cs -c "$CONFIG" --nologo -v quiet \
                                  && dotnet build deployment/standalone/start.cs -c "$CONFIG" --nologo -v quiet
echo "==> SBOM";                node scripts/sbom.mjs "${TMPDIR:-/tmp}/sentinel-sbom" >/dev/null   # fails on a package without version, hash or licence
echo "==> Helm chart lint";     for v in production-values local-accounts-values; do helm lint --strict deployment/helm/mcp-sentinel -f deployment/helm/mcp-sentinel/ci/$v.yaml; done
echo "==> .NET tests"           # SENTINEL_REQUIRE_HELM: the chart tests fail, not skip, without helm
SENTINEL_REQUIRE_HELM=1         dotnet test --solution McpSentinel.slnx --no-build -c "$CONFIG"
echo "==> CI passed"
