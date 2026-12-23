import { Button, Checkbox, DrawerBody, DrawerHeader, DrawerHeaderTitle, Field, Input, MessageBar, MessageBarBody, OverlayDrawer, Radio, RadioGroup, Select, Spinner, Tab, TabList, Textarea, makeStyles, mergeClasses, tokens } from "@fluentui/react-components";
import { Beaker20Regular, Checkmark16Filled, Delete16Regular, Dismiss16Regular, Dismiss24Regular, Play16Regular, Sparkle16Regular } from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useMemo, useRef, useState } from "react";
import { Link, useNavigate, useParams, useSearchParams } from "react-router";
import { ApiError, hasProject, unwrap, useClient, useMe, type Schemas } from "../api";
import { useI18n } from "../i18n";
import { useInstallation, useSecondPersonNeeded } from "../installation";
import type { MessageKey } from "../messages";
import { approveNow } from "../scenarios/approve";
import { assertions, confirmAssertions, type Content } from "../scenarios/content";
import { ButtonLink, Chip, DataTable, EmptyState, ErrorMessage, LoadingState, PageHeader, Panel, Section, useFormat, useNotify, type Column } from "../ui";
import { DeleteTest } from "./DeleteTest";
import { SavedSelections } from "./SavedSelections";
import { WorkerWait } from "../WorkerWait";
import { BusinessView, useVersion } from "./ScenarioDetail";
import { RunTest } from "./RunTest";
import { RunWarning, examineRun, loadVersions, startRun, type RunCheck } from "./runCheck";
import { HEALTH_REFRESH_MS, ServerDown, isDown } from "./ServerHealth";
import { kindOf, kinds, rememberKind, rememberedKind, type Kind } from "./testKind";

/** The choice "no model" (simple tests only); an empty choice means "not chosen yet" and falls to the first model. */
const NO_MODEL = "(none)";

const useStyles = makeStyles({
  rowActions: { display: "inline-flex", alignItems: "center", gap: tokens.spacingHorizontalXS, whiteSpace: "nowrap" },
  stack: { display: "grid", gap: tokens.spacingVerticalL },
  // "Writing the tests": a box of its own with the steps, the clock and what to expect.
  progress: {
    display: "grid", gap: tokens.spacingVerticalS, marginBlockStart: tokens.spacingVerticalM,
    padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`, borderRadius: tokens.borderRadiusMedium,
    border: `1px solid ${tokens.colorBrandStroke2}`, backgroundColor: tokens.colorBrandBackground2,
  },
  progressHead: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS, fontWeight: tokens.fontWeightSemibold },
  progressClock: { marginInlineStart: "auto", fontVariantNumeric: "tabular-nums", color: tokens.colorNeutralForeground2, fontWeight: tokens.fontWeightRegular },
  progressSteps: { listStyleType: "none", margin: 0, padding: 0, display: "grid", gap: tokens.spacingVerticalXS },
  step: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS, color: tokens.colorNeutralForeground3 },
  stepNow: { color: tokens.colorNeutralForeground1, fontWeight: tokens.fontWeightSemibold },
  stepDone: { color: tokens.colorNeutralForeground2 },
  stepMark: {
    width: "20px", height: "20px", flexShrink: 0, borderRadius: "50%", display: "inline-flex", alignItems: "center", justifyContent: "center",
    fontSize: tokens.fontSizeBase100, border: `1px solid ${tokens.colorNeutralStroke1}`, backgroundColor: tokens.colorNeutralBackground1,
  },
  stepMarkDone: { backgroundColor: tokens.colorPaletteGreenBackground3, borderTopColor: tokens.colorPaletteGreenBorder2, borderRightColor: tokens.colorPaletteGreenBorder2, borderBottomColor: tokens.colorPaletteGreenBorder2, borderLeftColor: tokens.colorPaletteGreenBorder2, color: tokens.colorNeutralForegroundOnBrand },
  progressNote: { margin: 0, color: tokens.colorNeutralForeground2, fontSize: tokens.fontSizeBase200 },
  outcome: { display: "flex", alignItems: "start", gap: tokens.spacingHorizontalS, marginBlockStart: tokens.spacingVerticalM, "& > :first-child": { flexGrow: 1 } },
  form: { display: "grid", gap: tokens.spacingVerticalM, maxWidth: "1100px" },
  row: { display: "flex", gap: tokens.spacingHorizontalM, alignItems: "end", flexWrap: "wrap" },
  // Fields with and without a hint line side by side: aligned at their labels, not at their bottoms.
  pickers: { display: "flex", gap: tokens.spacingHorizontalM, alignItems: "start", flexWrap: "wrap" },
  links: { margin: 0, display: "flex", gap: tokens.spacingHorizontalL, flexWrap: "wrap" },
  toolbar: { display: "flex", gap: tokens.spacingHorizontalS, alignItems: "end", flexWrap: "wrap", marginBlock: tokens.spacingVerticalS },
  // The ticked tests, one line per kind (ticked together they were a jumble).
  picked: {
    display: "grid", gap: tokens.spacingVerticalS, padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    border: `1px solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusMedium, backgroundColor: tokens.colorNeutralBackground1,
  },
  pickedKind: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalXS, flexWrap: "wrap" },
  pickedLabel: { minWidth: "9rem", fontWeight: tokens.fontWeightSemibold },
  pickedName: { maxWidth: "26rem", "& > span:last-child": { overflow: "hidden" } },
  pickedText: { overflow: "hidden", textOverflow: "ellipsis", whiteSpace: "nowrap" },
  hint: { margin: 0, color: tokens.colorNeutralForeground2, fontSize: tokens.fontSizeBase200 },
  peek: {
    display: "grid", gap: tokens.spacingVerticalM, padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`, marginBlockEnd: tokens.spacingVerticalS,
    border: `1px solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusMedium, backgroundColor: tokens.colorNeutralBackground2,
  },
});

