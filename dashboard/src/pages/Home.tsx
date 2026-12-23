import { Button, Checkbox, Field, Input, Select, makeStyles, tokens } from "@fluentui/react-components";
import { Add16Regular, ArrowRight16Regular } from "@fluentui/react-icons";
import { useMutation, useQueries, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent, type ReactNode } from "react";
import { Link, useNavigate } from "react-router";
import { hasGlobal, unwrap, useClient, useMe, type Schemas } from "../api";
import { useI18n } from "../i18n";
import { projectHref } from "../shell/navigation";
import {
  ButtonLink, DataTable, EmptyState, ErrorMessage, LoadingState, PageHeader, Panel, Section, StatusDot, classifications, useClassification, useFormat, type Column, type Tone,
} from "../ui";
import { terminal } from "./Executions";
import { HEALTH_REFRESH_MS, isDown } from "./ServerHealth";
import { keyFromTitle } from "./gatePolicy";
import { Counts, RunState } from "./RunBits";
import { endedBadly, successRate } from "./runNumbers";

type Project = Schemas["ProjectDto"];
type Run = Schemas["ExecutionSummaryDto"] & { project: Project };

const useStyles = makeStyles({
  attention: { listStyleType: "none", margin: 0, padding: 0, display: "grid" },
  attentionItem: {
    display: "flex", alignItems: "center", gap: tokens.spacingHorizontalM, flexWrap: "wrap", paddingBlock: tokens.spacingVerticalS,
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`, ":first-child": { borderTopStyle: "none" },
  },
  grow: { flexGrow: 1, minWidth: 0 },
  note: { margin: 0, color: tokens.colorNeutralForeground3 },
  welcome: { display: "grid", gap: tokens.spacingHorizontalL, gridTemplateColumns: "repeat(auto-fit, minmax(min(100%, 20rem), 1fr))" },
  choice: { display: "grid", gap: tokens.spacingVerticalS, alignContent: "start", padding: tokens.spacingHorizontalL },
  choiceTitle: { margin: 0, fontSize: tokens.fontSizeBase400, fontWeight: tokens.fontWeightSemibold },
  form: { display: "grid", gap: tokens.spacingVerticalM, maxWidth: "46rem" },
  fields: { display: "grid", gap: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`, gridTemplateColumns: "repeat(auto-fit, minmax(min(100%, 18rem), 1fr))", marginBlockStart: tokens.spacingVerticalM },
  summary: { cursor: "pointer", color: tokens.colorNeutralForeground2 },
  buttons: { display: "flex", gap: tokens.spacingHorizontalS },
});

const RECENT_DAYS = 30;

/**
 * The way in: what needs attention, the projects
 * with how they are doing, the latest runs. Without a project it says what the product does and how to begin.
 */
