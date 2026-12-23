import { Field, Select, makeStyles, tokens } from "@fluentui/react-components";
import { ArrowRight16Regular, BranchCompare20Regular, CheckmarkCircle20Regular, Server20Regular } from "@fluentui/react-icons";
import { useQuery } from "@tanstack/react-query";
import { Link, useParams, useSearchParams } from "react-router";
import { unwrap, useClient, type Schemas } from "../api";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";
import { projectHref } from "../shell/navigation";
import {
  Chip,
  Code,
  DataTable,
  EmptyState,
  ErrorMessage,
  LoadingState,
  PageHeader,
  Section,
  StatCard,
  StatGrid,
  Toolbar,
  type Column,
  type Tone,
} from "../ui";

const useStyles = makeStyles({
  // Widths go on the Select: the global Field rule (min-width: 0) wins over a class on the Field.
  filter: { width: "16rem", maxWidth: "100%" },
  wide: { width: "26rem", maxWidth: "100%" },
  stack: { display: "grid", gap: tokens.spacingVerticalL, marginBlockStart: tokens.spacingVerticalL },
  compare: {
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalM,
    flexWrap: "wrap",
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusLarge,
    backgroundColor: tokens.colorNeutralBackground1,
    fontSize: tokens.fontSizeBase200,
  },
  side: { display: "grid", gap: "2px", minWidth: 0 },
  sideLabel: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase100, textTransform: "uppercase", letterSpacing: "0.06em", fontWeight: tokens.fontWeightSemibold },
  arrow: { color: tokens.colorNeutralForeground3 },
  changes: { display: "grid", gap: tokens.spacingVerticalM },
  change: {
    display: "grid",
    gap: tokens.spacingVerticalS,
    padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusLarge,
    backgroundColor: tokens.colorNeutralBackground1,
    minWidth: 0,
  },
  changeTitle: { margin: 0, display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap", fontSize: tokens.fontSizeBase300 },
  description: { margin: 0, color: tokens.colorNeutralForeground2, overflowWrap: "anywhere" },
  hint: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
});

const kindTone: Record<string, Tone> = { breaking: "bad", "behavioural-risk": "warn", "non-breaking": "info" };
const kindOrder: Record<string, number> = { breaking: 0, "behavioural-risk": 1, "non-breaking": 2 };
type Snapshot = Schemas["CatalogSnapshotSummaryDto"];
type Affected = Schemas["ToolImpactDto"]["scenarios"][number];

/**
 * Catalog diff and impact (USER-WORKFLOWS §7 step 2): what changed between two discovered tool catalogs of a server —
 * by default the latest and the one before it — and which scenarios and golden datasets use the changed tools.
 */