/**
 * The tests of one server: choose the server, see its tests with their state, run the chosen ones.
 * Writing tests with the AI model opens on request, and by itself while there is no test. Results have their own page.
 */
export function TestsPage() {
  const { projectKey = "" } = useParams();
  const [params] = useSearchParams();
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const me = useMe().data;
  const secondPerson = useInstallation().data?.fourEyes === true;
  const path = { projectKey };
  const base = `/projects/${encodeURIComponent(projectKey)}`;
  const project = useQuery({ queryKey: ["project", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}", { params: { path } })) });
  const servers = useQuery({ queryKey: ["servers", projectKey], refetchInterval: HEALTH_REFRESH_MS, queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers", { params: { path } })) });
  const scenarios = useQuery({ queryKey: ["scenarios", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/scenarios", { params: { path } })) });
  const models = useQuery({
    queryKey: ["model-configurations", projectKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/model-configurations", { params: { path } })),
  });
  // An address that names a saved selection (an old link to a suite) opens on its server with its tests ticked.
  const suiteKey = params.get("suite");
  const suite = useQuery({
    queryKey: ["suite", projectKey, suiteKey],
    enabled: !!suiteKey,
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/suites/{suiteKey}", { params: { path: { projectKey, suiteKey: suiteKey! } } })),
  });
  const active = (servers.data ?? []).filter((s) => s.status !== "archived");
  // The page opens on the server last looked at here, not on the first by name: with several servers a test just saved
  // for one of them could not be found.
  const remembered = `sentinel.tests.server.${projectKey}`;
  const [server, setServerState] = useState(params.get("server") ?? (suiteKey ? "" : globalThis.localStorage?.getItem(remembered)) ?? "");
  const setServer = (key: string) => {
    setServerState(key);
    globalThis.localStorage?.setItem(remembered, key);
  };
  const named = params.get("server");
  useEffect(() => {
    if (named) globalThis.localStorage?.setItem(remembered, named);
  }, [named, remembered]);
  const [environment, setEnvironment] = useState("");
  const [model, setModel] = useState("");
  const [writing, setWriting] = useState(false);
  const [tab, setTab] = useState<Kind | null>(null);

  if (project.isPending || servers.isPending || (suiteKey && suite.isPending)) return <LoadingState rows={6} />;
  if (project.isError) return <ErrorMessage error={project.error} />;
  if (servers.isError) return <ErrorMessage error={servers.error} />;

  // Without a choice: the first server that can be tested, else the first one.
  const chosen = active.find((s) => s.key === (server || suite.data?.server)) ?? active.find((s) => s.environments.length > 0) ?? active[0];
  const environments = chosen?.environments.map((e) => e.environment) ?? [];
  const env = environments.includes(environment) ? environment : (environments[0] ?? "");
  const activeModels = (models.data ?? []).filter((m) => m.status === "active");
  const modelKey = model === NO_MODEL ? "" : activeModels.some((m) => m.key === model) ? model : (activeModels[0]?.key ?? "");
  const none = scenarios.isSuccess && !scenarios.data.some((s) => s.server === chosen?.key && s.status !== "deprecated");
  const mayGenerate = hasProject(me, projectKey, "scenarios.generate");
  return (
    <>
      <PageHeader
        title={t("tests.title")}
        intro={t("tests.intro")}
        action={
          chosen && (
            <>
              {hasProject(me, projectKey, "scenarios.edit") && <ButtonLink to={`${base}/scenarios/new?server=${encodeURIComponent(chosen.key)}`} appearance="subtle">{t("tests.newByHand")}</ButtonLink>}
              {mayGenerate && !!env && !none && !writing && <Button icon={<Sparkle16Regular />} onClick={() => setWriting(true)}>{t("tests.write")}</Button>}
            </>
          )
        }
      />
      {!chosen ? (
        <EmptyState icon={<Beaker20Regular />} title={t("tests.noServer")} action={<ButtonLink to={`${base}/servers`} appearance="primary">{t("home.addServer")}</ButtonLink>}>
          {t("tests.noServerText")}
        </EmptyState>
      ) : (
        <div className={styles.stack}>
          <div className={styles.pickers}>
            <Field label={t("tests.server")}>
              <Select value={chosen.key} onChange={(_, d) => setServer(d.value)}>
                {active.map((s) => <option key={s.key} value={s.key}>{s.name}</option>)}
              </Select>
            </Field>
            {environments.length > 1 && (
              <Field label={t("tests.environment")}>
                <Select value={env} onChange={(_, d) => setEnvironment(d.value)}>
                  {environments.map((e) => <option key={e} value={e}>{e}</option>)}
                </Select>
              </Field>
            )}
            {activeModels.length > 0 && (
              <Field label={t("tests.model")} hint={t("tests.modelHint")}>
                <Select value={modelKey} onChange={(_, d) => setModel(d.value === "" ? NO_MODEL : d.value)}>
                  {activeModels.map((m) => <option key={m.key} value={m.key}>{m.key}</option>)}
                  <option value="">{t("tests.noModel")}</option>
                </Select>
              </Field>
            )}
          </div>
          {!env && (
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>
                {t("tests.noConnection", { server: chosen.name })} <Link to={`${base}/servers?server=${encodeURIComponent(chosen.key)}`}>{t("tests.toConnection")}</Link>
              </MessageBarBody>
            </MessageBar>
          )}
          {/* Only where it matters: a tool test that is already written needs no model. */}
          {models.isSuccess && activeModels.length === 0 && (writing || none) && (
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>
                {t("tests.modelMissing")} <Link to={`${base}/settings#models`}>{t("tests.toModelSettings")}</Link>
              </MessageBarBody>
            </MessageBar>
          )}
          {env && <ServerDown projectKey={projectKey} server={chosen} environment={env} />}
          {env && <BlockedTools projectKey={projectKey} server={chosen.key} environment={env} />}
          {env && mayGenerate && (
            <Generate key={`${chosen.key}/${env}`} projectKey={projectKey} server={chosen.key} environment={env} model={modelKey} onWritten={setTab}
              open={writing || none} onClose={writing && !none ? () => setWriting(false) : undefined} />
          )}
          <TestList key={`list/${chosen.key}`} projectKey={projectKey} server={chosen.key} environment={env} model={modelKey}
            down={isDown(chosen.environments.find((e) => e.environment === env))} tab={tab} setTab={(kind) => { setTab(kind); rememberKind(projectKey, kind); }}
            initial={suite.data?.server === chosen.key ? suite.data : undefined} saved={params.get("test")} />
          <p className={styles.links}>
            <Link to={`${base}/coverage?server=${encodeURIComponent(chosen.key)}`}>{t("tests.toCoverage")}</Link>
            {secondPerson && <Link to={`${base}/work`}>{t("projectNav.work")}</Link>}
          </p>
        </div>
      )}
    </>
  );
}

/** "Write tests with AI": plain-language intent → a generation on the server's pool → drafts to try and review. */
function Generate({ projectKey, server, environment, model, open, onClose, onWritten }: {
  projectKey: string; server: string; environment: string; model: string;
  /** The form is asked for (or there is no test yet); a request going on, or its outcome, shows either way. */
  open: boolean;
  onClose: (() => void) | undefined;
  /** The tests asked for here are written: the list shows their kind. */
  onWritten: (kind: Kind) => void;
}) {
  const { t, locale } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const queryClient = useQueryClient();
  const [intent, setIntent] = useState("");
  const [count, setCount] = useState("5");
  // Which kind is written is chosen, and said everywhere after. Without a model only tool tests can be written.
  const [wanted, setWanted] = useState<Writes | null>(null);
  const writes: Writes = model ? (wanted ?? "assistant") : "tool";
  // The request is remembered per server, so a reload neither loses the work going on nor its outcome: it stays until the person closes it or asks for new tests.
  const remembered = `sentinel.generation.${projectKey}.${server}`;
  const [id, setIdState] = useState<string | null>(() => globalThis.localStorage?.getItem(remembered) ?? null);
  const setId = (next: string | null) => {
    setIdState(next);
    if (next) globalThis.localStorage?.setItem(remembered, next);
    else globalThis.localStorage?.removeItem(remembered);
  };
  const start = useMutation({
    mutationFn: () =>
      unwrap(client.POST("/api/v1/projects/{projectKey}/generation-requests", {
        params: { path: { projectKey } },
        body: {
          server, environment, tools: null, types: null, count: Math.min(20, Math.max(1, Number(count) || 5)),
          model: writes === "tool" ? null : model, requirements: writes === "tool" ? null : intent.trim() || null,
          deterministicOnly: writes === "tool", assistantOnly: writes === "assistant",
          language: locale,   // the drafts are written in the language the person works in
        },
      })),
    onSuccess: (g) => setId(g.id),
  });
  // A request still going on for this server is taken up again after a reload, instead of being lost.
  const pending = useQuery({
    queryKey: ["generation-requests", projectKey],
    enabled: id === null,
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/generation-requests", { params: { path: { projectKey }, query: { limit: 10 } } })),
  });
  const going = (pending.data ?? []).find((g) => g.server === server && g.template.startsWith("scenario-gen") && (g.status === "pending" || g.status === "running"));
  // One the person closed is not taken up again from a list fetched before it ended.
  const [closed, setClosed] = useState<string | null>(null);
  useEffect(() => {
    if (id !== null || !going || going.id === closed) return;
    setIdState(going.id);
    globalThis.localStorage?.setItem(remembered, going.id);
  }, [id, going, remembered, closed]);
  // A failed connection (the platform restarting, the network) is not the end of the work: it goes on on the worker,
  // so the page keeps asking.
  const refused = (e: unknown) => e instanceof ApiError && e.status < 500;
  const generation = useQuery({
    queryKey: ["generation", projectKey, id],
    enabled: id !== null,
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/generation-requests/{id}", { params: { path: { projectKey, id: id! } } })),
    retry: (count, e) => !refused(e) && count < 1000,
    retryDelay: 3000,
    refetchInterval: (q) => (refused(q.state.error) || (q.state.data && ["completed", "failed"].includes(q.state.data.status)) ? false : 1500),
  });
  const now = useNow(id !== null && !!generation.data && !["completed", "failed"].includes(generation.data.status));
  const elapsed = generation.data ? Math.max(0, Math.round((now - Date.parse(generation.data.createdUtc)) / 1000)) : 0;
  const clock = `${Math.floor(elapsed / 60)}:${String(elapsed % 60).padStart(2, "0")}`;
  const done = generation.data?.status === "completed";
  useEffect(() => {
    if (done) void queryClient.invalidateQueries({ queryKey: ["scenarios", projectKey] });
  }, [done, projectKey, queryClient]);
  // What was asked for, from the request itself: the form may say something else by now, or be closed.
  const p = generation.data?.parameters;
  const writing: Writes = p ? (p.assistantOnly ? "assistant" : p.deterministicOnly ? "tool" : "both") : writes;
  // Seen going on and now done: the list turns to what was written. An outcome read after a reload turns nothing.
  const followed = useRef(false);
  const status = generation.data?.status;
  useEffect(() => {
    if (status === "pending" || status === "running") followed.current = true;
    if (status !== "completed" || !followed.current) return;
    followed.current = false;
    if (generation.data!.scenarios.length > 0) onWritten(generation.data!.scenarios.some((s) => s.category === "agentic") ? "assistant" : "tool");
  }, [status, generation.data, onWritten]);
  if (!open && id === null) return null;
  const running = start.isPending || (id !== null && !generation.data && !refused(generation.error)) || (id !== null && generation.data && !["completed", "failed"].includes(generation.data.status));
  const reconnecting = id !== null && generation.failureCount > 0 && !refused(generation.error);
  return (
    <Section first title={t("tests.generate")} description={t("tests.generateIntro")} id="tests-generate">
      <Panel as="div">
      {open && !running && <form className={styles.form} aria-label={t("tests.generate")} onSubmit={(e) => { e.preventDefault(); setId(null); start.mutate(); }}>
        <Field label={t("tests.writes")} hint={model ? undefined : t("tests.writes.needsModel")}>
          <RadioGroup value={writes} onChange={(_, d) => setWanted(d.value as Writes)}>
            {(["assistant", "tool", "both"] as const).map((w) => (
              <Radio key={w} value={w} disabled={!model && w !== "tool"}
                label={<><strong>{t(`tests.writes.${w}`)}</strong><br /><span className={styles.hint}>{t(`tests.writes.${w}Text`)}</span></>} />
            ))}
          </RadioGroup>
        </Field>
        {writes !== "tool" && (
          <Field label={t("tests.intent")} hint={t("tests.intentHint")}>
            <Textarea value={intent} rows={4} placeholder={t("tests.intentPlaceholder")} onChange={(_, d) => setIntent(d.value)} />
          </Field>
        )}
        <div className={styles.row}>
          {writes !== "tool" && (
            <Field label={t("tests.count")}>
              <Input type="number" min={1} max={20} value={count} onChange={(_, d) => setCount(d.value)} />
            </Field>
          )}
          <Button type="submit" appearance="primary" disabled={!!running}>
            {t(`tests.writeButton.${writes}`)}
          </Button>
          {onClose && <Button onClick={onClose}>{t("common.cancel")}</Button>}
        </div>
      </form>}
      {running && (
        <div className={styles.progress} role="status" aria-live="polite">
          <div className={styles.progressHead}>
            <Spinner size="tiny" />
            {t(`tests.writing.${writing}`)}
            {generation.data && <span className={styles.progressClock}>{clock}</span>}
          </div>
          <ol className={styles.progressSteps}>
            {(["sent", "queued", "writing"] as const).map((step, i) => {
              const at = generation.data?.status === "running" ? 2 : generation.data?.status === "pending" ? 1 : 0;
              return (
                <li key={step} className={mergeClasses(styles.step, i === at && styles.stepNow, i < at && styles.stepDone)}>
                  <span className={mergeClasses(styles.stepMark, i < at && styles.stepMarkDone)} aria-hidden="true">
                    {i < at ? <Checkmark16Filled /> : i + 1}
                  </span>
                  {t(step === "writing" && writing === "tool" ? "tests.step.writingTool" : `tests.step.${step}`)}
                </li>
              );
            })}
          </ol>
          <p className={styles.progressNote}>{writing !== "tool" ? t("tests.generatingHint") : t("tests.generatingNoModel")} {t("tests.generatingLeave")}</p>
        </div>
      )}
      {reconnecting && <p className={styles.hint} role="status">{t("tests.stage.reconnecting")}</p>}
      <WorkerWait waiting={id !== null && generation.data?.status === "pending"} onGiveUp={() => setId(null)} environment={{ projectKey, serverKey: server, environmentKey: environment }} />
      {start.isError && <ErrorMessage error={start.error} />}
      {generation.isError && refused(generation.error) && <ErrorMessage error={generation.error} />}
      {(done || generation.data?.status === "failed") && generation.data && (
        <div className={styles.outcome}>
          {done ? <GenerationOutcome generation={generation.data} writes={writing} /> : <ErrorMessage error={new Error(generation.data.error ?? "")} />}
          <Button appearance="subtle" icon={<Dismiss16Regular />} aria-label={t("tests.closeOutcome")} title={t("tests.closeOutcome")} onClick={() => {
            setClosed(id);
            setId(null);
          }} />
        </div>
      )}
      </Panel>
    </Section>
  );
}

/** The time now, every second while `ticking`: for a clock of how long something has been going on. */
function useNow(ticking: boolean) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!ticking) return;
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, [ticking]);
  return now;
}

/** Says before a run that tools are blocked for tests here: tests calling them cannot be evaluated until a person decides. */
function BlockedTools({ projectKey, server, environment }: { projectKey: string; server: string; environment: string }) {
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const policies = useQuery({
    queryKey: ["tool-policies", projectKey, server, environment],
    queryFn: () =>
      unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/tool-policies", {
        params: { path: { projectKey, serverKey: server, environmentKey: environment } },
      })),
  });
  const blocked = (policies.data ?? []).filter((p) => p.action === "block").map((p) => p.toolName);
  if (blocked.length === 0) return null;
  const text = (
    <>
      {t("tests.blockedTools", { count: String(blocked.length), names: blocked.slice(0, 4).join(", ") + (blocked.length > 4 ? ", …" : "") })}{" "}
      <Link to={`/projects/${encodeURIComponent(projectKey)}/servers?server=${encodeURIComponent(server)}`}>{t("tests.toAllow")}</Link>
    </>
  );
  // With no tool allowed nothing can be tested: a warning. With some allowed it is often what was decided: a note.
  // A run whose tests need a blocked tool still asks first (RunWarning).
  return blocked.length < policies.data!.length ? <p className={styles.hint}>{text}</p> : (
    <MessageBar intent="warning" layout="multiline"><MessageBarBody>{text}</MessageBarBody></MessageBar>
  );
}

/** What a request writes: assistant tests by the model, tool tests from the tools' parameters, or both. */
type Writes = "assistant" | "tool" | "both";
type GenerationData = Schemas["GenerationRequestDto"];

/**
 * What a generation produced, in two kinds: assistant tests the model wrote (they run against a model) and tool tests
 * computed from the tools' parameters (they call a tool directly; no model). When the model's drafts were all dropped,
 * says why in plain words: usually tool names that the server does not have.
 */
function GenerationOutcome({ generation, writes }: { generation: GenerationData; writes: Writes }) {
  const { t } = useI18n();
  const assistant = generation.scenarios.filter((s) => s.category === "agentic").length;
  const tool = generation.scenarios.length - assistant;
  const all = generation.result?.discarded ?? [];
  // "duplicate of" is not a failure: the test is already there and was not added a second time.
  const duplicates = all.filter((d) => /: duplicate of /.test(d)).length;
  const discarded = all.filter((d) => !/: duplicate of /.test(d));
  const invented = [...new Set(discarded.flatMap((d) => [...d.matchAll(/unknown tool '([^']+)'/g)].map((m) => m[1]!)))];
  const modelFailed = writes !== "tool" && assistant === 0;
  return (
    <MessageBar intent={(generation.scenarios.length === 0 && duplicates === 0) || modelFailed ? "warning" : "success"} layout="multiline">
      <MessageBarBody>
        {generation.scenarios.length > 0
          ? assistant > 0 && tool > 0
            ? t("tests.generatedSplit", { assistant: String(assistant), tool: String(tool) })
            : t(assistant > 0 ? "tests.wrote.assistant" : "tests.wrote.tool", { count: String(generation.scenarios.length) })
          : duplicates > 0 ? t("tests.nothingNew") : t("tests.generatedNone")}
        {duplicates > 0 && ` ${t("tests.alreadyThere", { count: String(duplicates) })}`}
        {modelFailed && (
          <>
            {" "}
            {t("tests.modelWroteNone")}{" "}
            {invented.length > 0
              ? t("tests.modelInventedTools", { names: invented.slice(0, 5).join(", ") })
              : discarded.length > 0 ? t("tests.discarded", { count: String(discarded.length) }) : t("tests.modelEmpty")}
          </>
        )}
        {!modelFailed && discarded.length > 0 && ` ${t("tests.discarded", { count: String(discarded.length) })}`}
      </MessageBarBody>
    </MessageBar>
  );
}

const PICKED_SHOWN = 6;

/** The server's tests with their state; the chosen ones run at once, on the chosen environment. */
function TestList({ projectKey, server, environment, model, down, tab, setTab, initial, saved }: {
  projectKey: string; server: string; environment: string; model: string;
  /** The server does not answer now: nothing can run. */
  down: boolean;
  /** The tab chosen in this visit; without one, the one last looked at. */
  tab: Kind | null;
  setTab: (kind: Kind) => void;
  /** The key of a test just saved elsewhere, which a link here leads to. */
  saved: string | null;
  /** A saved selection to start with. */
  initial?: Schemas["SuiteDto"] | undefined;
}) {
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const navigate = useNavigate();
  const me = useMe().data;
  const scenarios = useQuery({
    queryKey: ["scenarios", projectKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/scenarios", { params: { path: { projectKey } } })),
  });
  // The newest first: the test someone looks for is mostly the one just written or changed.
  const everything = useMemo(() => (scenarios.data ?? []).filter((s) => s.server === server)
    .sort((a, b) => (b.currentCreatedUtc ?? "").localeCompare(a.currentCreatedUtc ?? "")), [scenarios.data, server]);
  const mine = useMemo(() => everything.filter((s) => s.status !== "deprecated"), [everything]);
  const retired = everything.length - mine.length;
  const [picked, setPicked] = useState<Set<string>>(() => new Set(initial?.entries.map((e) => e.scenario)));
  // The saved selection the ticks came from: run unchanged, it runs as that selection, so its result keeps naming it.
  const [suite, setSuite] = useState(initial);
  const [deleting, setDeleting] = useState<{ key: string; title: string } | null>(null);
  const mayDelete = hasProject(me, projectKey, "scenarios.deprecate");
  const [open, setOpen] = useState<string | null>(null);   // the one test whose content is shown in the list
  const justSaved = mine.find((s) => s.key === saved);
  const [stateFilter, setStateFilter] = useState("");
  const f = useFormat();
  const typeName = (type: string) => {
    const text = t(`scenario.type.${type}` as MessageKey);
    return text === `scenario.type.${type}` ? type : text.charAt(0).toLocaleUpperCase() + text.slice(1);
  };
  const present = kinds.filter((k) => mine.some((s) => kindOf(s) === k));
  const last = rememberedKind(projectKey);
  const shown = tab && present.includes(tab) ? tab : justSaved ? kindOf(justSaved) : last && present.includes(last) ? last : (present[0] ?? null);
  const chosen = mine.filter((s) => picked.has(s.key));
  const asSuite = suite && suite.entries.length === chosen.length && suite.entries.every((e) => picked.has(e.scenario)) ? suite : undefined;
  const needsModel = chosen.some((s) => s.category === "agentic");
  // What the chosen tests would use, before anything runs: the platform's own estimate of exactly this run, which creates nothing.
  const estimate = useQuery({
    queryKey: ["tests-estimate", projectKey, server, environment, needsModel ? model : "", chosen.map((s) => `${s.key}@${s.currentVersion}`).join(",")],
    queryFn: async () => {
      const versions = await loadVersions(client, projectKey, chosen.map((s) => ({ scenario: s.key, version: s.currentVersion })));
      return unwrap(client.POST("/api/v1/projects/{projectKey}/executions/estimate", {
        params: { path: { projectKey } },
        body: { server, environment, scenarios: versions.map((v) => JSON.stringify(v.content)), models: needsModel && model ? [model] : null, agentProfile: null, trials: null, trigger: "ui", ciContext: null },
      }));
    },
    enabled: chosen.length > 0 && !!environment && (!needsModel || !!model),
    retry: false,
  });
  const columns: Column<(typeof mine)[number]>[] = [
    {
      key: "pick",
      header: t("tests.col.pick"),
      width: "4rem",
      cell: (s) => (
        <Checkbox aria-label={t("tests.pick", { title: s.title })} checked={picked.has(s.key)}
          onChange={(_, d) => setPicked((p) => { const n = new Set(p); if (d.checked) n.add(s.key); else n.delete(s.key); return n; })} />
      ),
    },
    { key: "title", header: t("tests.col.test"), sort: (s) => s.title, wrap: true, cell: (s) => (
      <>
        <Link to={`${base}/scenarios/${encodeURIComponent(s.key)}`}>{s.title}</Link>
        {s === justSaved && <> <Chip tone="info">{t("tests.justSaved")}</Chip></>}
      </>
    ) },
    // What the test checks, in words (the titles alone did not say it).
    { key: "checks", header: t("tests.col.checks"), sort: (s) => s.type, wrap: true, cell: (s) => typeName(s.type) },
    {
      key: "state",
      header: t("tests.col.state"),
      sort: (s) => (approved(s) ? 0 : 1),
      // What runs from this page is the current version: "approved" only when that is the approved one.
      cell: (s) => (
        <Chip tone={approved(s) ? "good" : "warn"}>{t(`tests.state.${stateOf(s)}` as MessageKey)}</Chip>
      ),
    },
    {
      key: "peek",
      header: t("tests.col.content"),
      cell: (s) => (
        <span className={styles.rowActions}>
          <Button size="small" appearance="subtle" aria-label={t("tests.peekOf", { title: s.title })} onClick={() => setOpen(s.key)}>
            {t("tests.peek")}
          </Button>
          {mayDelete && (
            <Button size="small" appearance="subtle" icon={<Delete16Regular />} title={t("tests.delete")} aria-label={t("tests.deleteOf", { title: s.title })}
              onClick={() => setDeleting({ key: s.key, title: s.title })} />
          )}
        </span>
      ),
    },
  ];
  const opened = mine.find((s) => s.key === open);
  // Approving removes the button that had the focus, and the drawer hears Escape only while the focus is inside it.
  useEffect(() => {
    if (!open) return;
    const close = (e: KeyboardEvent) => { if (e.key === "Escape" && document.activeElement === document.body) setOpen(null); };
    document.addEventListener("keydown", close);
    return () => document.removeEventListener("keydown", close);
  }, [open]);
  // Asked before a run of which some tests would give no result; holds what was read, so "run anyway" sends exactly that.
  const [warning, setWarning] = useState<{ check: RunCheck; contents: string[] } | null>(null);
  const run = useMutation({
    mutationFn: async (confirmed: string[] | null) => {
      let contents = confirmed;
      if (!contents) {
        const examined = await examineRun(client, projectKey, server, environment, chosen.map((s) => ({ scenario: s.key, version: s.currentVersion })));
        contents = examined.versions.map((v) => JSON.stringify(v.content));
        if (examined.check.silent > 0) {
          setWarning({ check: examined.check, contents });
          return null;
        }
      }
      return startRun(client, projectKey, server, environment, contents, needsModel ? model : "", asSuite?.key);
    },
    onSuccess: (e) => {
      if (e) navigate(`/projects/${encodeURIComponent(projectKey)}/executions/${e.id}`);
    },
  });
  const base = `/projects/${encodeURIComponent(projectKey)}`;
  // A test just saved, that a link leads to, stands first and says so.
  const inTab = mine.filter((s) => kindOf(s) === shown).sort((a, b) => Number(b === justSaved) - Number(a === justSaved));
  const rows = stateFilter === "deprecated" ? everything.filter((s) => s.status === "deprecated") : stateFilter ? inTab.filter((s) => stateOf(s) === stateFilter) : inTab;
  const states = [...new Set(inTab.map(stateOf))];
  return (
    <Section first id="tests-list">
      {scenarios.isPending ? <LoadingState /> : everything.length === 0 ? <EmptyState compact title={t("tests.none")} /> : (
        <>
          {/* One tab per kind of test (the groups one under the other were confusing). */}
          {present.length > 1 && (
            <TabList selectedValue={shown} onTabSelect={(_, d) => { setTab(d.value as Kind); setStateFilter(""); }} aria-label={t("tests.kinds")}>
              {present.map((kind) => (
                <Tab key={kind} value={kind}>
                  {t(`tests.group.${kind}` as MessageKey)} ({mine.filter((s) => kindOf(s) === kind).length})
                </Tab>
              ))}
            </TabList>
          )}
          {shown && <p className={styles.hint}>{t(`tests.group.${shown}Text` as MessageKey)} {t("tests.approvedCount", { approved: String(inTab.filter(approved).length), total: String(inTab.length) })}</p>}
          {/* What to do with the ticked tests stands above the list: below a page of 20 rows nobody saw it. */}
          <div className={styles.toolbar}>
            {hasProject(me, projectKey, "executions.run") && (
              <Button appearance="primary" icon={<Play16Regular />} disabled={chosen.length === 0 || !environment || down || run.isPending || (needsModel && !model)} onClick={() => run.mutate(null)}>
                {run.isPending ? t("tests.running") : t("tests.runPicked", { count: String(chosen.length) })}
              </Button>
            )}
            <Button onClick={() => setPicked((p) => new Set([...p, ...inTab.map((s) => s.key)]))}>
              {t(present.length > 1 ? "tests.pickAllOf" : "tests.pickAll", { kind: shown ? t(`tests.group.${shown}` as MessageKey) : "" })}
            </Button>
            {picked.size > 0 && <Button appearance="subtle" onClick={() => setPicked(new Set())}>{t("tests.pickNone")}</Button>}
            <SavedSelections projectKey={projectKey} server={server} chosen={chosen.map((s) => s.key)}
              onPick={(x) => { setSuite(x); setPicked(new Set(x.entries.map((e) => e.scenario))); }} />
          </div>
          {chosen.length > 0 && down && <p role="status">{t("run.one.down")}</p>}
          {needsModel && !model && <p>{t("tests.runNeedsModel")}</p>}
          {chosen.length > 1 && (
            <div className={styles.picked} role="group" aria-label={t("tests.picked")}>
              {kinds.filter((k) => chosen.some((s) => kindOf(s) === k)).map((k) => {
                const those = chosen.filter((s) => kindOf(s) === k);
                return (
                  <div key={k} className={styles.pickedKind}>
                    <span className={styles.pickedLabel}>{t(`tests.group.${k}` as MessageKey)} ({those.length})</span>
                    {those.slice(0, PICKED_SHOWN).map((s) => (
                      <Button key={s.key} size="small" className={styles.pickedName} icon={<Dismiss16Regular />} iconPosition="after" title={s.title}
                        aria-label={t("tests.unpick", { title: s.title })} onClick={() => setPicked((p) => { const n = new Set(p); n.delete(s.key); return n; })}>
                        <span className={styles.pickedText}>{s.title}</span>
                      </Button>
                    ))}
                    {those.length > PICKED_SHOWN && <span className={styles.hint}>{t("tests.pickedMore", { count: those.length - PICKED_SHOWN })}</span>}
                    <Button size="small" appearance="subtle" onClick={() => setPicked((p) => new Set([...p].filter((key) => !those.some((s) => s.key === key))))}>
                      {t("tests.unpickKind")}
                    </Button>
                  </div>
                );
              })}
            </div>
          )}
          {chosen.length > 0 && (
            <p className={styles.hint} role="status">
              {estimate.data
                ? `${t("tests.estimate", { runs: f.number(estimate.data.items), tokens: f.number(estimate.data.inputTokens + estimate.data.outputTokens), input: f.number(estimate.data.inputTokens), output: f.number(estimate.data.outputTokens) })} ${
                    estimate.data.agenticItems === 0 ? t("tests.estimateNoModel") : estimate.data.cost == null ? t("estimate.noCost") : t("estimate.cost", { cost: estimate.data.cost, currency: estimate.data.currency })}`
                : estimate.isError ? t("tests.estimateFailed") : estimate.isFetching ? t("tests.estimating") : ""}
            </p>
          )}
          {run.isError && <ErrorMessage error={run.error} />}
          <DataTable rows={rows} columns={columns} rowKey={(s) => s.key} label={shown ? t(`tests.group.${shown}` as MessageKey) : t("tests.list")} pageSize={20}
            search={(s) => `${s.title} ${s.key} ${typeName(s.type)} ${s.tags.join(" ")} ${s.author?.displayName ?? ""}`} searchLabel={t("tests.find")}
            filters={
              <Select size="small" aria-label={t("tests.stateFilter")} value={stateFilter} onChange={(_, d) => setStateFilter(d.value)}>
                <option value="">{t("tests.stateAll")}</option>
                {["approved", "approvedNewer", "draft", "in-review", "rejected"].filter((v) => states.includes(v) || v === stateFilter).map((v) => (
                  <option key={v} value={v}>{t(`tests.state.${v}` as MessageKey)}</option>
                ))}
                {retired > 0 && <option value="deprecated">{t("tests.state.deprecated", { count: retired })}</option>}
              </Select>
            } />
          {/* A test's details open beside the list, not at the bottom of the page. */}
          <OverlayDrawer position="end" size="medium" open={!!opened} onOpenChange={(_, d) => !d.open && setOpen(null)}>
            {opened && (
              <>
                <DrawerHeader>
                  <DrawerHeaderTitle action={<Button appearance="subtle" aria-label={t("tests.peekHide")} icon={<Dismiss24Regular />} onClick={() => setOpen(null)} />}>
                    {opened.title}
                  </DrawerHeaderTitle>
                </DrawerHeader>
                <DrawerBody>
                  <Peek projectKey={projectKey} scenarioKey={opened.key} number={opened.currentVersion} active={opened.status === "active"} server={server} environment={environment} model={model} />
                </DrawerBody>
              </>
            )}
          </OverlayDrawer>
          <DeleteTest projectKey={projectKey} test={deleting} onClose={() => setDeleting(null)}
            onDeleted={(key) => setPicked((p) => { const n = new Set(p); n.delete(key); return n; })} />
          <RunWarning
            check={warning?.check ?? null}
            projectKey={projectKey}
            environment={environment}
            onCancel={() => setWarning(null)}
            onRun={() => {
              const contents = warning!.contents;
              setWarning(null);
              run.mutate(contents);
            }}
          />
        </>
      )}
    </Section>
  );
}

const approved = (s: { approvedVersion?: number | null; currentVersion: number }) => !!s.approvedVersion && s.approvedVersion === s.currentVersion;
/** What runs from the list is the current version: "approved" only when that is the approved one. */
const stateOf = (s: { approvedVersion?: number | null; currentVersion: number; currentState: string }) =>
  s.approvedVersion ? (approved(s) ? "approved" : "approvedNewer") : s.currentState;

/**
 * A test read where it is listed: what it does, what the user says and what is expected, with the way to confirm or
 * approve it — "the AI writes the test cases, I look once and approve" without leaving the
 * list for each test.
 */
function Peek({ projectKey, scenarioKey, number, active, server, environment, model }: { projectKey: string; scenarioKey: string; number: number; active: boolean; server: string; environment: string; model: string }) {
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const queryClient = useQueryClient();
  const notify = useNotify();
  const me = useMe().data;
  const secondPerson = useSecondPersonNeeded();
  const version = useVersion(projectKey, scenarioKey, number);
  const path = { projectKey, scenarioKey };
  const refresh = () => queryClient.invalidateQueries({ predicate: (q) => q.queryKey[1] === projectKey });
  const confirm = useMutation({
    mutationFn: (which: string | "all") =>
      unwrap(client.PUT("/api/v1/projects/{projectKey}/scenarios/{scenarioKey}/draft", {
        params: { path }, headers: { "If-Match": version.data!.etag },
        body: { content: JSON.stringify(confirmAssertions(version.data!.content as Content, which === "all" ? "all" : new Set([which]))) },
      })),
    onSuccess: () => {
      notify(t("scenario.confirmedNow"));
      return refresh();
    },
  });
  const approve = useMutation({
    mutationFn: () => approveNow(client, projectKey, scenarioKey, version.data!),
    onSuccess: () => {
      notify(t("scenario.approvedNow"));
      return refresh();
    },
  });
  if (version.isPending) return <LoadingState rows={3} />;
  if (version.isError) return <ErrorMessage error={version.error} />;
  const v = version.data;
  const content = v.content as Content;
  const mayEdit = active && v.state === "draft" && hasProject(me, projectKey, "scenarios.edit");
  const mayApproveNow = active && !secondPerson && (v.state === "draft" || v.state === "in-review")
    && hasProject(me, projectKey, "scenarios.approve") && (v.state === "in-review" || hasProject(me, projectKey, "scenarios.submit"));
  const unconfirmed = assertions(content).some((a) => a.confirmed === false);
  return (
    <div className={styles.peek}>
      <BusinessView content={content} level={4} onConfirm={mayEdit ? (which) => confirm.mutate(which) : undefined}
        confirming={confirm.isPending || approve.isPending} onApprove={mayApproveNow ? () => approve.mutate() : undefined} />
      <div className={styles.row}>
        {/* With unconfirmed expectations the button is beside them (in the box above); without, it is here. */}
        {mayApproveNow && !(mayEdit && unconfirmed) && (
          <Button appearance="primary" size="small" disabled={approve.isPending} onClick={() => approve.mutate()}>{t("scenario.approveNow")}</Button>
        )}
        {active && <RunTest projectKey={projectKey} server={server} scenario={scenarioKey} version={v.number} assistant={v.category === "agentic"} primary={!mayApproveNow} environment={environment} model={model} />}
        <Link to={`/projects/${encodeURIComponent(projectKey)}/scenarios/${encodeURIComponent(scenarioKey)}`}>{t("tests.openTest")}</Link>
      </div>
      {confirm.isError && <ErrorMessage error={confirm.error} />}
      {approve.isError && <ErrorMessage error={approve.error} />}
    </div>
  );
}
