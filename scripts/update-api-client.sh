#!/usr/bin/env bash
# Regenerates the OpenAPI snapshot from the running Api (via the Api tests) and the TypeScript client types from it.
# Run after changing an endpoint or a contract; commit packages/api-client/openapi.json and src/schema.d.ts.
set -euo pipefail
cd "$(dirname "$0")/.."
SENTINEL_UPDATE_OPENAPI=1 dotnet test --project tests/McpSentinel.Api.Tests -- --filter-class "*OpenApiTests"
npm run generate