export function HomePage() {
  const client = useClient();
  const { t } = useI18n();
  const f = useFormat();
  const styles = useStyles();
  const me = useMe().data ?? undefined;
  const canCreate = hasGlobal(me, "teams.manage");
  const canWorkers = hasGlobal(me, "workers.manage");
  const [creating, setCreating] = useState(false);
  const [showArchived, setShowArchived] = useState(false);
  const projects = useQuery({ queryKey: ["projects"], queryFn: () => unwrap(client.GET("/api/v1/projects")) });
  const all = projects.data ?? [];
  const active = all.filter((p) => p.status !== "archived");
  const archived = all.length - active.length;
  const runQueries = useQueries({
    queries: active.map((p) => ({
      queryKey: ["executions", p.key, "dashboard"],
      queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/executions", { params: { path: { projectKey: p.key }, query: { limit: 100 } } })),
    })),
  });
  const serverQueries = useQueries({
    queries: active.map((p) => ({
      queryKey: ["servers", p.key],
      refetchInterval: HEALTH_REFRESH_MS,
      queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers", { params: { path: { projectKey: p.key } } })),
    })),
  });
  const connections = active.flatMap((p, i) => (serverQueries[i]?.data ?? []).filter((s) => s.status !== "archived").map((s) => ({ project: p, server: s })));
  const discoveryQueries = useQueries({
    queries: connections.map(({ project, server }) => ({
      queryKey: ["discoveries", project.key, server.key],
      queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/discoveries", { params: { path: { projectKey: project.key, serverKey: server.key }, query: { limit: 20 } } })),
    })),
  });
  const workers = useQuery({ queryKey: ["workers", "overview"], queryFn: () => unwrap(client.GET("/api/v1/workers")), enabled: canWorkers });

  if (projects.isPending) return <><PageHeader title={t("nav.overview")} /><LoadingState rows={6} /></>;
  if (projects.isError) return <><PageHeader title={t("nav.overview")} /><ErrorMessage error={projects.error} /></>;
  if (all.length === 0) return <Welcome canCreate={canCreate} creating={creating} setCreating={setCreating} />;

  const serversOf = (p: Project) => (serverQueries[active.indexOf(p)]?.data ?? []).filter((s) => s.status !== "archived");
  const runsOf = (p: Project) => runQueries[active.indexOf(p)]?.data?.items ?? [];
  const loading = runQueries.some((q) => q.isPending) || serverQueries.some((q) => q.isPending);
  const failed = [...runQueries, ...serverQueries].find((q) => q.isError);
  const runs: Run[] = active.flatMap((p) => runsOf(p).map((r) => ({ ...r, project: p }))).sort((a, b) => b.createdUtc.localeCompare(a.createdUtc));

  // What a person has to act on, and only that: a connection whose last run ended badly, a project that cannot test yet,
  // no worker to run anything. An older failure followed by a good run is history.
  const attention: { key: string; tone: Tone; text: ReactNode; to: string; link: string }[] = [];
  if (workers.data && !workers.data.some((w) => w.live && w.status === "active"))
    attention.push({ key: "workers", tone: "bad", text: t("home.noWorker"), to: "/admin/workers", link: t("nav.workers") });
  for (const p of active) {
    const servers = serversOf(p);
    if (!loading && servers.length === 0) attention.push({ key: `${p.key}/none`, tone: "warn", text: t("home.noServer", { project: p.name }), to: projectHref(p.key, "servers"), link: t("home.addServer") });
    for (const s of servers)
      for (const e of s.environments) {
        const tried = [...(discoveryQueries[connections.findIndex((c) => c.project === p && c.server.key === s.key)]?.data ?? [])]
          .sort((a, b) => b.createdUtc.localeCompare(a.createdUtc)).find((d) => d.environment === e.environment);
        if (isDown(e)) {
          attention.push({
            key: `${p.key}/${s.key}/${e.environment}/down`, tone: "bad",
            text: t("health.homeDown", { server: s.name, environment: e.environment, project: p.name, when: e.health?.sinceUtc ? f.relative(e.health.sinceUtc) : "—" }),
            to: `${projectHref(p.key, "servers")}?server=${encodeURIComponent(s.key)}`, link: t("home.seeWhy"),
          });
          continue;
        }
        if (tried?.status === "failed") {
          attention.push({
            key: `${p.key}/${s.key}/${e.environment}/connection`, tone: "bad",
            text: t("home.notConnected", { server: s.name, environment: e.environment, project: p.name }), to: `${projectHref(p.key, "servers")}?server=${encodeURIComponent(s.key)}`, link: t("home.seeWhy"),
          });
          continue;   // no run can end well before that: one line, not two
        }
        const last = runsOf(p).find((r) => r.server === s.key && r.environment === e.environment && terminal(r.status));
        if (last && endedBadly(last))
          attention.push({
            key: `${p.key}/${s.key}/${e.environment}`,
            tone: last.verdict === "failed" ? "bad" : "warn",
            text: t(last.verdict === "failed" ? "home.lastFailed" : "home.lastErrored", { server: s.name, environment: e.environment, project: p.name, when: f.relative(last.createdUtc) }),
            to: `${projectHref(p.key, "executions")}/${last.id}`,
            link: t("home.seeResult"),
          });
      }
  }

  const since = Date.now() - RECENT_DAYS * 86400000;
  const projectColumns: Column<Project>[] = [
    { key: "name", header: t("projects.name"), sort: (p) => p.name, cell: (p) => <Link to={projectHref(p.key, "")}>{p.name}</Link> },
    { key: "servers", header: t("dashboard.col.servers"), align: "end", sort: (p) => serversOf(p).length, cell: (p) => (p.status === "archived" ? t("project.archived") : serversOf(p).length) },
    {
      key: "last", header: t("dashboard.col.lastRun"), sort: (p) => runsOf(p)[0]?.createdUtc,
      cell: (p) => { const last = runsOf(p)[0]; return last ? <><RunState run={last} /> <span className={styles.note}>{f.relative(last.createdUtc)}</span></> : <span className={styles.note}>{t("home.neverRun")}</span>; },
    },
    {
      key: "rate", header: t("home.passRate", { days: RECENT_DAYS }), align: "end",
      cell: (p) => f.percent(successRate(runsOf(p).filter((r) => terminal(r.status) && new Date(r.createdUtc).getTime() >= since)).rate),
    },
  ];
  const runColumns: Column<Run>[] = [
    { key: "created", header: t("executions.created"), sort: (r) => r.createdUtc, cell: (r) => <Link to={`${projectHref(r.project.key, "executions")}/${r.id}`}>{f.relative(r.createdUtc)}</Link> },
    { key: "target", header: t("executions.server"), sort: (r) => `${r.server}/${r.environment}`, cell: (r) => `${r.server} / ${r.environment}` },
    { key: "project", header: t("dashboard.col.project"), sort: (r) => r.project.name, cell: (r) => r.project.name, minor: true },
    { key: "verdict", header: t("executions.verdict"), sort: (r) => r.verdict ?? r.status, cell: (r) => <RunState run={r} /> },
    { key: "counts", header: t("home.col.tests"), cell: (r) => <Counts run={r} /> },
  ];

  return (
    <>
      <PageHeader
        title={t("nav.overview")}
        intro={t("home.intro")}
        action={canCreate && !creating ? <Button appearance="primary" icon={<Add16Regular />} onClick={() => setCreating(true)}>{t("projects.create")}</Button> : undefined}
      />
      {creating && <CreateProject onClose={() => setCreating(false)} />}
      {failed && <ErrorMessage error={failed.error} />}

      <Section title={t("home.attention")} id="attention" first={!creating}>
        {loading ? <LoadingState rows={2} /> : (
          <Panel as="div">
            {attention.length === 0 ? (
              <StatusDot tone="good">{t(runs.length > 0 ? "home.allGood" : "home.nothingYet")}</StatusDot>
            ) : (
              <ul className={styles.attention} aria-label={t("home.attention")}>
                {attention.map((a) => (
                  <li key={a.key} className={styles.attentionItem}>
                    <span className={styles.grow}><StatusDot tone={a.tone}>{a.text}</StatusDot></span>
                    <Link to={a.to}>{a.link}</Link>
                  </li>
                ))}
              </ul>
            )}
          </Panel>
        )}
      </Section>

      <Section title={t("nav.projects")} id="projects">
        <DataTable
          rows={showArchived ? all : active}
          columns={projectColumns}
          rowKey={(p) => p.key}
          label={t("nav.projects")}
          search={all.length > 8 ? (p) => `${p.name} ${p.key} ${p.teamKey}` : undefined}
          searchLabel={t("a.projects.search")}
          initialSort={{ key: "name", dir: "ascending" }}
          filters={archived > 0 && <Checkbox checked={showArchived} onChange={(_, d) => setShowArchived(!!d.checked)} label={t("projects.showArchived", { count: archived })} />}
        />
      </Section>

      {(loading || runs.length > 0) && (
        <Section title={t("dashboard.recentRuns")} id="recent-runs">
          {loading ? <LoadingState rows={3} /> : (
            <DataTable rows={runs.slice(0, 40)} columns={runColumns} rowKey={(r) => r.id} label={t("dashboard.recentRuns")} pageSize={8} />
          )}
        </Section>
      )}
    </>
  );
}

