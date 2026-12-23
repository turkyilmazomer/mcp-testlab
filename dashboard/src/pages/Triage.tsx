import { Button, Checkbox, Field, Input, Select, Textarea, makeStyles, tokens } from "@fluentui/react-components";
import { Tag20Regular, Warning16Regular } from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { Link, useParams } from "react-router";
import { hasProject, unwrap, useClient, useMe, type Schemas } from "../api";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";
import {
  Chip,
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
  useNotify,
  useValueLabel,
  type Column,
  type Tone,
} from "../ui";

const labels = ["server-defect", "test-defect", "model-limitation", "environment-issue", "known-issue", "flaky"] as const;

const labelTone = (label: string): Tone => (label === "flaky" || label === "known-issue" ? "warn" : "bad");

const useStyles = makeStyles({
  hint: { color: tokens.colorNeutralForeground3, overflowWrap: "anywhere", fontSize: tokens.fontSizeBase200 },
  failures: { display: "grid", gap: tokens.spacingVerticalM },
  failure: { gap: tokens.spacingVerticalS },
  failureHead: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  failureTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold, fontFamily: tokens.fontFamilyMonospace },
  grow: { flexGrow: 1 },
  line: { margin: 0, display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  trials: { color: tokens.colorNeutralForeground2, fontSize: tokens.fontSizeBase200, fontVariantNumeric: "tabular-nums" },
  form: {
    display: "grid",
    gap: tokens.spacingVerticalS,
    gridTemplateColumns: "repeat(auto-fit, minmax(min(16rem, 100%), 1fr))",
    alignItems: "start",
    paddingBlockStart: tokens.spacingVerticalS,
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
  },
  wide: { gridColumn: "1 / -1" },
  formActions: { gridColumn: "1 / -1", display: "flex", gap: tokens.spacingHorizontalS, alignItems: "center", flexWrap: "wrap" },
  warning: { margin: 0, display: "flex", alignItems: "center", gap: tokens.spacingHorizontalXS, color: tokens.colorPaletteMarigoldForeground2, fontSize: tokens.fontSizeBase200 },
  resolve: { display: "flex", gap: tokens.spacingHorizontalS, alignItems: "center" },
  resolveInput: { minWidth: "10rem" },
  filter: { minWidth: "11rem" },
  stack: { display: "grid", gap: tokens.spacingVerticalL },
  mono: { fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200 },
});

/** An issue key as text, an http(s) link as a link (the Api accepts nothing else, and React escapes the text). */
function DefectRef({ value }: { value: string | null | undefined }) {
  if (!value) return null;
  return /^https?:\/\//i.test(value) ? (
    <a href={value} target="_blank" rel="noopener noreferrer">
      {value}
    </a>
  ) : (
    <span>{value}</span>
  );
}

function TriageSummary({ triage }: { triage: Schemas["TriageDto"] }) {
  const { t, formatDateTime } = useI18n();
  const styles = useStyles();
  return (
    <p className={styles.line}>
      <Chip tone={labelTone(triage.label)}>{t(`triage.label.${triage.label}` as MessageKey)}</Chip>
      {triage.defectRef && <DefectRef value={triage.defectRef} />}
      {triage.note && <span>— {triage.note}</span>}
      <span className={styles.hint}>
        {t("triage.by", { name: triage.triagedBy.displayName, when: formatDateTime(triage.triagedUtc) })}
        {triage.target ? ` · ${t("triage.onTarget", { target: triage.target })}` : ` · ${t("triage.allTargets")}`}
      </span>
    </p>
  );
}

