# Runbooks

Operating procedures for MCP TestLab in production (DEPLOYMENT §11). Each runbook names the endpoints and settings
it uses; all of them exist in the current code. Steps marked *(planned)* describe designed behaviour that is not built
yet.

| Runbook | When |
|---|---|
| [upgrade.md](upgrade.md) | Every release |
| [restore.md](restore.md) | Database loss, corruption, or the quarterly drill |
| [key-rotation.md](key-rotation.md) | The key ring certificate nears expiry or is suspected compromised; IdP client secrets rotate |
| [worker-pool-onboarding.md](worker-pool-onboarding.md) | A new trust zone (e.g. the orders systems) needs its own workers |
| [incident-response.md](incident-response.md) | A credential, worker or account is suspected compromised; jobs stall |

Conventions: `API` means `https://<sentinel>/api/v1`, called by a person with the named permission (dashboard session
or personal API token). All changes listed here are audited; check `GET API/audit-events` afterwards.
