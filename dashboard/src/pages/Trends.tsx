import { Field, Select, makeStyles, tokens } from "@fluentui/react-components";
import { DataTrending20Regular } from "@fluentui/react-icons";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { Link, useParams, useSearchParams } from "react-router";
import { unwrap, useClient, type Schemas } from "../api";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";
import { useChartColors } from "../theme";
import {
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
  Toolbar,
  useFormat,
  type Column,
} from "../ui";
import { OutcomeBadge } from "./Executions";
import { GateBadge } from "./Report";

type Point = Schemas["TrendPointDto"];

/** "passed-share" is derived (scenario × target results passed / all); the rest are the execution's own metric keys. */
const PASSED = "passed-share";
const preferred = [
  PASSED,
  "output-correctness",
  "execution-success",
  "tool-selection",
  "argument-accuracy",
  "argument-schema-compliance",
  "multi-step",
  "tool-latency-p95-ms",
  "tool-latency-median-ms",
  "model-latency-p95-ms",
  "input-tokens",
  "output-tokens",
];

const valueOf = (p: Point, metric: string): number | null =>
  metric === PASSED ? (p.results > 0 ? p.resultsPassed / p.results : null) : (p.metrics[metric] ?? null);
const isRatio = (metric: string) => !metric.endsWith("-ms") && !metric.endsWith("-tokens") && metric !== "evaluated-items" && metric !== "expected-failures";
/** Latency and tokens: lower is better; every ratio here: higher is better. */
const lowerIsBetter = (metric: string) => metric.endsWith("-ms") || metric.endsWith("-tokens");

const useStyles = makeStyles({
  field: { minWidth: "13rem" },
  stack: { display: "grid", gap: tokens.spacingVerticalL },
  chartPanel: { padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL} ${tokens.spacingVerticalS}` },
  chart: { position: "relative", minWidth: 0 },
  svg: { width: "100%", height: "auto", display: "block", overflow: "visible" },
  axis: { fill: tokens.colorNeutralForeground3, fontSize: "11px", fontFamily: tokens.fontFamilyBase, fontVariantNumeric: "tabular-nums" },
  grid: { stroke: tokens.colorNeutralStroke2, strokeWidth: 1 },
  baseline: { stroke: tokens.colorNeutralStroke1, strokeWidth: 1 },
  hairline: { stroke: tokens.colorNeutralStroke1, strokeWidth: 1, strokeDasharray: "3 3" },
  dot: { stroke: tokens.colorNeutralBackground1, strokeWidth: 2 },
  hit: { fill: "transparent", outlineStyle: "none", cursor: "default", ":focus-visible": { outlineStyle: "none" } },
  focus: { fill: tokens.colorNeutralBackground1Hover },
  tooltip: {
    position: "absolute",
    pointerEvents: "none",
    zIndex: 1,
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: tokens.borderRadiusMedium,
    padding: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalS}`,
    boxShadow: tokens.shadow8,
    whiteSpace: "nowrap",
    fontSize: tokens.fontSizeBase200,
    display: "grid",
    gap: "2px",
  },
  value: { fontWeight: tokens.fontWeightSemibold, fontSize: tokens.fontSizeBase300, fontVariantNumeric: "tabular-nums" },
  hint: { color: tokens.colorNeutralForeground3 },
  num: { fontVariantNumeric: "tabular-nums" },
});

