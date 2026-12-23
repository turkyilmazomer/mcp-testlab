#!/usr/bin/env bash
# Runs restore-drill.sql against the development stack's SQL Server and then starts the stack's Api image against the
# restored copy: /health/ready proves the restored schema is current and the restored key ring decrypts with the
# certificate (DEPLOYMENT §8 "verify that secrets decrypt"). The drill Api gets no broker: it must never dispatch the
# restored copy's outbox to the live workers, so its message-broker check is expected to fail; the database and key-ring
# checks must pass. Usage: deployment/sql/drill/compose-drill.sh [--keep]
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
compose="$here/../../compose"
set -a; . "$compose/.env"; set +a
sql_container=mcp-sentinel-dev-sql-1
target=SentinelRestoreDrill

docker exec "$sql_container" mkdir -p /var/opt/mssql/backup
docker cp "$here/restore-drill.sql" "$sql_container:/var/opt/mssql/backup/restore-drill.sql" >/dev/null
docker exec "$sql_container" /opt/mssql-tools18/bin/sqlcmd -C -b -I -S localhost -U sa -P "$SQL_SA_PASSWORD" \
    -v Source=Sentinel Target="$target" BackupFile=/var/opt/mssql/backup/drill.bak DataDir=/var/opt/mssql/data \
    -i /var/opt/mssql/backup/restore-drill.sql

echo "==> Api against the restored database"
api_image=$(docker inspect --format '{{.Config.Image}}' mcp-sentinel-dev-api-1)
name=sentinel-restore-drill-api
docker rm -f "$name" >/dev/null 2>&1 || true
docker run -d --name "$name" --network mcp-sentinel-dev_default -v "$compose/.local:/certs:ro" \
    -e ASPNETCORE_ENVIRONMENT=Production -e ASPNETCORE_URLS=https://+:8443 \
    -e Kestrel__Certificates__Default__Path=/certs/api-tls.pfx -e Kestrel__Certificates__Default__Password="$API_TLS_PASSWORD" \
    -e ConnectionStrings__Sentinel="Server=sql;Database=$target;User ID=sentinel_api;Password=$SENTINEL_APP_PASSWORD;Encrypt=True;TrustServerCertificate=True" \
    -e Sentinel__Authentication__Authority=https://keycloak.localhost:18444/realms/sentinel \
    -e Sentinel__Authentication__ClientSecret="$DASHBOARD_CLIENT_SECRET" \
    -e Sentinel__DataProtection__CertificatePath=/certs/keyring.pfx -e Sentinel__DataProtection__CertificatePassword="$KEYRING_PASSWORD" \
    -e Sentinel__Retention__Enabled=false -e SSL_CERT_FILE=/certs/ca.crt \
    "$api_image" >/dev/null
status=""
for _ in $(seq 1 60); do
    status=$(docker run --rm --network mcp-sentinel-dev_default -v "$compose/.local/ca.crt:/ca.crt:ro" curlimages/curl:8.14.1 \
        -s --cacert /ca.crt --resolve "api:8443:$(docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' "$name")" \
        https://api:8443/health/ready 2>/dev/null || true)
    case "$status" in *'"database":{"status":"Healthy"'*'"key-ring":{"status":"Healthy"'*) break ;; esac
    sleep 2
done
docker logs "$name" 2>&1 | grep -iE '"LogLevel":"(Error|Critical)"' | head -5 || true
docker rm -f "$name" >/dev/null
echo "readiness of the Api on the restored database: ${status:-no answer}"
ok=false
case "$status" in *'"database":{"status":"Healthy"'*'"key-ring":{"status":"Healthy"'*) ok=true ;; esac

if [ "${1:-}" != "--keep" ]; then
    docker exec "$sql_container" /opt/mssql-tools18/bin/sqlcmd -C -b -I -S localhost -U sa -P "$SQL_SA_PASSWORD" \
        -Q "ALTER DATABASE [$target] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$target];" >/dev/null
    docker exec "$sql_container" rm -f /var/opt/mssql/backup/drill.bak
    echo "drill database and backup removed"
fi
$ok
