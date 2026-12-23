import { ProgressBar, makeStyles, mergeClasses, tokens } from "@fluentui/react-components";
import { Checkmark12Filled, Play16Regular } from "@fluentui/react-icons";
import { useQueries, useQuery } from "@tanstack/react-query";
import { Link, useParams } from "react-router";
import { hasProject, unwrap, useClient, useMe, type Schemas } from "../api";
import { useI18n } from "../i18n";
import { projectHref } from "../shell/navigation";
import {
  ButtonLink, Chip, DataTable, ErrorMessage, LoadingState, PageHeader, Panel, Section, StatCard, StatGrid, StatusDot, useFormat, type Column, type Tone,
} from "../ui";
import { terminal } from "./Executions";
import { GateBadge } from "./Report";
import { Counts, RunState } from "./RunBits";
import { successRate } from "./runNumbers";

const useStyles = makeStyles({
  last: { display: "inline-flex", alignItems: "center", gap: tokens.spacingHorizontalS },
  checklist: { marginBlockStart: tokens.spacingVerticalL },
  checkHead: { display: "flex", alignItems: "center", justifyContent: "space-between", gap: tokens.spacingHorizontalM, flexWrap: "wrap" },
  checkTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  checkCount: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, fontVariantNumeric: "tabular-nums" },
  steps: {
    listStyleType: "none",
    margin: 0,
    padding: 0,
    display: "grid",
    alignItems: "start",
    gridTemplateColumns: "repeat(auto-fit, minmax(min(14rem, 100%), 1fr))",
    gap: tokens.spacingHorizontalM,
  },
  step: {
    display: "grid",
    gridTemplateColumns: "22px minmax(0, 1fr)",
    gap: tokens.spacingHorizontalS,
    alignContent: "start",
    padding: tokens.spacingHorizontalM,
    borderRadius: tokens.borderRadiusMedium,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  stepNext: { border: `1px solid ${tokens.colorBrandStroke2}`, backgroundColor: tokens.colorBrandBackground2 },
  mark: {
    width: "20px",
    height: "20px",
    borderRadius: "50%",
    display: "inline-flex",
    alignItems: "center",
    justifyContent: "center",
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    color: tokens.colorNeutralForeground2,
  },
  done: { backgroundColor: tokens.colorPaletteGreenBackground3, border: `1px solid ${tokens.colorPaletteGreenBackground3}`, color: "#fff" },
  stepTitle: { margin: 0, fontWeight: tokens.fontWeightSemibold },
  stepText: { margin: `2px 0 ${tokens.spacingVerticalXS}`, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  note: { color: tokens.colorNeutralForeground3 },
});

type Run = Schemas["ExecutionSummaryDto"];
type Connection = { id: string; server: Schemas["ServerDto"]; environment: Schemas["ServerEnvironmentDto"] | null; tools?: Schemas["ToolPolicyDto"][] | undefined; discovery?: Schemas["DiscoveryDto"] | undefined; last?: Run | undefined };

/**
 * A project at a glance: what to do next until its first run (server → tools → tests → run), then how the latest runs
 * went, its servers with their connection, and the last results. Every number comes from the Api; the rest is one click
 * away (six cards, a release box and an activity list said the same things several times).
 */
export function ProjectPage() {
  const styles = useStyles();
  const { projectKey = "" } = useParams();
  const client = useClient();
  const { t } = useI18n();
  const f = useFormat();
  const me = useMe().data;
  const path = { projectKey };
  const base = projectHref(projectKey, "");
  const project = useQuery({ queryKey: ["project", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}", { params: { path } })) });
  const servers = useQuery({ queryKey: ["servers", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers", { params: { path } })) });
  const scenarios = useQuery({ queryKey: ["scenarios", projectKey, "overview"], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/scenarios", { params: { path } })) });
  const runs = useQuery({
    queryKey: ["executions", projectKey, "overview"],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/executions", { params: { path, query: { limit: 50 } } })),
  });
  const active = (servers.data ?? []).filter((s) => s.status !== "archived");
  const connected = active.flatMap((s) => s.environments.map((e) => ({ server: s, environment: e })));
  const policies = useQueries({
    queries: connected.map((c) => ({
      queryKey: ["policies", projectKey, c.server.key, c.environment.environment],
      queryFn: () =>
        unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/tool-policies", {
          params: { path: { projectKey, serverKey: c.server.key, environmentKey: c.environment.environment } },
        })),
    })),
  });
  const discoveries = useQueries({
    queries: active.map((s) => ({
      queryKey: ["discoveries", projectKey, s.key],
      queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/discoveries", { params: { path: { projectKey, serverKey: s.key }, query: { limit: 20 } } })),
    })),
  });

  if (project.isPending) return <><PageHeader title={projectKey} /><LoadingState rows={6} /></>;
  if (project.isError) return <ErrorMessage error={project.error} />;

  const runList = runs.data?.items ?? [];
  const finished = runList.filter((r) => terminal(r.status));
  const rows = active.flatMap((server): Connection[] =>
    server.environments.length === 0
      ? [{ id: server.key, server, environment: null }]
      : server.environments.map((environment) => ({
          id: `${server.key}/${environment.environment}`,
          server,
          environment,
          tools: policies[connected.findIndex((c) => c.server === server && c.environment === environment)]?.data,
          discovery: [...(discoveries[active.indexOf(server)]?.data ?? [])].sort((a, b) => b.createdUtc.localeCompare(a.createdUtc)).find((d) => d.environment === environment.environment),
          last: runList.find((r) => r.server === server.key && r.environment === environment.environment),
        })),
  );
  const loaded = !!servers.data && !!scenarios.data && !!runs.data && policies.every((q) => !q.isPending);
  const withTools = rows.filter((r) => r.tools && r.tools.length > 0);
  // Tests of a connection whose tools are all blocked give no result, however many are classified: that is the step.
  const callable = withTools.filter((r) => r.tools!.some((x) => x.action !== "block"));
  const approved = scenarios.data?.filter((s) => s.approvedVersion != null).length ?? 0;
  const steps = [
    { key: "server", done: connected.length > 0, text: t("overview.step.serverText"), to: `${base}/servers`, link: t("overview.step.serverLink") },
    {
      key: "allowTools", done: withTools.length > 0 && callable.length === withTools.length,
      text: withTools.length === 0 ? t("overview.step.toolsNone") : t("overview.step.toolsBlocked", { count: withTools.length - callable.length }),
      to: `${base}/servers`, link: t("overview.step.toolsLink"),
    },
    { key: "scenario", done: approved > 0, text: t("overview.step.scenarioText"), to: `${base}/tests`, link: t("overview.step.scenarioLink") },
    { key: "run", done: finished.length > 0, text: t("overview.step.runText"), to: `${base}/tests`, link: t("overview.step.runLink") },
  ] as const;
  const next = steps.findIndex((s) => !s.done);
  const doneCount = steps.filter((s) => s.done).length;

  const last = finished[0];
  const sample = finished.slice(0, 20);
  const counts = successRate(sample);
  const lastGate = finished.find((r) => r.gateVerdict);

  const connection = (r: Connection): [Tone, string] => {
    if (!r.environment) return ["neutral", t("overview.connNone")];
    if (!r.discovery) return ["neutral", t("overview.connNever")];
    const when = f.relative(r.discovery.completedUtc ?? r.discovery.createdUtc);
    return r.discovery.status === "completed" ? ["good", t("overview.connOk", { when })] : r.discovery.status === "failed" ? ["bad", t("overview.connFailed", { when })] : ["info", t("overview.connRunning")];
  };
  const serverColumns: Column<Connection>[] = [
    { key: "server", header: t("overview.server.col"), sort: (r) => r.server.name, cell: (r) => <Link to={`${base}/servers?server=${encodeURIComponent(r.server.key)}`}>{r.server.name}</Link> },
    ...(project.data.environments.length > 1 ? [{ key: "env", header: t("dashboard.col.environment"), cell: (r: Connection) => r.environment?.environment ?? "—" }] : []),
    { key: "connection", header: t("overview.server.connection"), cell: (r) => { const [tone, text] = connection(r); return <StatusDot tone={tone}>{text}</StatusDot>; } },
    {
      key: "tools", header: t("overview.server.tools"),
      cell: (r) => {
        if (!r.tools?.length) return "—";
        const allowed = r.tools.filter((x) => x.action !== "block").length;
        return allowed === 0 ? <Chip tone="warn">{t("overview.toolsAllBlocked", { total: r.tools.length })}</Chip> : t("overview.toolsAllowed", { total: r.tools.length, allowed });
      },
    },
    { key: "last", header: t("overview.server.lastRun"), cell: (r) => (r.last ? <span className={styles.last}><RunState run={r.last} /> <Link to={`${base}/executions/${r.last.id}`}>{f.relative(r.last.createdUtc)}</Link></span> : <span className={styles.note}>{t("home.neverRun")}</span>) },
  ];
  const runColumns: Column<Run>[] = [
    { key: "created", header: t("executions.created"), cell: (e) => <Link to={`${base}/executions/${e.id}`}>{f.relative(e.createdUtc)}</Link> },
    { key: "target", header: t("executions.server"), cell: (e) => `${e.server} / ${e.environment}` },
    { key: "verdict", header: t("executions.verdict"), cell: (e) => <RunState run={e} /> },
    { key: "counts", header: t("home.col.tests"), cell: (e) => <Counts run={e} /> },
  ];

  return (
    <>
      <PageHeader
        title={<>{project.data.name}{project.data.status === "archived" && <Chip tone="bad">{t("project.archived")}</Chip>}</>}
        action={
          hasProject(me, projectKey, "executions.run") && (finished.length > 0 || next < 0) ? (
            <ButtonLink to={`${base}/tests`} icon={<Play16Regular />} appearance="primary" size="medium">{t("overview.step.runLink")}</ButtonLink>
          ) : undefined
        }
      />
      {[servers, scenarios, runs].map((q, i) => q.isError && <ErrorMessage key={i} error={q.error} />)}

      {/* Once tests have run, the project is set up: what is still open stands in the table below. */}
      {loaded && finished.length === 0 && next >= 0 && (
        <Panel labelledBy="setup-title" className={styles.checklist}>
          <div className={styles.checkHead}>
            <h2 id="setup-title" className={styles.checkTitle}>{t("overview.setup", { done: doneCount, total: steps.length })}</h2>
          </div>
          <ProgressBar value={doneCount / steps.length} thickness="medium" aria-hidden="true" />
          <ol className={styles.steps}>
            {steps.map((s, i) => (
              <li key={s.key} className={mergeClasses(styles.step, i === next && styles.stepNext)}>
                <span className={mergeClasses(styles.mark, s.done && styles.done)} aria-hidden="true">{s.done ? <Checkmark12Filled /> : i + 1}</span>
                <div>
                  <p className={styles.stepTitle}>
                    {t(`overview.step.${s.key}`)}
                    {s.done && <span className={styles.checkCount}> ({t("overview.done")})</span>}
                  </p>
                  {/* Only the next step explains itself; the others are its outlook. */}
                  {i === next && <p className={styles.stepText}>{s.text}</p>}
                  {i === next && <ButtonLink to={s.to} appearance="primary">{s.link}</ButtonLink>}
                </div>
              </li>
            ))}
          </ol>
        </Panel>
      )}

      {last && (
        <StatGrid label={t("project.kpis")}>
          <StatCard label={t("project.kpi.lastRun")} value={<RunState run={last} />} hint={`${last.server} / ${last.environment} · ${f.relative(last.createdUtc)}`} to={`${base}/executions/${last.id}`} />
          <StatCard
            label={t("dashboard.kpi.passRate")}
            value={f.percent(counts.rate)}
            tone={counts.rate == null ? undefined : counts.rate >= 0.9 ? "good" : counts.rate >= 0.7 ? "warn" : "bad"}
            hint={t(counts.errored > 0 ? "project.kpi.passRateCountsErrored" : "project.kpi.passRateCounts", { runs: sample.length, passed: counts.passed, total: counts.judged, errored: counts.errored })}
          />
          {lastGate && <StatCard label={t("dashboard.kpi.gate")} value={<GateBadge value={lastGate.gateVerdict} />} hint={t("project.kpi.gateHint", { when: f.relative(lastGate.createdUtc) })} to={`${base}/releases`} />}
        </StatGrid>
      )}

      {servers.isPending ? <LoadingState rows={3} /> : active.length > 0 && (
        <Section title={t("overview.servers")} id="servers" actions={<Link to={`${base}/servers`}>{t("project.allServers")}</Link>}>
          <DataTable rows={rows} columns={serverColumns} rowKey={(r) => r.id} label={t("overview.servers")} pageSize={10} />
        </Section>
      )}

      {runList.length > 0 && (
        <Section title={t("overview.runs")} id="runs" actions={<Link to={`${base}/executions`}>{t("overview.allRuns")}</Link>}>
          <DataTable rows={runList.slice(0, 5)} columns={runColumns} rowKey={(e) => e.id} label={t("overview.runs")} />
        </Section>
      )}
    </>
  );
}
