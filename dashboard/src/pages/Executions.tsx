import {
  Button,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  ProgressBar,
  Select,
  Table,
  TableBody,
  TableCell,
  TableRow,
  makeStyles,
  tokens,
} from "@fluentui/react-components";
import {
  CheckmarkCircle20Regular,
  ClipboardTask20Regular,
  DocumentArrowDown16Regular,
  LockClosed16Regular,
  Mail16Regular,
  Stop16Regular,
  Timer20Regular,
  TaskListLtr20Regular,
} from "@fluentui/react-icons";
import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { createContext, useContext, useMemo, useState, type ReactNode } from "react";
import { Link, useParams } from "react-router";
import { unwrap, useClient, useMe, type Client, type Schemas } from "../api";
import { useI18n } from "../i18n";
import { Counts } from "./RunBits";
import type { MessageKey } from "../messages";
import { useReason } from "../reasons";
import { runMail, sharable } from "./mailRun";
import { download, exportName, runCsv, runJson } from "./exportRun";
import { useChartColors } from "../theme";
import {
  Chip,
  Code,
  ConfirmDialog,
  DataTable,
  EmptyState,
  ErrorMessage,
  Facts,
  Grid,
  LoadingState,
  Meter,
  Muted,
  PageHeader,
  Panel,
  Section,
  StatCard,
  StatGrid,
  StatusDot,
  useFormat,
  useNotify,
  useValueLabel,
  type Column,
  type Tone,
} from "../ui";
import { CriteriaSection } from "./Criteria";
import { FailuresSection } from "./Triage";
import { PromoteBaseline } from "./Gates";
import { endedBadly } from "./runNumbers";
import { CompatibilityMatrix, GateBadge, GateSection, RegressionSection } from "./Report";

/** Live progress polls every few seconds with the execution's ETag (ARCHITECTURE §14: polling with ETags, no push). */
export const PollIntervalContext = createContext(2000);

