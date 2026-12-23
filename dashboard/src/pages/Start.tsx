import { Button, Field, Input, MessageBar, MessageBarBody, Spinner, makeStyles, mergeClasses, tokens } from "@fluentui/react-components";
import { Checkmark12Filled, Dismiss12Filled, Play16Regular } from "@fluentui/react-icons";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { Link } from "react-router";
import { ApiError, hasGlobal, unwrap, useClient, useMe, type Client } from "../api";
import { allowMcpHost } from "../admin/allowHost";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";
import { Chip, PageHeader, Panel, Section, type Tone } from "../ui";

const useStyles = makeStyles({
  example: {
    display: "grid",
    gap: tokens.spacingHorizontalXL,
    gridTemplateColumns: "minmax(16rem, 2fr) minmax(0, 3fr)",
    alignItems: "start",
    "@media (max-width: 1000px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  controls: { display: "grid", gap: tokens.spacingVerticalM, alignContent: "start" },
  run: { justifySelf: "start" },
  progressHead: { display: "flex", alignItems: "baseline", justifyContent: "space-between", gap: tokens.spacingHorizontalM, marginBlockEnd: tokens.spacingVerticalXS },
  progressTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  progressCount: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, fontVariantNumeric: "tabular-nums" },
  steps: { listStyleType: "none", margin: 0, padding: 0, display: "grid" },
  step: {
    position: "relative",
    display: "grid",
    gridTemplateColumns: "22px minmax(0, 1fr) auto",
    gap: tokens.spacingHorizontalM,
    alignItems: "start",
    paddingBlock: "7px",
    // The line joining one step's marker to the next.
    "::before": {
      content: '""',
      position: "absolute",
      left: "10px",
      top: "30px",
      bottom: "-6px",
      width: "1px",
      backgroundColor: tokens.colorNeutralStroke2,
    },
    ":last-child::before": { display: "none" },
  },
  stepText: { lineHeight: tokens.lineHeightBase300, paddingBlockStart: "1px" },
  stepWaiting: { color: tokens.colorNeutralForeground3 },
  mark: {
    width: "22px",
    height: "22px",
    borderRadius: "50%",
    display: "inline-flex",
    alignItems: "center",
    justifyContent: "center",
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    color: tokens.colorNeutralForeground3,
    backgroundColor: tokens.colorNeutralBackground1,
    position: "relative",
    zIndex: 1,
  },
  markDone: { backgroundColor: tokens.colorPaletteGreenBackground3, border: `1px solid ${tokens.colorPaletteGreenBackground3}`, color: "#fff" },
  markSkipped: { backgroundColor: tokens.colorNeutralBackground3, color: tokens.colorPaletteGreenForeground1 },
  markFailed: { backgroundColor: tokens.colorPaletteRedBackground3, border: `1px solid ${tokens.colorPaletteRedBackground3}`, color: "#fff" },
  markRunning: { border: `1px solid ${tokens.colorBrandStroke1}` },
  terms: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fill, minmax(min(26rem, 100%), 1fr))",
    columnGap: tokens.spacingHorizontalXXL,
    margin: 0,
  },
  termItem: {
    display: "grid",
    gridTemplateColumns: "minmax(8rem, 10rem) minmax(0, 1fr)",
    columnGap: tokens.spacingHorizontalL,
    paddingBlock: tokens.spacingVerticalS,
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    "@media (max-width: 600px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  term: { fontWeight: tokens.fontWeightSemibold },
  definition: { margin: 0, color: tokens.colorNeutralForeground2 },
  own: { listStyleType: "none", margin: 0, padding: 0, display: "grid", gap: tokens.spacingVerticalS, counterReset: "own" },
  ownStep: {
    display: "grid",
    gridTemplateColumns: "22px minmax(0, 1fr)",
    gap: tokens.spacingHorizontalM,
    alignItems: "start",
    counterIncrement: "own",
    "::before": {
      content: "counter(own)",
      width: "22px",
      height: "22px",
      borderRadius: "50%",
      display: "inline-flex",
      alignItems: "center",
      justifyContent: "center",
      fontSize: tokens.fontSizeBase100,
      fontWeight: tokens.fontWeightSemibold,
      backgroundColor: tokens.colorNeutralBackground3,
      color: tokens.colorNeutralForeground2,
    },
  },
  summary: { cursor: "pointer", color: tokens.colorNeutralForeground2 },
  ready: { margin: 0, paddingInlineStart: tokens.spacingHorizontalXL, display: "grid", gap: tokens.spacingVerticalXS },
  ownText: { paddingBlockStart: "1px", lineHeight: tokens.lineHeightBase300 },
});