/** Label, defect reference, note and scope for one failure; records it from the failure's first failing trial. */
function TriageForm({
  projectKey,
  executionId,
  failure,
  onDone,
  onCancel,
}: {
  projectKey: string;
  executionId: string;
  failure: Schemas["ExecutionFailureDto"];
  onDone(warnings: string[]): void;
  onCancel(): void;
}) {
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [form, setForm] = useState({ label: failure.triage?.label ?? "", defectRef: "", note: "", allTargets: false });
  const save = useMutation({
    mutationFn: () =>
      unwrap(
        client.POST("/api/v1/projects/{projectKey}/executions/{executionId}/items/{scenario}/{target}/{trial}/triage", {
          params: { path: { projectKey, executionId, scenario: failure.scenario, target: failure.targetOrdinal, trial: failure.firstFailingTrial } },
          body: { label: form.label, defectRef: form.defectRef.trim() || null, note: form.note.trim() || null, allTargets: form.allTargets },
        }),
      ),
    onSuccess: async (saved) => {
      await queryClient.invalidateQueries({ queryKey: ["execution-failures", projectKey] });
      await queryClient.invalidateQueries({ queryKey: ["triage", projectKey] });
      notify(t("triage.saved"));
      onDone(saved.warnings ?? []);
    },
  });
  return (
    <div className={styles.form}>
      <Field label={t("triage.labelField")} required>
        <Select value={form.label} onChange={(_, d) => setForm({ ...form, label: d.value })}>
          <option value="" disabled>
            {t("triage.choose")}
          </option>
          {labels.map((l) => (
            <option key={l} value={l}>
              {t(`triage.label.${l}` as MessageKey)}
            </option>
          ))}
        </Select>
      </Field>
      <Field label={t("triage.defectRef")} hint={t("triage.defectRefHint")}>
        <Input value={form.defectRef} onChange={(_, d) => setForm({ ...form, defectRef: d.value })} />
      </Field>
      <Field label={t("triage.note")} className={styles.wide}>
        <Textarea value={form.note} onChange={(_, d) => setForm({ ...form, note: d.value })} resize="vertical" />
      </Field>
      {failure.targetOrdinal > 0 && (
        <Checkbox className={styles.wide} label={t("triage.allTargetsOption")} checked={form.allTargets} onChange={(_, d) => setForm({ ...form, allTargets: !!d.checked })} />
      )}
      <div className={styles.formActions}>
        <Button appearance="primary" size="small" disabled={!form.label || save.isPending} onClick={() => save.mutate()}>
          {t("triage.save")}
        </Button>
        <Button appearance="subtle" size="small" onClick={onCancel}>
          {t("common.cancel")}
        </Button>
      </div>
      {save.isError && (
        <div className={styles.wide}>
          <ErrorMessage error={save.error} />
        </div>
      )}
    </div>
  );
}

/**
 * The run's failures with the triage that covers each (USER-WORKFLOWS §8): a known issue labelled on an earlier run
 * shows here until resolved, so it is not triaged again; people with results.triage label or relabel from here.
 */
