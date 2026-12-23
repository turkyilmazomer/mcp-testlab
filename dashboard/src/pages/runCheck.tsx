import { makeStyles, tokens } from "@fluentui/react-components";
import { Link } from "react-router";
import { unwrap, type Client, type Schemas } from "../api";
import { useI18n } from "../i18n";
import { assertions, type Content } from "../scenarios/content";
import { ConfirmDialog } from "../ui";

/**
 * What a run could not tell, found before it starts (a run of 28 AI drafts against a server
 * whose tools were all blocked took eleven minutes to say "nothing could be evaluated"). Two things leave a test
 * without a verdict, and both are known beforehand: no expectation that counts (generated ones are advisory until a
 * person confirms them), and a step that calls a tool the environment blocks for tests (the call never reaches the
 * server). The rules are the engine's (ItemEvaluator.Verdict, ToolGateway); nothing here decides, it only says.
 */
export interface TestRef {
  scenario: string;
  version: number;
}

/** What is read of a test version: its content as the platform keeps it (never trusted in shape) and the tools it names. */
interface Version {
  scenario: string;
  title: string;
  content: unknown;
  toolRefs?: Schemas["ToolRefDto"][];
}

interface Named {
  key: string;
  title: string;
}

export interface RunCheck {
  total: number;
  /** No expectation that counts: every one is unconfirmed or advisory, or there is none. */
  unjudged: Named[];
  /** A step calls a tool that is blocked here (or stubbed, with no prepared answer in the test). */
  blocked: (Named & { tools: string[] })[];
  /** An assistant test whose expected tool is blocked: choice and arguments are still judged, the tool is not called. */
  selectionOnly: Named[];
  /** How many tests would end without passed or failed (in `unjudged`, in `blocked` or in both). */
  silent: number;
}

const list = (v: unknown): unknown[] => (Array.isArray(v) ? v : []);
const spec = (content: Content): Record<string, unknown> => {
  const s = content["spec"];
  return s && typeof s === "object" && !Array.isArray(s) ? (s as Record<string, unknown>) : {};
};

/** `action`: what the environment does with a tool in tests — "allow", "stub" or "block". */
export function checkRun(versions: Version[], action: (tool: string) => string): RunCheck {
  const check: RunCheck = { total: versions.length, unjudged: [], blocked: [], selectionOnly: [], silent: 0 };
  for (const v of versions) {
    const content = (v.content ?? {}) as Content;
    const named = { key: v.scenario, title: v.title || v.scenario };
    const refs = v.toolRefs ?? [];
    const prepared = new Set(refs.filter((r) => r.kind === "stubbed").map((r) => r.tool));
    const notCalled = (tool: string) => action(tool) === "block" || (action(tool) === "stub" && !prepared.has(tool));
    const of = (kind: string) => [...new Set(refs.filter((r) => r.kind === kind && notCalled(r.tool)).map((r) => r.tool))];

    // Probes of a protocol test are judged by the engine's own rules, not by expectations written in the test.
    const counts = assertions(content).some((a) => a.severity !== "advisory" && a.confirmed !== false) || list(spec(content)["probes"]).length > 0;
    const steps = of("step");
    if (!counts) check.unjudged.push(named);
    if (steps.length > 0) check.blocked.push({ ...named, tools: steps });
    else if (of("expected").length > 0) check.selectionOnly.push(named);
    if (!counts || steps.length > 0) check.silent++;
  }
  return check;
}

async function inBatches<T, R>(items: T[], size: number, load: (item: T) => Promise<R>): Promise<R[]> {
  const out: R[] = [];
  for (let i = 0; i < items.length; i += size) out.push(...(await Promise.all(items.slice(i, i + size).map(load))));
  return out;
}

/** The versions of the chosen tests, read eight at a time. */
export const loadVersions = (client: Client, projectKey: string, tests: TestRef[]) =>
  inBatches(tests, 8, (t) =>
    unwrap(client.GET("/api/v1/projects/{projectKey}/scenarios/{scenarioKey}/versions/{number}", {
      params: { path: { projectKey, scenarioKey: t.scenario, number: t.version } },
    })),
  );