/** The example's fixed names: one project with one server and one scenario, on the development stack's test server. */
const example = { team: "ornek", project: "ornek", environment: "dev", server: "payments", scenario: "payments.get-payment" };

const scenarioYaml = `apiVersion: sentinel/v1
kind: Scenario
metadata: { key: ${example.scenario}, title: A payment is read with get_payment, category: functional, type: functional }
spec:
  server: ${example.server}
  steps:
    - id: read
      call: get_payment
      arguments: { payment_id: pay_3Qc62HnB }
      assertions:
        - { id: ok, type: execution-succeeded }
        - id: amount
          type: result-contains
          path: $.structuredContent
          expected: { id: pay_3Qc62HnB, amount: 8000, currency: usd }
          options: { subset: true }
`;

type StepState = "waiting" | "running" | "done" | "skipped" | "failed";
const steps = ["team", "project", "pool", "rule", "server", "connection", "discovery", "policy", "scenario", "run"] as const;
type Step = (typeof steps)[number];

const stateTone: Record<StepState, Tone> = { waiting: "neutral", running: "info", done: "good", skipped: "good", failed: "bad" };

const conflict = (e: unknown) => e instanceof ApiError && e.status === 409;

/**
 * Getting started: what MCP TestLab does, the words it uses, a one-click example on the development stack's test server
 * (every step says what it does, and skips what already exists), and the path for one's own server.
 */
