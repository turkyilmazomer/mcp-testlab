#!/usr/bin/env bash
# Passive OWASP ZAP baseline scan of a running MCP TestLab (SECURITY §14, decision D7): unauthenticated, read-only,
# two minutes of spidering. Fails on any warning not reviewed in deployment/security/zap-baseline.conf.
# Usage: scripts/zap-baseline.sh [url]   (default: the compose stack, https://localhost:18443)
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
url="${1:-https://localhost:18443}"
target="${url/localhost/host.docker.internal}"   # the scanner runs in a container
out="$root/artifacts/zap"
mkdir -p "$out" && chmod 777 "$out"
cp "$root/deployment/security/zap-baseline.conf" "$out/rules.conf"
docker run --rm -v "$out:/zap/wrk:rw" zaproxy/zap-stable:2.16.1 \
  zap-baseline.py -t "$target/" -m 2 -c rules.conf -J zap-baseline.json -r zap-baseline.html --autooff -l WARN
echo "Report: $out/zap-baseline.html"
