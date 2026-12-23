import { Select, Table, TableBody, TableCell, TableHeader, TableHeaderCell, TableRow, makeStyles, tokens } from "@fluentui/react-components";
import { Server20Regular, TaskListSquareLtr20Regular } from "@fluentui/react-icons";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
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
  useFormat,
  type Column,
  type Tone,
} from "../ui";
import { StatusBadge } from "./Scenarios";

type Tool = Schemas["ToolCoverageDto"];
type CoverageScenario = Schemas["CoverageScenarioDto"];

const useStyles = makeStyles({
  server: { minWidth: "14rem" },
  hint: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, overflowWrap: "anywhere" },
  stack: { display: "grid", gap: tokens.spacingVerticalM, minWidth: 0 },
  requirement: { verticalAlign: "top", paddingBlock: "8px" },
  counts: { color: tokens.colorNeutralForeground2, fontSize: tokens.fontSizeBase200, fontVariantNumeric: "tabular-nums" },
  toolName: { fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200, fontWeight: tokens.fontWeightMedium },
  sub: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, fontFamily: tokens.fontFamilyMonospace },
  rows: {
    listStyleType: "none",
    margin: 0,
    padding: 0,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusLarge,
    backgroundColor: tokens.colorNeutralBackground1,
    overflow: "hidden",
  },
  row: {
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalS,
    flexWrap: "wrap",
    padding: `6px ${tokens.spacingHorizontalM}`,
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    ":first-child": { borderTop: "none" },
  },
  subTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  legend: { display: "flex", gap: tokens.spacingHorizontalS, alignItems: "center", flexWrap: "wrap" },
});

const dimensions = ["positive", "negative", "boundary", "error-handling", "multi-step"] as const;
const cellTone: Record<string, Tone> = { approved: "good", draft: "warn", missing: "neutral" };
const cellState = (tool: Tool, d: string) => (tool.approved.includes(d) ? "approved" : tool.covered.includes(d) ? "draft" : "missing");

/**
 * Requirements & Coverage (USER-WORKFLOWS §3.1): requirement → scenarios → criteria and how they are checked, scenarios
 * without a requirement, and each tool of the discovered catalog by test type — approved, draft only or missing.
 */