/** Reads the tests as they would run and what the environment does with their tools. */
export async function examineRun(client: Client, projectKey: string, server: string, environment: string, tests: TestRef[]) {
  const versions = await loadVersions(client, projectKey, tests);
  // A person who may not read the tool decisions is told nothing about them; that never holds a run back.
  let action = (_tool: string) => "allow";
  try {
    const [policies, servers] = await Promise.all([
      unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/tool-policies", {
        params: { path: { projectKey, serverKey: server, environmentKey: environment } },
      })),
      unwrap(client.GET("/api/v1/projects/{projectKey}/servers", { params: { path: { projectKey } } })),
    ]);
    const unlisted = servers.find((s) => s.key === server)?.environments.find((e) => e.environment === environment)?.defaultToolAction ?? "block";
    const decided = new Map(policies.map((p) => [p.toolName, p.action]));
    action = (tool) => decided.get(tool) ?? unlisted;
  } catch {
    /* unknown: say nothing about tools */
  }
  return { versions, check: checkRun(versions, action) };
}

/** Runs the current versions of the chosen tests as one run (drafts included: trying a test needs no approval). */
export function startRun(client: Client, projectKey: string, server: string, environment: string, contents: string[], model: string, suite?: string) {
  return unwrap(client.POST("/api/v1/projects/{projectKey}/executions", {
    params: { path: { projectKey } },
    headers: { "Idempotency-Key": crypto.randomUUID() },
    body: { ...(suite ? { server: null, scenarios: null, suite } : { server, scenarios: contents }), environment, models: model ? [model] : null, agentProfile: null, trials: null, trigger: "ui", ciContext: null },
  }));
}

const useStyles = makeStyles({
  body: { display: "grid", gap: tokens.spacingVerticalM },
  group: { display: "grid", gap: tokens.spacingVerticalXS },
  text: { margin: 0 },
  fix: { margin: 0, color: tokens.colorNeutralForeground2, fontSize: tokens.fontSizeBase200 },
  names: { margin: 0, paddingInlineStart: tokens.spacingHorizontalXL, fontSize: tokens.fontSizeBase200 },
});

const SHOWN = 5;

/** Asks before a run of which some tests would give no result: what, why, what to do about it — or run it anyway. */
export function RunWarning({
  check,
  projectKey,
  environment,
  busy,
  onRun,
  onCancel,
}: {
  check: RunCheck | null;
  projectKey: string;
  environment: string;
  busy?: boolean;
  onRun(): void;
  onCancel(): void;
}) {
  const { t } = useI18n();
  const styles = useStyles();
  if (!check) return null;
  const base = `/projects/${encodeURIComponent(projectKey)}`;
  const names = (tests: Named[]) => (
    <ul className={styles.names}>
      {tests.slice(0, SHOWN).map((n) => (
        <li key={n.key}>
          <Link to={`${base}/scenarios/${encodeURIComponent(n.key)}`}>{n.title}</Link>
        </li>
      ))}
      {tests.length > SHOWN && <li>{t("runCheck.more", { count: tests.length - SHOWN })}</li>}
    </ul>
  );
  const tools = [...new Set(check.blocked.flatMap((b) => b.tools))];
  return (
    <ConfirmDialog
      open
      danger={false}
      busy={busy}
      title={check.silent === check.total ? t("runCheck.titleAll") : t("runCheck.titleSome", { silent: check.silent, total: check.total })}
      confirmLabel={t("runCheck.runAnyway")}
      onConfirm={onRun}
      onCancel={onCancel}
    >
      <div className={styles.body}>
        {check.unjudged.length > 0 && (
          <div className={styles.group}>
            <p className={styles.text}>{t("runCheck.unjudged", { count: check.unjudged.length })}</p>
            {names(check.unjudged)}
            <p className={styles.fix}>{t("runCheck.unjudgedFix")}</p>
          </div>
        )}
        {check.blocked.length > 0 && (
          <div className={styles.group}>
            <p className={styles.text}>
              {t("runCheck.blocked", { count: check.blocked.length, environment, tools: tools.slice(0, SHOWN).join(", ") + (tools.length > SHOWN ? ", …" : "") })}
            </p>
            {names(check.blocked)}
            <p className={styles.fix}>
              {t("runCheck.blockedFix")} <Link to={`${base}/servers`}>{t("tests.toServers")}</Link>
            </p>
          </div>
        )}
        {check.selectionOnly.length > 0 && <p className={styles.fix}>{t("runCheck.selectionOnly", { count: check.selectionOnly.length })}</p>}
      </div>
    </ConfirmDialog>
  );
}
