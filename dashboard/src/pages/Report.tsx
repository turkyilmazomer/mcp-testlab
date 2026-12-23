import {
  Field,
  MessageBar,
  MessageBarBody,
  Select,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  makeStyles,
  tokens,
} from "@fluentui/react-components";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { Link } from "react-router";
import { unwrap, useClient, type Schemas } from "../api";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";
import { describeCondition } from "./gatePolicy";
import { useReason } from "../reasons";
import {
  Chip,
  Code,
  DataTable,
  ErrorMessage,
  Grid,
  LoadingState,
  Muted,
  Section,
  StatCard,
  StatGrid,
  Toolbar,
  useValueLabel,
  type Column,
  type Tone,
} from "../ui";

const useStyles = makeStyles({
  hint: { color: tokens.colorNeutralForeground3, overflowWrap: "anywhere", fontSize: tokens.fontSizeBase200 },
  detail: { color: tokens.colorNeutralForeground3, overflowWrap: "anywhere", fontSize: tokens.fontSizeBase200, marginBlockStart: "2px" },
  cell: { whiteSpace: "nowrap" },
  num: { fontVariantNumeric: "tabular-nums", whiteSpace: "nowrap" },
  mono: { fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200 },
  field: { minWidth: "14rem" },
  stack: { display: "grid", gap: tokens.spacingVerticalM, minWidth: 0 },
  line: { margin: 0, display: "flex", alignItems: "baseline", gap: "6px", flexWrap: "wrap" },
  statement: { margin: 0, color: tokens.colorNeutralForeground2 },
  pills: { listStyleType: "none", margin: 0, padding: 0, display: "flex", flexWrap: "wrap", gap: tokens.spacingHorizontalS },
  pill: {
    fontFamily: tokens.fontFamilyMonospace,
    fontSize: tokens.fontSizeBase200,
    padding: `2px ${tokens.spacingHorizontalS}`,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  subTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  list: { listStyleType: "none", margin: 0, padding: 0, display: "grid" },
  listItem: {
    paddingBlock: "6px",
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    ":first-child": { borderTop: "none" },
    overflowWrap: "anywhere",
  },
  block: { display: "grid", gap: tokens.spacingVerticalS, alignContent: "start", minWidth: 0 },
});

const percent = (v: number | null | undefined) => (v == null ? "n/a" : `${Math.round(v * 100)} %`);

const gateTone = (value: string): Tone => (value === "passed" ? "good" : value === "failed" ? "bad" : "warn");

/** passed | failed | inconclusive: an inconclusive gate is never shown as a pass. */
export function GateBadge({ value }: { value: string | null | undefined }) {
  const { t } = useI18n();
  if (!value) return null;
  return <Chip tone={gateTone(value)}>{t(`gate.verdict.${value}` as MessageKey)}</Chip>;
}

const ruleTone = (r: Schemas["GateRuleResultDto"]): Tone => (r.status === "passed" ? "good" : !r.blocking ? "info" : r.status === "failed" ? "bad" : "warn");

/** The quality gate of the run's latest evaluation revision (EVALUATION-SPEC §13): every rule, its value and status. */
export function GateSection({ projectKey, executionId }: { projectKey: string; executionId: string }) {
  const reason = useReason();
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  // A rule the gate form offers is said in words ("Share of tests that pass is at least 95 %"); another stays as written.
  const conditionText = (condition: string) => {
    const known = describeCondition(condition);
    if (!known) return <Code plain>{condition}</Code>;
    const label = t(`gates.rule.${known.kind}` as MessageKey);
    return known.unit === "zero" ? label : `${label} ${known.unit === "percent" ? `%${known.limit}` : `${known.limit} ms`}`;
  };
  const scopeText = (scope: string) => {
    const text = t(`gate.scope.${scope}` as MessageKey);
    return text === `gate.scope.${scope}` ? scope : text;
  };
  const actualText = (r: Schemas["GateRuleResultDto"]) => {
    if (r.actual == null) return "—";
    const unit = describeCondition(r.condition)?.unit;
    const rounded = Math.round(r.actual * 10000) / 10000;
    return unit === "percent" ? `%${Math.round(r.actual * 10000) / 100}` : unit === "ms" ? `${Math.round(r.actual)} ms` : String(rounded);
  };
  const gate = useQuery({
    queryKey: ["execution-gate", projectKey, executionId],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/executions/{executionId}/gate", { params: { path: { projectKey, executionId } } })),
  });
  if (gate.isPending) return <LoadingState rows={3} />;
  if (gate.isError) return <ErrorMessage error={gate.error} />;
  const g = gate.data[0];
  if (!g) return null;
  return (
    <Section
      id="gate"
      title={
        <>
          {t("gate.title", { policy: g.policy, version: g.policyVersion })} <GateBadge value={g.verdict} />
        </>
      }
      description={reason(g.reason)}
      actions={<Muted>{t("gate.revision", { revision: g.evaluationRevision })}</Muted>}
    >
      {g.rules.length > 0 && (
        <Table aria-label={t("gate.rules")} size="small">
          <TableHeader>
            <TableRow>
              <TableHeaderCell>{t("gate.rule")}</TableHeaderCell>
              <TableHeaderCell>{t("gate.condition")}</TableHeaderCell>
              <TableHeaderCell>{t("gate.scope")}</TableHeaderCell>
              <TableHeaderCell>{t("gate.severity")}</TableHeaderCell>
              <TableHeaderCell>{t("gate.result")}</TableHeaderCell>
              <TableHeaderCell>{t("gate.actual")}</TableHeaderCell>
            </TableRow>
          </TableHeader>
          <TableBody>
            {g.rules.map((r) => (
              <TableRow key={r.id}>
                <TableCell>
                  <Code plain>{r.id}</Code>
                </TableCell>
                <TableCell title={r.condition}>{conditionText(r.condition)}</TableCell>
                <TableCell>{scopeText(r.scope)}</TableCell>
                <TableCell>{r.blocking ? t("gate.blocking") : <Muted>{t("gate.advisory")}</Muted>}</TableCell>
                <TableCell>
                  <Chip tone={ruleTone(r)}>{t(`gate.status.${r.status}` as MessageKey)}</Chip>
                  {r.detail && <div className={styles.detail}>{r.detail}</div>}
                </TableCell>
                <TableCell className={styles.num}>{actualText(r)}</TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      )}
    </Section>
  );
}

/**
 * Scenarios × targets (EVALUATION-SPEC §12): the verdict of each scenario on each model configuration, with its pass rate
 * when there were several trials; a scenario that does not run on a target (agentic on the model-less one or the
 * reverse) is "not applicable". The scope statement is part of every compatibility report.
 */
export function CompatibilityMatrix({ results, target }: { results: Schemas["ExecutionResultsDto"]; target(ordinal: number): string }) {
  const label = useValueLabel();
  const { t } = useI18n();
  const styles = useStyles();
  const targets = [...new Set(results.scenarios.map((s) => s.targetOrdinal))].sort((a, b) => a - b);
  if (!targets.some((o) => o > 0)) return null; // no model configuration: nothing to compare across models
  const scenarios = [...new Map(results.scenarios.map((s) => [s.scenario, s.title])).entries()].sort(([a], [b]) => a.localeCompare(b));
  const cell = (scenario: string, ordinal: number) => results.scenarios.find((s) => s.scenario === scenario && s.targetOrdinal === ordinal);
  const columns: Column<[string, string]>[] = [
    { key: "scenario", header: t("execution.scenario"), sort: ([, title]) => title, wrap: true, cell: ([key, title]) => <span title={key}>{title}</span> },
    ...targets.map(
      (o): Column<[string, string]> => ({
        key: `t${o}`,
        header: target(o),
        sort: ([key]) => cell(key, o)?.passRate ?? -1,
        cell: ([key]) => {
          const c = cell(key, o);
          return c ? (
            <span className={styles.cell}>
              <Chip tone={c.verdict === "passed" ? "good" : c.verdict === "failed" ? "bad" : "warn"}>{label("outcome", c.verdict)}</Chip>
              {c.trials > 1 && ` ${percent(c.passRate)} (${c.passed}/${c.trials})`}
            </span>
          ) : (
            <span className={styles.hint}>{t("compat.notApplicable")}</span>
          );
        },
      }),
    ),
  ];
  return (
    <Section id="compatibility" title={t("compat.title")} description={t("compat.scope")}>
      <DataTable
        rows={scenarios}
        columns={columns}
        rowKey={([key]) => key}
        label={t("compat.title")}
        search={scenarios.length > 10 ? ([key, title]) => `${key} ${title}` : undefined}
        searchLabel={t("execution.searchScenarios")}
        pageSize={50}
      />
    </Section>
  );
}

const classTone = (c: string): Tone => (c === "new-failure" ? "bad" : c === "resolved" ? "good" : c === "persistent-failure" ? "warn" : c === "stable" ? "neutral" : "info");
const classRank: Record<string, number> = { "new-failure": 0, "persistent-failure": 1, inconclusive: 2, "test-changed": 3, added: 4, removed: 5, resolved: 6, stable: 7 };

/**
 * The regression report (EVALUATION-SPEC §11, USER-WORKFLOWS §3.5): the comparison stored with the run's baseline, or
 * one computed now against any other completed run of the project. A confounded comparison is flagged first.
 */
export function RegressionSection({ projectKey, executionId, baseline }: { projectKey: string; executionId: string; baseline?: string | null }) {
  const { t, formatDateTime } = useI18n();
  const label = useValueLabel();
  const runKind = (value: string) => {
    const text = t(`executions.kind.${value}` as MessageKey);
    return text === `executions.kind.${value}` ? value : text;
  };
  const styles = useStyles();
  const client = useClient();
  const path = { projectKey, executionId };
  const [other, setOther] = useState("");
  const [intended, setIntended] = useState("");
  const stored = useQuery({
    queryKey: ["execution-regression", projectKey, executionId],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/executions/{executionId}/regression", { params: { path } })),
  });
  const candidates = useQuery({
    queryKey: ["executions-compare-candidates", projectKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/executions", { params: { path: { projectKey }, query: { limit: 50 } } })),
  });
  const computed = useQuery({
    queryKey: ["execution-compare", projectKey, executionId, other, intended],
    queryFn: () =>
      unwrap(
        client.GET("/api/v1/projects/{projectKey}/executions/{executionId}/compare", {
          params: { path, query: { baseline: other, ...(intended ? { intended } : {}) } },
        }),
      ),
    enabled: !!other,
  });
  const shown = other ? computed.data : stored.data?.[0];
  const choices = (candidates.data?.items ?? []).filter((e) => e.id !== executionId && e.status === "completed");

  return (
    <Section
      id="regression"
      title={t("regression.title")}
      description={!other && stored.data?.length === 0 ? (baseline ? t("regression.noStored") : t("regression.noBaseline")) : t("regression.hint")}
      actions={
        <Toolbar>
          <Field label={t("regression.compareWith")} size="small" className={styles.field}>
            <Select size="small" value={other} onChange={(_, d) => setOther(d.value)}>
              <option value="">{stored.data?.[0] ? t("regression.storedOption") : t("regression.none")}</option>
              {choices.map((e) => (
                <option key={e.id} value={e.id}>{`${formatDateTime(e.createdUtc)} · ${runKind(e.kind)} · ${e.server}/${e.environment} · ${e.verdict ? label("outcome", e.verdict) : "?"}`}</option>
              ))}
            </Select>
          </Field>
          {other && (
            <Field label={t("regression.intended")} size="small">
              <Select size="small" value={intended} onChange={(_, d) => setIntended(d.value)}>
                <option value="">{t("regression.inferred")}</option>
                {["server", "model", "environment"].map((d) => (
                  <option key={d} value={d}>
                    {d}
                  </option>
                ))}
              </Select>
            </Field>
          )}
        </Toolbar>
      }
    >
      {(stored.isError || computed.isError) && <ErrorMessage error={stored.error ?? computed.error} />}
      {((other && computed.isPending) || (!other && stored.isPending)) && <LoadingState rows={3} />}
      {shown && <Comparison comparison={shown} projectKey={projectKey} />}
    </Section>
  );
}

type ScenarioChange = Schemas["RegressionComparisonDto"]["scenarios"][number];

function Comparison({ comparison: c, projectKey }: { comparison: Schemas["RegressionComparisonDto"]; projectKey: string }) {
  const { t } = useI18n();
  const styles = useStyles();
  const k = c.counts;
  const other = k.testChanged + k.added + k.removed + k.inconclusive;
  const columns: Column<ScenarioChange>[] = [
    {
      key: "scenario",
      header: t("execution.scenario"),
      sort: (s) => s.scenario,
      cell: (s) => <span className={styles.mono}>{s.target ? `${s.scenario} [${s.target}]` : s.scenario}</span>,
    },
    {
      key: "change",
      header: t("regression.classification"),
      sort: (s) => classRank[s.classification] ?? 9,
      cell: (s) => <Chip tone={classTone(s.classification)}>{t(`regression.class.${s.classification}` as MessageKey)}</Chip>,
    },
    { key: "confidence", header: t("regression.confidence"), sort: (s) => s.pValue ?? 1, cell: (s) => `${s.confidence}${s.pValue != null ? ` (p = ${s.pValue.toFixed(3)})` : ""}` },
    {
      key: "rates",
      header: t("regression.passRates"),
      sort: (s) => (s.currentPassRate ?? 0) - (s.baselinePassRate ?? 0),
      cell: (s) => <span className={styles.num}>{`${percent(s.baselinePassRate)} (n=${s.baselineTrials}) → ${percent(s.currentPassRate)} (n=${s.currentTrials})`}</span>,
    },
    { key: "note", header: t("regression.note"), wrap: true, cell: (s) => s.note },
  ];
  const changedCatalogs = c.catalog.filter((x) => x.changes.length > 0);
  return (
    <div className={styles.stack}>
      {c.comparability.confounded && (
        <MessageBar intent="warning" layout="multiline">
          <MessageBarBody>{t("regression.confounded", { statement: c.comparability.statement })}</MessageBarBody>
        </MessageBar>
      )}
      <p className={styles.line}>
        {t("regression.against")}{" "}
        <Link to={`/projects/${encodeURIComponent(projectKey)}/executions/${c.baselineExecution}`}>
          <Code plain>{c.baselineExecution}</Code>
        </Link>
        {c.id ? "" : ` (${t("regression.notStored")})`}
      </p>
      {!c.comparability.confounded && <p className={styles.statement}>{c.comparability.statement}</p>}
      {c.comparability.differences.length > 0 && (
        <ul aria-label={t("regression.differences")} className={styles.pills}>
          {c.comparability.differences.map((d) => (
            <li key={d.dimension} className={styles.pill}>
              {t("regression.difference", { dimension: d.dimension, baseline: d.baseline, current: d.current })}
              {d.primary ? "" : ` (${t("regression.secondary")})`}
            </li>
          ))}
        </ul>
      )}
      <StatGrid label={t("regression.summary")}>
        <StatCard label={t("regression.kpi.newFailures")} value={k.newFailures} tone={k.newFailures > 0 ? "bad" : "good"} hint={t("regression.kpi.significant", { count: k.significantNewFailures })} />
        <StatCard label={t("regression.kpi.resolved")} value={k.resolved} tone={k.resolved > 0 ? "good" : undefined} />
        <StatCard label={t("regression.kpi.persistent")} value={k.persistentFailures} tone={k.persistentFailures > 0 ? "warn" : undefined} />
        <StatCard label={t("regression.kpi.stable")} value={k.stable} />
        <StatCard
          label={t("regression.kpi.other")}
          value={other}
          hint={t("regression.kpi.otherHint", { testChanged: k.testChanged, added: k.added, removed: k.removed, inconclusive: k.inconclusive })}
        />
        <StatCard label={t("regression.kpi.breaking")} value={k.breakingCatalogChanges} tone={k.breakingCatalogChanges > 0 ? "bad" : undefined} />
      </StatGrid>
      {c.scenarios.length > 0 && (
        <DataTable
          rows={c.scenarios}
          columns={columns}
          rowKey={(s) => `${s.scenario}/${s.target ?? ""}`}
          label={t("regression.scenarios")}
          search={c.scenarios.length > 10 ? (s) => `${s.scenario} ${s.target ?? ""} ${s.classification} ${s.note}` : undefined}
          searchLabel={t("execution.searchScenarios")}
          initialSort={{ key: "change", dir: "ascending" }}
          pageSize={50}
        />
      )}
      {(c.findings.length > 0 || changedCatalogs.length > 0) && (
        <Grid min="24rem">
          {c.findings.length > 0 && (
            <div className={styles.block}>
              <h3 className={styles.subTitle}>{t("regression.findings")}</h3>
              <ul aria-label={t("regression.findings")} className={styles.list}>
                {c.findings.map((f, i) => (
                  <li key={i} className={styles.listItem}>
                    <Chip tone={f.degradation ? "bad" : "info"}>{f.kind}</Chip> {f.subject}: {f.description}
                  </li>
                ))}
              </ul>
            </div>
          )}
          {changedCatalogs.length > 0 && (
            <div className={styles.block}>
              <h3 className={styles.subTitle}>{t("regression.catalog")}</h3>
              {changedCatalogs.map((x) => (
                <div key={x.server} className={styles.block}>
                  <ul aria-label={t("regression.catalogOf", { server: x.server })} className={styles.list}>
                    {x.changes.map((ch, i) => (
                      <li key={i} className={styles.listItem}>
                        <Chip tone={ch.kind === "breaking" ? "bad" : ch.kind === "behavioural-risk" ? "warn" : "info"}>{ch.kind}</Chip> {ch.tool}: {ch.description}
                      </li>
                    ))}
                  </ul>
                  {x.affectedScenarios.length > 0 && <p className={styles.hint}>{t("regression.affected", { scenarios: x.affectedScenarios.join(", ") })}</p>}
                </div>
              ))}
            </div>
          )}
        </Grid>
      )}
    </div>
  );
}
