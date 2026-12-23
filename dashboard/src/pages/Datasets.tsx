import {
  Button,
  Checkbox,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Input,
  Select,
  makeStyles,
  mergeClasses,
  tokens,
} from "@fluentui/react-components";
import { Add16Regular, ArrowSync16Regular, Archive16Regular, Database20Regular, Delete16Regular, Edit16Regular, Play16Regular } from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { Link, useNavigate, useParams, useSearchParams } from "react-router";
import { hasProject, unwrap, useClient, useMe, type Schemas } from "../api";
import { useI18n } from "../i18n";
import { kindOf, kinds } from "./testKind";
import { DatasetBaselines, DatasetGate } from "./Gates";
import type { MessageKey } from "../messages";
import {
  ButtonLink,
  Chip,
  Code,
  ConfirmDialog,
  DataTable,
  EmptyState,
  ErrorMessage,
  useReturnFocus,
  LoadingState,
  PageHeader,
  Panel,
  Section,
  useFormat,
  useNotify,
  type Column,
  type Tone,
} from "../ui";

type Summary = Schemas["DatasetSummaryDto"];
type VersionSummary = Schemas["DatasetVersionSummaryDto"];
type Entry = Schemas["DatasetVersionDto"]["entries"][number];

const useStyles = makeStyles({
  form: { display: "grid", gap: tokens.spacingVerticalM },
  formRow: { display: "flex", gap: tokens.spacingHorizontalM, alignItems: "flex-end", flexWrap: "wrap" },
  grow: { flex: "1 1 18rem", minWidth: 0 },
  panels: { display: "grid", gap: tokens.spacingHorizontalM, gridTemplateColumns: "repeat(auto-fit, minmax(min(24rem, 100%), 1fr))", alignItems: "start" },
  panelTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  hint: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, overflowWrap: "anywhere" },
  binds: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, overflowWrap: "anywhere" },
  inline: { display: "inline-flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  sub: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  steps: {
    listStyleType: "none",
    margin: 0,
    padding: 0,
    display: "grid",
    gap: tokens.spacingHorizontalM,
    gridTemplateColumns: "repeat(auto-fit, minmax(min(15rem, 100%), 1fr))",
    counterReset: "how",
  },
  step: {
    display: "grid",
    gridTemplateColumns: "22px minmax(0, 1fr)",
    gap: tokens.spacingHorizontalS,
    padding: tokens.spacingHorizontalM,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    color: tokens.colorNeutralForeground2,
    fontSize: tokens.fontSizeBase200,
  },
  stepNumber: {
    width: "20px",
    height: "20px",
    borderRadius: "50%",
    display: "inline-flex",
    alignItems: "center",
    justifyContent: "center",
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
  },
  diff: { listStyleType: "none", margin: 0, padding: 0, border: `1px solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusLarge, overflow: "hidden" },
  diffRow: {
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalS,
    padding: `5px ${tokens.spacingHorizontalM}`,
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    ":first-child": { borderTop: "none" },
    fontFamily: tokens.fontFamilyMonospace,
    fontSize: tokens.fontSizeBase200,
  },
  mark: { width: "1ch", fontWeight: tokens.fontWeightSemibold, textAlign: "center" },
  plus: { color: tokens.colorPaletteGreenForeground1 },
  minus: { color: tokens.colorPaletteRedForeground1 },
  tilde: { color: tokens.colorPaletteMarigoldForeground1 },
  same: { color: tokens.colorNeutralForeground3 },
  compare: { display: "flex", gap: tokens.spacingHorizontalM, alignItems: "flex-end", flexWrap: "wrap" },
  compareField: { minWidth: "8rem" },
});

const stateTone: Record<string, Tone> = { published: "good", draft: "info", retired: "bad" };

const datasetsHref = (projectKey: string) => `/projects/${encodeURIComponent(projectKey)}/datasets`;

function useStateName() {
  const { t } = useI18n();
  return (state: string) => {
    const key = `dataset.stateName.${state}` as MessageKey;
    const text = t(key);
    return text === key ? state : text;
  };
}

export function DatasetsPage() {
  const { projectKey = "" } = useParams();
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const navigate = useNavigate();
  const notify = useNotify();
  const me = useMe().data;
  const path = { projectKey };
  const datasets = useQuery({ queryKey: ["datasets", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/datasets", { params: { path } })) });
  const servers = useQuery({ queryKey: ["servers", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers", { params: { path } })) });
  const [form, setForm] = useState({ key: "", name: "", server: "" });
  const [creating, setCreating] = useState(false);
  useReturnFocus(creating);
  const create = useMutation({
    mutationFn: () => unwrap(client.POST("/api/v1/projects/{projectKey}/datasets", { params: { path }, body: { key: form.key, name: form.name, server: form.server, description: null } })),
    onSuccess: (d) => {
      notify(t("datasets.created"));
      navigate(`${datasetsHref(projectKey)}/${encodeURIComponent(d.key)}`);
    },
  });
  const manage = hasProject(me, projectKey, "datasets.manage");
  const queryClient = useQueryClient();
  const [deleting, setDeleting] = useState<Summary | null>(null);
  const remove = useMutation({
    mutationFn: (datasetKey: string) => unwrap(client.DELETE("/api/v1/projects/{projectKey}/datasets/{datasetKey}", { params: { path: { projectKey, datasetKey } } })),
    onSuccess: async () => {
      setDeleting(null);
      notify(t("datasets.deleted"));
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ["datasets", projectKey] }),
        queryClient.invalidateQueries({ queryKey: ["executions", projectKey] }),
      ]);
    },
  });
  const canCreate = !!form.key && !!form.name && !!form.server && !create.isPending;
  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (canCreate) create.mutate();
  };

  const columns: Column<Summary>[] = [
    {
      key: "name",
      header: t("datasets.name"),
      sort: (d) => d.name,
      cell: (d) => <Link to={`${datasetsHref(projectKey)}/${encodeURIComponent(d.key)}`}>{d.name}</Link>,
    },
    { key: "key", header: t("datasets.key"), sort: (d) => d.key, cell: (d) => <span className={styles.sub}><Code plain>{d.key}</Code></span> },
    { key: "server", header: t("datasets.server"), sort: (d) => d.server, cell: (d) => <Code plain>{d.server}</Code> },
    {
      key: "published",
      header: t("datasets.published"),
      sort: (d) => d.publishedVersion,
      cell: (d) =>
        d.publishedVersion == null ? (
          <span className={styles.sub}>{t("datasets.notPublished")}</span>
        ) : (
          <span className={styles.inline}>
            <Chip tone="good">v{d.publishedVersion}</Chip>
            {d.publishedLabel && <span className={styles.sub}>{d.publishedLabel}</span>}
          </span>
        ),
    },
    {
      key: "draft",
      header: t("datasets.draft"),
      sort: (d) => d.draftVersion,
      cell: (d) => (d.draftVersion == null ? <span className={styles.sub}>—</span> : <Chip tone="info">v{d.draftVersion}</Chip>),
    },
    ...(manage
      ? ([
          {
            key: "actions",
            header: t("datasets.actions"),
            align: "end",
            cell: (d) => (
              <Button size="small" appearance="subtle" icon={<Delete16Regular />} aria-label={t("datasets.deleteNamed", { name: d.name })} onClick={() => setDeleting(d)}>
                {t("datasets.delete")}
              </Button>
            ),
          },
        ] as Column<Summary>[])
      : []),
  ];

  const createButton = manage && (
    <Button size="small" appearance="primary" icon={<Add16Regular />} onClick={() => setCreating(true)}>
      {t("datasets.create")}
    </Button>
  );

  return (
    <>
      {/* With no test set yet, the empty box has the button: the same one twice on a page is one too many. */}
      <PageHeader title={t("datasets.title")} intro={t("datasets.pageIntro")} action={(!!datasets.data?.length && createButton) || undefined} />
      {datasets.isError && <ErrorMessage error={datasets.error} />}
      {datasets.isPending ? (
        <LoadingState rows={4} />
      ) : (
        datasets.data && (
          <DataTable
            rows={datasets.data}
            columns={columns}
            rowKey={(d) => d.key}
            label={t("datasets.list")}
            search={datasets.data.length > 8 ? (d) => `${d.name} ${d.key} ${d.server} ${d.publishedLabel ?? ""}` : undefined}
            searchLabel={t("datasets.search")}
            initialSort={{ key: "name", dir: "ascending" }}
            empty={
              <EmptyState icon={<Database20Regular />} title={t("datasets.empty")} action={createButton || undefined}>
                {t("datasets.emptyText")}
              </EmptyState>
            }
          />
        )
      )}

      <ConfirmDialog
        open={deleting != null}
        title={t("datasets.deleteConfirmTitle", { name: deleting?.name ?? "" })}
        confirmLabel={t("datasets.deleteNow")}
        busy={remove.isPending}
        onConfirm={() => deleting && remove.mutate(deleting.key)}
        onCancel={() => {
          setDeleting(null);
          remove.reset();
        }}
      >
        <p>{t("datasets.deleteConfirm")}</p>
        {remove.isError && <ErrorMessage error={remove.error} />}
      </ConfirmDialog>

      <Section title={t("datasets.how")} description={t("datasets.howNote")}>
        <ol className={styles.steps}>
          {(["datasets.how1", "datasets.how2", "datasets.how3"] as const).map((key, i) => (
            <li key={key} className={styles.step}>
              <span className={styles.stepNumber} aria-hidden="true">
                {i + 1}
              </span>
              <span>{t(key)}</span>
            </li>
          ))}
        </ol>
      </Section>

      {/* Mounted only while open: a mounted Fluent Dialog leaves Tabster focus helpers in <body> (axe aria-hidden-focus). */}
      {creating && (
        <Dialog open={creating} onOpenChange={(_, d) => setCreating(d.open)}>
          <DialogSurface>
            <form onSubmit={submit} aria-label={t("datasets.create")}>
              <DialogBody>
                <DialogTitle>{t("datasets.create")}</DialogTitle>
                <DialogContent>
                  <div className={styles.form}>
                    <p className={styles.hint}>{t("datasets.createHint")}</p>
                    <Field label={t("datasets.name")} required>
                      <Input value={form.name} onChange={(_, d) => setForm({ ...form, name: d.value })} />
                    </Field>
                    <Field label={t("datasets.key")} required hint={t("datasets.keyHint")}>
                      <Input value={form.key} onChange={(_, d) => setForm({ ...form, key: d.value })} style={{ fontFamily: tokens.fontFamilyMonospace }} />
                    </Field>
                    <Field label={t("datasets.server")} required>
                      <Select value={form.server} onChange={(_, d) => setForm({ ...form, server: d.value })}>
                        <option value="">{t("wizard.chooseServer")}</option>
                        {servers.data?.map((s) => (
                          <option key={s.key} value={s.key}>
                            {s.name} ({s.key})
                          </option>
                        ))}
                      </Select>
                    </Field>
                    {create.isError && <ErrorMessage error={create.error} />}
                  </div>
                </DialogContent>
                <DialogActions>
                  <Button appearance="secondary" onClick={() => setCreating(false)}>
                    {t("common.cancel")}
                  </Button>
                  <Button appearance="primary" type="submit" disabled={!canCreate}>
                    {t("datasets.create")}
                  </Button>
                </DialogActions>
              </DialogBody>
            </form>
          </DialogSurface>
        </Dialog>
      )}
    </>
  );
}

type Act = { kind: "add"; tests: { scenario: string; version: number }[] } | { kind: "remove"; scenario: string } | { kind: "update" | "new" | "publish" | "retire" };

/**
 * A golden dataset (USER-WORKFLOWS §3.4): its versions; the draft assembled from approved scenarios of its server;
 * publishing bound to the manifest hash shown (a QA lead, signed in); retiring; comparing versions.
 */
export function DatasetPage() {
  const { projectKey = "", datasetKey = "" } = useParams();
  const [params, setParams] = useSearchParams();
  const { t, formatDateTime } = useI18n();
  const f = useFormat();
  const notify = useNotify();
  const stateName = useStateName();
  const styles = useStyles();
  const client = useClient();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const me = useMe().data;
  const path = { projectKey, datasetKey };
  const dataset = useQuery({ queryKey: ["dataset", projectKey, datasetKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/datasets/{datasetKey}", { params: { path } })) });
  const number = Number(params.get("v")) || dataset.data?.versions[0]?.number;
  const version = useQuery({
    queryKey: ["dataset-version", projectKey, datasetKey, number],
    enabled: number !== undefined,
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/datasets/{datasetKey}/versions/{number}", { params: { path: { ...path, number: number! } } })),
  });
  const approved = useQuery({
    queryKey: ["scenarios", projectKey, { server: dataset.data?.server }],
    enabled: !!dataset.data,
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/scenarios", { params: { path: { projectKey }, query: { server: dataset.data!.server } } })),
  });
  const [picks, setPicks] = useState<Set<string>>(new Set());
  const [label, setLabel] = useState("");
  const [reason, setReason] = useState("");
  const [diff, setDiff] = useState({ from: "", to: "" });
  const [confirm, setConfirm] = useState<"publish" | "retire" | null>(null);
  const refresh = () => queryClient.invalidateQueries({ predicate: (q) => q.queryKey[1] === projectKey });
  const act = useMutation({
    mutationFn: async (action: Act) => {
      switch (action.kind) {
        case "add":
        {
          // One request per test, one after the other: each changes the same draft.
          let last: Schemas["DatasetVersionDto"] | null = null;
          for (const test of action.tests)
            last = await unwrap(client.PUT("/api/v1/projects/{projectKey}/datasets/{datasetKey}/draft/entries/{scenarioKey}", { params: { path: { ...path, scenarioKey: test.scenario } }, body: { version: test.version } }));
          return last;
        }
        case "remove":
          return unwrap(client.DELETE("/api/v1/projects/{projectKey}/datasets/{datasetKey}/draft/entries/{scenarioKey}", { params: { path: { ...path, scenarioKey: action.scenario } } }));
        case "update":
          return unwrap(client.POST("/api/v1/projects/{projectKey}/datasets/{datasetKey}/draft/update-to-latest", { params: { path } }));
        case "new":
          return unwrap(client.POST("/api/v1/projects/{projectKey}/datasets/{datasetKey}/versions", { params: { path } }));
        case "publish":
          return unwrap(client.POST("/api/v1/projects/{projectKey}/datasets/{datasetKey}/draft/publish", { params: { path }, body: { manifestHash: version.data!.manifestHash, label: label.trim() || null } }));
        case "retire":
          return unwrap(client.POST("/api/v1/projects/{projectKey}/datasets/{datasetKey}/versions/{number}/retire", { params: { path: { ...path, number: number! } }, body: { reason: reason.trim() } }));
      }
    },
    onSuccess: async (result, action) => {
      if (action.kind === "publish") notify(t("dataset.publishedToast", { number: number! }));
      if (action.kind === "retire") notify(t("dataset.retiredToast", { number: number! }));
      if (action.kind === "new" && result && typeof result === "object" && "number" in result) notify(t("dataset.newVersionToast", { number: result.number }));
      if (result && typeof result === "object" && "number" in result) setParams({ v: String(result.number) });
      setPicks(new Set());
      setConfirm(null);
      await refresh();
    },
    // Some may have gone in before one was refused.
    onError: (_, action) => (action.kind === "add" ? refresh() : undefined),
  });
  const compare = useQuery({
    queryKey: ["dataset-diff", projectKey, datasetKey, diff.from, diff.to],
    enabled: !!diff.from && !!diff.to && diff.from !== diff.to,
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/datasets/{datasetKey}/diff", { params: { path, query: { from: Number(diff.from), to: Number(diff.to) } } })),
  });

  const back = { to: datasetsHref(projectKey), label: t("datasets.title") };
  if (dataset.isPending)
    return (
      <>
        <PageHeader title={datasetKey} back={back} />
        <LoadingState rows={6} />
      </>
    );
  if (dataset.isError)
    return (
      <>
        <PageHeader title={datasetKey} back={back} />
        <ErrorMessage error={dataset.error} />
      </>
    );
  const d = dataset.data;
  const v = version.data;
  const manage = hasProject(me, projectKey, "datasets.manage");
  const publish = hasProject(me, projectKey, "datasets.publish");
  const inDraft = new Set(v?.entries.map((e) => e.scenario));
  const candidates = (approved.data ?? []).filter((s: Schemas["ScenarioSummaryDto"]) => s.approvedVersion != null && s.status === "active" && !inDraft.has(s.key));
  const toAdd = candidates.filter((s) => picks.has(s.key));
  const editing = v?.state === "draft" && manage;

  const versionColumns: Column<VersionSummary>[] = [
    {
      key: "number",
      header: t("dataset.version"),
      sort: (x) => x.number,
      cell: (x) => (
        <span className={styles.inline}>
          <Link to={`?v=${x.number}`} aria-current={x.number === number ? "page" : undefined}>
            v{x.number}
          </Link>
          {x.number === number && <Chip tone="info">{t("scenario.shown")}</Chip>}
        </span>
      ),
    },
    { key: "state", header: t("dataset.state"), sort: (x) => x.state, cell: (x) => <Chip tone={stateTone[x.state] ?? "neutral"}>{stateName(x.state)}</Chip> },
    { key: "label", header: t("dataset.label"), sort: (x) => x.label, cell: (x) => x.label ?? <span className={styles.sub}>—</span> },
    { key: "entries", header: t("dataset.entries"), sort: (x) => x.entries, align: "end", cell: (x) => x.entries },
    {
      key: "hash",
      header: t("dataset.manifest"),
      cell: (x) => (x.manifestHash ? <span className={styles.sub} title={x.manifestHash}><Code plain>{x.manifestHash.slice(0, 19)}…</Code></span> : <span className={styles.sub}>—</span>),
      minor: true,
    },
    {
      key: "created",
      header: t("scenario.created"),
      sort: (x) => x.createdUtc,
      cell: (x) => <span title={formatDateTime(x.createdUtc)}>{f.relative(x.createdUtc)}</span>,
      minor: true,
    },
    {
      key: "published",
      header: t("dataset.published"),
      cell: (x) => (x.publishedUtc ? <span title={formatDateTime(x.publishedUtc)}>{f.relative(x.publishedUtc)}</span> : <span className={styles.sub}>—</span>),
    },
  ];

  const entryColumns: Column<Entry>[] = [
    {
      key: "scenario",
      header: t("dataset.scenario"),
      sort: (e) => e.title,
      wrap: true,
      cell: (e) => (
        <span className={styles.inline}>
          <Link to={`/projects/${encodeURIComponent(projectKey)}/scenarios/${encodeURIComponent(e.scenario)}?v=${e.version}`}>{e.title}</Link>
          <span className={styles.sub}>
            <Code plain>{e.scenario}</Code>
          </span>
        </span>
      ),
    },
    { key: "version", header: t("dataset.scenarioVersion"), sort: (e) => e.version, align: "end", cell: (e) => `v${e.version}` },
    {
      key: "issues",
      header: t("dataset.issues"),
      wrap: true,
      sort: (e) => e.issues.length,
      cell: (e) => (
        <span className={styles.inline}>
          {e.issues.map((i) => (
            <Chip key={i} tone={i === "deprecated" ? "bad" : "warn"}>
              {t(`dataset.issue.${i}` as MessageKey, { version: String(e.latestApprovedVersion ?? "") })}
            </Chip>
          ))}
        </span>
      ),
    },
    ...(editing
      ? [
          {
            key: "remove",
            header: <span className={styles.sub}>{t("dataset.actions")}</span>,
            align: "end" as const,
            width: "5rem",
            cell: (e: Entry) => (
              <Button
                size="small"
                appearance="subtle"
                icon={<Delete16Regular />}
                aria-label={t("dataset.remove", { scenario: e.scenario })}
                title={t("dataset.remove", { scenario: e.scenario })}
                disabled={act.isPending}
                onClick={() => act.mutate({ kind: "remove", scenario: e.scenario })}
              />
            ),
          },
        ]
      : []),
  ];

  return (
    <>
      <PageHeader
        back={back}
        title={d.name}
        meta={
          <>
            <Code>{d.key}</Code>
            <span>{t("dataset.forServer", { server: d.server })}</span>
            {d.gate && <Chip tone="neutral">{t("dataset.gate", { gate: d.gate })}</Chip>}
          </>
        }
        intro={d.description ?? undefined}
        action={
          manage && !d.versions.some((x) => x.state === "draft") ? (
            <Button size="small" icon={<Add16Regular />} disabled={act.isPending} onClick={() => act.mutate({ kind: "new" })}>
              {t("dataset.newVersion")}
            </Button>
          ) : undefined
        }
      />

      <Section
        first
        title={t("dataset.versions")}
        actions={
          d.versions.some((x) => x.state !== "draft") && (
            <Link to={`/projects/${encodeURIComponent(projectKey)}/trends?dataset=${encodeURIComponent(d.key)}`}>{t("dataset.trends")}</Link>
          )
        }
      >
        <DataTable rows={d.versions} columns={versionColumns} rowKey={(x) => String(x.number)} label={t("dataset.versions")} pageSize={10} />
      </Section>
      <DatasetGate projectKey={projectKey} dataset={d} />
      <DatasetBaselines projectKey={projectKey} datasetKey={d.key} />

      {version.isPending && number !== undefined && <LoadingState rows={4} />}
      {version.isError && <ErrorMessage error={version.error} />}
      {v && (
        <Section
          title={
            <span className={styles.inline}>
              {t("scenario.versionNumber", { number: v.number })}
              <Chip tone={stateTone[v.state] ?? "neutral"}>{stateName(v.state)}</Chip>
            </span>
          }
          description={
            <>
              {t("dataset.manifest")}: <Code plain>{v.manifestHash}</Code>
            </>
          }
          actions={
            v.state === "published" && (
              <Button
                size="small"
                appearance="primary"
                icon={<Play16Regular />}
                onClick={() => navigate(`/projects/${encodeURIComponent(projectKey)}/run?dataset=${encodeURIComponent(d.key)}&version=${v.number}`)}
              >
                {t("dataset.run", { number: v.number })}
              </Button>
            )
          }
        >
          <DataTable
            rows={v.entries}
            columns={entryColumns}
            rowKey={(e) => e.scenario}
            label={t("dataset.entries")}
            search={v.entries.length > 10 ? (e) => `${e.title} ${e.scenario}` : undefined}
            searchLabel={t("dataset.searchEntries")}
            pageSize={50}
            empty={<EmptyState compact title={t("dataset.noEntries")}>{editing ? t("dataset.noEntriesText") : undefined}</EmptyState>}
          />

          {(editing || (v.state === "published" && publish)) && (
            <div className={styles.panels}>
              {editing && (
                <Panel labelledBy="dataset-add">
                  <h3 id="dataset-add" className={styles.panelTitle}>
                    {t("dataset.add")}
                  </h3>
                  {candidates.length > 0 && (
                    <>
                      <p className={styles.hint}>{t("dataset.chooseMany")}</p>
                      <DataTable
                        rows={candidates}
                        rowKey={(s) => s.key}
                        label={t("dataset.chooseScenario")}
                        search={(s) => `${s.title} ${s.key} ${s.tags.join(" ")}`}
                        searchLabel={t("tests.find")}
                        pageSize={10}
                        groupBy={{ of: (s) => kindOf(s), order: kinds, label: (kind, count) => `${t(`tests.group.${kind}` as MessageKey)} (${count})` }}
                        columns={[
                          {
                            key: "pick", header: t("tests.col.pick"), width: "4rem",
                            cell: (s) => (
                              <Checkbox aria-label={t("tests.pick", { title: s.title })} checked={picks.has(s.key)}
                                onChange={(_, x) => setPicks((p) => { const n = new Set(p); if (x.checked) n.add(s.key); else n.delete(s.key); return n; })} />
                            ),
                          },
                          { key: "title", header: t("tests.col.test"), wrap: true, sort: (s) => s.title, cell: (s) => s.title },
                          { key: "version", header: t("dataset.scenarioVersion"), align: "end", cell: (s) => `v${s.approvedVersion}` },
                        ]}
                      />
                    </>
                  )}
                  <div className={styles.inline}>
                    {candidates.length > 0 && (
                      <>
                        <Button appearance="primary" icon={<Add16Regular />} disabled={toAdd.length === 0 || act.isPending}
                          onClick={() => act.mutate({ kind: "add", tests: toAdd.map((s) => ({ scenario: s.key, version: s.approvedVersion! })) })}>
                          {t("dataset.addPicked", { count: toAdd.length })}
                        </Button>
                        <Button disabled={toAdd.length === candidates.length} onClick={() => setPicks(new Set(candidates.map((s) => s.key)))}>{t("dataset.pickAll", { count: candidates.length })}</Button>
                        {toAdd.length > 0 && <Button appearance="subtle" onClick={() => setPicks(new Set())}>{t("tests.pickNone")}</Button>}
                      </>
                    )}
                    {hasProject(me, projectKey, "scenarios.edit") && (
                      <ButtonLink to={`/projects/${encodeURIComponent(projectKey)}/scenarios/new?server=${encodeURIComponent(d.server)}&dataset=${encodeURIComponent(d.key)}`} icon={<Edit16Regular />}>
                        {t("dataset.writeHere")}
                      </ButtonLink>
                    )}
                  </div>
                  {approved.isSuccess && candidates.length === 0 && <p className={styles.hint}>{t("dataset.noCandidates")}</p>}
                  <div>
                    <Button size="small" appearance="subtle" icon={<ArrowSync16Regular />} disabled={act.isPending} onClick={() => act.mutate({ kind: "update" })}>
                      {t("dataset.updateAll")}
                    </Button>
                  </div>
                </Panel>
              )}
              {editing && publish && (
                <Panel labelledBy="dataset-publish">
                  <h3 id="dataset-publish" className={styles.panelTitle}>
                    {t("dataset.publishTitle")}
                  </h3>
                  <div className={styles.formRow}>
                    <Field className={styles.grow} label={t("dataset.publishLabel")}>
                      <Input value={label} onChange={(_, x) => setLabel(x.value)} />
                    </Field>
                    <Button appearance="primary" disabled={act.isPending || v.entries.length === 0} onClick={() => setConfirm("publish")}>
                      {t("dataset.publish", { number: v.number })}
                    </Button>
                  </div>
                  <p className={styles.binds}>{t("dataset.publishBinds", { hash: v.manifestHash })}</p>
                </Panel>
              )}
              {v.state === "published" && publish && (
                <Panel labelledBy="dataset-retire">
                  <h3 id="dataset-retire" className={styles.panelTitle}>
                    {t("dataset.retireTitle")}
                  </h3>
                  <div className={styles.formRow}>
                    <Field className={styles.grow} label={t("dataset.retireReason")}>
                      <Input value={reason} onChange={(_, x) => setReason(x.value)} />
                    </Field>
                    <Button icon={<Archive16Regular />} disabled={!reason.trim() || act.isPending} onClick={() => setConfirm("retire")}>
                      {t("dataset.retire", { number: v.number })}
                    </Button>
                  </div>
                </Panel>
              )}
            </div>
          )}
          {act.isError && <ErrorMessage error={act.error} />}
        </Section>
      )}

      {d.versions.length > 1 && (
        <Section title={t("dataset.diff")} description={t("dataset.diffHint")}>
          <div className={styles.compare}>
            {(["from", "to"] as const).map((side) => (
              <Field key={side} className={styles.compareField} label={t(`dataset.${side}`)}>
                <Select size="small" value={diff[side]} onChange={(_, x) => setDiff({ ...diff, [side]: x.value })}>
                  <option value="" />
                  {d.versions.map((x) => (
                    <option key={x.number} value={String(x.number)}>
                      v{x.number}
                    </option>
                  ))}
                </Select>
              </Field>
            ))}
          </div>
          {compare.isFetching && !compare.data && <LoadingState rows={2} />}
          {compare.isError && <ErrorMessage error={compare.error} />}
          {compare.data && (
            <ul aria-label={t("dataset.diff")} className={styles.diff}>
              {compare.data.added.map((e) => (
                <li key={`a${e.scenario}`} className={styles.diffRow}>
                  <span className={mergeClasses(styles.mark, styles.plus)} aria-hidden="true">
                    +
                  </span>
                  <span>
                    {t("dataset.added")}: {e.scenario} v{e.version}
                  </span>
                </li>
              ))}
              {compare.data.removed.map((e) => (
                <li key={`r${e.scenario}`} className={styles.diffRow}>
                  <span className={mergeClasses(styles.mark, styles.minus)} aria-hidden="true">
                    −
                  </span>
                  <span>
                    {t("dataset.removed")}: {e.scenario} v{e.version}
                  </span>
                </li>
              ))}
              {compare.data.updated.map((e) => (
                <li key={`u${e.scenario}`} className={styles.diffRow}>
                  <span className={mergeClasses(styles.mark, styles.tilde)} aria-hidden="true">
                    ~
                  </span>
                  <span>
                    {t("dataset.updated")}: {e.scenario} v{e.fromVersion} → v{e.toVersion}
                  </span>
                </li>
              ))}
              <li className={styles.diffRow}>
                <span className={mergeClasses(styles.mark, styles.same)} aria-hidden="true">
                  =
                </span>
                <span>{t("dataset.unchanged", { count: compare.data.unchanged })}</span>
              </li>
            </ul>
          )}
        </Section>
      )}

      {v && (
        <>
          <ConfirmDialog
            open={confirm === "publish"}
            danger={false}
            title={t("dataset.publishConfirmTitle", { number: v.number })}
            confirmLabel={t("dataset.publish", { number: v.number })}
            busy={act.isPending}
            onConfirm={() => act.mutate({ kind: "publish" })}
            onCancel={() => setConfirm(null)}
          >
            {t("dataset.publishConfirmText", { count: v.entries.length })}
          </ConfirmDialog>
          <ConfirmDialog
            open={confirm === "retire"}
            title={t("dataset.retireConfirmTitle", { number: v.number })}
            confirmLabel={t("dataset.retire", { number: v.number })}
            busy={act.isPending}
            onConfirm={() => act.mutate({ kind: "retire" })}
            onCancel={() => setConfirm(null)}
          >
            {t("dataset.retireConfirmText", { reason: reason.trim() })}
          </ConfirmDialog>
        </>
      )}
    </>
  );
}