export function StartPage() {
  const client = useClient();
  const { t } = useI18n();
  const me = useMe().data;
  const styles = useStyles();
  const [typedUrl, setUrl] = useState<string | null>(null);
  const [typedPool, setPool] = useState<string | null>(null);
  const [state, setState] = useState<Partial<Record<Step, StepState>>>({});
  const [failure, setFailure] = useState<string | null>(null);
  const [execution, setExecution] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const canSetUp = ["teams.manage", "workers.manage", "network.manage"].every((p) => hasGlobal(me ?? undefined, p));
  // The installation says whether an example MCP server came with it and where its workers reach it (the development
  // stack and the one-machine package have one; a company's installation has none). The page used to assume the
  // development stack: elsewhere it created a pool nobody works for and waited (2026-12-20).
  const installation = useQuery({ queryKey: ["installation"], queryFn: () => unwrap(client.GET("/bff/installation")), enabled: canSetUp, retry: false });
  const pools = useQuery({ queryKey: ["worker-pools"], queryFn: () => unwrap(client.GET("/api/v1/worker-pools")), enabled: canSetUp, retry: false });
  const noExample = installation.isSuccess && !installation.data.exampleServerUrl;
  const url = typedUrl ?? installation.data?.exampleServerUrl ?? "";
  // The pool that has a worker at work, when there is one: a pool "dev" left by an earlier attempt on the one-machine
  // package has none, and the example waited in it.
  const workers = useQuery({ queryKey: ["workers"], queryFn: () => unwrap(client.GET("/api/v1/workers")), enabled: canSetUp, retry: false });
  const pool = typedPool ?? workers.data?.find((w) => w.live)?.pool ?? (pools.data?.some((p) => p.key === "dev") ? "dev" : (pools.data?.[0]?.key ?? "dev"));

  const run = async () => {
    setBusy(true);
    setFailure(null);
    setExecution(null);
    setState({});
    let current: Step = "team";
    const step = async (name: Step, action: () => Promise<StepState | void>) => {
      current = name;
      setState((s) => ({ ...s, [name]: "running" }));
      const result = (await action()) ?? "done";
      setState((s) => ({ ...s, [name]: result }));
    };
    try {
      const id = await setUp(client, me!.userId, url, pool, step);
      setExecution(id);
    } catch (e) {
      setState((s) => ({ ...s, [current]: "failed" }));
      setFailure(`${t(`start.step.${current}` as MessageKey)}: ${e instanceof Error ? e.message : String(e)}`);
    } finally {
      setBusy(false);
    }
  };

  const host = (() => {
    try {
      return new URL(url);
    } catch {
      return null;
    }
  })();
  const finished = steps.filter((s) => state[s] === "done" || state[s] === "skipped").length;

  const marker = (s: StepState, index: number) => {
    switch (s) {
      case "running":
        return <Spinner size="extra-tiny" as="span" />;
      case "done":
      case "skipped":
        return <Checkmark12Filled />;
      case "failed":
        return <Dismiss12Filled />;
      default:
        return index + 1;
    }
  };

  return (
    <>
      <PageHeader title={t("start.title")} intro={t("start.what")} />

      <Section title={t("start.example")} description={t("start.exampleIntro")} id="example" first>
        {canSetUp && noExample ? (
          <MessageBar intent="info" layout="multiline">
            <MessageBarBody>{t("start.noExample")}</MessageBarBody>
          </MessageBar>
        ) : canSetUp ? (
          <Panel>
            <div className={styles.example}>
              <div className={styles.controls}>
                <Button appearance="primary" icon={<Play16Regular />} className={styles.run} onClick={() => void run()} disabled={busy || !host}>
                  {t("start.runExample")}
                </Button>
                {/* The defaults fit the installation; a person who knows better can change them. */}
                <details>
                  <summary className={styles.summary}>{t("common.moreSettings")}</summary>
                  <Field label={t("start.url")} hint={t("start.urlHint")}>
                    <Input value={url} onChange={(_, d) => setUrl(d.value)} />
                  </Field>
                  <Field label={t("start.pool")} hint={t("start.poolHint")}>
                    <Input value={pool} onChange={(_, d) => setPool(d.value)} />
                  </Field>
                </details>
                {failure && (
                  <MessageBar intent="error" layout="multiline">
                    <MessageBarBody>
                      {failure} {t("start.failureHint")}
                    </MessageBarBody>
                  </MessageBar>
                )}
                {execution && (
                  <MessageBar intent="success" layout="multiline">
                    <MessageBarBody>
                      {t("start.done")} <Link to={`/projects/${example.project}/executions/${execution}`}>{t("start.openRun")}</Link> ·{" "}
                      <Link to={`/projects/${example.project}/servers`}>{t("start.openServers")}</Link>
                    </MessageBarBody>
                  </MessageBar>
                )}
              </div>
              {/* The steps say what is happening while it happens; before that they were ten lines nobody asked for. */}
              {Object.keys(state).length > 0 && <div>
                <div className={styles.progressHead}>
                  <h3 className={styles.progressTitle} id="example-steps-title">
                    {t("start.progress")}
                  </h3>
                  <span className={styles.progressCount}>{t("start.stepsDone", { done: finished, total: steps.length })}</span>
                </div>
                <ol className={styles.steps} aria-label={t("start.progress")}>
                  {steps.map((s, i) => {
                    const current = state[s] ?? "waiting";
                    return (
                      <li key={s} className={styles.step}>
                        <span
                          aria-hidden="true"
                          className={mergeClasses(
                            styles.mark,
                            current === "done" && styles.markDone,
                            current === "skipped" && styles.markSkipped,
                            current === "failed" && styles.markFailed,
                            current === "running" && styles.markRunning,
                          )}
                        >
                          {marker(current, i)}
                        </span>
                        <span className={mergeClasses(styles.stepText, current === "waiting" && styles.stepWaiting)}>
                          {t(`start.step.${s}` as MessageKey, { pool, host: host?.host ?? "", project: example.project, server: example.server })}
                        </span>
                        <Chip tone={stateTone[current]}>{t(`start.status.${current}` as MessageKey)}</Chip>
                      </li>
                    );
                  })}
                </ol>
              </div>}
            </div>
          </Panel>
        ) : (
          <MessageBar intent="info" layout="multiline">
            <MessageBarBody>{t("start.needsAdmin")}</MessageBarBody>
          </MessageBar>
        )}
      </Section>

      <Section title={t("start.own")} id="own">
        <ol className={styles.own}>
          {(
            [
              ["start.own.project", "/", "nav.overview"],
              ["start.own.server"],
              ["start.own.scenario"],
              ["start.own.run"],
            ] as [MessageKey, string?, MessageKey?][]
          ).map(([text, to, link]) => (
            <li key={text} className={styles.ownStep}>
              <span className={styles.ownText}>
                {t(text)}
                {to && link && (
                  <>
                    {" "}
                    <Link to={to}>{t(link)}</Link>
                  </>
                )}
              </span>
            </li>
          ))}
        </ol>
      </Section>

      <Section title={t("start.ready")} description={t("start.readyText")} id="ready">
        <ul className={styles.ready}>
          <li>{t("start.ready.worker")} {hasGlobal(me ?? undefined, "workers.manage") && <Link to="/admin/workers">{t("nav.workers")}</Link>}</li>
          <li>{t("start.ready.model")} {hasGlobal(me ?? undefined, "providers.manage") && <Link to="/admin/providers">{t("nav.providers")}</Link>}</li>
        </ul>
      </Section>

      <Section title={t("start.terms")} id="terms">
        <dl className={styles.terms}>
          {(["project", "server", "environment", "worker", "pool", "rule", "secret", "tool", "scenario", "run", "dataset", "provider"] as const).map((k) => (
            <div key={k} className={styles.termItem}>
              <dt className={styles.term}>{t(`start.term.${k}` as MessageKey)}</dt>
              <dd className={styles.definition}>{t(`start.define.${k}` as MessageKey)}</dd>
            </div>
          ))}
        </dl>
      </Section>
    </>
  );
}

