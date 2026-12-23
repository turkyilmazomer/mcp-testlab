import { Button, Checkbox, Field, Input, MessageBar, MessageBarBody, Select, makeStyles, tokens } from "@fluentui/react-components";
import { Add16Regular, ShieldCheckmark20Regular } from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState, type FormEvent } from "react";
import { Link, useParams } from "react-router";
import { hasProject, unwrap, useClient, useMe, type Schemas } from "../api";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";
import { Chip, Code, ConfirmDialog, DataTable, EmptyState, ErrorMessage, LoadingState, Muted, PageHeader, Panel, Section, useFormat, useNotify, useValueLabel, type Column } from "../ui";
import { emptyGateForm, gateDocument, gateFormOf, gateFormProblems, keyFromTitle, ruleCatalog, type GateForm } from "./gatePolicy";

const useStyles = makeStyles({
  split: {
    display: "grid",
    gap: tokens.spacingHorizontalL,
    gridTemplateColumns: "minmax(0, 1fr) minmax(20rem, 28rem)",
    alignItems: "start",
    "@media (max-width: 1100px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  form: { display: "grid", gap: tokens.spacingVerticalM },
  formTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  text: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  fieldset: { border: "none", margin: 0, padding: 0, minWidth: 0, display: "grid", gap: tokens.spacingVerticalS },
  legend: { padding: 0, marginBlockEnd: tokens.spacingVerticalXS, fontWeight: tokens.fontWeightSemibold },
  rule: { display: "grid", gridTemplateColumns: "minmax(0, 1fr) 6rem", columnGap: tokens.spacingHorizontalS, alignItems: "center" },
  ruleHint: { gridColumn: "1 / -1", margin: 0, paddingInlineStart: "32px", color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  actions: { display: "flex", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  rowActions: { display: "flex", gap: tokens.spacingHorizontalXS, justifyContent: "flex-end", flexWrap: "wrap" },
  pre: {
    margin: 0, padding: tokens.spacingVerticalS, fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200,
    backgroundColor: tokens.colorNeutralBackground3, borderRadius: tokens.borderRadiusMedium, whiteSpace: "pre-wrap", overflowWrap: "anywhere",
  },
  inline: { display: "inline-flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
});

type Policy = Schemas["GatePolicySummaryDto"];

/**
 * Quality gates of a project (EVALUATION-SPEC §13): the rules a run must meet to count as passed. One of them is the
 * project's default; a test set may name its own. Saving the form of an existing gate adds a version to it.
 */
export function GatesPage() {
  const { projectKey = "" } = useParams();
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const me = useMe();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const path = { projectKey };
  const manage = hasProject(me.data, projectKey, "gates.manage");
  const [editing, setEditing] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);   // the form only on request: the list is what the page is about
  const [form, setForm] = useState<GateForm>(emptyGateForm);
  const [keyTyped, setKeyTyped] = useState(false);
  const [tried, setTried] = useState(false);

  const policies = useQuery({ queryKey: ["gate-policies", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/gate-policies", { params: { path } })) });
  const detail = useQuery({
    queryKey: ["gate-policy", projectKey, editing],
    enabled: editing != null,
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/gate-policies/{policyKey}", { params: { path: { projectKey, policyKey: editing! } } })),
  });
  const stored = detail.data && editing === detail.data.key ? gateFormOf(detail.data.latest.content) : undefined;
  const handwritten = editing != null && detail.data != null && stored === null;
  useEffect(() => {
    if (stored) setForm(stored);
    // Only when another gate's content arrives: typing in the form must not be undone by a refetch.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [detail.data?.key, detail.data?.latest.number]);

  const reset = () => {
    setEditing(null);
    setCreating(false);
    setForm(emptyGateForm());
    setKeyTyped(false);
    setTried(false);
  };
  const refresh = () =>
    Promise.all([
      queryClient.invalidateQueries({ queryKey: ["gate-policies", projectKey] }),
      queryClient.invalidateQueries({ queryKey: ["gate-policy", projectKey] }),
    ]);
  const save = useMutation({
    mutationFn: () =>
      editing
        ? unwrap(client.POST("/api/v1/projects/{projectKey}/gate-policies/{policyKey}/versions", { params: { path: { projectKey, policyKey: editing } }, body: { content: gateDocument(form) } }))
        : unwrap(client.POST("/api/v1/projects/{projectKey}/gate-policies", { params: { path }, body: { content: gateDocument(form) } })),
    onSuccess: async (saved) => {
      notify(t("gates.saved", { name: saved.title, version: saved.latest.number }));
      reset();
      await refresh();
    },
  });
  const setDefault = useMutation({
    mutationFn: (x: { key: string; on: boolean }) =>
      unwrap(client.PUT("/api/v1/projects/{projectKey}/gate-policies/{policyKey}/project-default", { params: { path: { projectKey, policyKey: x.key } }, body: { default: x.on } })),
    onSuccess: refresh,
  });

  const problems = gateFormProblems(form);
  const submit = (e: FormEvent) => {
    e.preventDefault();
    setTried(true);
    if (problems.length === 0 && !save.isPending) save.mutate();
  };

  const list = policies.data ?? [];
  const columns: Column<Policy>[] = [
    {
      key: "name",
      header: t("gates.name"),
      sort: (x) => x.title,
      cell: (x) => (
        <span className={styles.inline}>
          {x.title}
          {x.projectDefault && <Chip tone="info">{t("gates.default")}</Chip>}
        </span>
      ),
    },
    { key: "key", header: t("gates.key"), sort: (x) => x.key, cell: (x) => <Code plain>{x.key}</Code>, minor: true },
    { key: "version", header: t("gates.version"), align: "end", sort: (x) => x.latestVersion, cell: (x) => `v${x.latestVersion}` },
    ...(manage
      ? ([
          {
            key: "actions",
            header: t("gates.actions"),
            align: "end",
            cell: (x) => (
              <span className={styles.rowActions}>
                <Button size="small" appearance="subtle" aria-label={t("gates.editNamed", { name: x.title })} onClick={() => { save.reset(); setTried(false); setEditing(x.key); }}>
                  {t("gates.edit")}
                </Button>
                <Button
                  size="small"
                  appearance="subtle"
                  disabled={setDefault.isPending}
                  aria-label={t(x.projectDefault ? "gates.removeDefaultNamed" : "gates.makeDefaultNamed", { name: x.title })}
                  onClick={() => setDefault.mutate({ key: x.key, on: !x.projectDefault })}
                >
                  {t(x.projectDefault ? "gates.removeDefault" : "gates.makeDefault")}
                </Button>
              </span>
            ),
          },
        ] as Column<Policy>[])
      : []),
  ];

  const formOpen = creating || editing != null;
  const newButton = manage && !formOpen && (
    <Button appearance="primary" size="small" icon={<Add16Regular />} onClick={() => setCreating(true)}>
      {t("gates.new")}
    </Button>
  );

  return (
    <>
      <PageHeader title={t("gates.title")} intro={t("gates.intro")} action={(list.length > 0 && newButton) || undefined} />
      {policies.data && list.length > 0 && !list.some((x) => x.projectDefault) && (
        <MessageBar intent="warning">
          <MessageBarBody>{t("gates.noDefault")}</MessageBarBody>
        </MessageBar>
      )}
      <div className={formOpen || !manage ? styles.split : undefined}>
        <Section title={t("gates.list")} id="gates" first>
          {policies.isError && <ErrorMessage error={policies.error} />}
          {setDefault.isError && <ErrorMessage error={setDefault.error} />}
          {policies.isPending ? (
            <LoadingState rows={3} />
          ) : (
            policies.data && (
              <DataTable
                rows={list}
                columns={columns}
                rowKey={(x) => x.key}
                label={t("gates.list")}
                initialSort={{ key: "name", dir: "ascending" }}
                empty={
                  <EmptyState icon={<ShieldCheckmark20Regular />} title={t("gates.none")} action={newButton || undefined}>
                    {manage ? t("gates.noneText") : t("gates.noneReadOnly")}
                  </EmptyState>
                }
              />
            )
          )}
          <p className={styles.text}>{t("gates.whichApplies")}</p>
        </Section>

        {manage && !formOpen ? null : manage ? (
          <Panel labelledBy="gate-form-title">
            <h2 id="gate-form-title" className={styles.formTitle}>
              {editing ? t("gates.editTitle", { name: detail.data?.title ?? editing }) : t("gates.create")}
            </h2>
            {editing && detail.isPending && <LoadingState rows={4} />}
            {editing && detail.isError && <ErrorMessage error={detail.error} />}
            {editing && detail.data && detail.data.datasets.length > 0 && <p className={styles.text}>{t("gates.usedBy", { datasets: detail.data.datasets.join(", ") })}</p>}
            {handwritten ? (
              <>
                <MessageBar intent="info">
                  <MessageBarBody>{t("gates.handwritten")}</MessageBarBody>
                </MessageBar>
                <pre className={styles.pre}>{detail.data!.latest.content}</pre>
                <div className={styles.actions}>
                  <Button onClick={reset}>{t("gates.cancelEdit")}</Button>
                </div>
              </>
            ) : (
              (!editing || stored) && (
                <form className={styles.form} onSubmit={submit} aria-label={editing ? t("gates.editTitle", { name: detail.data?.title ?? editing }) : t("gates.create")} noValidate>
                  <p className={styles.text}>{editing ? t("gates.editHint") : t("gates.createHint")}</p>
                  <Field label={t("gates.name")} required>
                    <Input
                      value={form.title}
                      maxLength={120}
                      onChange={(_, d) => setForm({ ...form, title: d.value, key: editing || keyTyped ? form.key : keyFromTitle(d.value) })}
                    />
                  </Field>
                  {!editing && (
                    <Field label={t("gates.key")} required hint={t("gates.keyHint")}>
                      <Input
                        value={form.key}
                        maxLength={60}
                        onChange={(_, d) => {
                          setKeyTyped(true);
                          setForm({ ...form, key: d.value });
                        }}
                      />
                    </Field>
                  )}
                  <fieldset className={styles.fieldset}>
                    <legend className={styles.legend}>{t("gates.rules")}</legend>
                    {ruleCatalog.map((r) => {
                      const value = form.rules[r.kind];
                      const label = t(`gates.rule.${r.kind}` as MessageKey);
                      return (
                        <div key={r.kind} className={styles.rule}>
                          <Checkbox label={label} checked={value.on} onChange={(_, d) => setForm({ ...form, rules: { ...form.rules, [r.kind]: { ...value, on: !!d.checked } } })} />
                          {r.unit === "zero" || !value.on ? (
                            <span />
                          ) : (
                            <Input
                              type="number"
                              aria-label={t("gates.ruleValue", { rule: label })}
                              min={0}
                              max={r.unit === "percent" ? 100 : undefined}
                              step={r.unit === "percent" ? 0.5 : 100}
                              value={Number.isFinite(value.value) ? String(value.value) : ""}
                              contentAfter={r.unit === "percent" ? "%" : "ms"}
                              onChange={(_, d) => setForm({ ...form, rules: { ...form.rules, [r.kind]: { ...value, value: d.value === "" ? Number.NaN : Number(d.value) } } })}
                            />
                          )}
                          {value.on && (r.needsBaseline || r.kind === "errored" || r.kind === "latency") && (
                            <p className={styles.ruleHint}>{t(r.needsBaseline ? "gates.hint.baseline" : r.kind === "errored" ? "gates.hint.errored" : "gates.hint.advisory")}</p>
                          )}
                        </div>
                      );
                    })}
                  </fieldset>
                  {tried && problems.length > 0 && (
                    <MessageBar intent="error">
                      <MessageBarBody>
                        {problems.map((p) => (
                          <span key={p}>{t(p)} </span>
                        ))}
                      </MessageBarBody>
                    </MessageBar>
                  )}
                  {save.isError && <ErrorMessage error={save.error} />}
                  <div className={styles.actions}>
                    <Button type="submit" appearance="primary" disabled={save.isPending}>
                      {editing ? t("gates.saveVersion") : t("gates.save")}
                    </Button>
                    <Button onClick={reset}>{t("gates.cancelEdit")}</Button>
                  </div>
                </form>
              )
            )}
          </Panel>
        ) : (
          <Panel label={t("gates.title")}>
            <p className={styles.text}>{t("gates.readOnly")}</p>
          </Panel>
        )}
      </div>
    </>
  );
}

/** The gate of a test set: the project's default, or one named for this set (who may: gates.manage). */
export function DatasetGate({ projectKey, dataset }: { projectKey: string; dataset: Schemas["DatasetDto"] }) {
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const me = useMe();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const manage = hasProject(me.data, projectKey, "gates.manage");
  const policies = useQuery({
    queryKey: ["gate-policies", projectKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/gate-policies", { params: { path: { projectKey } } })),
  });
  const set = useMutation({
    mutationFn: (policy: string | null) =>
      unwrap(client.PUT("/api/v1/projects/{projectKey}/datasets/{datasetKey}/gate", { params: { path: { projectKey, datasetKey: dataset.key } }, body: { policy } })),
    onSuccess: async () => {
      notify(t("dataset.gateSaved"));
      await Promise.all([queryClient.invalidateQueries({ queryKey: ["dataset", projectKey] }), queryClient.invalidateQueries({ queryKey: ["gate-policy", projectKey] })]);
    },
  });
  const list = policies.data ?? [];
  const fallback = list.find((x) => x.projectDefault);
  const gatesHref = `/projects/${encodeURIComponent(projectKey)}/gates`;
  return (
    <Section title={t("dataset.gateTitle")} description={t("dataset.gateIntro")} id="dataset-gate">
      {policies.isError && <ErrorMessage error={policies.error} />}
      {policies.data && list.length === 0 && (
        <p className={styles.text}>
          {t("dataset.gateNone")} <Link to={gatesHref}>{t("gates.title")}</Link>
        </p>
      )}
      {list.length > 0 && (
        <Field label={t("dataset.gateLabel")} hint={!dataset.gate && !fallback ? t("dataset.gateNoDefault") : undefined} style={{ maxWidth: "28rem" }}>
          <Select value={dataset.gate ?? ""} disabled={!manage || set.isPending} onChange={(_, d) => set.mutate(d.value === "" ? null : d.value)}>
            <option value="">{fallback ? t("dataset.gateDefault", { name: fallback.title }) : t("dataset.gateDefaultNone")}</option>
            {list.map((x) => (
              <option key={x.key} value={x.key}>
                {x.title}
              </option>
            ))}
          </Select>
        </Field>
      )}
      {set.isError && <ErrorMessage error={set.error} />}
    </Section>
  );
}

/** The reference runs of a test set: the active one is what later runs are compared with; replaced ones stay listed. */
export function DatasetBaselines({ projectKey, datasetKey }: { projectKey: string; datasetKey: string }) {
  const { t } = useI18n();
  const f = useFormat();
  const label = useValueLabel();
  const client = useClient();
  const baselines = useQuery({
    queryKey: ["baselines", projectKey, datasetKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/datasets/{datasetKey}/baselines", { params: { path: { projectKey, datasetKey } } })),
  });
  const columns: Column<Schemas["BaselineDto"]>[] = [
    {
      key: "run",
      header: t("baseline.run"),
      cell: (b) => (
        <Link to={`/projects/${encodeURIComponent(projectKey)}/executions/${b.execution}`}>
          <Code plain>{b.execution.slice(0, 8)}</Code>
        </Link>
      ),
    },
    { key: "version", header: t("baseline.datasetVersion"), cell: (b) => (b.datasetVersion == null ? <Muted>—</Muted> : `v${b.datasetVersion}`) },
    { key: "verdict", header: t("baseline.verdict"), cell: (b) => (b.verdict ? label("outcome", b.verdict) : <Muted>—</Muted>) },
    { key: "by", header: t("baseline.by"), cell: (b) => b.promotedBy.displayName, minor: true },
    { key: "when", header: t("baseline.when"), sort: (b) => b.promotedUtc, cell: (b) => f.day(b.promotedUtc), minor: true },
    { key: "state", header: t("baseline.state"), cell: (b) => (b.active ? <Chip tone="good">{t("baseline.active")}</Chip> : <Muted>{t("baseline.replaced")}</Muted>) },
  ];
  return (
    <Section title={t("baseline.title")} description={t("baseline.intro")} id="baselines">
      {baselines.isError && <ErrorMessage error={baselines.error} />}
      {baselines.isPending && <LoadingState rows={2} />}
      {baselines.data && (
        <DataTable
          rows={baselines.data}
          columns={columns}
          rowKey={(b) => b.id}
          label={t("baseline.title")}
          pageSize={5}
          initialSort={{ key: "when", dir: "descending" }}
          empty={<EmptyState compact title={t("baseline.noneTitle")}>{t("baseline.none")}</EmptyState>}
        />
      )}
    </Section>
  );
}

/** On a finished run of a test set: make it the reference later runs are compared with (who may: baselines.promote). */
export function PromoteBaseline({ projectKey, execution }: { projectKey: string; execution: Schemas["ExecutionDto"] }) {
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const me = useMe();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [asking, setAsking] = useState(false);
  const datasetKey = execution.source?.kind === "dataset" ? execution.source.key : null;
  const eligible = !!datasetKey && execution.status === "completed" && execution.verdict !== "errored";
  const baselines = useQuery({
    queryKey: ["baselines", projectKey, datasetKey],
    enabled: eligible,
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/datasets/{datasetKey}/baselines", { params: { path: { projectKey, datasetKey: datasetKey! } } })),
  });
  const promote = useMutation({
    mutationFn: () =>
      unwrap(client.POST("/api/v1/projects/{projectKey}/datasets/{datasetKey}/baselines", { params: { path: { projectKey, datasetKey: datasetKey! } }, body: { execution: execution.id, tag: null } })),
    onSuccess: async () => {
      setAsking(false);
      notify(t("baseline.promoted"));
      await queryClient.invalidateQueries({ queryKey: ["baselines", projectKey, datasetKey] });
    },
  });
  if (!eligible || !baselines.data) return null;
  const active = baselines.data.some((b) => b.active && b.execution === execution.id);
  const may = hasProject(me.data, projectKey, "baselines.promote");
  return (
    <Panel labelledBy="baseline-panel-title">
      <h3 id="baseline-panel-title" className={styles.formTitle}>
        {t("baseline.title")}
      </h3>
      <p className={styles.text}>{active ? t("baseline.isActive") : t("baseline.explain", { dataset: datasetKey! })}</p>
      {!active && may && (
        <div className={styles.actions}>
          <Button onClick={() => setAsking(true)}>{t("baseline.promote")}</Button>
        </div>
      )}
      {!active && !may && <p className={styles.text}>{t("baseline.noPermission")}</p>}
      <ConfirmDialog
        open={asking}
        danger={false}
        title={t("baseline.promoteConfirmTitle")}
        confirmLabel={t("baseline.promote")}
        busy={promote.isPending}
        onConfirm={() => promote.mutate()}
        onCancel={() => {
          setAsking(false);
          promote.reset();
        }}
      >
        <p>{t("baseline.promoteConfirm", { dataset: datasetKey! })}</p>
        {promote.isError && <ErrorMessage error={promote.error} />}
      </ConfirmDialog>
    </Panel>
  );
}
