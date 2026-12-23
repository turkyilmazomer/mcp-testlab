#!/usr/bin/env bash
# Builds a package of the one-machine installation (README.md) for a machine that cannot build: no source, no Node.js,
# no package downloads there — only the .NET 10 runtime, a SQL Server and a RabbitMQ. Run it on a machine that can
# build (nuget.org and the npm registry reachable):
#
#   deployment/standalone/package.sh            → artifacts/mcp-sentinel-standalone.zip
#
# The programs are published framework-dependent and portable (no platform chosen), so the same package runs on
# Windows, macOS and Linux and is started with `dotnet <program>.dll`: no executable of its own for a virus scanner or
# an application-control policy to judge. Nothing secret is in the package, and nothing secret is put into its folder: setup keeps passwords and certificates
# in the person's profile, so the folder can be replaced by a newer package.
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT="${1:-artifacts/mcp-sentinel-standalone}"
rm -rf "$OUT" "$OUT.zip"
mkdir -p "$OUT/app" "$OUT/sql"

echo "==> dashboard";  npm ci --ignore-scripts --no-audit --no-fund >/dev/null && npm run build --silent
publish() { local project="$1" out="$2"; shift 2; dotnet publish "$project" -c Release -o "$out" "$@" --no-self-contained -p:UseAppHost=false -p:ContinuousIntegrationBuild=true --nologo -v quiet; }   # CI build: no folder of this machine in the files
echo "==> Api";        publish src/platform/McpSentinel.Api/McpSentinel.Api.csproj "$OUT/app/api"
cp -R dashboard/dist "$OUT/app/api/wwwroot"
echo "==> worker";     publish src/hosts/McpSentinel.Worker/McpSentinel.Worker.csproj "$OUT/app/worker"
echo "==> example";    publish samples/fixture-mcp-server-dotnet/McpSentinel.Fixtures.McpServer/McpSentinel.Fixtures.McpServer.csproj "$OUT/app/example"
echo "==> CLI";        publish src/hosts/McpSentinel.Cli/McpSentinel.Cli.csproj "$OUT/cli"
echo "==> setup";      publish deployment/standalone/setup.cs "$OUT/setup" -p:DebugType=none "-p:PathMap=$HOME=/_"
echo "==> start";      publish deployment/standalone/start.cs "$OUT/start" -p:DebugType=none "-p:PathMap=$HOME=/_"
cp deployment/sql/00-database.sql deployment/sql/10-roles.sql "$OUT/sql/"

# Launchers: the package's own folder, whatever the current one is.
for name in setup start; do
  printf '@echo off\r\ndotnet "%%~dp0%s\\%s.dll" %%*\r\n' "$name" "$name" > "$OUT/$name.cmd"
  printf '#!/usr/bin/env bash\nexec dotnet "$(dirname "$0")/%s/%s.dll" "$@"\n' "$name" "$name" > "$OUT/$name.sh"
done
printf '@echo off\r\ndotnet "%%~dp0cli\\sentinel.dll" %%*\r\n' > "$OUT/sentinel.cmd"
printf '#!/usr/bin/env bash\nexec dotnet "$(dirname "$0")/cli/sentinel.dll" "$@"\n' > "$OUT/sentinel.sh"
chmod +x "$OUT"/*.sh

mkdir -p "$OUT/docs" && cp -R docs/tr "$OUT/docs/tr"   # the Turkish guides, with their links to each other
cp docs/DEPLOYMENT.md docs/SECURITY.md "$OUT/docs/"          # the two English documents those guides point to
VERSION="$(git describe --always --dirty)"
cat > "$OUT/README.txt" <<EOF
MCP TestLab — one machine, no containers (built from $VERSION)

Needs on this machine: the .NET 10 runtime or SDK, a SQL Server 2022 or newer, a RabbitMQ.
Nothing is downloaded while setting up.

  setup.cmd --sql "Server=localhost;Integrated Security=True;TrustServerCertificate=True" --rabbitmq amqp://user@host:5672/vhost
  start.cmd

setup checks what is needed, creates certificates and passwords, and creates or upgrades the database.
start runs the Api with the dashboard, one worker and an example MCP server (this machine only, for the
Getting-started page; start.cmd --no-example leaves it out); the first start prints the administrator's password once.
sentinel.cmd is the command line tool (sentinel.cmd --help).
On macOS and Linux: ./setup.sh, ./start.sh, ./sentinel.sh.

If setup.cmd prints nothing (some security software empties .cmd files), run the programs directly:
  dotnet setup\\setup.dll ...     dotnet start\\start.dll     dotnet cli\\sentinel.dll

Passwords and certificates are kept outside this folder, in your profile
(Windows: %LOCALAPPDATA%\\mcp-sentinel\\standalone), so this folder can be replaced by a newer package.
To install a newer package: stop, unpack it over this folder, run setup (no options needed) and start again.
An older installation that still has a .local folder here: do not delete it; setup moves it once.

Guides, in Turkish, in docs\\tr:
  TEK-BILGISAYAR.md  step by step, from the first command to the first test result — start here
  KULLANIM.md        using the dashboard (the same on every installation)
  README.md          which guide is for what; what this installation shares with one on a company's servers
  SOZLUK.md          the words
EOF

( cd "$(dirname "$OUT")" && zip -qr "$(basename "$OUT").zip" "$(basename "$OUT")" )
echo "==> $OUT.zip ($(du -h "$OUT.zip" | cut -f1)), built from $VERSION"