export function CatalogImpactPage() {
  const { projectKey = "" } = useParams();
  const [search, setSearch] = useSearchParams();
  const { t, formatDateTime } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const server = search.get("server") ?? "";
  const from = search.get("from") ?? "";
  const to = search.get("to") ?? "";
  const servers = useQuery({
    queryKey: ["servers", projectKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers", { params: { path: { projectKey } } })),
  });
  const discoveries = useQuery({
    queryKey: ["discoveries", projectKey, server],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/discoveries", { params: { path: { projectKey, serverKey: server }, query: { limit: 50 } } })),
    enabled: !!server,
  });
  const impact = useQuery({
    queryKey: ["catalog-impact", projectKey, server, from, to],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/catalog-impact", {
      params: { path: { projectKey, serverKey: server }, query: { ...(from ? { from } : {}), ...(to ? { to } : {}) } },
    })),
    enabled: !!server,
  });
  // Distinct snapshots, newest first: one catalog may have been discovered many times.
  const snapshots = [...new Map((discoveries.data ?? []).filter((d) => d.snapshot).map((d) => [d.snapshot!.id, d.snapshot!])).values()];
  const set = (values: Record<string, string>) => {
    const next = new URLSearchParams(search);
    for (const [k, v] of Object.entries(values)) if (v) next.set(k, v); else next.delete(k);
    setSearch(next);
  };
  const snapshotLabel = (s: { capturedUtc: string; toolCount: number; serverVersion?: string | null; contentHash: string }) =>
    t("impact.snapshot", { when: formatDateTime(s.capturedUtc), tools: s.toolCount, version: s.serverVersion ?? "?", hash: s.contentHash.slice(7, 19) });
  const i = impact.data;
  const changes = [...(i?.changes ?? [])].sort((a, b) => (kindOrder[a.kind] ?? 9) - (kindOrder[b.kind] ?? 9) || a.tool.localeCompare(b.tool));
  const breaking = changes.filter((c) => c.kind === "breaking").length;
  const scenarioHref = (scenario: string) => projectHref(projectKey, `scenarios/${encodeURIComponent(scenario)}`);

  const side = (label: string, s: Snapshot) => (
    <div className={styles.side}>
      <span className={styles.sideLabel}>{label}</span>
      <span>
        {formatDateTime(s.capturedUtc)} · {t("a.impact.tools", { count: s.toolCount })} · {t("a.impact.version", { version: s.serverVersion ?? "?" })} ·{" "}
        <Code plain>{s.contentHash.slice(7, 19)}</Code>
      </span>
    </div>
  );

  const columns = (): Column<Affected>[] => [
    {
      key: "scenario",
      header: t("execution.scenario"),
      sort: (s) => s.title,
      cell: (s) => <Link to={scenarioHref(s.scenario)}>{s.title}</Link>,
      wrap: true,
    },
    { key: "current", header: t("impact.current"), sort: (s) => s.currentVersion, cell: (s) => <Code plain>{`v${s.currentVersion}`}</Code> },
    {
      key: "approved",
      header: t("impact.approved"),
      sort: (s) => s.approvedVersion ?? -1,
      cell: (s) =>
        s.approvedVersion == null ? (
          <Chip tone="neutral">{t("impact.notApproved")}</Chip>
        ) : (
          <span>
            <Code plain>{`v${s.approvedVersion}`}</Code>
            {!s.approvedUsesTool && (
              <>
                {" "}
                <Chip tone="good">{t("impact.approvedDoesNotUse")}</Chip>
              </>
            )}
          </span>
        ),
    },
    { key: "datasets", header: t("impact.datasets"), sort: (s) => s.datasets.length, cell: (s) => (s.datasets.length === 0 ? "—" : s.datasets.join(", ")), wrap: true },
  ];

  return (
    <>
      <PageHeader title={t("impact.title")} intro={t("impact.pageIntro")} back={{ to: projectHref(projectKey, ""), label: t("a.impact.back") }} />
      <Toolbar>
        <Field label={t("coverage.server")} size="small">
          <Select size="small" className={styles.filter} value={server} onChange={(_, d) => set({ server: d.value, from: "", to: "" })}>
            <option value="" disabled>
              {t("triage.choose")}
            </option>
            {servers.data?.map((s) => (
              <option key={s.key} value={s.key}>
                {s.name}
              </option>
            ))}
          </Select>
        </Field>
        {server && snapshots.length > 1 && (
          <>
            <Field label={t("impact.from")} size="small">
              <Select size="small" className={styles.wide} value={from} onChange={(_, d) => set({ from: d.value })}>
                <option value="">{t("impact.previous")}</option>
                {snapshots.map((s) => (
                  <option key={s.id} value={s.id}>
                    {snapshotLabel(s)}
                  </option>
                ))}
              </Select>
            </Field>
            <Field label={t("impact.to")} size="small">
              <Select size="small" className={styles.wide} value={to} onChange={(_, d) => set({ to: d.value })}>
                <option value="">{t("impact.latest")}</option>
                {snapshots.map((s) => (
                  <option key={s.id} value={s.id}>
                    {snapshotLabel(s)}
                  </option>
                ))}
              </Select>
            </Field>
          </>
        )}
      </Toolbar>
      <div className={styles.stack}>
        {(servers.isError || discoveries.isError || impact.isError) && <ErrorMessage error={servers.error ?? discoveries.error ?? impact.error} />}
        {!server && !servers.isPending && (
          <EmptyState icon={<Server20Regular />} title={t("a.impact.chooseTitle")}>
            {servers.data?.length === 0 ? t("project.noServers") : t("a.impact.chooseText")}
          </EmptyState>
        )}
        {server && impact.isPending && <LoadingState rows={4} />}
        {i && !i.to && (
          <EmptyState icon={<BranchCompare20Regular />} title={t("a.impact.noCatalogTitle")}>
            {t("impact.noCatalog")}
          </EmptyState>
        )}
        {i && i.to && !i.from && (
          <EmptyState icon={<BranchCompare20Regular />} title={t("a.impact.singleTitle")}>
            {t("impact.single")}
          </EmptyState>
        )}
        {i && i.from && i.to && (
          <>
            <div className={styles.compare} role="group" aria-label={t("impact.between", { from: snapshotLabel(i.from), to: snapshotLabel(i.to) })}>
              {side(t("impact.from"), i.from)}
              <ArrowRight16Regular className={styles.arrow} aria-hidden="true" />
              {side(t("impact.to"), i.to)}
            </div>
            {i.changes.length === 0 ? (
              <EmptyState icon={<CheckmarkCircle20Regular />} title={t("impact.noChanges")} />
            ) : (
              <>
                <StatGrid label={t("impact.summary", { changes: i.changes.length, scenarios: i.affectedScenarios, datasets: i.affectedDatasets })}>
                  <StatCard label={t("a.impact.kpi.changes")} value={i.changes.length} />
                  <StatCard label={t("a.impact.kpi.breaking")} value={breaking} tone={breaking > 0 ? "bad" : "good"} />
                  <StatCard label={t("a.impact.kpi.scenarios")} value={i.affectedScenarios} tone={i.affectedScenarios > 0 ? "warn" : undefined} />
                  <StatCard label={t("a.impact.kpi.datasets")} value={i.affectedDatasets} tone={i.affectedDatasets > 0 ? "warn" : undefined} />
                </StatGrid>
                <Section title={t("a.impact.changes")} description={t("impact.summary", { changes: i.changes.length, scenarios: i.affectedScenarios, datasets: i.affectedDatasets })} first>
                  <div className={styles.changes}>
                    {changes.map((c) => (
                      <section key={c.tool} aria-label={c.tool} className={styles.change}>
                        <h3 className={styles.changeTitle}>
                          <Chip tone={kindTone[c.kind] ?? "neutral"}>{t(`impact.kind.${c.kind}` as MessageKey)}</Chip>
                          <Code>{c.tool}</Code>
                        </h3>
                        <p className={styles.description}>{c.description}</p>
                        {c.scenarios.length === 0 ? (
                          <p className={styles.hint}>{t("impact.noScenarios")}</p>
                        ) : (
                          <DataTable rows={c.scenarios} columns={columns()} rowKey={(s) => s.scenario} label={t("impact.scenariosOf", { tool: c.tool })} pageSize={10} />
                        )}
                      </section>
                    ))}
                  </div>
                </Section>
              </>
            )}
          </>
        )}
      </div>
    </>
  );
}
