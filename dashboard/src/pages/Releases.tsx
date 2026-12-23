import { Button, Field, Input, Select, Textarea, makeStyles, tokens } from "@fluentui/react-components";
import { ErrorCircle16Regular, Rocket20Regular } from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { Link, useParams, useSearchParams } from "react-router";
import { hasProject, unwrap, useClient, useMe, type Schemas } from "../api";
import { useI18n } from "../i18n";
import { useReleaseText } from "../reasons";
import type { MessageKey } from "../messages";
import {
  Chip,
  Code,
  DataTable,
  EmptyState,
  ErrorMessage,
  LoadingState,
  Muted,
  PageHeader,
  Panel,
  Section,
  StatCard,
  StatGrid,
  StatusDot,
  Toolbar,
  useFormat,
  useNotify,
  type Column,
  type Tone,
} from "../ui";
import { OutcomeBadge } from "./Executions";

const useStyles = makeStyles({
  field: { minWidth: "14rem" },
  hint: { color: tokens.colorNeutralForeground3, overflowWrap: "anywhere", fontSize: tokens.fontSizeBase200, margin: 0 },
  sub: { color: tokens.colorNeutralForeground3, overflowWrap: "anywhere", fontSize: tokens.fontSizeBase200 },
  mono: { fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200, color: tokens.colorNeutralForeground3, overflowWrap: "anywhere" },
  cellStack: { display: "grid", gap: "2px" },
  layout: {
    display: "grid",
    gap: tokens.spacingHorizontalXL,
    gridTemplateColumns: "minmax(0, 1fr) minmax(18rem, 24rem)",
    alignItems: "start",
    marginBlockStart: tokens.spacingVerticalL,
    "@media (max-width: 1100px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  main: { display: "grid", minWidth: 0 },
  emptyWrap: { marginBlockStart: tokens.spacingVerticalL },
  side: { display: "grid", gap: tokens.spacingVerticalM, alignContent: "start", minWidth: 0 },
  first: { marginBlockStart: 0 },
  blocking: { listStyleType: "none", margin: 0, padding: 0, display: "grid", gap: tokens.spacingVerticalXS },
  issue: {
    display: "flex",
    gap: tokens.spacingHorizontalS,
    alignItems: "flex-start",
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderLeft: `3px solid ${tokens.colorPaletteRedBorder2}`,
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground1,
  },
  issueIcon: { color: tokens.colorPaletteRedForeground1, flexShrink: 0, marginBlockStart: "2px" },
  list: { listStyleType: "none", margin: 0, padding: 0, display: "grid" },
  row: {
    paddingBlock: "6px",
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    ":first-child": { borderTop: "none" },
    overflowWrap: "anywhere",
  },
  decisionRow: { display: "grid", gap: "2px", paddingBlock: tokens.spacingVerticalS, borderTop: `1px solid ${tokens.colorNeutralStroke2}`, ":first-child": { borderTop: "none" } },
  panelTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  form: { display: "grid", gap: tokens.spacingVerticalM },
});

const recommendationTone: Record<string, Tone> = { ready: "good", "not-ready": "bad", "no-evidence": "warn" };
const decisionTone = (d: string): Tone => (d === "rejected" ? "bad" : d === "approved" ? "good" : "warn");

/**
 * Release Readiness (USER-WORKFLOWS §7): pick a server and a version label its runs carry; see the evidence, what blocks
 * an approval and the decisions so far; a QA lead signs off on exactly the readiness shown (its hash goes with the decision).
 */
export function ReleasesPage() {
  const { projectKey = "" } = useParams();
  const [search, setSearch] = useSearchParams();
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const server = search.get("server") ?? "";
  const version = search.get("version") ?? "";
  const servers = useQuery({
    queryKey: ["servers", projectKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers", { params: { path: { projectKey } } })),
  });
  const versions = useQuery({
    queryKey: ["release-versions", projectKey, server],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/release-versions", { params: { path: { projectKey, serverKey: server } } })),
    enabled: !!server,
  });
  const choose = (next: { server?: string; version?: string }) => {
    const s = next.server ?? server;
    const v = next.server !== undefined ? "" : (next.version ?? version);
    setSearch(Object.fromEntries(Object.entries({ server: s, version: v }).filter(([, x]) => x)));
  };

  return (
    <>
      <PageHeader title={t("release.title")} intro={t("release.pageIntro")} />
      <Toolbar>
        <Field label={t("coverage.server")} size="small" className={styles.field}>
          <Select size="small" value={server} onChange={(_, d) => choose({ server: d.value })}>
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
        {server && (
          <Field label={t("release.version")} size="small" className={styles.field}>
            <Select size="small" value={version} onChange={(_, d) => choose({ version: d.value })}>
              <option value="" disabled>
                {t("triage.choose")}
              </option>
              {versions.data?.map((v) => (
                <option key={v.version} value={v.version}>
                  {t("release.versionOption", { version: v.version, runs: v.runs })}
                  {v.latestDecision ? ` — ${t(`release.decision.${v.latestDecision}` as MessageKey)}` : ""}
                </option>
              ))}
            </Select>
          </Field>
        )}
      </Toolbar>
      {servers.isError && <ErrorMessage error={servers.error} />}
      {versions.isError && <ErrorMessage error={versions.error} />}
      {!server && (
        <div className={styles.emptyWrap}>
          <EmptyState icon={<Rocket20Regular />} title={t("release.chooseServer")}>
            {t("release.chooseServerText")}
          </EmptyState>
        </div>
      )}
      {server && versions.data?.length === 0 && (
        <div className={styles.emptyWrap}>
          <EmptyState icon={<Rocket20Regular />} title={t("release.noVersionsTitle")}>
            {t("release.noVersions")}
          </EmptyState>
        </div>
      )}
      {server && !version && !!versions.data?.length && (
        <div className={styles.emptyWrap}>
          <EmptyState icon={<Rocket20Regular />} title={t("release.chooseVersion")}>
            {t("release.chooseVersionText", { count: versions.data.length })}
          </EmptyState>
        </div>
      )}
      {server && version && <Readiness projectKey={projectKey} server={server} version={version} />}
    </>
  );
}

type EvidenceRun = Schemas["ReleaseReadinessDto"]["runs"][number];

function Readiness({ projectKey, server, version }: { projectKey: string; server: string; version: string }) {
  const { t, formatDateTime } = useI18n();
  const releaseText = useReleaseText();
  const f = useFormat();
  const styles = useStyles();
  const client = useClient();
  const me = useMe().data;
  const path = { projectKey, serverKey: server };
  const readiness = useQuery({
    queryKey: ["release-readiness", projectKey, server, version],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/release-readiness", { params: { path, query: { version } } })),
  });
  const history = useQuery({
    queryKey: ["release-assessments", projectKey, server, version],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/release-assessments", { params: { path, query: { version } } })),
  });
  if (readiness.isPending) return <LoadingState rows={6} />;
  if (readiness.isError) return <ErrorMessage error={readiness.error} />;
  const r = readiness.data;
  const execution = (id: string) => `/projects/${encodeURIComponent(projectKey)}/executions/${id}`;
  const mayAssess = hasProject(me, projectKey, "release.assess");

  const columns: Column<EvidenceRun>[] = [
    { key: "source", header: t("release.source"), sort: (run) => run.source, cell: (run) => <Link to={execution(run.execution)}>{releaseText.source(run.source)}</Link> },
    { key: "environment", header: t("release.environment"), sort: (run) => run.environment, cell: (run) => run.environment },
    {
      key: "completed",
      header: t("trends.completed"),
      sort: (run) => run.completedUtc,
      minor: true,
      cell: (run) => (run.completedUtc ? <span title={formatDateTime(run.completedUtc)}>{f.relative(run.completedUtc)}</span> : "—"),
    },
    { key: "verdict", header: t("executions.verdict"), sort: (run) => run.verdict ?? "", cell: (run) => (run.verdict ? <OutcomeBadge value={run.verdict} /> : "—") },
    {
      key: "gate",
      header: t("release.gate"),
      sort: (run) => run.gateVerdict ?? "",
      wrap: true,
      cell: (run) => (
        <div className={styles.cellStack}>
          {run.gateVerdict ? (
            <StatusDot tone={run.gateVerdict === "passed" ? "good" : run.gateVerdict === "failed" ? "bad" : "warn"}>
              {`${t(`gate.verdict.${run.gateVerdict}` as MessageKey)} (${run.gate ?? "?"})`}
            </StatusDot>
          ) : (
            <Muted>{t("release.ungated")}</Muted>
          )}
          {run.gateProblems.map((g) => (
            <div key={g.id} className={styles.mono}>{`${g.id}: ${g.condition} ${g.status}`}</div>
          ))}
        </div>
      ),
    },
    {
      key: "models",
      header: t("release.models"),
      wrap: true,
      cell: (run) => (
        <div className={styles.cellStack}>
          {run.targets.map((x) => (
            <div key={x.target}>{t("release.target", { target: releaseText.target(x.target), passed: x.passed, total: x.scenarios })}</div>
          ))}
        </div>
      ),
    },
    {
      key: "regression",
      header: t("release.regression"),
      wrap: true,
      cell: (run) =>
        run.regression ? (
          <div className={styles.cellStack}>
            <div>{t("release.newFailures", { n: run.regression.newFailures, significant: run.regression.significantNewFailures })}</div>
            {run.regression.newFailureScenarios.map((s) => (
              <div key={s} className={styles.mono}>
                {s}
              </div>
            ))}
            {run.regression.breakingChanges.map((c) => (
              <div key={c}>{c}</div>
            ))}
            <Link to={execution(run.regression.baselineExecution)}>{t("release.baseline")}</Link>
          </div>
        ) : (
          <Muted>{t("release.noBaseline")}</Muted>
        ),
    },
  ];

  return (
    <>
      <Section
        id="readiness"
        title={
          <>
            {t("release.readiness", { version: r.version })} <Chip tone={recommendationTone[r.recommendation] ?? "info"}>{t(`release.recommendation.${r.recommendation}` as MessageKey)}</Chip>
          </>
        }
        description={t(`release.recommendationText.${r.recommendation}` as MessageKey)}
      >
        <StatGrid label={t("release.summary")}>
          <StatCard label={t("release.kpi.blocking")} value={r.blockingIssues.length} tone={r.blockingIssues.length > 0 ? "bad" : "good"} />
          <StatCard label={t("release.kpi.runs")} value={r.runs.length} hint={r.superseded.length ? t("release.kpi.superseded", { count: r.superseded.length }) : undefined} />
          <StatCard label={t("release.kpi.triage")} value={r.openTriage.length} tone={r.openTriage.length > 0 ? "warn" : undefined} />
          {r.coverage && (
            <StatCard
              label={t("release.kpi.coverage")}
              value={`${r.coverage.toolsWithApprovedTests}/${r.coverage.tools}`}
              tone={r.coverage.tools > 0 && r.coverage.toolsWithApprovedTests === r.coverage.tools ? "good" : "warn"}
              hint={t("release.kpi.coverageHint")}
            />
          )}
        </StatGrid>
      </Section>

      <div className={styles.layout}>
        <div className={styles.main}>
          {r.blockingIssues.length > 0 && (
            <Section id="blocking" level={3} title={t("release.blocking")} className={styles.first}>
              <ul className={styles.blocking}>
                {r.blockingIssues.map((i) => (
                  <li key={i.id} className={styles.issue}>
                    <ErrorCircle16Regular className={styles.issueIcon} aria-hidden="true" />
                    <span>{releaseText.issue(i.description)}</span>
                  </li>
                ))}
              </ul>
            </Section>
          )}

          <Section id="evidence" level={3} title={t("release.runs")} className={r.blockingIssues.length > 0 ? undefined : styles.first}>
            {r.runs.length === 0 ? (
              <EmptyState compact title={t("release.noRuns")} />
            ) : (
              <DataTable rows={r.runs} columns={columns} rowKey={(run) => run.execution} label={t("release.runs")} pageSize={50} />
            )}
            {r.superseded.length > 0 && <p className={styles.hint}>{t("release.superseded", { n: r.superseded.length })}</p>}
          </Section>

          <Section id="open-triage" level={3} title={t("release.openTriage")}>
            {r.openTriage.length === 0 ? (
              <p className={styles.hint}>{t("release.noTriage")}</p>
            ) : (
              <ul className={styles.list}>
                {r.openTriage.map((x) => (
                  <li key={x.id} className={styles.row}>{`${x.scenario} — ${t(`triage.label.${x.label}` as MessageKey)}${x.defectRef ? ` (${x.defectRef})` : ""}`}</li>
                ))}
              </ul>
            )}
          </Section>

          {r.coverage && (
            <Section id="coverage" level={3} title={t("release.coverage")}>
              <p className={styles.hint}>
                {t("release.coverageSummary", {
                  approved: r.coverage.toolsWithApprovedTests,
                  tools: r.coverage.tools,
                  requirements: r.coverage.requirements,
                  unlinked: r.coverage.scenariosWithoutRequirement,
                })}
              </p>
            </Section>
          )}
        </div>

        <div className={styles.side}>
          {mayAssess && <Decision projectKey={projectKey} server={server} readiness={r} />}
          <Panel labelledBy="history-title">
            <h3 id="history-title" className={styles.panelTitle}>
              {t("release.history")}
            </h3>
            {history.isError && <ErrorMessage error={history.error} />}
            {history.isPending && <LoadingState rows={2} />}
            {history.data?.length === 0 && <p className={styles.hint}>{t("release.noDecisions")}</p>}
            {history.data && history.data.length > 0 && <History assessments={history.data} />}
          </Panel>
        </div>
      </div>
    </>
  );
}

function History({ assessments }: { assessments: Schemas["ReleaseAssessmentDto"][] }) {
  const { t, formatDateTime } = useI18n();
  const styles = useStyles();
  return (
    <ul aria-label={t("release.history")} className={styles.list}>
      {assessments.map((a) => (
        <li key={a.id} className={styles.decisionRow}>
          <span>
            <Chip tone={decisionTone(a.decision)}>{t(`release.decision.${a.decision}` as MessageKey)}</Chip>{" "}
            <span className={styles.sub}>{t("triage.by", { name: a.decidedBy.displayName, when: formatDateTime(a.decidedUtc) })}</span>
          </span>
          <span>{a.justification}</span>
          {a.waivers.map((w) => (
            <div key={w.issue} className={styles.sub}>
              {t("release.waived", { issue: w.issue, reason: w.reason })}
            </div>
          ))}
          {a.evidenceHash && (
            <span className={styles.sub}>
              <Code plain>{a.evidenceHash}</Code>
            </span>
          )}
        </li>
      ))}
    </ul>
  );
}

/** The decision on exactly this readiness: approval needs no blocking issue, or one waiver reason per blocking issue. */
function Decision({ projectKey, server, readiness }: { projectKey: string; server: string; readiness: Schemas["ReleaseReadinessDto"] }) {
  const { t } = useI18n();
  const releaseText = useReleaseText();
  const styles = useStyles();
  const client = useClient();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [decision, setDecision] = useState("");
  const [justification, setJustification] = useState("");
  const [reasons, setReasons] = useState<Record<string, string>>({});
  const blocked = readiness.blockingIssues.length > 0;
  const options = readiness.recommendation === "no-evidence" ? ["rejected"] : blocked ? ["approved-with-waiver", "rejected"] : ["approved", "rejected"];
  const waiving = decision === "approved-with-waiver";
  const complete = !!decision && !!justification.trim() && (!waiving || readiness.blockingIssues.every((i) => reasons[i.id]?.trim()));
  const decide = useMutation({
    mutationFn: () =>
      unwrap(
        client.POST("/api/v1/projects/{projectKey}/servers/{serverKey}/release-assessments", {
          params: { path: { projectKey, serverKey: server } },
          body: {
            version: readiness.version,
            decision,
            justification: justification.trim(),
            readinessHash: readiness.readinessHash ?? "",
            waivers: waiving ? readiness.blockingIssues.map((i) => ({ issue: i.id, reason: reasons[i.id]!.trim() })) : null,
          },
        }),
      ),
    onSettled: async () => {
      await queryClient.invalidateQueries({ queryKey: ["release-assessments", projectKey, server] });
      await queryClient.invalidateQueries({ queryKey: ["release-readiness", projectKey, server] });
      await queryClient.invalidateQueries({ queryKey: ["release-versions", projectKey, server] });
    },
    onSuccess: () => {
      setDecision("");
      setJustification("");
      setReasons({});
      notify(t("release.recorded"));
    },
  });
  return (
    <Panel labelledBy="decision-heading">
      <h3 id="decision-heading" className={styles.panelTitle}>
        {t("release.decide")}
      </h3>
      <p className={styles.hint}>{t("release.decideHint", { hash: readiness.readinessHash ?? "" })}</p>
      <div className={styles.form}>
        <Field label={t("release.decisionField")} required>
          <Select value={decision} onChange={(_, d) => setDecision(d.value)}>
            <option value="" disabled>
              {t("triage.choose")}
            </option>
            {options.map((o) => (
              <option key={o} value={o}>
                {t(`release.decision.${o}` as MessageKey)}
              </option>
            ))}
          </Select>
        </Field>
        {waiving &&
          readiness.blockingIssues.map((i) => (
            <Field key={i.id} label={t("release.waiverFor", { issue: releaseText.issue(i.description) })} required>
              <Input value={reasons[i.id] ?? ""} onChange={(_, d) => setReasons({ ...reasons, [i.id]: d.value })} />
            </Field>
          ))}
        <Field label={t("release.justification")} required>
          <Textarea value={justification} onChange={(_, d) => setJustification(d.value)} resize="vertical" />
        </Field>
        <div>
          <Button appearance="primary" disabled={!complete || decide.isPending} onClick={() => decide.mutate()}>
            {t("release.record")}
          </Button>
        </div>
        {decide.isError && <ErrorMessage error={decide.error} />}
      </div>
    </Panel>
  );
}
