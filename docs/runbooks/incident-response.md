# Incident response

First: record what you see; every action below is audited, and `POST API/audit-events/verify` (`audit.read`)
confirms the audit chain was not altered.

| Suspicion | Contain | Then |
|---|---|---|
| A CI token leaked | `DELETE API/projects/{p}/ci-tokens/{id}` (`project.manage`) | Review the token's audit events (`GET API/audit-events`, actor = token); issue a new token |
| A personal API token leaked | Its owner deletes it (`DELETE API/me/tokens/{id}`); an administrator disables the account if the owner cannot be reached (`POST API/users/{id}/disable`, `users.manage`) | Review the user's audit events |
| A user account is compromised | `POST API/users/{id}/disable` (`users.manage`); disable the account in the IdP | Review its role assignments and audit events; re-enable after the IdP reset |
| A worker host is compromised | Administration → Workers → *Disable* (or `POST API/workers/{id}/disable`): its claims are refused at once; rotate the zone's worker client secret in the IdP ([key-rotation.md](key-rotation.md)) | Rebuild the host; review jobs it ran (attempts list the worker) |
| A stored secret leaked | Rotate it at its source, then `PUT API/projects/{p}/secrets/{name}` with the new value | Bindings stay; check which environments use it |
| The key ring certificate leaked | [key-rotation.md](key-rotation.md), compromised case | Rotate every stored secret at its source |
| Jobs stall in a pool | Administration → Workers: are there live, active workers in the pool? Draining or disabled ones take nothing | Broker: the pool queue `sentinel.jobs.{pool}` and the dead-letter queue `sentinel.jobs.dead` (a message there was malformed or refused repeatedly) |
| An MCP server behaves maliciously in a run | Block or stub the tool (tool policies of the server environment) or remove the network rule | Triage the failing items (Triage page); runs keep their evidence (place them on legal hold if needed) |

Evidence preservation: put the affected executions on legal hold (execution page → *Place on legal hold*, or
`PUT API/projects/{p}/executions/{id}/legal-hold`, `project.manage`) so retention does not delete their evidence.
