# MCP TestLab Helm chart

`mcp-sentinel/` installs the Api (with the dashboard), one Deployment per worker pool, and a pre-install/pre-upgrade
Job that applies the schema migrations. It is for an on-premise Kubernetes or OpenShift cluster (DEPLOYMENT §2). SQL
Server, RabbitMQ and the identity provider (when there is one) are enterprise services outside the chart.

There are two ways to sign in, and an installation may use either or both:

| | With an identity provider (OIDC) | Without one: built-in local accounts |
|---|---|---|
| People | Single sign-on through the IdP (`api.authentication.authority`) | User names and passwords kept by Sentinel (`api.localAccounts.enabled`) |
| Workers | One IdP client per trust zone (`api.workerClients`) | A worker key per pool, issued in the dashboard (`workers.credentials: workerKey`) |
| Example | `ci/production-values.yaml` | `ci/local-accounts-values.yaml` |

## Before installing

1. **Database (DBA).** Create the database and run `deployment/sql/00-database.sql` and `10-roles.sql`. Then create
   two logins: one in `sentinel_migrator` for the migration Job, and one in `sentinel_app` for the Api. The Api never
   migrates. It reports *not ready* until the Job has run.
2. **Images.** Push `api`, `worker` and `migrator` to the internal registry under one tag, built from
   `deployment/docker/{api,worker,migrator}.Dockerfile`. Set `image.registry` and `image.tag`.
