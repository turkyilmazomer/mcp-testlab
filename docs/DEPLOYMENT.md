# MCP TestLab — Deployment and Operations

> Status: **Accepted 2026-12-17** (architecture review).
> On-premise first; no public cloud dependency.

## 1. Production Topology

```mermaid
flowchart TB
    subgraph users[Corporate network]
        browsers[Browsers]
        devs[Developer machines<br/>VS Code + CLI]
        ci[CI agents]
    end
    lb[Internal load balancer / reverse proxy<br/>TLS termination or passthrough]
    subgraph platform[Platform zone]
        api1[Api instance 1]
        api2[Api instance 2]
        mq[(RabbitMQ cluster<br/>3 nodes, quorum queues)]
    end
    subgraph data[Data zone — DBA managed]
        sql[(SQL Server<br/>Always On AG or FCI)]
    end
    subgraph wz1[Worker pool: general]
        wa[Worker]
        wb[Worker]
    end
    subgraph wz2[Worker pool: orders-zone]
        wc[Worker]
    end
    idp[(Enterprise IdP)]
    otel[(OTLP collector →<br/>enterprise monitoring)]
    orders[Orders MCP server]
    llmp[On-prem LLM endpoints]

    browsers --> lb
    devs --> lb
    ci --> lb
    lb --> api1
    lb --> api2
    api1 --> sql
    api2 --> sql
    api1 --> mq
    api2 --> mq
    api1 --> idp
    wa --> lb
    wb --> lb
    wc --> lb
    wa --> mq
    wc --> mq
    wc --> orders
    wa --> llmp
    wc --> llmp
    api1 --> otel
    wa --> otel
```

## 2. Components

| Component | Artifact | Notes |
|---|---|---|
| Api (includes dashboard static files) | Container image `mcp-sentinel/api` (Linux, chiseled .NET 10 ASP.NET runtime) | Stateless; ≥ 2 instances for availability |
| Worker | Container image `mcp-sentinel/worker` | Stateless; scaled per pool |
| Migration bundle | Container image `mcp-sentinel/migrator` or idempotent SQL script | Run by the deployment pipeline before Api rollout |
| SQL Server | Existing enterprise instance (2022+; 2025 recommended) | DBA-owned |
| RabbitMQ | 4.x cluster | Existing enterprise cluster or dedicated |
| CLI | Self-contained single-file binaries (win-x64, linux-x64, osx-arm64, osx-x64) + `dotnet tool` package | Internal artifact repository |
| VS Code extension | Platform-specific VSIX packages (embedding the CLI) | Internal distribution (OQ-18) |

**Container platform:** Linux containers are the primary target. Kubernetes/OpenShift (if available) or Docker
hosts managed by configuration management. Windows hosting (IIS/Windows services) for the Api is technically possible
but not recommended: worker sandboxing and network policy tooling assume Linux (OQ-04).

## 3. Environments

| Environment | Purpose | Composition |
|---|---|---|
| **Development** (Docker Compose) | Local development and integration tests | `sql-server` (Developer Edition image), `rabbitmq` (management image), `keycloak` (dev IdP), `aspire-dashboard` (OTLP viewer), `fixture-mcp-server` (stdio and HTTP, both eras), Api, Worker |
| **Test / Staging** | Release candidate validation, DAST, load tests | Production-like, smaller |
| **Production** | Enterprise use | §1 topology |

Development notes: the SQL Server Linux image is x64; on Apple Silicon it runs under emulation (works, slower) — CI uses
x64 runners.

## 4. Configuration

- `appsettings.json` (defaults) + `appsettings.{Environment}.json` + **environment variables** (override); options
  validated at startup (`ValidateOnStart`).
- Secrets (connection strings, RabbitMQ credentials, OIDC client secrets, Data Protection certificate) come from the
  orchestrator's secret mechanism or files mounted read-only — never from images or source.
