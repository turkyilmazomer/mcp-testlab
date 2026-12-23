import { Button, Field, Input, MessageBar, MessageBarBody, Select, makeStyles, mergeClasses, tokens } from "@fluentui/react-components";
import { Key20Regular, Server20Regular, Stack20Regular } from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { unwrap, useClient, type Schemas } from "../api";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";
import {
  Chip,
  Code,
  CommandBlock,
  ConfirmDialog,
  DataTable,
  EmptyState,
  ErrorMessage,
  LoadingState,
  PageHeader,
  Panel,
  Reveal,
  Section,
  StatusDot,
  useFormat,
  useNotify,
  type Column,
  type Tone,
} from "../ui";

type Action = "drain" | "disable" | "activate";

const statusTone: Record<string, Tone> = { active: "good", draining: "warn", disabled: "bad" };

const useStyles = makeStyles({
  form: {
    display: "grid",
    gap: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    gridTemplateColumns: "repeat(3, minmax(0, 1fr)) auto",
    alignItems: "start",
    "@media (max-width: 900px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  formTwo: { gridTemplateColumns: "repeat(2, minmax(0, 1fr)) auto" },
  formTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  formIntro: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  submit: { justifySelf: "start", marginBlockStart: "22px" },
  cell: { display: "inline-flex", alignItems: "center", gap: tokens.spacingHorizontalS },
  rowActions: { display: "inline-flex", gap: tokens.spacingHorizontalXS, justifyContent: "flex-end" },
  muted: { color: tokens.colorNeutralForeground3 },
  stack: { display: "grid", gap: tokens.spacingVerticalM },
});

/**
 * Worker pools and the workers serving them (DEPLOYMENT §7): before an upgrade or a scale-down an operator drains a
 * worker — its running jobs finish, it takes no new ones — and reactivates it afterwards. Needs workers.manage.
 */
export function WorkersPage() {
  const client = useClient();
  const { t, formatDateTime } = useI18n();
  const f = useFormat();
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [key, setKey] = useState("");
  const [name, setName] = useState("");
  const [zone, setZone] = useState("");
  const [removing, setRemoving] = useState<Schemas["WorkerDto"] | null>(null);
  // Draining or disabling stops a worker taking jobs: asked first, and said plainly when it is the pool's last one
  // (a drained worker left tests waiting with nothing saying why).
  const [stopping, setStopping] = useState<{ worker: Schemas["WorkerDto"]; action: Action } | null>(null);
  const pools = useQuery({ queryKey: ["worker-pools"], queryFn: () => unwrap(client.GET("/api/v1/worker-pools")) });
  const workers = useQuery({ queryKey: ["workers"], queryFn: () => unwrap(client.GET("/api/v1/workers")), refetchInterval: 15_000 });
  const keys = useWorkerKeys();
  const createPool = useMutation({
    mutationFn: () => unwrap(client.POST("/api/v1/worker-pools", { body: { key, name, networkZone: zone } })),
    onSuccess: async (created) => {
      setKey("");
      setName("");
      setZone("");
      notify(t("workers.poolCreated", { key: created.key }));
      await queryClient.invalidateQueries({ queryKey: ["worker-pools"] });
    },
  });
  const setStatus = useMutation({
    mutationFn: ({ id, action }: { id: string; action: Action }) =>
      unwrap(client.POST("/api/v1/workers/{workerId}/{action}", { params: { path: { workerId: id, action } } })),
    onSuccess: (updated) => {
      setStopping(null);
      queryClient.setQueryData<Schemas["WorkerDto"][]>(["workers"], (list) => list?.map((w) => (w.id === updated.id ? updated : w)));
    },
  });

  const submit = (e: FormEvent) => {
    e.preventDefault();
    createPool.mutate();
  };
  const remove = useMutation({
    mutationFn: (id: string) => unwrap(client.DELETE("/api/v1/workers/{workerId}", { params: { path: { workerId: id } } })),
    onSuccess: async () => {
      setRemoving(null);
      await queryClient.invalidateQueries({ queryKey: ["workers"] });
    },
  });
  const actions = (w: Schemas["WorkerDto"]): Action[] =>
    w.status === "active" ? ["drain", "disable"] : w.status === "draining" ? ["activate", "disable"] : ["activate"];

  const list = workers.data ?? [];
  const live = list.filter((w) => w.live);

  const workerColumns: Column<Schemas["WorkerDto"]>[] = [
    { key: "instance", header: t("workers.instance"), sort: (w) => w.instanceName, cell: (w) => <Code plain>{w.instanceName}</Code> },
    { key: "pool", header: t("workers.pool"), sort: (w) => w.pool, cell: (w) => w.pool },
    {
      key: "status",
      header: t("workers.status"),
      sort: (w) => `${w.live ? 0 : 1}${w.status}`,
      cell: (w) => (
        <span className={styles.cell}>
          <StatusDot tone={w.live ? (statusTone[w.status] ?? "neutral") : "neutral"}>{t(`workers.status.${w.status}` as MessageKey)}</StatusDot>
          {!w.live && <Chip tone="neutral">{t("workers.notLive")}</Chip>}
        </span>
      ),
    },
    {
      key: "heartbeat",
      header: t("workers.lastHeartbeat"),
      sort: (w) => w.lastHeartbeatUtc,
      cell: (w) => <span title={formatDateTime(w.lastHeartbeatUtc)}>{f.relative(w.lastHeartbeatUtc)}</span>,
    },
    { key: "running", header: t("workers.running"), align: "end", sort: (w) => w.runningJobs, cell: (w) => w.runningJobs },
    { key: "version", header: t("workers.version"), sort: (w) => w.version, cell: (w) => <Code plain>{w.version}</Code>, minor: true },
    {
      key: "actions",
      header: t("workers.actions"),
      align: "end",
      cell: (w) => (
        <span className={styles.rowActions}>
          {!w.live && w.runningJobs === 0 && (
            <Button size="small" appearance="subtle" onClick={() => setRemoving(w)} aria-label={t("workers.removeNamed", { instance: w.instanceName })}>
              {t("workers.removeShort")}
            </Button>
          )}
          {w.live &&
            actions(w).map((action) => (
              <Button
                key={action}
                size="small"
                appearance="subtle"
                disabled={setStatus.isPending}
                aria-label={t(`workers.action.${action}Named` as MessageKey, { instance: w.instanceName })}
                onClick={() => (action === "activate" ? setStatus.mutate({ id: w.id, action }) : setStopping({ worker: w, action }))}
              >
                {t(`workers.action.${action}` as MessageKey)}
              </Button>
            ))}
        </span>
      ),
    },
  ];

  const poolColumns: Column<Schemas["WorkerPoolDto"]>[] = [
    { key: "key", header: t("workers.poolKey"), sort: (p) => p.key, cell: (p) => <Code plain>{p.key}</Code> },
    { key: "name", header: t("workers.poolName"), sort: (p) => p.name, cell: (p) => p.name },
    { key: "zone", header: t("workers.zone"), sort: (p) => p.networkZone, cell: (p) => p.networkZone },
    {
      key: "live",
      header: t("workers.liveWorkers"),
      align: "end",
      sort: (p) => live.filter((w) => w.pool === p.key).length,
      cell: (p) => (workers.data ? live.filter((w) => w.pool === p.key).length : "—"),
    },
  ];

  return (
    <>
      <PageHeader title={t("workers.title")} intro={t("workers.intro")} />

      <Section title={t("workers.workers")} description={t("workers.drainHelp")} id="workers">
        {workers.isError && <ErrorMessage error={workers.error} />}
        {(setStatus.isError || remove.isError) && <ErrorMessage error={setStatus.error ?? remove.error} />}
        {workers.isPending ? (
          <LoadingState rows={3} />
        ) : (
          workers.data && (
            <DataTable
              rows={list}
              columns={workerColumns}
              rowKey={(w) => w.id}
              label={t("workers.workers")}
              search={list.length > 10 ? (w) => `${w.instanceName} ${w.pool} ${w.version} ${w.clientId}` : undefined}
              searchLabel={t("workers.search")}
              initialSort={{ key: "status", dir: "ascending" }}
              empty={
                <EmptyState icon={<Server20Regular />} title={t("workers.none")}>
                  {t("workers.noneText")}
                </EmptyState>
              }
            />
          )
        )}
      </Section>

      <Section title={t("workers.pools")} description={t("workers.poolsIntro")} id="pools">
        <div className={styles.stack}>
          <div className={styles.stack}>
            {pools.isError && <ErrorMessage error={pools.error} />}
            {pools.isPending ? (
              <LoadingState rows={2} />
            ) : (
              pools.data && (
                <DataTable
                  rows={pools.data}
                  columns={poolColumns}
                  rowKey={(p) => p.key}
                  label={t("workers.pools")}
                  empty={
                    <EmptyState compact icon={<Stack20Regular />} title={t("workers.noPools")}>
                      {t("workers.noPoolsText")}
                    </EmptyState>
                  }
                />
              )
            )}
          </div>
          <Reveal label={t("workers.newPool")}>
            <Panel labelledBy="create-pool-title">
              <h3 id="create-pool-title" className={styles.formTitle}>
                {t("workers.createPool")}
              </h3>
              <form className={styles.form} onSubmit={submit} aria-label={t("workers.createPool")}>
                <Field label={t("workers.poolKey")} required hint={t("workers.poolKeyHint")}>
                  {/* Capitals and spaces are not part of a key: made one as the person types, instead of refused afterwards. */}
                  <Input value={key} onChange={(_, d) => setKey(d.value.toLowerCase().replace(/\s+/g, "-"))} />
                </Field>
                <Field label={t("workers.poolName")} required>
                  <Input value={name} onChange={(_, d) => setName(d.value)} />
                </Field>
                <Field label={t("workers.zone")} required>
                  <Input value={zone} onChange={(_, d) => setZone(d.value)} />
                </Field>
                <Button type="submit" appearance="primary" className={styles.submit} disabled={createPool.isPending}>
                  {t("workers.createPool")}
                </Button>
              </form>
              {createPool.isError && <ErrorMessage error={createPool.error} />}
            </Panel>
          </Reveal>
        </div>
      </Section>

      <WorkerKeys pools={pools.data?.map((p) => p.key) ?? []} keys={keys} />

      <ConfirmDialog
        open={!!stopping}
        title={stopping ? t(`workers.action.${stopping.action}Named` as MessageKey, { instance: stopping.worker.instanceName }) + "?" : ""}
        confirmLabel={stopping ? t(`workers.action.${stopping.action}` as MessageKey) : ""}
        busy={setStatus.isPending}
        onConfirm={() => stopping && setStatus.mutate({ id: stopping.worker.id, action: stopping.action })}
        onCancel={() => setStopping(null)}
      >
        <p>{stopping && t(stopping.action === "drain" ? "workers.drainText" : "workers.disableText")}</p>
        {stopping && !list.some((w) => w.id !== stopping.worker.id && w.live && w.status === "active" && w.pool === stopping.worker.pool) && (
          <MessageBar intent="warning" layout="multiline">
            <MessageBarBody>{t("workers.lastInPool", { pool: stopping.worker.pool })}</MessageBarBody>
          </MessageBar>
        )}
        {setStatus.isError && <ErrorMessage error={setStatus.error} />}
      </ConfirmDialog>

      <ConfirmDialog
        open={!!removing}
        title={t("workers.removeTitle", { instance: removing?.instanceName ?? "" })}
        confirmLabel={t("workers.remove")}
        busy={remove.isPending}
        onConfirm={() => removing && remove.mutate(removing.id)}
        onCancel={() => setRemoving(null)}
      >
        {t("workers.removeText")}
      </ConfirmDialog>
    </>
  );
}

/**
 * Worker keys (SECURITY §3.2): a worker started with one needs no identity provider. The key is shown once; set it as
 * Sentinel__Worker__WorkerKey on the worker. Revoking it stops every worker using it at its next request.
 */
function WorkerKeys({ pools, keys }: { pools: string[]; keys: ReturnType<typeof useWorkerKeys> }) {
  const client = useClient();
  const { t, formatDateTime } = useI18n();
  const f = useFormat();
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [name, setName] = useState("");
  const [pool, setPool] = useState("");
  const [revoking, setRevoking] = useState<Schemas["WorkerKeyDto"] | null>(null);
  const create = useMutation({
    mutationFn: () => unwrap(client.POST("/api/v1/worker-keys", { body: { name, pools: [pool || "*"] } })),
    onSuccess: async () => {
      setName("");
      await queryClient.invalidateQueries({ queryKey: ["worker-keys"] });
    },
  });
  const revoke = useMutation({
    mutationFn: (keyId: string) => unwrap(client.DELETE("/api/v1/worker-keys/{keyId}", { params: { path: { keyId } } })),
    onSuccess: async () => {
      if (revoking) notify(t("workerKeys.revokedNamed", { name: revoking.name }));
      setRevoking(null);
      await queryClient.invalidateQueries({ queryKey: ["worker-keys"] });
    },
  });
  const submit = (e: FormEvent) => {
    e.preventDefault();
    create.mutate();
  };
  const columns: Column<Schemas["WorkerKeyDto"]>[] = [
    { key: "name", header: t("workerKeys.name"), sort: (k) => k.name, cell: (k) => <Code plain>{k.name}</Code> },
    { key: "prefix", header: t("workerKeys.prefix"), cell: (k) => <Code>{k.prefix}</Code> },
    {
      key: "pools",
      header: t("workerKeys.pools"),
      sort: (k) => k.pools.join(","),
      cell: (k) => k.pools.map((p) => (p === "*" ? t("workerKeys.allPools") : p)).join(", "),
    },
    {
      key: "used",
      header: t("workerKeys.lastUsed"),
      sort: (k) => k.lastUsedUtc,
      cell: (k) => (k.lastUsedUtc ? <span title={formatDateTime(k.lastUsedUtc)}>{f.relative(k.lastUsedUtc)}</span> : <span className={styles.muted}>{t("workerKeys.neverUsed")}</span>),
      minor: true,
    },
    {
      key: "status",
      header: t("workers.status"),
      sort: (k) => (k.revokedUtc ? 1 : 0),
      cell: (k) => (k.revokedUtc ? <Chip tone="neutral">{t("workerKeys.revoked")}</Chip> : <Chip tone="good">{t("workerKeys.active")}</Chip>),
    },
    {
      key: "actions",
      header: t("workers.actions"),
      align: "end",
      cell: (k) =>
        !k.revokedUtc && (
          <Button size="small" appearance="subtle" onClick={() => setRevoking(k)} aria-label={t("workerKeys.revokeNamed", { name: k.name })}>
            {t("workerKeys.revoke")}
          </Button>
        ),
    },
  ];
  return (
    <Section title={t("workerKeys.title")} description={t("workerKeys.intro")} id="worker-keys">
      <div className={styles.stack}>
        <div className={styles.stack}>
          {keys.isError && <ErrorMessage error={keys.error} />}
          {revoke.isError && <ErrorMessage error={revoke.error} />}
          {keys.isPending ? (
            <LoadingState rows={2} />
          ) : (
            keys.data && (
              <DataTable
                rows={keys.data}
                columns={columns}
                rowKey={(k) => k.id}
                label={t("workerKeys.title")}
                initialSort={{ key: "status", dir: "ascending" }}
                empty={
                  <EmptyState compact icon={<Key20Regular />} title={t("workerKeys.none")}>
                    {t("workerKeys.noneText")}
                  </EmptyState>
                }
              />
            )
          )}
          {create.data && (
            <MessageBar intent="success" role="status" layout="multiline">
              <MessageBarBody>
                <div>{t("workerKeys.created", { name: create.data.key.name })}</div>
                <CommandBlock command={`Sentinel__Worker__WorkerKey=${create.data.secret}`} />
              </MessageBarBody>
            </MessageBar>
          )}
        </div>
        <Reveal label={t("workerKeys.new")}>
          <Panel labelledBy="create-key-title">
            <h3 id="create-key-title" className={styles.formTitle}>
              {t("workerKeys.create")}
            </h3>
            <form className={mergeClasses(styles.form, styles.formTwo)} onSubmit={submit} aria-label={t("workerKeys.create")}>
              <Field label={t("workerKeys.name")} required hint={t("workerKeys.nameHint")}>
                <Input value={name} onChange={(_, d) => setName(d.value)} />
              </Field>
              <Field label={t("workerKeys.pool")}>
                <Select value={pool} onChange={(_, d) => setPool(d.value)}>
                  <option value="">{t("workerKeys.allPools")}</option>
                  {pools.map((p) => (
                    <option key={p} value={p}>
                      {p}
                    </option>
                  ))}
                </Select>
              </Field>
              <Button type="submit" appearance="secondary" className={styles.submit} disabled={create.isPending || !name}>
                {t("workerKeys.create")}
              </Button>
            </form>
            {create.isError && <ErrorMessage error={create.error} />}
          </Panel>
        </Reveal>
      </div>
      <ConfirmDialog
        open={!!revoking}
        title={t("workerKeys.revokeTitle", { name: revoking?.name ?? "" })}
        confirmLabel={t("workerKeys.revoke")}
        busy={revoke.isPending}
        onConfirm={() => revoking && revoke.mutate(revoking.id)}
        onCancel={() => setRevoking(null)}
      >
        {t("workerKeys.revokeText")}
      </ConfirmDialog>
    </Section>
  );
}

function useWorkerKeys() {
  const client = useClient();
  return useQuery({ queryKey: ["worker-keys"], queryFn: () => unwrap(client.GET("/api/v1/worker-keys")) });
}