export function CoveragePage() {
  const { projectKey = "" } = useParams();
  const { t, formatDateTime } = useI18n();
  const f = useFormat();
  const styles = useStyles();
  const client = useClient();
  const servers = useQuery({ queryKey: ["servers", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers", { params: { path: { projectKey } } })) });
  const [params] = useSearchParams();
  const [chosen, setChosen] = useState(params.get("server") ?? "");
  const server = chosen || servers.data?.[0]?.key || "";
  const coverage = useQuery({
    queryKey: ["coverage", projectKey, server],
    enabled: !!server,
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/coverage", { params: { path: { projectKey }, query: { server } } })),
  });
  const scenarioLink = (key: string, title: string) => <Link to={`/projects/${encodeURIComponent(projectKey)}/scenarios/${encodeURIComponent(key)}`}>{title}</Link>;
  const counts = (s: CoverageScenario) => t("coverage.criteriaCounts", { total: s.criteria, automated: s.automated, manual: s.manual, unconfirmed: s.unconfirmedOnly });

  const toolColumns: Column<Tool>[] = [
    { key: "tool", header: t("coverage.tool"), sort: (x) => x.tool, cell: (x) => <span className={styles.toolName}>{x.tool}</span> },
    ...dimensions.map(
      (d): Column<Tool> => ({
        key: d,
        header: t(`coverage.dim.${d}` as MessageKey),
        sort: (x) => ["approved", "draft", "missing"].indexOf(cellState(x, d)),
        cell: (x) => {
          const state = cellState(x, d);
          return <Chip tone={cellTone[state]!}>{t(`coverage.cell.${state}` as MessageKey)}</Chip>;
        },
      }),
    ),
    { key: "unexercised", header: t("coverage.unexercised"), wrap: true, cell: (x) => <span className={styles.sub}>{x.unexercisedProperties.join(", ")}</span> },
  ];

  const serverPicker = (servers.data?.length ?? 0) > 0 && (
    <Select size="small" className={styles.server} aria-label={t("coverage.server")} value={server} onChange={(_, d) => setChosen(d.value)}>
      {servers.data?.map((s) => (
        <option key={s.key} value={s.key}>
          {s.name} ({s.key})
        </option>
      ))}
    </Select>
  );

  const c = coverage.data;
  const scenarioCount = c ? new Set(c.requirements.flatMap((r) => r.scenarios.map((s) => s.scenario))).size : 0;
  const cells = c ? c.tools.length * dimensions.length : 0;
  const approvedCells = c ? c.tools.reduce((n, x) => n + dimensions.filter((d) => x.approved.includes(d)).length, 0) : 0;
  const draftCells = c ? c.tools.reduce((n, x) => n + dimensions.filter((d) => !x.approved.includes(d) && x.covered.includes(d)).length, 0) : 0;
  const untested = c ? c.tools.filter((x) => x.covered.length === 0 && x.approved.length === 0).length : 0;

  return (
    <>
      <PageHeader title={t("coverage.title")} intro={t("coverage.pageIntro")} action={serverPicker || undefined} />
      {servers.isError && <ErrorMessage error={servers.error} />}
      {servers.isPending && <LoadingState rows={6} />}
      {servers.isSuccess && servers.data.length === 0 && (
        <EmptyState icon={<Server20Regular />} title={t("dashboard.noServers")} action={<Link to={projectHref(projectKey, "servers")}>{t("overview.step.serverLink")}</Link>}>
          {t("coverage.noServersText")}
        </EmptyState>
      )}
      {coverage.isPending && server && <LoadingState rows={6} />}
      {coverage.isError && <ErrorMessage error={coverage.error} />}
      {c && (
        <>
          <StatGrid label={t("coverage.summary")}>
            <StatCard label={t("coverage.requirements")} value={c.requirements.length} hint={t("coverage.kpi.requirementsHint", { count: scenarioCount })} />
            <StatCard
              label={t("coverage.kpi.unlinked")}
              value={c.unlinked.length}
              tone={c.unlinked.length > 0 ? "warn" : undefined}
              hint={t("coverage.kpi.unlinkedHint")}
            />
            <StatCard
              label={t("coverage.kpi.tools")}
              value={c.catalogHash === null ? "—" : c.tools.length}
              hint={c.catalogHash === null ? t("coverage.kpi.noCatalog") : t("coverage.kpi.untested", { count: untested })}
              tone={untested > 0 ? "warn" : undefined}
            />
            <StatCard
              label={t("coverage.kpi.approved")}
              value={cells ? f.percent(approvedCells / cells) : "—"}
              hint={t("coverage.kpi.approvedHint", { approved: approvedCells, draft: draftCells, total: cells })}
              tone={cells && approvedCells === cells ? "good" : undefined}
            />
          </StatGrid>

          <Section title={t("coverage.requirements")} description={t("coverage.requirementsHint")}>
            {c.requirements.length === 0 ? (
              <EmptyState compact icon={<TaskListSquareLtr20Regular />} title={t("coverage.noRequirements")}>
                {t("coverage.noRequirementsText")}
              </EmptyState>
            ) : (
              <Table aria-label={t("coverage.requirements")} size="small">
                <TableHeader>
                  <TableRow>
                    <TableHeaderCell>{t("coverage.requirement")}</TableHeaderCell>
                    <TableHeaderCell>{t("coverage.scenario")}</TableHeaderCell>
                    <TableHeaderCell>{t("coverage.status")}</TableHeaderCell>
                    <TableHeaderCell>{t("coverage.criteria")}</TableHeaderCell>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {c.requirements.flatMap((r) =>
                    r.scenarios.map((s, i) => (
                      <TableRow key={`${r.requirement}/${s.scenario}`}>
                        {i === 0 && (
                          <TableCell rowSpan={r.scenarios.length} className={styles.requirement}>
                            <Code>{r.requirement}</Code>
                          </TableCell>
                        )}
                        <TableCell>{scenarioLink(s.scenario, s.title)}</TableCell>
                        <TableCell>
                          <StatusBadge label={s.label} />
                        </TableCell>
                        <TableCell className={styles.counts}>{counts(s)}</TableCell>
                      </TableRow>
                    )),
                  )}
                </TableBody>
              </Table>
            )}
            {c.unlinked.length > 0 && (
              <details>
                <summary className={styles.subTitle}>{t("coverage.unlinked")} ({c.unlinked.length})</summary>
                <ul aria-label={t("coverage.unlinked")} className={styles.rows}>
                  {c.unlinked.map((s) => (
                    <li key={s.scenario} className={styles.row}>
                      {scenarioLink(s.scenario, s.title)} <StatusBadge label={s.label} />
                      <span className={styles.counts}>{counts(s)}</span>
                    </li>
                  ))}
                </ul>
              </details>
            )}
          </Section>

          <Section
            title={t("coverage.tools")}
            description={c.catalogHash === null ? undefined : t("coverage.catalog", { hash: c.catalogHash, when: formatDateTime(c.catalogCapturedUtc!) })}
            actions={
              c.catalogHash !== null && (
                <span className={styles.legend} aria-label={t("coverage.legend")} role="group">
                  <Chip tone="good">{t("coverage.cell.approved")}</Chip>
                  <Chip tone="warn">{t("coverage.cell.draft")}</Chip>
                  <Chip tone="neutral">{t("coverage.cell.missing")}</Chip>
                </span>
              )
            }
          >
            {c.catalogHash === null ? (
              <EmptyState compact icon={<Server20Regular />} title={t("coverage.noCatalog")} action={<Link to={projectHref(projectKey, "servers")}>{t("overview.step.serverLink")}</Link>} />
            ) : (
              <>
                <p className={styles.hint}>{t("coverage.toolsHint")}</p>
                <DataTable
                  rows={c.tools}
                  columns={toolColumns}
                  rowKey={(x) => x.tool}
                  label={t("coverage.tools")}
                  search={c.tools.length > 10 ? (x) => x.tool : undefined}
                  searchLabel={t("coverage.searchTools")}
                  pageSize={10}
                  empty={<EmptyState compact title={t("coverage.noTools")} />}
                />
              </>
            )}
            {c.unknownTools.length > 0 && (
              <div className={styles.stack}>
                <h3 className={styles.subTitle}>{t("coverage.unknownTools")}</h3>
                <ul className={styles.rows}>
                  {c.unknownTools.map((u) => (
                    <li key={u} className={styles.row}>
                      <Code plain>{u}</Code>
                    </li>
                  ))}
                </ul>
              </div>
            )}
          </Section>
        </>
      )}
    </>
  );
}