3. **Secrets.** The chart reads secrets only from Secrets created beforehand. No secret value goes in a values file
   (SECURITY §6).

   | Secret (default name) | Keys |
   |---|---|
   | `mcp-sentinel-api` | `connection-string` (the `sentinel_app` login), `rabbitmq-uri`, `tls.pfx` and `tls-password` (the Api's HTTPS certificate), `keyring.pfx` and `keyring-password` (Data Protection key ring certificate, escrowed: DEPLOYMENT §8). With an identity provider also `oidc-client-secret`; with `api.localAccounts.bootstrapAdminUserName` also `local-admin-password` (the first administrator's initial password) |
   | `mcp-sentinel-migrator` | `connection-string` (the `sentinel_migrator` login) |
   | `mcp-sentinel-worker` (a pool may name its own) | `rabbitmq-uri`, and `client-secret` (the worker's IdP client) or `worker-key` (see [Without an identity provider](#without-an-identity-provider)) |

   Example: `kubectl create secret generic mcp-sentinel-migrator --from-literal=connection-string='Server=…'`,
   or the cluster's external-secrets or sealed-secrets mechanism.
4. **Identity provider (optional).** You need the dashboard client (`api.authentication.clientId`) and one
   client-credentials client per worker trust zone (`api.workerClients`, and `clientId` on the pool). See SECURITY §3.
   Without an identity provider, skip this step and follow the next section.

## Without an identity provider

1. Leave `api.authentication.authority` empty and set `api.localAccounts.enabled: true`. Set
   `api.localAccounts.bootstrapAdminUserName` (for example `admin`) and put an initial password in the Api Secret under
   `local-admin-password`. Example: `ci/local-accounts-values.yaml`.
2. Install. Sign in to the dashboard with that user name and password. You are asked for a new password at once. The
   setting only works while no Platform Admin exists, so it cannot be used to take over the installation later.
3. Create the worker pools (Administration → Workers → Create pool). Then issue a key for each pool on the same page
   under Worker keys. The key is shown once.
4. Put the key in the pool's Secret:
   `kubectl patch secret mcp-sentinel-worker -p '{"stringData":{"worker-key":"sntw_…"}}'`.
   Until the key is there, the worker pods report `CreateContainerConfigError`. Kubernetes keeps retrying and starts
   them once the key exists; nothing needs to be restarted.
5. Add the other people under Administration → Users → New user. Each gets a temporary password that must be
   changed at the first sign-in.

Revoking a key in the dashboard stops every worker that uses it at its next request. To replace a key, issue a new one,
patch the Secret and restart the pool: `kubectl rollout restart deployment/<release>-worker-<pool>`.

With an identity provider, local accounts can be enabled as well (for example an emergency account), and a single pool
can use a worker key (`credentials: workerKey` on the pool) while the others keep client credentials.

## Upgrades

The migration Job runs first, under the migrator login (expand first, DEPLOYMENT §7). After it, the DBA runs
`deployment/sql/10-roles.sql` again. That script is idempotent, and its DENY rules (for example, append-only release
assessments) can only reach tables that exist, and new tables arrive with migrations. The migrator login is not
allowed to change permissions. Append-only tables are also protected by triggers, which the migrations create.

Drill (2026-12-18, SQL Server 2022): on a database prepared with `00-database.sql` and `10-roles.sql`, the migrator
image ran under a login with only `sentinel_migrator` and applied all 19 migrations, including the triggers. A
second run applied nothing.

## Install

```bash
helm upgrade --install sentinel deployment/helm/mcp-sentinel -n sentinel -f my-values.yaml
```

Start `my-values.yaml` from `mcp-sentinel/ci/production-values.yaml`. It has two pools in separate zones, an ingress
that terminates TLS, and restricted egress. After the first install, create each worker pool in the dashboard
(Administration → Workers → Create pool). Workers retry registration until their pool exists.

## What the chart enforces

- **Pods.** Every pod runs as non-root (UID 1654, the .NET chiseled images' `app` user) on a read-only root file
  system. All capabilities are dropped, the `RuntimeDefault` seccomp profile applies, and no service-account token is
  mounted. Only `/tmp` is writable (`emptyDir` with a size limit).
- **Api.**
  - It serves HTTPS on 8443 with its own certificate, and it is behind a `NetworkPolicy` (ingress on 8443 from
    `networkPolicy.apiIngressFrom`).
  - Probes: startup and liveness use `/health/live`; readiness uses `/health/ready`, which is not ready while SQL is
    unreachable, a migration is pending or the key ring cannot be used.
  - Rolling updates keep every replica serving (`maxUnavailable: 0`). With two or more replicas, a
    PodDisruptionBudget keeps one available.
- **Workers.**
  - Each pool is its own Deployment and NetworkPolicy: no inbound traffic. Outbound traffic may go only to DNS, the
    Api, `networkPolicy.brokerEgress` (RabbitMQ and the IdP), and the pool's `egressTargets`.
  - `platformNetworks` is passed to the worker as well, so its egress policy refuses the platform's own networks
    even when a project's rule would allow them (SECURITY §8.2).
- **Values.** Missing required values stop the render with a message: a way to sign in (an identity provider or local
  accounts), the IdP issuer for client-credentials workers, the ingress host, broker egress. Invalid pool names and
  worker credential types stop it too.

## Known limits

- **Worker health.** The worker has no HTTP health endpoint, so its pods have no probes. Kubernetes restarts a worker
  whose process exits, and the platform's worker list shows liveness through heartbeats.
- **Scaling down workers.** Drain the worker in the dashboard first. On SIGTERM, running items stop and are re-queued
  once their lease expires (60 s by default).
- **stdio MCP servers.** A stdio server is started inside the worker container, so the worker image must contain it.
  The chart does not add servers to the image.
- **Tested environments.** The chart is checked by `helm lint`, by a server-side dry run against a Kubernetes API
  server, and by the chart tests (`tests/McpSentinel.Api.Tests/HelmChartTests.cs`). On 2026-12-19 it was installed
  on a one-node kind cluster (Kubernetes 1.37) without an identity provider, with the real images, SQL Server 2022 and
  RabbitMQ 4.4. The migration Job ran, the Api became ready, and the first administrator signed in and had to change
  the password. The pool and its key were created in the dashboard, and the worker waited for its key, then registered.
  Revoking the key refused its next heartbeat (401). A `helm upgrade` ran too. Not checked there: an install with an
  identity provider, whether the cluster enforces the NetworkPolicies (only that they apply), and the Ingress. It has
  not run on OpenShift.
  OpenShift assigns its own UIDs, so there you remove `runAsUser`, `runAsGroup` and `fsGroup` from
  `podSecurityContext`.