/** The example, step by step; whatever already exists is kept (409 or found), so it can be run again. Returns the run id. */
async function setUp(
  client: Client,
  userId: string,
  url: string,
  pool: string,
  step: (name: Step, action: () => Promise<StepState | void>) => Promise<void>,
): Promise<string> {
  const p = { projectKey: example.project };
  const env = { ...p, serverKey: example.server, environmentKey: example.environment };
  const created = async (call: () => Promise<unknown>): Promise<StepState> => {
    try {
      await call();
      return "done";
    } catch (e) {
      if (conflict(e)) return "skipped";
      throw e;
    }
  };

  await step("team", () => created(() => unwrap(client.POST("/api/v1/teams", { body: { key: example.team, name: "Örnek / Example", externalGroupId: null } }))));
  await step("project", () =>
    created(() =>
      unwrap(client.POST("/api/v1/projects", {
        body: {
          key: example.project, name: "Örnek proje / Example project", teamKey: example.team, dataClassification: "internal", ownerUserId: userId,
          environments: [{ key: example.environment, isProductionLike: false }],
        },
      })),
    ),
  );
  await step("pool", () => created(() => unwrap(client.POST("/api/v1/worker-pools", { body: { key: pool, name: pool, networkZone: pool } }))));
  const target = new URL(url);
  const port = target.port || (target.protocol === "https:" ? "443" : "80");
  await step("rule", async () => ((await allowMcpHost(client, pool, target.hostname, port, target.protocol === "http:")) === "exists" ? "skipped" : "done"));
  await step("server", () => created(() => unwrap(client.POST("/api/v1/projects/{projectKey}/servers", { params: { path: p }, body: { key: example.server, name: "Payments (example)" } }))));
  await step("connection", async () => {
    const server = await unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}", { params: { path: { ...p, serverKey: example.server } } }));
    const existing = server.environments.find((e) => e.environment === example.environment);
    await unwrap(client.PUT("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}", {
      params: { path: env },
      headers: existing ? { "If-Match": existing.etag } : undefined,
      body: {
        connection: { transport: "streamable-http", url } as never, dataClassification: "internal", defaultToolAction: "block", maxParallelItems: 4,
        workerPool: pool,
      },
    }));
  });
  await step("discovery", async () => {
    const started = await unwrap(client.POST("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/discoveries", { params: { path: env } }));
    for (let i = 0; i < 90; i++) {
      const d = await unwrap(client.GET("/api/v1/projects/{projectKey}/discoveries/{discoveryId}", { params: { path: { ...p, discoveryId: started.id } } }));
      if (d.status === "completed") return;
      if (d.status === "failed") throw new Error(d.error ?? "discovery failed");
      await new Promise((r) => setTimeout(r, 1000));
    }
    throw new Error("no worker answered within 90 seconds");
  });
  await step("policy", async () => {
    await unwrap(client.PUT("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/tool-policies/{toolName}", {
      params: { path: { ...env, toolName: "get_payment" } }, body: { classification: "read-only", action: "allow", blockInvalidArguments: true },
    }));
  });
  await step("scenario", () => created(() => unwrap(client.POST("/api/v1/projects/{projectKey}/scenarios", { params: { path: p }, body: { content: scenarioYaml, origin: "manual" } }))));
  let id = "";
  await step("run", async () => {
    const run = await unwrap(client.POST("/api/v1/projects/{projectKey}/executions", {
      params: { path: p },
      body: { server: example.server, environment: example.environment, scenarios: [scenarioYaml], models: null, agentProfile: null, trials: 1, trigger: null, ciContext: null },
    }));
    id = run.id;
  });
  return id;
}