export function FailuresSection({ projectKey, executionId, target }: { projectKey: string; executionId: string; target(ordinal: number): string }) {
  const label = useValueLabel();
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const me = useMe().data;
  const mayTriage = hasProject(me, projectKey, "results.triage");
  const [editing, setEditing] = useState<string | null>(null);
  const [warnings, setWarnings] = useState<Record<string, string[]>>({});
  const failures = useQuery({
    queryKey: ["execution-failures", projectKey, executionId],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/executions/{executionId}/failures", { params: { path: { projectKey, executionId } } })),
  });
  if (failures.isPending) return <LoadingState rows={2} />;
  if (failures.isError) return <ErrorMessage error={failures.error} />;
  if (failures.data.length === 0) return null;
  const open = failures.data.filter((f) => !f.triage).length;
  return (
    <Section
      id="failures"
      title={t("triage.failures")}
      description={t("triage.failuresHint")}
      actions={<Muted>{t("triage.openCount", { open, total: failures.data.length })}</Muted>}
    >
      <div className={styles.failures}>
        {failures.data.map((f) => {
          const key = `${f.scenario}/${f.targetOrdinal}`;
          const heading = t("results.target", { scenario: f.scenario, target: target(f.targetOrdinal) });
          return (
            <Panel key={key} label={heading} className={styles.failure}>
              <div className={styles.failureHead}>
                <h3 className={styles.failureTitle}>{heading}</h3>
                <Chip tone={f.verdict === "failed" ? "bad" : "warn"}>{label("outcome", f.verdict)}</Chip>
                {f.flaky && <Chip tone="warn">{t("execution.flaky")}</Chip>}
                <span className={styles.trials}>{t("triage.trials", { passed: f.passed, trials: f.trials, failed: f.failed, errored: f.errored })}</span>
                <span className={styles.grow} />
                {mayTriage && editing !== key && (
                  <Button size="small" appearance={f.triage ? "subtle" : "secondary"} icon={<Tag20Regular />} onClick={() => setEditing(key)}>
                    {f.triage ? t("triage.relabel") : t("triage.triage")}
                  </Button>
                )}
              </div>
              {f.triage ? <TriageSummary triage={f.triage} /> : <p className={styles.hint}>{t("triage.none")}</p>}
              {(warnings[key] ?? []).map((w) => (
                <p key={w} role="status" className={styles.warning}>
                  <Warning16Regular aria-hidden="true" />
                  {w}
                </p>
              ))}
              {mayTriage && editing === key && (
                <TriageForm
                  projectKey={projectKey}
                  executionId={executionId}
                  failure={f}
                  onCancel={() => setEditing(null)}
                  onDone={(w) => {
                    setEditing(null);
                    setWarnings({ ...warnings, [key]: w });
                  }}
                />
              )}
            </Panel>
          );
        })}
      </div>
    </Section>
  );
}

type Triage = Schemas["TriageDto"];

