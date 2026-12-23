import { Button, MessageBar, MessageBarActions, MessageBarBody } from "@fluentui/react-components";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { unwrap, useClient, type Schemas } from "./api";
import { useI18n } from "./i18n";
import type { MessageKey } from "./messages";

type Worker = Pick<Schemas["WorkerDto"], "pool" | "live" | "runningJobs">;

/**
 * Why a job that nobody has taken is still waiting, from what the platform knows about its workers. `workers`: those
 * registered lately, or undefined when the person may not see them (then only the general words can be said). `pool`:
 * the pool the job waits in, when the connection names one.
 */
export function waitReason(workers: Worker[] | undefined, pool: string | null | undefined): { key: MessageKey; values?: Record<string, string> } {
  if (!workers) return { key: "wait.noWorker" };
  const live = workers.filter((w) => w.live);
  // Registered and not live: a worker registers first and reports only once it reads its queue. One that cannot sign in
  // to the broker stays like this for ever (found in real use, twice: 2026-12-20 and 2026-12-21).
  if (live.length === 0) return { key: workers.length > 0 ? "wait.registeredNotWorking" : "wait.noneStarted" };
  const mine = pool ? live.filter((w) => w.pool === pool) : live;
  if (mine.length === 0) return { key: "wait.otherPool", values: { pool: pool!, pools: [...new Set(live.map((w) => w.pool))].sort().join(", ") } };
  if (mine.every((w) => w.runningJobs > 0)) return { key: "wait.busy", values: { count: String(mine.reduce((n, w) => n + w.runningJobs, 0)) } };
  return { key: "wait.notDelivered", values: { pool: mine[0]!.pool } };
}

/**
 * A job (writing tests, a discovery, preparing a sign-in) is done by a worker. While none has taken it the page used to
 * show "working…" for ever, and then one sentence that sent the person to ask an administrator. After a while this looks
 * at the workers and says which of the reasons it is, in plain words, and lets the person stop waiting. `environment`:
 * where the job runs, so that a job waiting in a pool without a worker can be told from one that is only queued.
 */
export function WorkerWait({ waiting, onGiveUp, afterMs = 20000, environment }: {
  waiting: boolean;
  onGiveUp?: () => void;
  afterMs?: number;
  environment?: { projectKey: string; serverKey: string; environmentKey: string };
}) {
  const { t } = useI18n();
  const client = useClient();
  const [long, setLong] = useState(false);
  useEffect(() => {
    setLong(false);
    if (!waiting) return;
    const timer = setTimeout(() => setLong(true), afterMs);
    return () => clearTimeout(timer);
  }, [waiting, afterMs]);
  const shown = waiting && long;
  // Only people who may manage workers may list them; for everyone else the request is refused and the general words stay.
  const workers = useQuery({ queryKey: ["workers", "waiting"], queryFn: () => unwrap(client.GET("/api/v1/workers")), enabled: shown, retry: false, refetchInterval: 5000 });
  const server = useQuery({
    queryKey: ["server", "waiting", environment?.projectKey, environment?.serverKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}", { params: { path: { projectKey: environment!.projectKey, serverKey: environment!.serverKey } } })),
    enabled: shown && !!environment,
    retry: false,
  });
  if (!shown) return null;
  const pool = server.data?.environments.find((e) => e.environment === environment?.environmentKey)?.workerPool ?? null;
  const reason = waitReason(workers.isSuccess ? workers.data : undefined, pool);
  return (
    <MessageBar intent="warning" layout="multiline">
      <MessageBarBody>{t(reason.key, reason.values)}</MessageBarBody>
      {onGiveUp && (
        <MessageBarActions>
          <Button size="small" onClick={onGiveUp}>{t("wait.giveUp")}</Button>
        </MessageBarActions>
      )}
    </MessageBar>
  );
}