/** Quality trends of a golden dataset: one metric over its completed runs, with the table of all values. */
export function TrendsPage() {
  const { projectKey = "" } = useParams();
  const [search, setSearch] = useSearchParams();
  const { t, formatDateTime } = useI18n();
  const f = useFormat();
  const styles = useStyles();
  const client = useClient();
  const dataset = search.get("dataset") ?? "";
  const environment = search.get("environment") ?? "";
  const [metric, setMetric] = useState(PASSED);
  const datasets = useQuery({
    queryKey: ["datasets", projectKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/datasets", { params: { path: { projectKey } } })),
  });
  const trend = useQuery({
    queryKey: ["dataset-trend", projectKey, dataset, environment],
    queryFn: () =>
      unwrap(
        client.GET("/api/v1/projects/{projectKey}/datasets/{datasetKey}/trends", {
          params: { path: { projectKey, datasetKey: dataset }, query: environment ? { environment } : {} },
        }),
      ),
    enabled: !!dataset,
    placeholderData: (previous) => previous,
  });
  const points = trend.data?.points ?? [];
  const environments = [...new Set(points.map((p) => p.environment))].sort();
  const available = preferred.filter((m) => m === PASSED || points.some((p) => m in p.metrics));
  const set = (key: string, value: string) => {
    const next = new URLSearchParams(search);
    if (value) next.set(key, value);
    else next.delete(key);
    setSearch(next);
  };
  const label = (m: string) => t(`trends.metric.${m}` as MessageKey);
  const format = (v: number | null) => (v == null ? "—" : isRatio(metric) ? `${Math.round(v * 1000) / 10} %` : `${Math.round(v)}${metric.endsWith("-ms") ? " ms" : ""}`);
  const chartTitle = t("trends.chartTitle", { metric: label(metric), dataset });

  const measured = points.map((p) => ({ p, v: valueOf(p, metric) })).filter((x): x is { p: Point; v: number } => x.v != null);
  const latest = measured.at(-1);
  const previous = measured.at(-2);
  const delta = latest && previous ? latest.v - previous.v : null;
  const average = measured.length ? measured.reduce((s, x) => s + x.v, 0) / measured.length : null;
  const best = measured.length ? (lowerIsBetter(metric) ? Math.min(...measured.map((x) => x.v)) : Math.max(...measured.map((x) => x.v))) : null;
  const worst = measured.length ? (lowerIsBetter(metric) ? Math.max(...measured.map((x) => x.v)) : Math.min(...measured.map((x) => x.v))) : null;
  const deltaText =
    delta == null ? "—" : isRatio(metric) ? `${delta > 0 ? "+" : ""}${Math.round(delta * 1000) / 10} pp` : `${delta > 0 ? "+" : ""}${Math.round(delta)}${metric.endsWith("-ms") ? " ms" : ""}`;
  const improved = delta == null || delta === 0 ? undefined : (delta > 0) !== lowerIsBetter(metric);

  const columns: Column<Point>[] = [
    {
      key: "completed",
      header: t("trends.completed"),
      sort: (p) => p.completedUtc,
      cell: (p) => <Link to={`/projects/${encodeURIComponent(projectKey)}/executions/${p.execution}`}>{formatDateTime(p.completedUtc)}</Link>,
    },
    { key: "server", header: t("release.version"), sort: (p) => p.serverVersion ?? "", cell: (p) => p.serverVersion ?? "—" },
    { key: "dataset", header: t("trends.datasetVersion"), sort: (p) => p.datasetVersion, cell: (p) => `v${p.datasetVersion}` },
    { key: "environment", header: t("release.environment"), sort: (p) => p.environment, cell: (p) => p.environment },
    { key: "verdict", header: t("executions.verdict"), sort: (p) => p.verdict ?? "", cell: (p) => (p.verdict ? <OutcomeBadge value={p.verdict} /> : "—") },
    { key: "gate", header: t("executions.gate"), sort: (p) => p.gateVerdict ?? "", cell: (p) => (p.gateVerdict ? <GateBadge value={p.gateVerdict} /> : "—") },
    { key: "value", header: label(metric), align: "end", sort: (p) => valueOf(p, metric), cell: (p) => <span className={styles.num}>{format(valueOf(p, metric))}</span> },
  ];

  return (
    <>
      <PageHeader title={t("trends.title")} intro={t("trends.pageIntro")} />
      <Toolbar>
        <Field label={t("trends.dataset")} size="small" className={styles.field}>
          <Select size="small" value={dataset} onChange={(_, d) => set("dataset", d.value)}>
            <option value="" disabled>
              {t("triage.choose")}
            </option>
            {datasets.data?.map((d) => (
              <option key={d.key} value={d.key}>
                {d.name}
              </option>
            ))}
          </Select>
        </Field>
        {dataset && (
          <Field label={t("release.environment")} size="small" className={styles.field}>
            <Select size="small" value={environment} onChange={(_, d) => set("environment", d.value)}>
              <option value="">{t("trends.allEnvironments")}</option>
              {[...new Set([...environments, environment].filter(Boolean))].map((e) => (
                <option key={e} value={e}>
                  {e}
                </option>
              ))}
            </Select>
          </Field>
        )}
        {dataset && (
          <Field label={t("trends.metric")} size="small" className={styles.field}>
            <Select size="small" value={metric} onChange={(_, d) => setMetric(d.value)}>
              {available.map((m) => (
                <option key={m} value={m}>
                  {label(m)}
                </option>
              ))}
            </Select>
          </Field>
        )}
      </Toolbar>
      {datasets.isError && <ErrorMessage error={datasets.error} />}
      {trend.isError && <ErrorMessage error={trend.error} />}
      {!dataset && (
        <Section>
          <EmptyState icon={<DataTrending20Regular />} title={t("trends.chooseDataset")}>
            {t("trends.chooseDatasetText")}
          </EmptyState>
        </Section>
      )}
      {dataset && trend.isPending && <LoadingState rows={6} />}
      {dataset && trend.isSuccess && points.length === 0 && (
        <Section>
          <EmptyState icon={<DataTrending20Regular />} title={t("trends.empty")}>
            {t("trends.emptyText")}
          </EmptyState>
        </Section>
      )}
      {points.length > 0 && (
        <div style={{ opacity: trend.isFetching ? 0.6 : 1 }}>
          <Section title={chartTitle} id="trend" description={t("trends.chartHint", { count: points.length })}>
            <StatGrid label={t("trends.summary")}>
              <StatCard
                label={t("trends.kpi.latest")}
                value={latest ? format(latest.v) : "—"}
                hint={latest ? <span title={formatDateTime(latest.p.completedUtc)}>{f.relative(latest.p.completedUtc)}</span> : undefined}
              />
              <StatCard
                label={t("trends.kpi.change")}
                value={deltaText}
                tone={improved === undefined ? undefined : improved ? "good" : "bad"}
                hint={improved === undefined ? t("trends.kpi.changeHint") : improved ? t("trends.kpi.better") : t("trends.kpi.worse")}
              />
              <StatCard label={t("trends.kpi.average")} value={format(average)} hint={t("trends.kpi.averageHint", { count: measured.length })} />
              <StatCard label={t("trends.kpi.best")} value={format(best)} hint={t("trends.kpi.worst", { value: format(worst) })} />
            </StatGrid>
            <Panel as="div" className={styles.chartPanel}>
              <LineChart
                points={points}
                value={(p) => valueOf(p, metric)}
                ratio={isRatio(metric)}
                format={format}
                describe={(p) =>
                  `${formatDateTime(p.completedUtc)} · v${p.datasetVersion}${p.serverVersion ? ` · ${p.serverVersion}` : ""}${p.gateVerdict ? ` · ${t(`gate.verdict.${p.gateVerdict}` as MessageKey)}` : ""}`
                }
                label={chartTitle}
              />
            </Panel>
          </Section>
          <Section title={t("trends.table")} id="runs">
            <DataTable
              rows={[...points].reverse()}
              columns={columns}
              rowKey={(p) => p.execution}
              label={t("trends.table")}
              pageSize={50}
              footer={<Muted>{t("trends.tableHint")}</Muted>}
            />
          </Section>
        </div>
      )}
    </>
  );
}

/**
 * One series over the runs in time order (evenly spaced: runs, not calendar time). Ratios on a fixed 0–100 % axis, other
 * metrics from 0 to their maximum. A run without the value leaves a gap — nothing is interpolated. Each run's column is
 * the hit target, on hover and keyboard focus, and shows a hairline and the value; the table below has every value.
 * Chart specs: a 2 px line, a hairline solid grid, 11 px axis text, a tooltip on the surface colour.
 */
export function LineChart({
  points,
  value,
  ratio,
  format,
  describe,
  label,
}: {
  points: Point[];
  value(p: Point): number | null;
  ratio: boolean;
  format(v: number | null): string;
  describe(p: Point): string;
  label: string;
}) {
  const styles = useStyles();
  const colors = useChartColors();
  const [active, setActive] = useState<number | null>(null);
  const width = 720,
    height = 220,
    left = 52,
    right = 16,
    top = 10,
    bottom = 26;
  const values = points.map(value);
  const max = ratio ? 1 : niceMax(Math.max(1, ...values.filter((v): v is number => v != null)));
  const step = points.length > 1 ? (width - left - right) / (points.length - 1) : 0;
  const x = (i: number) => (points.length > 1 ? left + i * step : (left + width - right) / 2);
  const y = (v: number) => top + (1 - v / max) * (height - top - bottom);
  const segments: string[] = [];
  let current = "";
  values.forEach((v, i) => {
    if (v == null) {
      if (current) segments.push(current);
      current = "";
      return;
    }
    current += `${current ? "L" : "M"}${x(i).toFixed(1)},${y(v).toFixed(1)}`;
  });
  if (current) segments.push(current);
  const ticks = [0, 0.25, 0.5, 0.75, 1].map((f) => f * max);
  const column = points.length > 1 ? step : width - left - right;
  const labelEvery = Math.max(1, Math.ceil(points.length / 6));
  const shortDate = (p: Point) => describe(p).split(" · ")[0]!.replace(/ UTC$/, "");

  return (
    <div className={styles.chart}>
      <svg className={styles.svg} viewBox={`0 0 ${width} ${height}`} role="img" aria-label={label} onMouseLeave={() => setActive(null)}>
        {ticks.map((v, i) => (
          <g key={v}>
            <line className={i === 0 ? styles.baseline : styles.grid} x1={left} x2={width - right} y1={y(v)} y2={y(v)} />
            <text className={styles.axis} x={left - 8} y={y(v) + 4} textAnchor="end">
              {format(v)}
            </text>
          </g>
        ))}
        {points.map((p, i) =>
          i % labelEvery === 0 || i === points.length - 1 ? (
            (i === points.length - 1 || points.length - 1 - i >= labelEvery / 2) && (
              <text
                key={`l${p.execution}`}
                className={styles.axis}
                x={x(i)}
                y={height - 8}
                textAnchor={points.length === 1 ? "middle" : i === 0 ? "start" : i === points.length - 1 ? "end" : "middle"}
              >
                {shortDate(p)}
              </text>
            )
          ) : null,
        )}
        {active != null && <rect className={styles.focus} x={x(active) - Math.min(column, 40) / 2} y={top} width={Math.min(column, 40)} height={height - top - bottom} rx={4} />}
        {active != null && <line className={styles.hairline} x1={x(active)} x2={x(active)} y1={top} y2={height - bottom} />}
        {segments.map((d) => (
          <path key={d} d={d} fill="none" stroke={colors.brand} strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />
        ))}
        {values.map((v, i) => (v == null ? null : <circle key={points[i]!.execution} className={styles.dot} cx={x(i)} cy={y(v)} r={active === i ? 5 : 3.5} fill={colors.brand} />))}
        {points.map((p, i) => (
          <rect
            key={p.execution}
            className={styles.hit}
            x={x(i) - column / 2}
            y={top}
            width={column}
            height={height - top - bottom}
            tabIndex={0}
            aria-label={`${describe(p)}: ${format(values[i] ?? null)}`}
            onMouseEnter={() => setActive(i)}
            onFocus={() => setActive(i)}
            onBlur={() => setActive(null)}
          />
        ))}
      </svg>
      {active != null && (
        <div
          role="tooltip"
          className={styles.tooltip}
          style={{ left: `${(x(active) / width) * 100}%`, top: 0, transform: `translateX(${active > points.length / 2 ? "calc(-100% - 10px)" : "10px"})` }}
        >
          <div className={styles.value}>{format(values[active] ?? null)}</div>
          <div className={styles.hint}>{describe(points[active]!)}</div>
        </div>
      )}
    </div>
  );
}

function niceMax(v: number) {
  const padded = v * 1.1;
  const magnitude = 10 ** Math.floor(Math.log10(padded));
  const n = padded / magnitude;
  const nice = n <= 1 ? 1 : n <= 2 ? 2 : n <= 2.5 ? 2.5 : n <= 5 ? 5 : 10;
  return nice * magnitude;
}