const useStyles = makeStyles({
  exportActions: { display: "inline-flex", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  more: {
    marginBlockStart: tokens.spacingVerticalXXL,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusLarge,
    padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`,
  },
  moreSummary: { cursor: "pointer", fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  moreBody: { display: "grid", gap: tokens.spacingVerticalL, marginBlockStart: tokens.spacingVerticalM },
  filter: { minWidth: "10rem" },
  meterCell: { display: "inline-flex", alignItems: "center", gap: tokens.spacingHorizontalS, fontVariantNumeric: "tabular-nums" },
  meter: { width: "64px", flexShrink: 0 },
  stack: { display: "grid", gap: tokens.spacingVerticalL },
  details: {
    display: "grid",
    gap: tokens.spacingHorizontalXL,
    gridTemplateColumns: "minmax(0, 1fr) minmax(16rem, 22rem)",
    alignItems: "start",
    "@media (max-width: 960px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  factsColumns: {
    display: "grid",
    gap: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalXXL}`,
    gridTemplateColumns: "repeat(auto-fit, minmax(min(22rem, 100%), 1fr))",
    alignItems: "start",
  },
  panelTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold, display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS },
  panelText: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  form: { display: "grid", gap: tokens.spacingVerticalS, justifyItems: "start" },
  formField: { width: "100%" },
  progress: { marginBlockStart: "2px" },
  sub: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  num: { fontVariantNumeric: "tabular-nums" },
  scenario: { display: "grid", gap: "1px", minWidth: 0 },
  key: { fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200 },
  mono: { fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200, overflowWrap: "anywhere" },
  outcome: { display: "inline-flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  metricBlock: { display: "grid", gap: tokens.spacingVerticalS, alignContent: "start", minWidth: 0 },
  metricTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  metricValue: { textAlign: "end", fontVariantNumeric: "tabular-nums", whiteSpace: "nowrap" },
});

export const terminal = (status: string) => status === "completed" || status === "failed" || status === "cancelled";

const outcomeTone = (value: string): Tone => (value === "passed" ? "good" : value === "failed" ? "bad" : value === "errored" ? "warn" : "info");

/** A verdict or an item's outcome: passed / failed / errored … in words, with its colour. */
export function OutcomeBadge({ value }: { value: string | null | undefined }) {
  const { t } = useI18n();
  const label = useValueLabel();
  if (!value) return <Chip tone="neutral">{t("executions.pending")}</Chip>;
  return <Chip tone={outcomeTone(value)}>{label("outcome", value)}</Chip>;
}

const statusTone = (status: string): Tone => (status === "failed" ? "bad" : status === "cancelled" || status === "completed" ? "neutral" : "info");

/** Where a run is: waiting, running, finishing, completed, failed (by the platform) or cancelled. */
export function StatusBadge({ status }: { status: string }) {
  const label = useValueLabel();
  return <StatusDot tone={statusTone(status)}>{label("runStatus", status)}</StatusDot>;
}

/** A run's state in one cell: its verdict once judged, otherwise where it is. */
function RunResult({ run }: { run: Schemas["ExecutionSummaryDto"] }) {
  if (run.status === "completed") return <OutcomeBadge value={run.verdict} />;
  return <StatusBadge status={run.status} />;
}

/** "850 ms", "12.4 s", "3 min 05 s", "1 h 02 min" in the reader's language. */
export function useDuration() {
  const { t, locale } = useI18n();
  return useMemo(() => {
    const decimal = new Intl.NumberFormat(locale === "tr" ? "tr-TR" : "en-GB", { maximumFractionDigits: 1 });
    return (ms: number | null | undefined) => {
      if (ms == null || Number.isNaN(ms)) return "—";
      if (ms < 1000) return t("duration.ms", { n: Math.round(ms) });
      if (ms < 60_000) return t("duration.s", { n: decimal.format(ms / 1000) });
      const s = Math.round(ms / 1000);
      if (s < 3600) return t("duration.min", { m: Math.floor(s / 60), s: String(s % 60).padStart(2, "0") });
      return t("duration.h", { h: Math.floor(s / 3600), m: String(Math.floor((s % 3600) / 60)).padStart(2, "0") });
    };
  }, [t, locale]);
}

/** A thin bar of a run's items: passed, failed, errored, and what is still to run. */
function RunMeter({ counters: c }: { counters: Schemas["ExecutionCounters"] }) {
  const { t } = useI18n();
  const colors = useChartColors();
  const styles = useStyles();
  return (
    <span className={styles.meter}>
      <Meter
        label={t("executions.counters", { ...c })}
        parts={[
          { value: c.passed, color: colors.passed, label: t("dashboard.series.passed") },
          { value: c.failed, color: colors.failed, label: t("dashboard.series.failed") },
          { value: c.errored, color: colors.errored, label: t("dashboard.series.errored") },
          { value: Math.max(0, c.total - c.passed - c.failed - c.errored), color: colors.neutral, label: t("executions.remaining") },
        ]}
      />
    </span>
  );
}

const executionsPath = "/api/v1/projects/{projectKey}/executions" as const;

type ListFilter = "" | "active" | "passed" | "failed" | "errored" | "cancelled";
const listFilters: ListFilter[] = ["", "active", "passed", "failed", "errored", "cancelled"];

const matches = (filter: ListFilter, e: Schemas["ExecutionSummaryDto"]) =>
  filter === ""
    ? true
    : filter === "active"
      ? !terminal(e.status)
      : filter === "cancelled"
        ? e.status === "cancelled"
        : e.status === "completed" && e.verdict === filter;

export function ExecutionsPage() {
  const styles = useStyles();
  const { projectKey = "" } = useParams();
  const client = useClient();
  const { t, formatDateTime } = useI18n();
  const f = useFormat();
  const [filter, setFilter] = useState<ListFilter>("");
  const [server, setServer] = useState("");   // one MCP server's runs; the numbers above follow it
  const pages = useInfiniteQuery({
    queryKey: ["executions", projectKey],
    initialPageParam: undefined as string | undefined,
    queryFn: ({ pageParam }) =>
      unwrap(client.GET(executionsPath, { params: { path: { projectKey }, query: { limit: 25, ...(pageParam ? { before: pageParam } : {}) } } })),
    getNextPageParam: (last) => last.nextBefore ?? undefined,
  });
  const loaded = pages.data?.pages.flatMap((p) => p.items) ?? [];
  const servers = [...new Set(loaded.map((r) => r.server))].sort((a, b) => a.localeCompare(b));
  const rows = server ? loaded.filter((r) => r.server === server) : loaded;
  const base = `/projects/${encodeURIComponent(projectKey)}`;
  const kind = (value: string) => {
    const text = t(`executions.kind.${value}` as MessageKey);
    return text === `executions.kind.${value}` ? value : text;
  };

  const finished = rows.filter((r) => r.status === "completed");
  const judged = finished.reduce((s, r) => ({ passed: s.passed + r.counters.passed, total: s.total + r.counters.passed + r.counters.failed }), { passed: 0, total: 0 });   // errored items were not judged
  const passRate = judged.total > 0 ? judged.passed / judged.total : null;
  const running = rows.filter((r) => !terminal(r.status)).length;
  const ended = rows.filter((r) => terminal(r.status));
  const failedRuns = ended.filter(endedBadly).length;
  const erroredRuns = ended.filter((r) => r.verdict === "errored").length;
  const gated = rows.filter((r) => r.gateVerdict);
  const gateFailed = gated.filter((r) => r.gateVerdict === "failed").length;
  const gateInconclusive = gated.filter((r) => r.gateVerdict === "inconclusive").length;

  const columns: Column<Schemas["ExecutionSummaryDto"]>[] = [
    {
      key: "created",
      header: t("executions.created"),
      sort: (e) => e.createdUtc,
      cell: (e) => (
        <Link to={`${base}/executions/${e.id}`} title={formatDateTime(e.createdUtc)}>
          {f.relative(e.createdUtc)}
        </Link>
      ),
    },
    {
      key: "target", header: t("executions.server"), sort: (e) => `${e.server}/${e.environment}`,
      // A run of a published set or a saved selection says so; an ordinary one needs no word for it.
      cell: (e) => <span title={e.id}>{e.server} / {e.environment} {e.kind !== "ad-hoc" && <Muted>· {kind(e.kind)}</Muted>}</span>,
    },
    { key: "verdict", header: t("executions.verdict"), sort: (e) => (e.status === "completed" ? (e.verdict ?? "") : e.status), cell: (e) => <RunResult run={e} /> },
    ...(gated.length > 0
      ? [{ key: "gate", header: t("executions.gate"), sort: (e: Schemas["ExecutionSummaryDto"]) => e.gateVerdict ?? "", cell: (e: Schemas["ExecutionSummaryDto"]) => (e.gateVerdict ? <GateBadge value={e.gateVerdict} /> : <Muted>—</Muted>) }]
      : []),
    {
      key: "progress",
      header: t("home.col.tests"),
      sort: (e) => (e.counters.total ? e.counters.passed / e.counters.total : 0),
      cell: (e) => <span className={styles.meterCell}><RunMeter counters={e.counters} /> <Counts run={e} /></span>,
    },
  ];

  const filterLabel = (value: ListFilter) => t(`executions.filter.${value || "all"}` as MessageKey);

  return (
    <>
      <PageHeader
        title={t("executions.title")}
        intro={t("executions.pageIntro")}
      />
      {pages.isPending && <LoadingState rows={6} />}
      {pages.isError && <ErrorMessage error={pages.error} />}
      {pages.isSuccess && rows.length === 0 && (
        <EmptyState
          icon={<ClipboardTask20Regular />}
          title={t("executions.emptyTitle")}
        >
          {t("executions.emptyText")}
        </EmptyState>
      )}
      {rows.length > 0 && (
        <div className={styles.stack}>
          <StatGrid label={t("executions.summary")}>
            <StatCard
              label={t("dashboard.kpi.passRate")}
              value={f.percent(passRate)}
              tone={passRate == null ? undefined : passRate >= 0.9 ? "good" : passRate >= 0.7 ? "warn" : "bad"}
              hint={judged.total ? t("dashboard.kpi.passRateHint", { passed: judged.passed, total: judged.total }) : t("dashboard.noResultsYet")}
            />
            <StatCard label={t("dashboard.kpi.failed")} value={failedRuns} tone={failedRuns > 0 ? "bad" : undefined} hint={t(erroredRuns > 0 ? "executions.kpi.failedHintErrored" : "executions.kpi.failedHint", { count: ended.length, errored: erroredRuns })} />
            {running > 0 && <StatCard label={t("executions.kpi.active")} value={running} hint={t("executions.kpi.activeHint")} />}
            {gated.length > 0 && (
              <StatCard label={t("dashboard.kpi.gate")} value={`${gated.length - gateFailed - gateInconclusive}/${gated.length}`} tone={gateFailed > 0 ? "bad" : undefined}
                hint={t("dashboard.kpi.gateHint", { failed: gateFailed, inconclusive: gateInconclusive })} />
            )}
          </StatGrid>
          <DataTable
            rows={rows.filter((e) => matches(filter, e))}
            columns={columns}
            rowKey={(e) => e.id}
            label={t("executions.list")}
            search={(e) => `${e.id} ${e.server} ${e.environment} ${e.kind} ${e.status} ${e.verdict ?? ""}`}
            searchLabel={t("executions.search")}
            pageSize={50}
            filters={
              <>
                {servers.length > 0 && (
                  <Select size="small" className={styles.filter} aria-label={t("executions.serverFilter")} value={server} onChange={(_, d) => setServer(d.value)}>
                    <option value="">{t("executions.allServers")}</option>
                    {servers.map((s) => (
                      <option key={s} value={s}>
                        {s}
                      </option>
                    ))}
                  </Select>
                )}
                <Select size="small" className={styles.filter} aria-label={t("executions.filter")} value={filter} onChange={(_, d) => setFilter(d.value as ListFilter)}>
                  {listFilters.map((v) => (
                    <option key={v} value={v}>
                      {filterLabel(v)}
                    </option>
                  ))}
                </Select>
              </>
            }
            footer={
              pages.hasNextPage && (
                <Button size="small" onClick={() => void pages.fetchNextPage()} disabled={pages.isFetchingNextPage}>
                  {t("executions.more")}
                </Button>
              )
            }
          />
        </div>
      )}
    </>
  );
}

/**
 * The execution, kept current while it runs: each poll sends the last ETag and a 304 keeps what is shown, so a long
 * run costs one cheap request per interval. Polling stops once the execution is terminal.
 */
function useLiveExecution(client: Client, projectKey: string, executionId: string) {
  const interval = useContext(PollIntervalContext);
  const queryClient = useQueryClient();
  const key = ["execution", projectKey, executionId];
  return useQuery({
    queryKey: key,
    queryFn: async () => {
      const previous = queryClient.getQueryData<Schemas["ExecutionDto"]>(key);
      const call = client.GET("/api/v1/projects/{projectKey}/executions/{executionId}", {
        params: { path: { projectKey, executionId }, ...(previous?.eTag ? { header: { "If-None-Match": previous.eTag } } : {}) },
      });
      const { response } = await call;
      if (response.status === 304 && previous) return previous;
      return unwrap(call);
    },
    refetchInterval: (query) => (query.state.data && terminal(query.state.data.status) ? false : interval),
  });
}

type Item = Schemas["ExecutionItemDto"];
type ItemFilter = "" | "problems" | "passed" | "failed" | "errored" | "open";
const itemFilters: ItemFilter[] = ["", "problems", "failed", "errored", "passed", "open"];
const itemMatches = (filter: ItemFilter, i: Item) =>
  filter === ""
    ? true
    : filter === "problems"
      ? i.outcome === "failed" || i.outcome === "errored"
      : filter === "open"
        ? !i.outcome
        : i.outcome === filter;

/** CSV columns, in the order runCsv writes them. */
const csvHeaders: MessageKey[] = ["execution.export.scenario", "execution.export.model", "execution.export.trial", "execution.export.status",
  "execution.export.outcome", "execution.export.category", "execution.export.reason", "execution.export.durationMs", "execution.export.attempts", "execution.export.completed"];

export function ExecutionPage() {
  const [more, setMore] = useState(false);   // "Details and measurements": closed until a person opens it
  const reason = useReason();
  const valueLabel = useValueLabel();
  const { projectKey = "", executionId = "" } = useParams();
  const client = useClient();
  const styles = useStyles();
  const { t, formatDateTime } = useI18n();
  const f = useFormat();
  const duration = useDuration();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const execution = useLiveExecution(client, projectKey, executionId);
  const { locale } = useI18n();
  const e = execution.data;
  const path = { projectKey, executionId };
  // Items and results follow the execution: refetched whenever its ETag changes, never polled on their own.
  const items = useQuery({
    queryKey: ["execution-items", projectKey, executionId, e?.eTag],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/executions/{executionId}/items", { params: { path } })),
    enabled: !!e,
    placeholderData: (previous) => previous,
  });
  const results = useQuery({
    queryKey: ["execution-results", projectKey, executionId, e?.eTag],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/executions/{executionId}/results", { params: { path } })),
    enabled: !!e && e.status === "completed",
  });
  const me = useMe();
  const permissions = me.data?.projects.find((p) => p.projectKey === projectKey)?.permissions ?? [];
  const [confirmCancel, setConfirmCancel] = useState(false);
  const cancel = useMutation({
    mutationFn: () => unwrap(client.POST("/api/v1/projects/{projectKey}/executions/{executionId}/cancel", { params: { path } })),
    onSuccess: (updated) => {
      queryClient.setQueryData(["execution", projectKey, executionId], updated);
      notify(t("execution.cancelRequested"));
    },
    onSettled: () => setConfirmCancel(false),
  });

  const [holdReason, setHoldReason] = useState("");
  const [confirmRelease, setConfirmRelease] = useState(false);
  const legalHold = useMutation({
    mutationFn: (hold: boolean) =>
      unwrap(client.PUT("/api/v1/projects/{projectKey}/executions/{executionId}/legal-hold", { params: { path }, body: { hold, reason: hold ? holdReason : null } })),
    onSuccess: (updated) => {
      setHoldReason("");
      queryClient.setQueryData(["execution", projectKey, executionId], updated);
      notify(updated.legalHold ? t("execution.legalHoldPlaced") : t("execution.legalHoldReleased"));
    },
    onSettled: () => setConfirmRelease(false),
  });

  const [itemFilter, setItemFilter] = useState<ItemFilter>("");
  const listHref = `/projects/${encodeURIComponent(projectKey)}/executions`;

  if (execution.isPending)
    return (
      <>
        <PageHeader title={t("executions.title")} back={{ to: listHref, label: t("executions.backTo") }} />
        <LoadingState rows={8} />
      </>
    );
  if (execution.isError) return <ErrorMessage error={execution.error} />;
  const x = e!;
  const done = terminal(x.status);
  const c = x.counters;
  // A value the Api sends as a code (ui, ci) in words; a value without a text is shown as it is.
  const word = (group: string, value: string) => {
    const text = t(`${group}.${value}` as MessageKey);
    return text === `${group}.${value}` ? value : text;
  };
  const target = (ordinal: number) => (ordinal === 0 ? t("executions.noModel") : x.targets.find((tg) => tg.ordinal === ordinal)?.modelConfiguration ?? `#${ordinal}`);
  // Cancelling needs executions.cancel, or one's own execution with executions.run; the Api decides, the button only hides.
  const mayCancel = permissions.includes("executions.cancel") || (permissions.includes("executions.run") && x.requestedByUserId === me.data?.userId);
  // The pass rate is over the items that got a verdict: one that could not be evaluated (errored) is neither.
  const judged = c.passed + c.failed;
  const passRate = judged > 0 ? c.passed / judged : null;
  const started = x.startedUtc ? new Date(x.startedUtc).getTime() : null;
  const ended = x.completedUtc ? new Date(x.completedUtc).getTime() : done ? null : Date.now();
  const elapsed = started != null && ended != null ? Math.max(0, ended - started) : null;
  const inputTokens = x.inputTokens ?? 0;
  const outputTokens = x.outputTokens ?? 0;
  const kindText = (() => {
    const text = t(`executions.kind.${x.kind}` as MessageKey);
    return text === `executions.kind.${x.kind}` ? x.kind : text;
  })();
  const itemRows = items.data ?? [];
  const titleOf = (scenario: string) => results.data?.scenarios.find((r) => r.scenario === scenario)?.title;
  // Run but not judged (expectations nobody confirmed), and calls the tool policy stopped: both need a person, not a rerun.
  const unconfirmedItems = itemRows.filter((i) => i.outcome === "skipped" && /^Not evaluated: none of/.test(i.reason ?? "")).length;
  const blockedItems = itemRows.filter((i) => i.failureCategory === "policy-blocked").length;

  const resultColumns: Column<Schemas["ScenarioResultDto"]>[] = [
    {
      key: "scenario",
      header: t("execution.scenario"),
      sort: (s) => s.title,
      wrap: true,
      cell: (s) => (
        <span className={styles.scenario}>
          <span>{s.title}</span>
          <span className={styles.key}>{s.scenario}</span>
        </span>
      ),
    },
    { key: "target", header: t("execution.target"), sort: (s) => target(s.targetOrdinal), cell: (s) => target(s.targetOrdinal) },
    {
      key: "verdict",
      header: t("executions.verdict"),
      sort: (s) => s.verdict,
      cell: (s) => (
        <span className={styles.outcome}>
          <OutcomeBadge value={s.verdict} />
          {s.flaky && <Chip tone="warn">{t("execution.flaky")}</Chip>}
        </span>
      ),
    },
    { key: "trials", header: t("execution.trialsPassed"), align: "end", sort: (s) => s.passed / Math.max(1, s.trials), cell: (s) => <span className={styles.num}>{`${s.passed}/${s.trials}`}</span> },
    {
      key: "rate",
      header: t("execution.passRate"),
      align: "end",
      sort: (s) => s.passRate,
      cell: (s) => <span className={styles.num}>{s.passRate == null ? "n/a" : `${percent(s.passRate)} (${percent(s.wilsonLow)}–${percent(s.wilsonHigh)})`}</span>,
    },
  ];

  const itemColumns: Column<Item>[] = [
    {
      key: "scenario",
      header: t("execution.test"),
      sort: (i) => i.scenario,
      cell: (i) => (
        <>
          {/* The test by its title, as everywhere else; its key under it for whoever looks one up. */}
          <Link to={itemPath(projectKey, executionId, i)}>{titleOf(i.scenario) ?? i.scenario}</Link>
          {titleOf(i.scenario) && <div className={styles.key}>{i.scenario}</div>}
        </>
      ),
    },
    { key: "target", header: t("execution.target"), sort: (i) => target(i.targetOrdinal), cell: (i) => target(i.targetOrdinal) },
    { key: "trial", header: t("execution.trial"), align: "end", sort: (i) => i.trial, cell: (i) => <span className={styles.num}>{i.trial}</span> },
    {
      key: "status",
      header: t("executions.status"),
      sort: (i) => i.status,
      minor: true,
      cell: (i) => (
        <>
          {valueLabel("runStatus", i.status)}
          {i.attempts > 1 && <Muted>{` (${t("execution.attempts", { count: i.attempts })})`}</Muted>}
        </>
      ),
    },
    {
      key: "outcome",
      header: t("execution.outcome"),
      sort: (i) => i.outcome ?? "",
      cell: (i) => (
        <span className={styles.outcome}>
          {i.outcome ? <OutcomeBadge value={i.outcome} /> : <Muted>—</Muted>}
          {i.failureCategory && <span className={styles.sub}>{valueLabel("failure", i.failureCategory)}</span>}
        </span>
      ),
    },
    { key: "reason", header: t("execution.reason"), wrap: true, cell: (i) => reason(i.reason) },
    { key: "duration", header: t("execution.duration"), align: "end", sort: (i) => i.durationMs, cell: (i) => <span className={styles.num}>{duration(i.durationMs)}</span> },
  ];

  const facts: [string, ReactNode][] = [
    [t("execution.id"), <Code key="id">{x.id}</Code>],
    [t("executions.kind"), kindText],
    ...(x.source?.key
      ? ([[t("execution.source"), <span key="source"><Code plain>{x.source.key}</Code>{x.source.version != null ? ` v${x.source.version}` : ""}{x.source.label ? ` (${x.source.label})` : ""}</span>]] as [string, ReactNode][])
      : []),
    [t("execution.trigger"), word("execution.trigger", x.trigger)],
    [t("executions.created"), formatDateTime(x.createdUtc)],
    ...(x.startedUtc ? ([[t("execution.started"), formatDateTime(x.startedUtc)]] as [string, ReactNode][]) : []),
    ...(x.completedUtc ? ([[t("execution.completed"), formatDateTime(x.completedUtc)]] as [string, ReactNode][]) : []),
    [
      t("execution.targets"),
      x.targets
        .map((tg) =>
          tg.ordinal === 0
            ? t("execution.target.noModel")
            : t("execution.target.model", { model: tg.modelConfiguration ?? "", version: tg.modelConfigurationVersion ?? "" }) +
              (tg.agentProfile ? ` · ${tg.agentProfile} v${tg.agentProfileVersion}` : ""),
        )
        .join(", "),
    ],
  ];
  const evidence: [string, ReactNode][] = [
    [t("execution.manifest"), <Code key="manifest">{x.manifestHash}</Code>],
    [
      t("execution.tokens"),
      <>
        {t("execution.tokensUsed", { input: inputTokens, output: outputTokens })}
        {x.estimate && x.estimate.agenticItems > 0 && ` · ${t("execution.estimated", { input: x.estimate.inputTokens, output: x.estimate.outputTokens })}`}
        {x.estimate?.cost != null && ` · ${t("estimate.cost", { cost: x.estimate.cost, currency: x.estimate.currency })}`}
      </>,
    ],
    ...(x.gate ? ([[t("execution.gatePolicy"), `${x.gate.policy} v${x.gate.version}`]] as [string, ReactNode][]) : []),
    ...(x.baseline
      ? ([[
          t("execution.baseline"),
          <span key="baseline">
            <Link to={`${listHref}/${x.baseline.execution}`}>
              <Code plain>{x.baseline.execution.slice(0, 8)}</Code>
            </Link>
            {x.baseline.tag ? ` (${x.baseline.tag})` : ""}
          </span>,
        ]] as [string, ReactNode][])
      : []),
    [t("execution.legalHold"), x.legalHold ? t("execution.legalHoldOn", { reason: x.legalHoldReason ?? "" }) : t("execution.legalHoldOff")],
  ];

  return (
    <>
      <PageHeader
        back={{ to: listHref, label: t("executions.backTo") }}
        title={
          <>
            <span>{t("execution.title", { server: x.server, environment: x.environment })}</span>
            {x.status !== "completed" && <StatusBadge status={x.status} />}
            {(x.status === "completed" || (x.status === "failed" && !!x.verdict)) && <OutcomeBadge value={x.verdict} />}
            <GateBadge value={x.gateVerdict} />
          </>
        }
        meta={
          <>
            <Code>{x.id.slice(0, 8)}</Code>
            <span>{kindText}</span>
            <span aria-hidden="true">·</span>
            <span title={formatDateTime(x.createdUtc)}>{t("execution.createdWhen", { when: f.relative(x.createdUtc) })}</span>
            {x.legalHold && (
              <Chip tone="info">
                <LockClosed16Regular aria-hidden="true" style={{ verticalAlign: "text-bottom" }} /> {t("execution.legalHold")}
              </Chip>
            )}
          </>
        }
        intro={x.verdictReason ? reason(x.verdictReason) : undefined}
        action={
          <span className={styles.exportActions}>
            {/* Only once the run has ended: a file of a run still going would be half of it. */}
            {done && items.data && (
              <>
                <Button icon={<DocumentArrowDown16Regular />} onClick={() => download(exportName(x, "csv"), "text/csv;charset=utf-8",
                  runCsv(items.data, csvHeaders.map((h) => t(h)), reason, locale === "tr" ? ";" : ","))}>
                  {t("execution.export.csv")}
                </Button>
                <Button icon={<DocumentArrowDown16Regular />} onClick={() => download(exportName(x, "json"), "application/json",
                  runJson({ execution: x, results: results.data, items: items.data }))}>
                  {t("execution.export.json")}
                </Button>
                <Button as="a" icon={<Mail16Regular />} title={t("mail.means")} href={runMail(x, items.data, {
                  t: (key, values) => t(key, values),
                  verdict: valueLabel(x.verdict ? "outcome" : "runStatus", x.verdict ?? x.status),
                  when: formatDateTime(x.completedUtc ?? x.createdUtc),
                  title: (scenario) => titleOf(scenario) ?? scenario,
                  outcome: (i) => valueLabel(i.outcome ? "outcome" : "runStatus", i.outcome ?? i.status),
                  reason: (i) => reason(i.reason) ?? "",
                  link: sharable(window.location.hostname) ? window.location.href : null,
                })}>
                  {t("mail.button")}
                </Button>
              </>
            )}
            {!done && mayCancel && (
              <Button icon={<Stop16Regular />} onClick={() => setConfirmCancel(true)} disabled={cancel.isPending || !!x.cancelRequestedUtc}>
                {x.cancelRequestedUtc ? t("execution.cancelRequested") : t("execution.cancel")}
              </Button>
            )}
          </span>
        }
      />
      <ConfirmDialog
        open={confirmCancel}
        title={t("execution.cancelTitle")}
        confirmLabel={t("execution.cancelConfirm")}
        onConfirm={() => cancel.mutate()}
        onCancel={() => setConfirmCancel(false)}
        busy={cancel.isPending}
      >
        {t("execution.cancelText")}
      </ConfirmDialog>
      {cancel.isError && <ErrorMessage error={cancel.error} />}
      {x.cancelReason && (
        <MessageBar intent="warning">
          <MessageBarBody>
            <span role="status">{t(`execution.cancelReason.${x.cancelReason}` as MessageKey)}</span>
          </MessageBarBody>
        </MessageBar>
      )}

      {x.targets.length > 0 && x.targets.every((tg) => tg.ordinal === 0) && (
        <MessageBar intent="info" layout="multiline">
          <MessageBarBody>{t("execution.toolTestsOnly")}</MessageBarBody>
        </MessageBar>
      )}

      {unconfirmedItems > 0 && (
        <MessageBar intent="warning" layout="multiline">
          <MessageBarBody>{t("execution.unconfirmedNote", { count: String(unconfirmedItems) })}</MessageBarBody>
        </MessageBar>
      )}
      {blockedItems > 0 && (
        <MessageBar intent="warning" layout="multiline">
          <MessageBarBody>
            {t("execution.blockedNote", { count: String(blockedItems) })}{" "}
            <Link to={`/projects/${encodeURIComponent(projectKey)}/servers`}>{t("execution.blockedNoteLink")}</Link>
          </MessageBarBody>
        </MessageBar>
      )}

      <StatGrid label={t("execution.summary")}>
        {!terminal(x.status) && (
          <StatCard
            label={t("executions.progress")}
            icon={<TaskListLtr20Regular />}
            value={`${c.completed}/${c.total}`}
            hint={<span aria-live="polite">{t("executions.counters", { ...c })}</span>}
          >
            <ProgressBar className={styles.progress} value={c.total === 0 ? 0 : c.completed / c.total} aria-label={t("executions.progress")} />
          </StatCard>
        )}
        <StatCard
          label={t("dashboard.kpi.passRate")}
          icon={<CheckmarkCircle20Regular />}
          value={f.percent(passRate)}
          tone={passRate == null ? undefined : passRate >= 0.9 ? "good" : passRate >= 0.7 ? "warn" : "bad"}
          hint={terminal(x.status) ? t("executions.counters", { ...c }) : t("execution.kpi.passRateHint", { passed: c.passed, judged })}
        />
        <StatCard
          label={t("execution.duration")}
          icon={<Timer20Regular />}
          value={duration(elapsed)}
          hint={x.startedUtc ? <span title={formatDateTime(x.startedUtc)}>{t("execution.kpi.startedWhen", { when: f.relative(x.startedUtc) })}</span> : t("execution.kpi.notStarted")}
        />
      </StatGrid>

      <Section title={t("execution.items")} id="items" description={t("execution.itemsHint")}>
        {items.isError && <ErrorMessage error={items.error} />}
        {items.isPending && <LoadingState rows={4} />}
        {items.data && (
          <DataTable
            rows={itemRows.filter((i) => itemMatches(itemFilter, i))}
            // A column that says the same in every row is left out: one trial each, everything completed.
            // … and no "Model" column where no test used one: it read "Model: no model was used".
            columns={itemColumns.filter((c) => !(c.key === "trial" && itemRows.every((i) => i.trial === 1)) && !(c.key === "status" && itemRows.every((i) => i.status === "completed"))
              && !(c.key === "target" && itemRows.every((i) => i.targetOrdinal === 0)))}
            rowKey={(i) => `${i.scenario}/${i.targetOrdinal}/${i.trial}`}
            label={t("execution.items")}
            groupBy={{
              of: (i) => (i.targetOrdinal === 0 ? "tool" : "assistant"),
              order: ["assistant", "tool"],
              label: (group, count) => `${t(group === "tool" ? "tests.group.tool" : "tests.group.assistant")} (${count})`,
            }}
            search={(i) => `${i.scenario} ${titleOf(i.scenario) ?? ""} ${target(i.targetOrdinal)} ${i.reason ?? ""} ${i.failureCategory ?? ""}`}
            searchLabel={t("execution.searchItems")}
            pageSize={50}
            filters={
              <Select size="small" className={styles.filter} aria-label={t("execution.itemFilter")} value={itemFilter} onChange={(_, d) => setItemFilter(d.value as ItemFilter)}>
                {itemFilters.map((v) => (
                  <option key={v} value={v}>
                    {t(`execution.itemFilter.${v || "all"}` as MessageKey)}
                  </option>
                ))}
              </Select>
            }
          />
        )}
      </Section>

      {x.status === "completed" && <GateSection projectKey={projectKey} executionId={executionId} />}

      {/* What a person reads first is above: the verdict and each test with its result and reason. The rest — numbers
          per scenario, metrics, comparisons, criteria, identifiers, legal hold — is for release decisions and audits,
          and was what made this page "very long". Closed until opened. */}
      <details className={styles.more} open={more}>
        <summary
          className={styles.moreSummary}
          onClick={(e) => {
            e.preventDefault();
            setMore(!more);
          }}
        >
          {t("execution.more")}
        </summary>
        <p className={styles.panelText}>{t("execution.moreText")}</p>
        <div className={styles.moreBody}>
      {results.isError && <ErrorMessage error={results.error} />}
      {results.data && results.data.scenarios.length > 0 && (
        <>
          <Section title={t("execution.results")} id="results" description={t("execution.resultsHint")}>
            <DataTable
              rows={results.data.scenarios}
              columns={resultColumns.filter((c) => !(c.key === "target" && results.data!.scenarios.every((r) => r.targetOrdinal === 0)))}
              rowKey={(s) => `${s.scenario}/${s.targetOrdinal}`}
              label={t("execution.results")}
              search={results.data.scenarios.length > 10 ? (s) => `${s.scenario} ${s.title} ${target(s.targetOrdinal)}` : undefined}
              searchLabel={t("execution.searchScenarios")}
              pageSize={50}
            />
          </Section>
          <Metrics metrics={results.data.metrics} target={target} />
          <CompatibilityMatrix results={results.data} target={target} />
        </>
      )}

      {x.status === "completed" && <RegressionSection projectKey={projectKey} executionId={executionId} baseline={x.baseline?.execution} />}

      {done && <CriteriaSection projectKey={projectKey} executionId={executionId} target={target} />}
      {x.status === "completed" && <FailuresSection projectKey={projectKey} executionId={executionId} target={target} />}

      <Section title={t("execution.details")} id="details">
        <div className={styles.details}>
          <div className={styles.factsColumns}>
            <Facts items={facts} />
            <Facts items={evidence} />
          </div>
          <PromoteBaseline projectKey={projectKey} execution={x} />
          {permissions.includes("project.manage") && (
            <Panel labelledBy="hold-title">
              <h3 id="hold-title" className={styles.panelTitle}>
                <LockClosed16Regular aria-hidden="true" />
                {t("execution.legalHold")}
              </h3>
              <p className={styles.panelText}>{x.legalHold ? t("execution.legalHoldHeld") : t("execution.legalHoldExplain")}</p>
              <form
                className={styles.form}
                onSubmit={(ev) => {
                  ev.preventDefault();
                  if (x.legalHold) setConfirmRelease(true);
                  else legalHold.mutate(true);
                }}
              >
                {!x.legalHold && (
                  <Field label={t("execution.legalHoldReason")} className={styles.formField}>
                    <Input value={holdReason} onChange={(_, d) => setHoldReason(d.value)} />
                  </Field>
                )}
                <Button type="submit" size="small" disabled={legalHold.isPending || (!x.legalHold && holdReason.trim() === "")}>
                  {x.legalHold ? t("execution.legalHoldRelease") : t("execution.legalHoldSet")}
                </Button>
                {legalHold.isError && <ErrorMessage error={legalHold.error} />}
              </form>
              <ConfirmDialog
                open={confirmRelease}
                title={t("execution.legalHoldReleaseTitle")}
                confirmLabel={t("execution.legalHoldReleaseConfirm")}
                onConfirm={() => legalHold.mutate(false)}
                onCancel={() => setConfirmRelease(false)}
                busy={legalHold.isPending}
              >
                {t("execution.legalHoldReleaseText")}
              </ConfirmDialog>
            </Panel>
          )}
        </div>
      </Section>

        </div>
      </details>
    </>
  );
}

function Metrics({ metrics, target }: { metrics: Schemas["MetricValueDto"][]; target: (ordinal: number) => string }) {
  const { t } = useI18n();
  const styles = useStyles();
  const metricName = (key: string) => {
    const name = t(`trends.metric.${key}` as MessageKey);
    return name === `trends.metric.${key}` ? key : name;
  };
  const byTarget = new Map<number, Schemas["MetricValueDto"][]>();
  for (const m of metrics.filter((v) => v.scope === "target")) byTarget.set(m.targetOrdinal ?? 0, [...(byTarget.get(m.targetOrdinal ?? 0) ?? []), m]);
  if (byTarget.size === 0) return null;
  return (
    <Section title={t("execution.metricsTitle")} id="metrics" description={t("execution.metricsHint")}>
      <Grid min="20rem">
        {[...byTarget].map(([ordinal, values]) => (
          <section key={ordinal} aria-labelledby={`metrics-${ordinal}`} className={styles.metricBlock}>
            <h3 id={`metrics-${ordinal}`} className={styles.metricTitle}>
              {t("execution.metrics", { target: target(ordinal) })}
            </h3>
            <Table aria-label={t("execution.metrics", { target: target(ordinal) })} size="small">
              <TableBody>
                {values.map((m) => (
                  <TableRow key={m.key}>
                    <TableCell>{metricName(m.key)}</TableCell>
                    <TableCell className={styles.metricValue}>
                      {m.numerator != null && m.denominator != null ? `${percent(m.value)} (${m.numerator}/${m.denominator})` : m.key.endsWith("-ms") ? `${Math.round(m.value)} ms` : String(m.value)}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </section>
        ))}
      </Grid>
    </Section>
  );
}

export const percent = (v: number | null | undefined) => (v == null ? "n/a" : `${Math.round(v * 100)}%`);

export const itemPath = (projectKey: string, executionId: string, i: { scenario: string; targetOrdinal: number; trial: number }) =>
  `/projects/${encodeURIComponent(projectKey)}/executions/${executionId}/items/${encodeURIComponent(i.scenario)}/${i.targetOrdinal}/${i.trial}`;