/** The first visit: what this is, in two sentences, and the two ways to begin. */
function Welcome({ canCreate, creating, setCreating }: { canCreate: boolean; creating: boolean; setCreating(on: boolean): void }) {
  const { t } = useI18n();
  const styles = useStyles();
  return (
    <>
      <PageHeader title={t("home.welcome")} intro={t("home.welcomeText")} />
      {creating && <CreateProject onClose={() => setCreating(false)} />}
      {!canCreate && <EmptyState title={t("home.askAdmin")}>{t("home.askAdminText")}</EmptyState>}
      {canCreate && !creating && (
        <div className={styles.welcome}>
          <Panel labelledBy="begin-own" className={styles.choice}>
            <h2 id="begin-own" className={styles.choiceTitle}>{t("home.own")}</h2>
            <p className={styles.note}>{t("home.ownText")}</p>
            <div><Button appearance="primary" icon={<Add16Regular />} onClick={() => setCreating(true)}>{t("home.ownStart")}</Button></div>
          </Panel>
          <Panel labelledBy="begin-example" className={styles.choice}>
            <h2 id="begin-example" className={styles.choiceTitle}>{t("home.example")}</h2>
            <p className={styles.note}>{t("home.exampleText")}</p>
            <div><ButtonLink to="/start" icon={<ArrowRight16Regular />}>{t("home.exampleStart")}</ButtonLink></div>
          </Panel>
        </div>
      )}
    </>
  );
}

