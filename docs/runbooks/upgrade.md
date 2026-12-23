# Upgrade

Order (DEPLOYMENT §7): back up → migrate (expand) → re-apply roles → Api rolling update → workers drained and rolled.

1. **Back up.** Take a full backup (or confirm the last log backup is recent). Note the release you are leaving.
2. **Migrate.** With Helm the pre-upgrade Job does it (`helm upgrade …`); otherwise run the migrator image under the
   `sentinel_migrator` login:
   `docker run --rm <registry>/migrator:<tag> --connection "<migrator connection string>"`.
   Running it twice is safe (it applies only pending migrations). A failed Job stops the upgrade before any Api pod
   changes.
3. **Re-apply roles (DBA).** Run `deployment/sql/10-roles.sql` against the database. It is idempotent; DENY rules reach
   new tables only after the migration created them.
4. **Api.** The rolling update keeps every replica serving (`maxUnavailable: 0`). A new pod is ready only when
   `/health/ready` reports the database reachable, no pending migration and the key ring usable — a pod of the new
   release on an old schema stays not ready, which is the signal that step 2 did not run.
5. **Workers, one pool at a time.**
   1. Dashboard → Administration → Workers (or `POST API/workers/{id}/drain`, permission `workers.manage`) for each
      worker of the pool. A draining worker finishes its running jobs and takes no new ones; queued work waits in the
      broker.
   2. Wait until its *Running jobs* is 0.
   3. Roll the pool's Deployment. New pods register as new, active workers; the drained registrations stop
      heartbeating and are shown as *No heartbeat*, then drop out of the list after 24 hours.
   - Without draining, SIGTERM stops running items; their leases expire (60 s by default) and the reaper re-queues
     them for another worker. Nothing is lost, but the items run again.
6. **Verify.** `GET API/me` answers; run a small execution on each pool; `POST API/audit-events/verify`
   (`audit.read`) reports the chain intact.

Rollback: application rollback is safe while the release only *expanded* the schema. A database rollback is a restore
([restore.md](restore.md)).
