# Development stack (Docker Compose)

Local, production-shaped environment for MCP TestLab (DEPLOYMENT §3). Not for production: development CA,
Keycloak in dev mode, SQL Server Developer Edition, Aspire Dashboard without authentication.

| Service | Purpose | Address |
|---|---|---|
| `sql` | SQL Server 2022 Developer Edition (OQ-01 baseline) | `127.0.0.1:14333` |
| `db-init` | Runs once per `up`: creates the database, `00-database.sql`, the idempotent EF migration script, `10-roles.sql`, and the `sentinel_api` login in the `sentinel_app` role | — |
| `keycloak` | Stand-in for the enterprise IdP (OQ-03), realm `sentinel` | https://keycloak.localhost:18444 |
| `rabbitmq` | RabbitMQ 4.4.2 (S5): job dispatch to worker pools; management UI | http://localhost:15672 |
| `aspire-dashboard` | Traces, metrics and logs over OTLP | http://localhost:18888 |
| `api` | The Api with the dashboard, `ASPNETCORE_ENVIRONMENT=Production`, as the `sentinel_api` login | https://localhost:18443 |
| `worker` | One worker of pool `dev` (Keycloak client `sentinel-worker`, client credentials); on both networks | — (no inbound ports) |
| `fixture-mcp` | The .NET fixture MCP server (known tools, Streamable HTTP) as a system under test, on the `targets` network | `http://fixture-mcp:8080/mcp` (worker only) |
| `payments-demo` | A made-up payments back office (`samples/demo-mcp-server-payments`), for showing the product; reachable as `http://payments-demo:8080/mcp` with a network rule for that host | — |

The worker registers for pool `dev`, which does not exist in a new database: until an administrator creates it
(Administration → Workers → *Create pool*, or `POST /api/v1/worker-pools`, key `dev`), the worker logs a warning and
retries (up to every 30 s). The same page lists the workers and drains, disables or reactivates them. To run against the
fixture: a network rule for pool `dev` (purpose `mcp`, host `fixture-mcp`, port `8080`, `allowHttp`), a server
environment with `{ transport: streamable-http, url: http://fixture-mcp:8080/mcp }` and worker pool `dev`. The smoke
test below does exactly this.

## Start

```bash
./setup.sh                    # once: random secrets in .env, certificates and realm in .local/ (both git-ignored)
docker compose up --build -d  # first start is slow on Apple Silicon: SQL Server runs under x64 emulation
```

Open https://localhost:18443 and sign in as `alice` (the first Platform Admin, through
`Sentinel:Bootstrap:PlatformAdminSubject`) or `bob` (no roles; member of the IdP group `team-inventory`). The
passwords are in `.env`. Trust `.local/ca.crt` in the browser or OS to avoid certificate warnings.

Local accounts are enabled too (SECURITY §3.1): the sign-in page offers user name and password next to Keycloak.
`alice` and `bob` are Keycloak accounts: they sign in with the *company account* button, never in the user-name form,
which knows only Sentinel's own local accounts. On a new database where no Platform Admin exists yet (alice becomes one
at her first sign-in), `admin` with `LOCAL_ADMIN_PASSWORD` from `.env` becomes the first
Platform Admin and must choose a new password; otherwise an administrator creates local users under Administration →
Users. To try an installation **without** an identity provider, set `Sentinel__Authentication__Authority` to an empty
value for the `api` service and start the worker with a worker key (Administration → Workers → *Worker keys*) in
`Sentinel__Worker__WorkerKey` instead of `Authority`/`ClientSecret`.

## How it fits together

- **One issuer URL for browser and Api:** Keycloak runs with hostname `https://keycloak.localhost:18444`. Browsers
  resolve `*.localhost` to the loopback address; inside the compose network `keycloak.localhost` is an alias of the
  Keycloak container. It is a different *site* from the Api, like a real enterprise IdP, so the SameSite=Strict landing
  rule (OQ-23) is exercised.
- **TLS:** `make-certs.cs` creates a development CA and one certificate for `localhost`, `keycloak.localhost` and
  `api`. The Api trusts the CA through `SSL_CERT_FILE` (OpenSSL on Linux) for Keycloak's back channel.
- **Key ring:** `.local/keyring.pfx` protects the Data Protection keys stored in SQL. Regenerating it (`setup.sh
  --force`) makes stored secrets unreadable: then also run `docker compose down -v`.
- **Two networks:** `default` (`172.30.10.0/24`: SQL Server, RabbitMQ, Keycloak, Api, worker) is the platform;
  `targets` (`172.30.20.0/24`) holds systems under test. The worker is on both and lists the platform network in
  `PlatformNetworks`, so a server environment pointing at the Api, the database or the broker is refused even when a
  network rule names the host (SECURITY §8.2) — the smoke test checks this with a discovery aimed at `https://api:8443`.
- **Least privilege:** the Api connects as `sentinel_api` (role `sentinel_app`: DML only, audit append-only). It never
  migrates; `/health/ready` reports a schema behind the release as not ready.

## Smoke test

```bash
SENTINEL_COMPOSE_URL=https://localhost:18443 dotnet test --project tests/McpSentinel.Api.Tests -- --filter-class "*ComposeStackTests"
```

Readiness over TLS checked against the development CA, then in Chrome: Keycloak sign-in as alice, return to the
requested deep link, create a team, verify the audit chain, no CSP violation. Second test (M4.7c): as alice, through the
Api from the page — a team, a project, pool `dev`, network rules, two server environments; a discovery of the fixture
completes on the compose worker, a discovery aimed at the Api is refused by the worker's egress policy; a CI token and
`sentinel run --remote --wait` (in process, over TLS with the development CA) pass; the dashboard shows the execution,
its item and the trace with the worker's name.

## Load test and restore drill (M8)

```bash
# 50 simulated users (one CI token each) reading for 60 s, then 20 executions × 10 items on the compose worker:
SENTINEL_COMPOSE_URL=https://localhost:18443 SENTINEL_LOAD=1 \
  dotnet test --project tests/McpSentinel.Api.Tests -- --filter-class "*ComposeLoadTests"    # → artifacts/load/compose-load.json
# Backup, verified restore under another name, DBCC CHECKDB, table comparison, Api readiness on the copy; then cleanup:
../sql/drill/compose-drill.sh
```

Knobs: `SENTINEL_LOAD_USERS`, `SENTINEL_LOAD_SECONDS`, `SENTINEL_LOAD_EXECUTIONS`, `SENTINEL_LOAD_TRIALS`. The numbers
describe this one-machine stack, not production capacity.

## Reset

```bash
docker compose down -v        # removes the database volume
./setup.sh --force            # new secrets, certificates and realm
```