/** The project's triage (USER-WORKFLOWS §3 "Triage"): active labels, optionally the resolved history; resolving one. */
export function TriagePage() {
  const { projectKey = "" } = useParams();
  const { t, formatDateTime } = useI18n();
  const f = useFormat();
  const styles = useStyles();
  const client = useClient();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const me = useMe().data;
  const mayTriage = hasProject(me, projectKey, "results.triage");
  const [resolved, setResolved] = useState(false);
  const [labelFilter, setLabelFilter] = useState("");
  const [notes, setNotes] = useState<Record<string, string>>({});
  const triage = useQuery({
    queryKey: ["triage", projectKey, resolved],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/triage", { params: { path: { projectKey }, query: { resolved } } })),
  });
  const resolve = useMutation({
    mutationFn: (id: string) =>
      unwrap(
        client.POST("/api/v1/projects/{projectKey}/triage/{triageId}/resolve", {
          params: { path: { projectKey, triageId: id } },
          body: { note: notes[id]?.trim() || null },
        }),
      ),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["triage", projectKey] });
      await queryClient.invalidateQueries({ queryKey: ["execution-failures", projectKey] });
      notify(t("triage.resolvedToast"));
    },
  });
  const rows = triage.data ?? [];
  const active = rows.filter((x) => x.active);
  const count = (l: string) => active.filter((x) => x.label === l).length;
  const itemHref = (x: Triage) =>
    x.item ? `/projects/${encodeURIComponent(projectKey)}/executions/${x.item.execution}/items/${encodeURIComponent(x.item.scenario)}/${x.item.target}/${x.item.trial}` : undefined;

  const columns: Column<Triage>[] = [
    {
      key: "scenario",
      header: t("coverage.scenario"),
      sort: (x) => x.scenario,
      cell: (x) =>
        itemHref(x) ? (
          <Link to={itemHref(x)!} className={styles.mono}>
            {x.scenario}
          </Link>
        ) : (
          <span className={styles.mono}>{x.scenario}</span>
        ),
    },
    { key: "target", header: t("execution.target"), sort: (x) => x.target ?? "", cell: (x) => x.target ?? t("triage.allTargets") },
    { key: "label", header: t("triage.labelField"), sort: (x) => x.label, cell: (x) => <Chip tone={labelTone(x.label)}>{t(`triage.label.${x.label}` as MessageKey)}</Chip> },
    { key: "defect", header: t("triage.defectRef"), sort: (x) => x.defectRef ?? "", cell: (x) => <DefectRef value={x.defectRef} /> },
    { key: "note", header: t("triage.note"), wrap: true, minor: true, cell: (x) => x.note },
    {
      key: "triaged",
      header: t("triage.triaged"),
      sort: (x) => x.triagedUtc,
      cell: (x) => (
        <span title={formatDateTime(x.triagedUtc)}>
          {x.triagedBy.displayName} <Muted>· {f.relative(x.triagedUtc)}</Muted>
        </span>
      ),
    },
    {
      key: "state",
      header: t("triage.state"),
      wrap: true,
      cell: (x) => (
        <>
          {x.active && !mayTriage && <Chip tone="warn">{t("triage.active")}</Chip>}
          {x.active && mayTriage && (
            <div className={styles.resolve}>
              <Input
                size="small"
                className={styles.resolveInput}
                aria-label={t("triage.resolutionNote")}
                placeholder={t("triage.resolutionPlaceholder")}
                value={notes[x.id] ?? ""}
                onChange={(_, d) => setNotes({ ...notes, [x.id]: d.value })}
              />
              <Button size="small" onClick={() => resolve.mutate(x.id)} disabled={resolve.isPending}>
                {t("triage.resolve")}
              </Button>
            </div>
          )}
          {!x.active && (
            <span className={styles.hint}>
              {t("triage.resolvedBy", { name: x.resolvedBy?.displayName ?? "?", when: x.resolvedUtc ? formatDateTime(x.resolvedUtc) : "" })}
              {x.resolution ? ` — ${x.resolution}` : ""}
            </span>
          )}
        </>
      ),
    },
  ];

  return (
    <>
      <PageHeader title={t("triage.title")} intro={t("triage.pageIntro")} />
      {triage.isError && <ErrorMessage error={triage.error} />}
      {resolve.isError && <ErrorMessage error={resolve.error} />}
      <div className={styles.stack}>
        {active.length > 0 && (
          <StatGrid label={t("triage.summary")}>
            <StatCard label={t("triage.kpi.active")} value={active.length} hint={t("triage.kpi.activeHint")} />
            {labels
              .filter((l) => count(l) > 0)
              .map((l) => (
                <StatCard key={l} label={t(`triage.label.${l}` as MessageKey)} value={count(l)} tone={l === "server-defect" ? "bad" : undefined} />
              ))}
          </StatGrid>
        )}
        <Toolbar>
          <Checkbox label={t("triage.showResolved")} checked={resolved} onChange={(_, d) => setResolved(!!d.checked)} />
        </Toolbar>
        {triage.isPending && <LoadingState rows={5} />}
        {triage.data && rows.length === 0 && (
          <EmptyState icon={<Tag20Regular />} title={t("triage.empty")}>
            {resolved ? t("triage.emptyResolvedText") : t("triage.emptyText")}
          </EmptyState>
        )}
        {rows.length > 0 && (
          <DataTable
            rows={rows.filter((x) => !labelFilter || x.label === labelFilter)}
            columns={columns}
            rowKey={(x) => x.id}
            label={t("triage.title", { project: projectKey })}
            search={(x) => `${x.scenario} ${x.target ?? ""} ${x.defectRef ?? ""} ${x.note ?? ""} ${x.triagedBy.displayName}`}
            searchLabel={t("triage.search")}
            initialSort={{ key: "triaged", dir: "descending" }}
            pageSize={50}
            filters={
              <Select size="small" className={styles.filter} aria-label={t("triage.labelField")} value={labelFilter} onChange={(_, d) => setLabelFilter(d.value)}>
                <option value="">{t("triage.allLabels")}</option>
                {labels.map((l) => (
                  <option key={l} value={l}>
                    {t(`triage.label.${l}` as MessageKey)}
                  </option>
                ))}
              </Select>
            }
          />
        )}
      </div>
    </>
  );
}
