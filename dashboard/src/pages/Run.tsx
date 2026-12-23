import { Button, Checkbox, Field, Input, Select, makeStyles, tokens } from "@fluentui/react-components";
import { Calculator20Regular, Play16Regular } from "@fluentui/react-icons";
import { useMutation, useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useNavigate, useParams, useSearchParams } from "react-router";
import { unwrap, useClient, type Schemas } from "../api";
import { useI18n } from "../i18n";
import { EmptyState, ErrorMessage, LoadingState, PageHeader, Panel, useFormat } from "../ui";
import { RunWarning, examineRun, type RunCheck, type TestRef } from "./runCheck";

const useStyles = makeStyles({
  layout: {
    display: "grid",
    gap: tokens.spacingHorizontalXL,
    gridTemplateColumns: "minmax(0, 44rem) minmax(16rem, 22rem)",
    alignItems: "start",
    "@media (max-width: 1000px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  form: { display: "grid", gap: tokens.spacingVerticalL, minWidth: 0 },
  panelTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  panelText: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  fields: {
    display: "grid",
    gap: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`,
    gridTemplateColumns: "repeat(auto-fit, minmax(min(16rem, 100%), 1fr))",
    alignItems: "start",
  },
  fieldset: { border: "none", margin: 0, padding: 0, minWidth: 0, display: "grid", gap: tokens.spacingVerticalXS },
  legend: { padding: 0, marginBlockEnd: tokens.spacingVerticalXS, fontWeight: tokens.fontWeightSemibold, fontSize: tokens.fontSizeBase300 },
  models: { display: "flex", flexWrap: "wrap", gap: `0 ${tokens.spacingHorizontalL}` },
  none: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  submit: { display: "flex", gap: tokens.spacingHorizontalM, alignItems: "center", flexWrap: "wrap" },
  side: { position: "sticky", top: tokens.spacingVerticalL, display: "grid", gap: tokens.spacingVerticalM },
  numbers: { display: "grid", gridTemplateColumns: "repeat(2, minmax(0, 1fr))", gap: tokens.spacingVerticalM, margin: 0 },
  number: { display: "grid", gap: "2px", margin: 0 },
  numberLabel: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  numberValue: { margin: 0, fontSize: tokens.fontSizeBase500, fontWeight: tokens.fontWeightSemibold, fontVariantNumeric: "tabular-nums" },
  summary: { margin: 0, color: tokens.colorNeutralForeground2, fontSize: tokens.fontSizeBase200 },
  notes: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, display: "grid", gap: "2px" },
});

/** A set up to this size is read test by test before a run; a larger one starts without the question. */
const CHECKED = 60;

/**
 * Run a published test set (USER-WORKFLOWS §3.1): the runs a release is decided by. The server comes from the set; models
 * matter only for assistant tests (the platform ignores them otherwise). Ticked tests run from the Tests page.
 */
export function RunPage() {
  const { projectKey = "" } = useParams();
  const [params] = useSearchParams();
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const navigate = useNavigate();
  const path = { projectKey };
  const [key, setKey] = useState(params.get("dataset") ?? "");
  const [version, setVersion] = useState(params.get("version") ?? "");
  const [chosenEnvironment, setEnvironment] = useState("");
  const [models, setModels] = useState<string[]>([]);
  const [trials, setTrials] = useState("");
  const [serverVersion, setServerVersion] = useState("");

  const project = useQuery({ queryKey: ["project", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}", { params: { path } })) });
  const datasets = useQuery({ queryKey: ["datasets", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/datasets", { params: { path } })) });
  const configurations = useQuery({
    queryKey: ["model-configurations", projectKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/model-configurations", { params: { path } })),
  });

  // One environment needs no choosing.
  const environments = project.data?.environments ?? [];
  const environment = chosenEnvironment || (environments.length === 1 ? environments[0]!.key : "");

  const body = {
    server: null,
    environment,
    scenarios: null,
    models: models.length > 0 ? models : null,
    agentProfile: null,
    trials: trials.trim() ? Number(trials) : null,
    trigger: "ui",
    // The release page groups runs by this name; a run without it belongs to no version (the CLI: --server-version).
    ciContext: serverVersion.trim() ? ({ serverVersion: serverVersion.trim() } as unknown as Schemas["JsonObject"]) : null,
    dataset: key,
    datasetVersion: version.trim() || null,
  };
  const start = useMutation({
    mutationFn: () =>
      unwrap(
        client.POST("/api/v1/projects/{projectKey}/executions", {
          params: { path },
          headers: { "Idempotency-Key": crypto.randomUUID() }, // a repeated click after a lost response does not start a second run
          body,
        }),
      ),
    onSuccess: (e) => navigate(`/projects/${encodeURIComponent(projectKey)}/executions/${e.id}`),
  });
  // Before the start: would some of these tests end without a result (nothing confirmed to judge by, or a tool that is
  // blocked in this environment)? Then the person is asked first. What cannot be read here is never held against the
  // run — the platform answers the start itself. Sets above CHECKED tests are not read one by one.
  const [warning, setWarning] = useState<RunCheck | null>(null);
  const examine = useMutation({
    mutationFn: async (): Promise<RunCheck | null> => {
      try {
        let server: string | undefined;
        let tests: TestRef[] = [];
        const dataset = datasets.data?.find((d) => d.key === key);
        const number = version.trim() ? Number(version) : dataset?.publishedVersion;
        if (dataset && number != null && Number.isInteger(number)) {
          const published = await unwrap(
            client.GET("/api/v1/projects/{projectKey}/datasets/{datasetKey}/versions/{number}", { params: { path: { projectKey, datasetKey: key, number } } }),
          );
          server = dataset.server;
          tests = published.entries.map((e) => ({ scenario: e.scenario, version: e.version }));
        }
        if (!server || tests.length === 0 || tests.length > CHECKED) return null;
        const { check } = await examineRun(client, projectKey, server, environment, tests);
        return check.silent > 0 ? check : null;
      } catch {
        return null;
      }
    },
    onSuccess: (check) => (check ? setWarning(check) : start.mutate()),
  });
  const busy = examine.isPending || start.isPending;
  // The cost estimate (OQ-13) of exactly this request; the platform checks it the same way as a run, creating nothing.
  const estimate = useQuery({
    queryKey: ["execution-estimate", projectKey, body],
    queryFn: () => unwrap(client.POST("/api/v1/projects/{projectKey}/executions/estimate", { params: { path }, body })),
    enabled: !!key && !!environment,
    retry: false,
  });

  // Every test set and suite belongs to one server: its tests run there.
  const options = (datasets.data ?? []).filter((d) => d.publishedVersion != null).map((d) => ({ key: d.key, server: d.server, label: t("run.optionOn", { name: d.name, server: d.server }) }));
  const chosenServer = options.find((o) => o.key === key)?.server;
  const activeModels = configurations.data?.filter((c) => c.status === "active") ?? [];
  const ready = !!key && !!environment;

  return (
    <>
      <PageHeader title={t("run.title")} intro={t("run.intro")} />
      <div className={styles.layout}>
        <form
          className={styles.form}
          aria-label={t("run.title")}
          onSubmit={(ev) => {
            ev.preventDefault();
            if (ready && !busy) examine.mutate();
          }}
        >
          <Panel labelledBy="run-what">
            <h3 id="run-what" className={styles.panelTitle}>
              {t("run.what")}
            </h3>
            <div className={styles.fields}>
              <Field
                label={t("run.dataset")}
                hint={chosenServer ? t("run.runsOn", { server: chosenServer }) : options.length === 0 ? t("run.noDatasets") : undefined}
              >
                <Select value={key} onChange={(_, d) => setKey(d.value)}>
                  <option value="">{t("run.choose")}</option>
                  {options.map((o) => (
                    <option key={o.key} value={o.key}>
                      {o.label}
                    </option>
                  ))}
                </Select>
              </Field>
              <Field label={t("run.version")}>
                <Input value={version} onChange={(_, d) => setVersion(d.value)} />
              </Field>
            </div>
          </Panel>

          <Panel labelledBy="run-where">
            <h3 id="run-where" className={styles.panelTitle}>
              {t("run.where")}
            </h3>
            <div className={styles.fields}>
              <Field label={t("run.environment")}>
                <Select value={environment} onChange={(_, d) => setEnvironment(d.value)}>
                  <option value="">{t("run.choose")}</option>
                  {environments.map((e) => (
                    <option key={e.key} value={e.key}>
                      {e.key}
                    </option>
                  ))}
                </Select>
              </Field>
              <Field label={t("run.trials")}>
                <Input type="number" min={1} value={trials} onChange={(_, d) => setTrials(d.value)} />
              </Field>
              <Field label={t("run.serverVersion")} hint={t("run.serverVersionHint")}>
                <Input value={serverVersion} maxLength={64} onChange={(_, d) => setServerVersion(d.value)} />
              </Field>
            </div>
            <fieldset className={styles.fieldset}>
              <legend className={styles.legend}>{t("run.models")}</legend>
              <p className={styles.none}>{t("run.modelsHint")}</p>
              {configurations.data && activeModels.length === 0 && <p className={styles.none}>{t("run.noModels")}</p>}
              <div className={styles.models}>
                {activeModels.map((c) => (
                  <Checkbox
                    key={c.key}
                    label={c.key}
                    checked={models.includes(c.key)}
                    onChange={(_, d) => setModels(d.checked ? [...models, c.key] : models.filter((m) => m !== c.key))}
                  />
                ))}
              </div>
            </fieldset>
          </Panel>

          {start.isError && <ErrorMessage error={start.error} />}
          <div className={styles.submit}>
            <Button type="submit" appearance="primary" icon={<Play16Regular />} disabled={!ready || busy}>
              {t("run.start")}
            </Button>
            {!ready && <span className={styles.none}>{t("run.needs")}</span>}
            <span role="status" className={styles.none}>{examine.isPending && t("runCheck.checking")}</span>
          </div>
        </form>
        <RunWarning
          check={warning}
          projectKey={projectKey}
          environment={environment}
          onCancel={() => setWarning(null)}
          onRun={() => {
            setWarning(null);
            start.mutate();
          }}
        />

        <div className={styles.side}>
          <Panel as="div">
            <h3 id="estimate-title" className={styles.panelTitle}>
              {t("estimate.title")}
            </h3>
            {!ready && (
              <EmptyState compact icon={<Calculator20Regular />} title={t("run.estimateWaiting")}>
                {t("run.estimateWaitingText")}
              </EmptyState>
            )}
            {ready && estimate.isPending && <LoadingState rows={2} />}
            {ready && estimate.isError && <ErrorMessage error={estimate.error} />}
            {ready && estimate.data && <Estimate estimate={estimate.data} />}
          </Panel>
        </div>
      </div>
    </>
  );
}

/** Items, model tokens and cost — labelled as an estimate (EVALUATION-SPEC §9.1), with what it assumed. */
export function Estimate({ estimate }: { estimate: Schemas["ExecutionEstimateDto"] }) {
  const { t } = useI18n();
  const f = useFormat();
  const styles = useStyles();
  return (
    <section aria-label={t("estimate.title")} className={styles.form}>
      <dl className={styles.numbers}>
        <div className={styles.number}>
          <dt className={styles.numberLabel}>{t("estimate.items")}</dt>
          <dd className={styles.numberValue}>{f.number(estimate.items)}</dd>
        </div>
        <div className={styles.number}>
          <dt className={styles.numberLabel}>{t("estimate.agentic")}</dt>
          <dd className={styles.numberValue}>{f.number(estimate.agenticItems)}</dd>
        </div>
        <div className={styles.number}>
          <dt className={styles.numberLabel}>{t("estimate.tokens")}</dt>
          <dd className={styles.numberValue}>{f.number(estimate.inputTokens + estimate.outputTokens)}</dd>
        </div>
        <div className={styles.number}>
          <dt className={styles.numberLabel}>{t("estimate.costLabel")}</dt>
          <dd className={styles.numberValue}>{estimate.agenticItems === 0 ? `0 ${estimate.currency}` : estimate.cost == null ? "—" : `${estimate.cost} ${estimate.currency}`}</dd>
        </div>
      </dl>
      <p className={styles.summary}>
        {t("estimate.summary", { items: estimate.items, agentic: estimate.agenticItems, input: estimate.inputTokens, output: estimate.outputTokens })}{" "}
        {estimate.agenticItems === 0 ? "" : estimate.cost == null ? t("estimate.noCost") : t("estimate.cost", { cost: estimate.cost, currency: estimate.currency })}
      </p>
      {estimate.notes.length > 0 && (
        <ul className={styles.notes}>
          {estimate.notes.map((n) => (
            <li key={n}>{n}</li>
          ))}
        </ul>
      )}
    </section>
  );
}
