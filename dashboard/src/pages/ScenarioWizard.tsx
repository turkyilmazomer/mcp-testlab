import {
  Button, Checkbox, Field, Input, MessageBar, MessageBarBody, Radio, RadioGroup, Select, Textarea, makeStyles, tokens,
} from "@fluentui/react-components";
import { Add16Regular, Delete16Regular } from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useMemo, useState } from "react";
import { Link, useNavigate, useParams, useSearchParams } from "react-router";
import { unwrap, useClient } from "../api";
import { useI18n } from "../i18n";
import { useSecondPersonNeeded } from "../installation";
import { approveNow } from "../scenarios/approve";
import type { MessageKey } from "../messages";
import { autoType, build, emptyWizard, fields, scenarioTypes, suggestKey, type Field as SchemaField, type Problem, type WizardState } from "../scenarios/build";
import { pretty } from "../scenarios/content";
import { EmptyState, ErrorMessage, LoadingState, PageHeader, Panel, Section, StatusDot, useNotify, type Tone } from "../ui";
import { BusinessView, CodeBlock } from "./ScenarioDetail";

const useStyles = makeStyles({
  layout: {
    display: "grid",
    gap: tokens.spacingHorizontalXL,
    gridTemplateColumns: "minmax(0, 1fr) minmax(16rem, 20rem)",
    alignItems: "start",
    "@media (max-width: 1100px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  main: { minWidth: 0, maxWidth: "64rem" },
  side: { position: "sticky", top: tokens.spacingVerticalL, minWidth: 0, "@media (max-width: 1100px)": { position: "static" } },
  form: { display: "grid", gap: tokens.spacingVerticalM, minWidth: 0 },
  grid: { display: "grid", gap: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`, gridTemplateColumns: "repeat(auto-fill, minmax(min(14rem, 100%), 1fr))", alignItems: "start" },
  wide: { gridColumn: "1 / -1" },
  key: { fontFamily: tokens.fontFamilyMonospace },
  hint: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  options: { display: "flex", gap: `0 ${tokens.spacingHorizontalL}`, flexWrap: "wrap" },
  toolName: { fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200, fontWeight: tokens.fontWeightMedium },
  toolText: { color: tokens.colorNeutralForeground2, fontSize: tokens.fontSizeBase200 },
  fieldset: {
    margin: 0,
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalL} ${tokens.spacingVerticalM}`,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusLarge,
    backgroundColor: tokens.colorNeutralBackground1,
    display: "grid",
    gap: tokens.spacingVerticalS,
    minWidth: 0,
  },
  legend: { paddingInline: tokens.spacingHorizontalXS, fontWeight: tokens.fontWeightSemibold, fontSize: tokens.fontSizeBase300 },
  innerFieldset: { margin: 0, padding: 0, border: "none", display: "flex", flexWrap: "wrap", gap: `0 ${tokens.spacingHorizontalM}`, minWidth: 0 },
  innerLegend: { padding: 0, marginBlockEnd: tokens.spacingVerticalXXS, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  mono: { fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200 },
  criterionHead: { display: "flex", alignItems: "center", justifyContent: "space-between", gap: tokens.spacingHorizontalS },
  criterionTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  policies: { listStyleType: "none", margin: 0, padding: 0, display: "grid", gap: tokens.spacingVerticalXS },
  policy: { display: "flex", alignItems: "baseline", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  warning: { color: tokens.colorPaletteMarigoldForeground1, fontWeight: tokens.fontWeightSemibold },
  sideTitle: { margin: 0, fontSize: tokens.fontSizeBase400, fontWeight: tokens.fontWeightSemibold },
  steps: { listStyleType: "none", margin: 0, padding: 0, display: "grid" },
  step: {
    display: "flex",
    alignItems: "center",
    justifyContent: "space-between",
    gap: tokens.spacingHorizontalS,
    paddingBlock: "5px",
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    ":first-child": { borderTop: "none" },
    fontSize: tokens.fontSizeBase200,
  },
  stepLink: { color: tokens.colorNeutralForeground1, textDecoration: "none", ":hover": { textDecoration: "underline" } },
  problems: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL },
  buttons: { display: "grid", gap: tokens.spacingVerticalS },
  preview: { display: "grid", gap: tokens.spacingVerticalM, minWidth: 0 },
  stack: { display: "grid", gap: tokens.spacingVerticalM, minWidth: 0 },
  more: { color: tokens.colorBrandForeground1, cursor: "pointer" },
  remove: { justifySelf: "start" },
  chosen: { listStyleType: "none", margin: 0, padding: 0, display: "grid", gap: tokens.spacingVerticalXS },
  chosenItem: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalM, flexWrap: "wrap" },
  advanced: {
    marginBlockStart: tokens.spacingVerticalXXL,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusLarge,
    padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`,
  },
  advancedSummary: { cursor: "pointer", fontSize: tokens.fontSizeBase400, fontWeight: tokens.fontWeightSemibold },
  advancedBody: { display: "grid", gap: tokens.spacingVerticalL, marginBlockStart: tokens.spacingVerticalM, minWidth: 0 },
  subTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  subHead: { display: "flex", alignItems: "center", justifyContent: "space-between", gap: tokens.spacingHorizontalM, flexWrap: "wrap" },
});

type Tool = { name: string; description?: string; inputSchema?: unknown };
type Step = "context" | "input" | "behaviour" | "advanced";

/** Which step of the form a problem belongs to, so the outline can point at it. */
const problemStep: Record<string, Step> = {
  "wizard.problem.server": "context",
  "wizard.problem.key": "advanced",
  "wizard.problem.title": "context",
  "wizard.problem.prompt": "input",
  "wizard.problem.noExpectation": "behaviour",
  "wizard.problem.noToolConflict": "behaviour",
  "wizard.problem.bothWays": "behaviour",
  "wizard.problem.value": "behaviour",
  "wizard.problem.criterionText": "advanced",
  "wizard.problem.criterionLink": "advanced",
};
const stepList: Step[] = ["context", "input", "behaviour", "advanced"];

/** A tool in a list to choose from: its name and the start of what it does. */
const brief = (tool: Tool) => {
  const text = (tool.description ?? "").replace(/\s+/g, " ").trim();
  if (!text) return tool.name;
  const first = text.split(/(?<=[.!?])\s/)[0]!;
  return `${tool.name} — ${first.length > 70 ? first.slice(0, 69).trimEnd() + "…" : first}`;
};

/**
 * The Scenario Wizard (USER-WORKFLOWS §3.2): a guided, form-based agentic scenario for testers — the expected tools come
 * from the server's discovered catalog with their descriptions, expected values from each tool's input schema. The
 * result is an ordinary draft the platform validates with the engine's loader; a person wrote every expectation.
 *
 * Three questions carry a test: which server, what the user says, what the assistant should do. Everything else is
 * under "Other settings". A tool is chosen from a list and then stands with its description and its values; a tool
 * that is expected is not offered as forbidden and the other way round, so the two cannot be said of one tool
 * (a table of every tool with a "should use" and a "must not use" box each let both be
 * ticked, and the page was "too complicated to understand").
 */
export function ScenarioWizardPage() {
  const { projectKey = "" } = useParams();
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const navigate = useNavigate();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [params] = useSearchParams();
  const [state, setState] = useState<WizardState>(() => ({ ...emptyWizard, server: params.get("server") ?? "" }));   // from a server's tests: that server
  const dataset = params.get("dataset");   // from a test set: the approved test is added to it
  // What is missing is said once somebody tries to save, not on a form nobody has touched yet.
  const [tried, setTried] = useState(false);
  const [keyEdited, setKeyEdited] = useState(false);
  // The kind of test follows from the answers (no tool, one tool, several) until a person chooses one.
  const [typeChosen, setTypeChosen] = useState(false);
  const [advancedOpen, setAdvancedOpen] = useState(false);
  const [environment, setEnvironment] = useState("");
  const set = (patch: Partial<WizardState>) =>
    setState((s) => {
      const next = { ...s, ...patch };
      if (!keyEdited && ("title" in patch || "server" in patch) && next.server) next.key = suggestKey(next.server, next.title);
      if (!typeChosen && !("type" in patch)) next.type = autoType(next);
      return next;
    });
  const project = { projectKey };
  const testsHref = `/projects/${encodeURIComponent(projectKey)}/tests`;

  const servers = useQuery({ queryKey: ["servers", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers", { params: { path: project } })) });
  // The server's catalog: its latest completed discovery's snapshot.
  const catalog = useQuery({
    queryKey: ["wizard-catalog", projectKey, state.server],
    enabled: !!state.server,
    queryFn: async () => {
      const path = { projectKey, serverKey: state.server };
      const discoveries = await unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/discoveries", { params: { path, query: { limit: 20 } } }));
      const latest = discoveries.find((d) => d.status === "completed" && d.snapshot);
      if (!latest?.snapshot) return null;
      const snapshot = await unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/catalog-snapshots/{snapshotId}", {
        params: { path: { ...path, snapshotId: latest.snapshot.id } },
      }));
      return snapshot.tools as unknown as Tool[];
    },
  });
  const policies = useQuery({
    queryKey: ["wizard-policies", projectKey, state.server, environment],
    enabled: !!state.server && !!environment,
    queryFn: () =>
      unwrap(client.GET("/api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/tool-policies", {
        params: { path: { projectKey, serverKey: state.server, environmentKey: environment } },
      })),
  });

  const tools = catalog.data ?? [];
  const schemas = useMemo(() => Object.fromEntries(tools.map((tool) => [tool.name, fields(tool.inputSchema)])), [tools]);
  const built = build(state, schemas);
  const document = built.document;
  // A key nobody typed comes from the server and the title: with one of them missing, that is what to fill in.
  const problems = built.problems.filter((p) => !(p.key === "wizard.problem.key" && !keyEdited && (!state.server || !state.title.trim())));
  const assertionIds = ((document["spec"] as { assertions: { id: string }[] }).assertions ?? []).map((a) => a.id);
  const server = servers.data?.find((s) => s.key === state.server);
  // A key nobody typed follows the server and the title: while it is wrong, those are what to fill in, not the key.
  const stepOf = (p: Problem): Step | undefined => (p.key === "wizard.problem.key" && !keyEdited ? "context" : problemStep[p.key]);
  const problemsOf = (step: Step) => problems.filter((p: Problem) => stepOf(p) === step).length;
  // "Other settings" is closed until a person opens it, and open whenever something in it has to be fixed.
  const advancedShown = advancedOpen || problemsOf("advanced") > 0;

  // Where nobody else has to approve, the second button saves and
  // approves in one step; elsewhere it sends the test to the person who approves.
  const secondPerson = useSecondPersonNeeded();
  const save = useMutation({
    mutationFn: async (submit: boolean) => {
      const created = await unwrap(client.POST("/api/v1/projects/{projectKey}/scenarios", { params: { path: project }, body: { content: JSON.stringify(document), origin: "manual" } }));
      if (submit && !secondPerson) {
        const approved = await approveNow(client, projectKey, created.scenario, created);
        // Written for a test set: it goes into the set's draft the moment it is approved.
        if (dataset)
          await unwrap(client.PUT("/api/v1/projects/{projectKey}/datasets/{datasetKey}/draft/entries/{scenarioKey}", {
            params: { path: { projectKey, datasetKey: dataset, scenarioKey: created.scenario } }, body: { version: approved.number },
          }));
      }
      else if (submit)
        await unwrap(client.POST("/api/v1/projects/{projectKey}/scenarios/{scenarioKey}/draft/submit", {
          params: { path: { projectKey, scenarioKey: created.scenario } }, headers: { "If-Match": created.etag },
        }));
      return created;
    },
    onSuccess: async (created, submit) => {
      notify(submit ? t(secondPerson ? "wizard.savedSubmitted" : "wizard.savedApproved") : t("wizard.saved"));
      await queryClient.invalidateQueries({ predicate: (q) => q.queryKey[1] === projectKey });
      if (dataset && submit && !secondPerson) {
        notify(t("dataset.writtenInto"));
        navigate(`/projects/${encodeURIComponent(projectKey)}/datasets/${encodeURIComponent(dataset)}`);
      } else navigate(`/projects/${encodeURIComponent(projectKey)}/scenarios/${encodeURIComponent(created.scenario)}`);
    },
  });

  // A tool is in one list at most: what is expected is not offered as forbidden, and the other way round.
  const free = tools.filter((x) => !state.expected.includes(x.name) && !state.forbidden.includes(x.name));
  const described = (name: string) => tools.find((x) => x.name === name)?.description ?? "";
  const expect = (tool: string) => tool && set({ expected: [...state.expected, tool] });
  const unexpect = (tool: string) => {
    const { [tool]: _gone, ...values } = state.values;
    set({ expected: state.expected.filter((x) => x !== tool), values });
  };
  const setValue = (tool: string, field: string, patch: Partial<{ value: string; ignoreCase: boolean }>) =>
    set({ values: { ...state.values, [tool]: { ...state.values[tool], [field]: { value: "", ignoreCase: false, ...state.values[tool]?.[field], ...patch } } } });
  const setCriterion = (i: number, patch: Partial<WizardState["criteria"][number]>) =>
    set({ criteria: state.criteria.map((c, j) => (j === i ? { ...c, ...patch } : c)) });
  const typeWord = (type: string) => {
    const key = `scenario.type.${type}`;
    const text = t(key as MessageKey);
    return text === key ? type : text;
  };

  return (
    <>
      <PageHeader title={t("wizard.title")} intro={t("wizard.intro")} back={dataset ? { to: `/projects/${encodeURIComponent(projectKey)}/datasets/${encodeURIComponent(dataset)}`, label: t("datasets.title") } : { to: testsHref, label: t("projectNav.tests") }} />
      {dataset && (
        <MessageBar intent="info" layout="multiline">
          <MessageBarBody>{t(secondPerson ? "dataset.writeHereReview" : "dataset.writeHereMeans")}</MessageBarBody>
        </MessageBar>
      )}
      <MessageBar intent="info" layout="multiline">
        <MessageBarBody>
          {t("wizard.easierWay")} <Link to={`/projects/${encodeURIComponent(projectKey)}/tests`}>{t("projectNav.tests")}</Link>
        </MessageBarBody>
      </MessageBar>
      <div className={styles.layout}>
        <div className={styles.main}>
          <Section first id="w-context" title={t("wizard.step.context")} description={t("wizard.contextHint")}>
            {servers.isError && <ErrorMessage error={servers.error} />}
            <Panel as="div">
              <div className={styles.grid}>
                <Field label={t("wizard.server")} required>
                  <Select
                    value={state.server}
                    onChange={(_, d) => {
                      set({ server: d.value, expected: [], forbidden: [], values: {} });
                      setEnvironment("");
                    }}
                  >
                    <option value="">{t("wizard.chooseServer")}</option>
                    {servers.data?.filter((s) => s.status === "active").map((s) => (
                      <option key={s.key} value={s.key}>
                        {s.name} ({s.key})
                      </option>
                    ))}
                  </Select>
                </Field>
                <Field className={styles.wide} label={t("wizard.titleField")} required>
                  <Input value={state.title} onChange={(_, d) => set({ title: d.value })} />
                </Field>
              </div>
            </Panel>
          </Section>

          <Section id="w-input" title={t("wizard.step.input")} description={t("wizard.inputHint")}>
            <Panel as="div">
              <Field label={t("wizard.prompt")} required>
                <Textarea value={state.prompt} onChange={(_, d) => set({ prompt: d.value })} resize="vertical" rows={3} />
              </Field>
            </Panel>
          </Section>

          <Section id="w-behaviour" title={t("wizard.step.behaviour")} description={t("wizard.behaviourHint")}>
            <div className={styles.stack}>
              {!state.server && <EmptyState compact title={t("wizard.chooseServerFirst")} />}
              {state.server && catalog.isPending && <LoadingState rows={3} />}
              {catalog.isError && <ErrorMessage error={catalog.error} />}
              {state.server && catalog.data === null && (
                <MessageBar intent="warning">
                  <MessageBarBody>{t("wizard.noCatalog")}</MessageBarBody>
                </MessageBar>
              )}
              <Panel as="div">
                <RadioGroup
                  aria-label={t("wizard.step.behaviour")}
                  value={state.noTool ? "none" : "tool"}
                  onChange={(_, d) => set(d.value === "none" ? { noTool: true, expected: [], values: {} } : { noTool: false })}
                >
                  <Radio value="tool" label={t("wizard.mode.tool")} />
                  <Radio value="none" label={t("wizard.mode.none")} />
                </RadioGroup>
                {state.noTool ? (
                  <p className={styles.hint}>{t("wizard.mode.noneHint")}</p>
                ) : (
                  <Field label={t("wizard.pickExpected")} hint={t("wizard.pickExpectedHint")}>
                    <Select value="" disabled={free.length === 0} onChange={(_, d) => expect(d.value)}>
                      <option value="">{t(state.expected.length === 0 ? "wizard.chooseTool" : "wizard.addAnotherTool")}</option>
                      {free.map((x) => (
                        <option key={x.name} value={x.name}>
                          {brief(x)}
                        </option>
                      ))}
                    </Select>
                  </Field>
                )}
              </Panel>
              {state.expected.map((tool) => (
                <fieldset key={tool} className={styles.fieldset}>
                  <legend className={styles.legend}>{t("wizard.valuesFor", { tool })}</legend>
                  <ToolDescription text={described(tool)} />
                  {(schemas[tool] ?? []).length === 0 ? (
                    <p className={styles.hint}>{t("wizard.noFields")}</p>
                  ) : (
                    <>
                      <p className={styles.hint}>{t("wizard.valuesHint")}</p>
                      <div className={styles.grid}>
                        {(schemas[tool] ?? []).map((field) => (
                          <ValueField key={field.name} tool={tool} field={field} value={state.values[tool]?.[field.name]} onChange={(patch) => setValue(tool, field.name, patch)} />
                        ))}
                      </div>
                    </>
                  )}
                  <Button size="small" className={styles.remove} icon={<Delete16Regular />} aria-label={`${t("wizard.removeTool")}: ${tool}`} onClick={() => unexpect(tool)}>
                    {t("wizard.removeTool")}
                  </Button>
                </fieldset>
              ))}
              <Panel as="div">
                <Field label={t("wizard.answer")} hint={t("wizard.answerHint")}>
                  <Input value={state.answer} onChange={(_, d) => set({ answer: d.value })} />
                </Field>
                {state.answer.trim() && (
                  <Checkbox label={t("wizard.answerBlocking")} checked={state.answerBlocking} onChange={(_, d) => set({ answerBlocking: !!d.checked })} />
                )}
              </Panel>
            </div>
          </Section>

          {/* Open when a person opens it, and whenever something in it has to be fixed before saving. */}
          <details id="w-advanced" className={styles.advanced} open={advancedShown}>
            <summary
              className={styles.advancedSummary}
              onClick={(e) => {
                e.preventDefault();   // the page decides: a click toggles the person's choice, a problem inside keeps it open
                setAdvancedOpen(!advancedShown);
              }}
            >
              {t("wizard.step.advanced")}
            </summary>
            <div className={styles.advancedBody}>
              <p className={styles.hint}>{t("wizard.advancedHint")}</p>

              <Panel as="div">
                <Field label={t("wizard.pickForbidden")} hint={t("wizard.pickForbiddenHint")}>
                  <Select value="" disabled={free.length === 0} onChange={(_, d) => d.value && set({ forbidden: [...state.forbidden, d.value] })}>
                    <option value="">{t("wizard.chooseTool")}</option>
                    {free.map((x) => (
                      <option key={x.name} value={x.name}>
                        {brief(x)}
                      </option>
                    ))}
                  </Select>
                </Field>
                {state.forbidden.length > 0 && (
                  <ul aria-label={t("wizard.pickForbidden")} className={styles.chosen}>
                    {state.forbidden.map((tool) => (
                      <li key={tool} className={styles.chosenItem}>
                        <span className={styles.toolName}>{tool}</span>
                        <Button size="small" icon={<Delete16Regular />} aria-label={`${t("wizard.removeTool")}: ${tool}`} onClick={() => set({ forbidden: state.forbidden.filter((x) => x !== tool) })}>
                          {t("wizard.removeTool")}
                        </Button>
                      </li>
                    ))}
                  </ul>
                )}
                <Checkbox label={t("wizard.schemaCheck")} checked={state.schemaCheck} onChange={(_, d) => set({ schemaCheck: !!d.checked })} />
              </Panel>

              <Panel as="div">
                <h3 className={styles.subTitle}>{t("wizard.sub.identity")}</h3>
                <div className={styles.grid}>
                  <Field label={t("wizard.type")}>
                    <Select
                      value={typeChosen ? state.type : ""}
                      onChange={(_, d) => {
                        setTypeChosen(d.value !== "");
                        set({ type: (d.value || autoType(state)) as WizardState["type"] });
                      }}
                    >
                      <option value="">{t("wizard.typeAuto", { type: typeWord(autoType(state)) })}</option>
                      {scenarioTypes.map((x) => (
                        <option key={x} value={x}>
                          {typeWord(x)}
                        </option>
                      ))}
                    </Select>
                  </Field>
                  <Field label={t("wizard.priority")}>
                    <Select value={state.priority} onChange={(_, d) => set({ priority: d.value as WizardState["priority"] })}>
                      {["low", "medium", "high", "critical"].map((x) => (
                        <option key={x} value={x}>
                          {t(`scenario.priority.${x}` as MessageKey)}
                        </option>
                      ))}
                    </Select>
                  </Field>
                  <Field className={styles.wide} label={t("wizard.key")} hint={t("wizard.keyHint")}>
                    <Input
                      className={styles.key}
                      value={state.key}
                      onChange={(_, d) => {
                        setKeyEdited(true);
                        set({ key: d.value });
                      }}
                    />
                  </Field>
                  <Field className={styles.wide} label={t("wizard.description")}>
                    <Textarea value={state.description} onChange={(_, d) => set({ description: d.value })} resize="vertical" />
                  </Field>
                  <Field className={styles.wide} label={t("wizard.requirements")}>
                    <Input value={state.requirements} onChange={(_, d) => set({ requirements: d.value })} placeholder="REQ-142, REQ-150" />
                  </Field>
                </div>
              </Panel>

              <div className={styles.stack}>
                <div className={styles.subHead}>
                  <div>
                    <h3 className={styles.subTitle}>{t("wizard.step.criteria")}</h3>
                    <p className={styles.hint}>{t("wizard.criteriaHint")}</p>
                  </div>
                  <Button size="small" icon={<Add16Regular />} onClick={() => set({ criteria: [...state.criteria, { text: "", manual: false, verifiedBy: [] }] })}>
                    {t("wizard.addCriterion")}
                  </Button>
                </div>
                {state.criteria.map((c, i) => (
                  <Panel as="div" key={i}>
                    <div className={styles.criterionHead}>
                      <h4 id={`w-criterion-${i}`} className={styles.criterionTitle}>
                        {t("wizard.criterion", { n: i + 1 })}
                      </h4>
                      <Button
                        size="small"
                        appearance="subtle"
                        icon={<Delete16Regular />}
                        aria-label={t("wizard.removeCriterion", { n: i + 1 })}
                        title={t("wizard.removeCriterion", { n: i + 1 })}
                        onClick={() => set({ criteria: state.criteria.filter((_, j) => j !== i) })}
                      />
                    </div>
                    <Field>
                      <Textarea aria-labelledby={`w-criterion-${i}`} value={c.text} onChange={(_, d) => setCriterion(i, { text: d.value })} resize="vertical" />
                    </Field>
                    <Checkbox label={t("wizard.manual")} checked={c.manual} onChange={(_, d) => setCriterion(i, { manual: !!d.checked })} />
                    {!c.manual && (
                      <fieldset className={styles.innerFieldset}>
                        <legend className={styles.innerLegend}>{t("wizard.verifiedBy")}</legend>
                        {assertionIds.length === 0 && <span className={styles.hint}>{t("wizard.noAssertions")}</span>}
                        {assertionIds.map((id) => (
                          <Checkbox
                            key={id}
                            label={<span className={styles.mono}>{id}</span>}
                            checked={c.verifiedBy.includes(id)}
                            onChange={(_, d) => setCriterion(i, { verifiedBy: d.checked ? [...c.verifiedBy, id] : c.verifiedBy.filter((x) => x !== id) })}
                          />
                        ))}
                      </fieldset>
                    )}
                  </Panel>
                ))}
              </div>

              <Panel as="div">
                <h3 className={styles.subTitle}>{t("wizard.step.safety")}</h3>
                <p className={styles.hint}>{t("wizard.safetyHint")}</p>
                <div className={styles.grid}>
                  <Field label={t("wizard.environment")}>
                    <Select value={environment} onChange={(_, d) => setEnvironment(d.value)} disabled={!server}>
                      <option value="">{t("wizard.chooseEnvironment")}</option>
                      {server?.environments.map((e) => (
                        <option key={e.environment} value={e.environment}>
                          {e.environment}
                        </option>
                      ))}
                    </Select>
                  </Field>
                </div>
                {policies.isError && <ErrorMessage error={policies.error} />}
                {environment && policies.isPending && <LoadingState rows={2} />}
                {policies.data && (
                  <ul aria-label={t("wizard.step.safety")} className={styles.policies}>
                    {[...state.expected, ...state.forbidden].map((tool) => {
                      const policy = policies.data.find((p) => p.toolName === tool);
                      const action = policy?.action ?? server?.environments.find((e) => e.environment === environment)?.defaultToolAction ?? "";
                      const warn = state.expected.includes(tool) && action !== "allow";
                      const tone: Tone = warn ? "warn" : !policy ? "neutral" : action === "allow" ? "good" : "info";
                      return (
                        <li key={tool} className={styles.policy}>
                          <StatusDot tone={tone}>
                            <span>{policy ? t("wizard.policy", { tool, classification: policy.classification, action: policy.action }) : t("wizard.noPolicy", { tool })}</span>
                          </StatusDot>
                          {warn && <strong className={styles.warning}> — {t("wizard.policyWarning", { tool, environment, action })}</strong>}
                        </li>
                      );
                    })}
                  </ul>
                )}
                {policies.data && state.expected.length + state.forbidden.length === 0 && <p className={styles.hint}>{t("wizard.noToolsChosen")}</p>}
              </Panel>
            </div>
          </details>

          <Section id="w-review" title={t("wizard.preview")} description={t("wizard.previewHint")}>
            <div className={styles.preview}>
              <Panel as="div">
                <BusinessView content={document} />
              </Panel>
              <details>
                <summary>{t("scenario.technical")}</summary>
                <CodeBlock code={pretty(document)} label={t("scenario.technical")} />
              </details>
            </div>
          </Section>
        </div>

        <aside className={styles.side} aria-labelledby="w-preview">
          <Panel as="div">
            <h2 id="w-preview" className={styles.sideTitle}>
              {t("wizard.step.preview")}
            </h2>
            <nav aria-label={t("wizard.outline")}>
              <ol className={styles.steps}>
                {stepList.map((step) => {
                  const open = problemsOf(step);
                  return (
                    <li key={step} className={styles.step}>
                      <a className={styles.stepLink} href={`#w-${step}`}>
                        {t(`wizard.step.${step}` as MessageKey)}
                      </a>
                      {open > 0 ? <StatusDot tone={tried ? "warn" : "neutral"}>{tried ? t("wizard.toFix", { count: open }) : t("wizard.toFill")}</StatusDot> : step !== "advanced" && <StatusDot tone="good">{t("wizard.stepDone")}</StatusDot>}
                    </li>
                  );
                })}
              </ol>
            </nav>
            {problems.length > 0 ? tried && (
              <MessageBar intent="warning" layout="multiline">
                <MessageBarBody>
                  <strong>{t("wizard.problems")}</strong>
                  <ul aria-label={t("wizard.problems")} className={styles.problems}>
                    {problems.map((p, i) => (
                      <li key={i}>{t(p.key, p.values)}</li>
                    ))}
                  </ul>
                </MessageBarBody>
              </MessageBar>
            ) : (
              <StatusDot tone="good">{t("wizard.ready")}</StatusDot>
            )}
            {save.isError && <ErrorMessage error={save.error} />}
            <div className={styles.buttons}>
              <Button appearance="primary" disabled={save.isPending} onClick={() => (problems.length > 0 ? setTried(true) : save.mutate(false))}>
                {t("wizard.save")}
              </Button>
              <Button disabled={save.isPending} onClick={() => (problems.length > 0 ? setTried(true) : save.mutate(true))}>
                {t(secondPerson ? "wizard.saveSubmit" : "wizard.saveApprove")}
              </Button>
            </div>
            <p className={styles.hint}>{t(secondPerson ? "wizard.saveHint" : "wizard.saveHintAlone")}</p>
          </Panel>
        </aside>
      </div>
    </>
  );
}

