# Restore

The database is the only state that matters: RabbitMQ holds no authoritative state, Api and workers are stateless.
Secrets and sessions are protected by the key ring stored in the database **and** the key ring certificate, which is
not in the database (escrowed in the enterprise PKI, DEPLOYMENT §8). A restore without that certificate brings back
the data but not the secrets.

## Restore the database

1. Stop the Api's writes: scale the Api to 0 (or take it out of the load balancer) and drain or stop the workers.
2. Restore the full backup, then differentials and logs to the chosen point (DBA standard procedure), under the same
   database name, or under a new name and repoint `ConnectionStrings:Sentinel`.
3. Run `deployment/sql/10-roles.sql` and check the application login is mapped to its user (logins live on the server,
   users in the database: after a restore to another server, re-map with `ALTER USER … WITH LOGIN = …`).
4. Start one Api instance. `/health/ready` must report `database` and `key-ring` healthy. A key-ring failure means
   the certificate (or a previous certificate) the keys were protected with is not configured: see
   [key-rotation.md](key-rotation.md).
5. `POST API/audit-events/verify` (`audit.read`): the chain must verify; compare its head with the last exported anchor.
6. Scale the Api and workers back. Jobs whose leases expired are re-queued by the reaper; jobs left `Queued` are
   re-published to the broker after 300 s (`Sentinel:Dispatch:RepublishQueuedAfterSeconds`), so a lost broker is
   recovered without manual action.

## Drill (quarterly)

`deployment/sql/drill/restore-drill.sql` backs up (COPY_ONLY — the regular backup chain is untouched), verifies the
backup, restores it under a name ending in `Drill`, runs DBCC CHECKDB and compares every table with the source:

```bash
sqlcmd -b -I -v Source=Sentinel Target=SentinelRestoreDrill BackupFile=/backup/drill.bak DataDir=/var/opt/mssql/data \
       -i deployment/sql/drill/restore-drill.sql
```

Then start an Api instance against the restored copy **without** a broker setting (it must never dispatch the copy's
outbox to the live workers) and check `/health/ready` as in step 4. For the development stack,
`deployment/sql/drill/compose-drill.sh` does all of it and removes the copy afterwards.

Result 2026-12-18 (compose stack, SQL Server 2022): backup verified, DBCC CHECKDB clean, 70 of 71 tables identical
(the live worker heartbeat table changed during the drill), restored copy ready with the key ring usable.