- Key settings: `Sentinel:Dashboard:Root` (built dashboard; default the Api's `wwwroot`), `ConnectionStrings:Sentinel`, `RabbitMq:*` (hosts, vhost, TLS), `Oidc:*` (authority, client, audiences),
  `Sentinel:DataProtection:CertificatePath` / `CertificatePassword` / `PreviousCertificates` (key ring certificate, PKCS#12, mounted read-only; required), `Worker:Pool`, `Worker:MaxConcurrentItems`, `Telemetry:OtlpEndpoint`,
  `Platform:PublicUrl`.
- Retention (DATABASE-DESIGN §9): `Sentinel:Retention:Enabled` (default `true`), `RawArtifactDays` (30),
  `TraceDetailDays` (90, at least `RawArtifactDays`), `BatchSize` (5,000), `MaxBatchesPerRound` (20),
  `IntervalMinutes` (60). Invalid values stop the Api at startup. The values are the decided policy (D4, 2026-12-18).
- Rate limits (SECURITY §5): `Sentinel:RateLimits:Enabled` (default `true`), `RequestsPerSecond` (20), `Burst` (100),
  `ExpensivePerMinute` (60), `AnonymousPerMinute` (300). Behind a reverse proxy, anonymous limits are per client address
  only when the proxy is listed in `Sentinel:ReverseProxy:TrustedProxies` (otherwise every anonymous caller shares the
  proxy's address).

## 5. Health, Logging, Monitoring

| Endpoint | Api | Worker |
|---|---|---|
| `/health/live` | Process alive | Process alive |
| `/health/ready` | SQL reachable, schema version current, Data Protection keys loaded, RabbitMQ reachable (degraded if not — Api can still serve reads) | Api reachable, RabbitMQ consumer connected, registered |

- **As implemented (M3.7, Api):** `/health/live` (process) and `/health/ready` (SQL reachable and no pending
  migration — the Api never migrates, so a schema behind the release is *not ready*; Data Protection key ring usable),
  both anonymous, status and short descriptions only (503 when not ready). RabbitMQ joins readiness in M4.
  OpenTelemetry: traces (ASP.NET Core without health and asset requests, HttpClient, SqlClient without statement
  text), metrics (ASP.NET Core, HttpClient, runtime, `sentinel.audit.events` by action and outcome) and logs, exported
  over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set; JSON console logs outside Development. Verified: spans carry
  the route but no bearer token, query value, secret value or user id.
- First administrator: `Sentinel:Bootstrap:PlatformAdminSubject` (IdP subject) gets Platform Admin at sign-in while
  no Platform Admin exists (audited as actor `bootstrap`); afterwards the setting has no effect. No local accounts.
- Example server: `Sentinel:Example:ServerUrl` is the address of an example MCP server that came with the
  installation, as its workers reach it. The dashboard's Getting-started page offers its one-click example only when
  this is set (the development stack and the one-machine package set it; leave it empty elsewhere).
- **Logs:** structured JSON to stdout (collected by the platform's log shipper) and/or OTLP logs.
- **Traces/metrics:** OpenTelemetry → OTLP → on-prem backend (Prometheus/Grafana, Elastic, Splunk — OQ-10).
- **Key operational metrics:** job queue depth and age per pool, lease expirations, attempts abandoned, items/min,
  ingestion latency, provider error/429 rates, MCP connection failures per server environment, outbox lag,
  finalization duration, SQL dependency latency, retention purge progress.
- **Alerts (proposal):** queue age > 10 min; no live workers in a pool with queued jobs; outbox lag > 2 min; provider
  error rate > 20 %; reaper re-queue spikes; Api readiness failures; **dead-letter queue depth > 0**; outbox messages
  returned as unroutable (pool queue missing); worker consumer cancelled by the broker.

## 6. Database Deployment

1. DBA creates the database, logins/users (`sentinel_app`, `sentinel_migrator`, `sentinel_maintenance`), enables
   `READ_COMMITTED_SNAPSHOT`, TDE, and the artifact filegroup.
2. Deployment pipeline runs the migration bundle/script under `sentinel_migrator` (idempotent).
3. Api starts; readiness confirms the schema version.
4. Seed data (system roles, permissions, metric definitions) is part of migrations — idempotent.

Collation: database default per DBA standard; identifier columns use explicit binary collation (DATABASE-DESIGN §3).

## 7. Upgrades

- **Order:** database migration (expand) → Api rolling update → Workers rolling update (drain first) → contract
  migration in a later release.
- **Version compatibility:** Api supports worker protocol N and N-1; workers of an unsupported version are refused at
  claim and show as *incompatible* in the admin UI.
- **Clients:** the Api publishes minimum/recommended CLI and extension versions at `/api/v1/meta/clients`; clients warn
  or refuse accordingly.
- **Rollback:** application rollback is safe within an expand phase; database rollback is by restore, therefore
  contract migrations are released only after the new version is stable.

## 8. Backup and Recovery

| Item | Method | Proposal |
|---|---|---|
| SQL Server | Full + differential + transaction log backups (FULL recovery model), encrypted, off-host | RPO 15 min, RTO 4 h (NFR-08, to confirm) |
| **Data Protection key ring** | Stored in SQL (backed up with it) **and** protecting certificate escrowed in the enterprise PKI/HSM | Without the certificate, built-in secrets and sessions are unrecoverable |
| RabbitMQ | No backup required: holds no authoritative state. After loss, the reaper re-publishes `Queued` jobs from SQL | Definitions (vhosts, users, policies) kept as code |
| Configuration | Deployment manifests in source control | — |
| Workers / Api | Stateless — redeploy | — |

**Recovery drills:** restore to staging quarterly; verify that secrets decrypt, executions resume (expired leases
re-queued), and audit hash chain verifies. (`POST /api/v1/audit-events/verify`; compare its head hash with the last exported anchor).
Behind a reverse proxy that terminates TLS, list the proxy in `Sentinel:ReverseProxy:TrustedProxies` (IP addresses or
CIDR networks; `ForwardLimit` for a chain, default 1; `ForwardHost: true` only if the proxy rewrites the Host header).
The Api then takes the scheme (`X-Forwarded-Proto`) and the client address (`X-Forwarded-For`) from those proxies only:
without it, every dashboard change fails (anti-forgery tokens and Secure cookies need HTTPS), sign-in callbacks are
built with `http://`, and audit events record the proxy's address. Empty (the default), no forwarded header is
believed — the setting for an Api that serves TLS itself, as the compose stack does. An entry that is not an address or
network, or a network covering every address, stops the start.

## 9. Offline / Air-Gapped Operation

- Builds use internal NuGet, npm and container registries; no build step downloads from the internet.
- Runtime makes no outbound internet calls except to LLM providers an admin explicitly registers.
- Documentation, JSON Schemas and the dashboard are served from the Api; no CDN usage in the dashboard.

## 10. Capacity Starting Point (to be validated by load tests)

| Component | Starting size |
|---|---|
| Api | 2 × (2 vCPU, 4 GiB) |
| Worker | 2–4 per pool × (2 vCPU, 2 GiB), `MaxConcurrentItems` 8 — workers are I/O-bound (waiting on LLMs and servers) |
| SQL Server | 8 vCPU, 32 GiB, fast storage; data size depends on retention (DATABASE-DESIGN §8) |
| RabbitMQ | 3 × (2 vCPU, 4 GiB) |

**Measured (M8, 2026-12-18) on the compose stack** — one developer machine, SQL Server emulated (x64 on Apple
Silicon), one Api, one worker with `MaxConcurrency` 4, the fixture MCP server; `ComposeLoadTests`,
`artifacts/load/compose-load.json`:

| Measurement | Result | NFR-07 proposal |
|---|---|---|
| Interactive reads: 50 simulated users (one CI token each, 0.5 s think time), 60 s | 97.5 requests/s, p50 10.6 ms, **p95 31 ms**, p99 113 ms, 0 errors, 0 rate-limit refusals | p95 < 500 ms |
| Dispatch on an idle worker (5 sequential single-item runs, created → started) | **1.3–1.8 s** | < 5 s |
| Throughput: 20 runs × 10 items queued at once | 200 items in 108 s (≈ 111 items/min on one worker); created → started p50 48 s, which is queueing for capacity, not dispatch | — |

Not measured here: production-sized SQL Server, several Api instances, real LLM latency (an agentic item waits on the
model, so items/min per worker drops by orders of magnitude), and NFR-06's 50,000 items/day sustained over a day.
The fixture throughput suggests one worker is not the limit for deterministic items; for agentic items size the pool
from the model endpoint's latency and rate limits.

## 11. Deployment Assets to Be Produced

`deployment/docker/` (Dockerfiles), `deployment/compose/` (development stack), `deployment/k8s/` (manifests or Helm chart
if Kubernetes/OpenShift is confirmed), `deployment/sql/` (DBA scripts: database creation, logins, permissions),
`deployment/ci/` (pipeline templates), runbooks (`docs/runbooks/`: upgrade, restore, key rotation, worker pool
onboarding, incident response).

**As implemented (M8.2).** `deployment/helm/mcp-sentinel` (Helm chart; see its README) and
`deployment/docker/migrator.Dockerfile` (the EF migrations as a self-contained bundle, run by the chart's
pre-install/pre-upgrade Job under the migrator login). Evidence:
- the chart passes `helm lint --strict`;
- both its example and its minimal values pass a strict server-side dry run against Kubernetes 1.37 (kind);
- it passes the `restricted` Pod Security Standard without warnings;
- `HelmChartTests` checks the pod security settings, secrets by reference only, per-pool network isolation, and that
  every setting the chart writes names a real option.

- installed on a one-node kind cluster without an identity provider (2026-12-19). Real images, SQL Server 2022 and
  RabbitMQ were used. The migration Job ran, the Api became ready, the bootstrap administrator signed in with a forced
  password change, and a worker registered with a worker key. Revoking the key refused the worker's next request.
  This install found a defect that had been there since M8.2: Helm wrote `maxResponseBytes` as `3.3554432e+07` and
  the worker refused to start. Integer settings are now rendered as integers, and `HelmChartTests` converts every
  value the way the configuration binder does.

Not verified: OpenShift (its own UID ranges, see the chart README); an install with an IdP inside a cluster; whether
the cluster enforces the NetworkPolicies; the Ingress. The worker has no HTTP health endpoint yet (§5), so its pods have no probes.