/**
 * A new project needs a name; everything else has a default a person can change. Its owner is who creates it; a team is
 * made on the way unless one is chosen. It opens on its servers, the next thing to do. Needs teams.manage.
 */
function CreateProject({ onClose }: { onClose(): void }) {
  const client = useClient();
  const { t } = useI18n();
  const classificationName = useClassification();
  const me = useMe().data;
  const styles = useStyles();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const teams = useQuery({ queryKey: ["teams"], queryFn: () => unwrap(client.GET("/api/v1/teams")) });
  const [name, setName] = useState("");
  const [typedKey, setTypedKey] = useState<string | null>(null);
  const [team, setTeam] = useState("");
  const [classification, setClassification] = useState("internal");
  const [environments, setEnvironments] = useState("dev");
  const [production, setProduction] = useState("");
  const key = typedKey ?? keyFromTitle(name);
  const create = useMutation({
    mutationFn: async () => {
      const teamKey = team || key;
      if (!teams.data?.some((x) => x.key === teamKey))
        await unwrap(client.POST("/api/v1/teams", { body: { key: teamKey, name: team ? teamKey : name.trim(), externalGroupId: null } }));
      const prod = production.split(/[\s,]+/).filter(Boolean);
      const keys = [...environments.split(/[\s,]+/).filter(Boolean), ...prod];
      return unwrap(client.POST("/api/v1/projects", {
        body: {
          key, name: name.trim(), teamKey, dataClassification: classification, ownerUserId: me!.userId,
          environments: [...new Set(keys)].map((k) => ({ key: k, isProductionLike: prod.includes(k) })),
        },
      }));
    },
    onSuccess: async (created) => {
      await queryClient.invalidateQueries({ queryKey: ["projects"] });
      await queryClient.invalidateQueries({ queryKey: ["me"] });
      navigate(projectHref(created.key, "servers"));
    },
  });
  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (name.trim() && key) create.mutate();
  };
  return (
    <Section first title={t("projects.create")} description={t("home.createIntro")} id="project-create">
      <Panel as="div">
        <form className={styles.form} onSubmit={submit} aria-label={t("projects.create")}>
          <Field label={t("projects.name")} required hint={key ? t("home.keyIs", { key }) : undefined}>
            <Input value={name} autoFocus onChange={(_, d) => setName(d.value)} />
          </Field>
          <details>
            <summary className={styles.summary}>{t("common.moreSettings")}</summary>
            <div className={styles.fields}>
              <Field label={t("projects.key")} hint={t("projects.keyHint")}>
                <Input value={key} onChange={(_, d) => setTypedKey(d.value.toLowerCase())} />
              </Field>
              <Field label={t("projects.team")} hint={t("projects.teamHint")}>
                <Select value={team} onChange={(_, d) => setTeam(d.value)}>
                  <option value="">{t("projects.newTeam")}</option>
                  {teams.data?.map((x) => <option key={x.key} value={x.key}>{x.name} ({x.key})</option>)}
                </Select>
              </Field>
              <Field label={t("projects.environments")} hint={t("projects.environmentsHint")}>
                <Input value={environments} onChange={(_, d) => setEnvironments(d.value)} />
              </Field>
              <Field label={t("projects.productionEnvironments")} hint={t("projects.productionHint")}>
                <Input value={production} onChange={(_, d) => setProduction(d.value)} />
              </Field>
              <Field label={t("projects.classification")} hint={t("projects.classificationHint")}>
                <Select value={classification} onChange={(_, d) => setClassification(d.value)}>
                  {classifications.map((c) => <option key={c} value={c}>{classificationName(c)}</option>)}
                </Select>
              </Field>
            </div>
          </details>
          {create.isError && <ErrorMessage error={create.error} />}
          <div className={styles.buttons}>
            <Button type="submit" appearance="primary" disabled={!name.trim() || !key || create.isPending}>{t("home.createAndGoOn")}</Button>
            <Button onClick={onClose}>{t("common.cancel")}</Button>
          </div>
        </form>
      </Panel>
    </Section>
  );
}