/** What the tool says about itself: short ones whole, long ones folded behind their beginning. */
function ToolDescription({ text }: { text: string }) {
  const { t } = useI18n();
  const styles = useStyles();
  const clean = text.replace(/\s+/g, " ").trim();
  if (!clean) return null;
  if (clean.length <= 220) return <p className={styles.toolText}>{clean}</p>;
  return (
    <details className={styles.toolText}>
      <summary>
        {clean.slice(0, 180).trimEnd()}… <span className={styles.more}>{t("wizard.showMore")}</span>
      </summary>
      {clean}
    </details>
  );
}

/** One input-schema property as a form field: a choice for enums and booleans, text otherwise (typed when saved). */
function ValueField({ tool, field, value, onChange }: { tool: string; field: SchemaField; value: { value: string; ignoreCase: boolean } | undefined;
  onChange(patch: Partial<{ value: string; ignoreCase: boolean }>): void }) {
  const { t } = useI18n();
  const label = `${field.name} (${field.type})`;
  const choices = field.enum ?? (field.type === "boolean" ? [true, false] : undefined);
  return (
    <div>
      <Field label={label} hint={field.description}>
        {choices ? (
          <Select aria-label={`${tool} ${field.name}`} value={value?.value ?? ""} onChange={(_, d) => onChange({ value: d.value })}>
            <option value="" />
            {choices.map((c) => (
              <option key={String(c)} value={typeof c === "string" ? c : JSON.stringify(c)}>
                {String(c)}
              </option>
            ))}
          </Select>
        ) : (
          <Input aria-label={`${tool} ${field.name}`} value={value?.value ?? ""} onChange={(_, d) => onChange({ value: d.value })} />
        )}
      </Field>
      {field.type === "string" && !field.enum && (
        <Checkbox label={t("wizard.ignoreCase")} checked={value?.ignoreCase ?? false} onChange={(_, d) => onChange({ ignoreCase: !!d.checked })} />
      )}
    </div>
  );
}
