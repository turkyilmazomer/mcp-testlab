import { Button, Checkbox, Field, Input, MessageBar, MessageBarBody, Select, Spinner, Textarea, makeStyles, tokens } from "@fluentui/react-components";
import { Dismiss16Regular, Play16Regular } from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useId, useState, type FormEvent } from "react";
import { Link } from "react-router";
import { ApiError, hasProject, unwrap, useClient, useMe, type Client, type Schemas } from "../api";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";
import { useReason } from "../reasons";
import { fields as fieldsOf, suggestKey, type Field as SchemaField } from "../scenarios/build";
import { answerValues, argumentsOf, hidesValues, outcomeOf, testOf, type CallOutcome, type RecordedCall } from "../scenarios/tryTool";
import { Chip, ConfirmDialog, ErrorMessage, type Tone } from "../ui";
import { WorkerWait } from "../WorkerWait";
import { useDuration } from "./Executions";

const useStyles = makeStyles({
  panel: {
    gridColumn: "1 / -1", minWidth: 0, display: "grid", gap: tokens.spacingVerticalM, backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorBrandStroke1}`, borderRadius: tokens.borderRadiusMedium, padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`,
  },
  head: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  title: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold, overflowWrap: "anywhere" },
  grow: { flexGrow: 1 },
  note: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, maxWidth: "90ch" },
  form: { display: "grid", gap: tokens.spacingVerticalM, minWidth: 0 },
  fields: { display: "grid", gap: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`, gridTemplateColumns: "repeat(auto-fill, minmax(min(16rem, 100%), 1fr))", alignItems: "start" },
  wide: { gridColumn: "1 / -1" },
  mono: { "& textarea": { fontFamily: tokens.fontFamilyMonospace } },
  result: { display: "grid", gap: tokens.spacingVerticalS, minWidth: 0, borderTop: `1px solid ${tokens.colorNeutralStroke2}`, paddingBlockStart: tokens.spacingVerticalM },
  io: { display: "grid", gap: tokens.spacingHorizontalM, gridTemplateColumns: "repeat(auto-fit, minmax(min(18rem, 100%), 1fr))", minWidth: 0 },
  part: { display: "grid", gap: tokens.spacingVerticalXS, minWidth: 0, alignContent: "start" },
  label: { fontSize: tokens.fontSizeBase200, fontWeight: tokens.fontWeightSemibold },
  pre: {
    margin: 0, maxHeight: "24rem", overflow: "auto", whiteSpace: "pre-wrap", overflowWrap: "anywhere", fontFamily: tokens.fontFamilyMonospace,
    fontSize: tokens.fontSizeBase200, lineHeight: tokens.lineHeightBase200, backgroundColor: tokens.colorNeutralBackground3,
    border: `1px solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusMedium, padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
  },
  checks: { display: "grid", justifyItems: "start" },
  titleField: { maxWidth: "36rem" },
});

/** May the person try tools here: start a call, and read what a tool answered. */
export const mayTryTools = (me: Parameters<typeof hasProject>[0], projectKey: string) =>
  hasProject(me, projectKey, "executions.run") && hasProject(me, projectKey, "results.read-raw");

/** The answer is stored with the call's result; the run's own closing step after it has nothing to add to a try. */
const isOver = (run: Schemas["ExecutionDto"] | undefined) =>
  !!run && (["completed", "failed", "cancelled"].includes(run.status) || (run.counters?.completed ?? 0) > 0);
const outcomeTone: Record<CallOutcome, Tone> = { answered: "good", refused: "bad", "timed-out": "bad", "not-called": "warn" };

/** "00:00:00.0423" as the worker records it → milliseconds. */
const spanMs = (span: string | undefined) => {
  const m = /^(\d+):(\d+):(\d+(?:\.\d+)?)$/.exec(span ?? "");
  return m ? (Number(m[1]) * 3600 + Number(m[2]) * 60 + Number(m[3])) * 1000 : null;
};

/** A text that is JSON is easier to read broken into lines; anything else stays as it came. */
const readable = (text: string) => {
  try {
    const value = JSON.parse(text) as unknown;
    return value && typeof value === "object" ? JSON.stringify(value, null, 2) : text;
  } catch {
    return text;
  }
};

/**
 * "Try": one call of one tool with values typed into a form made from the tool's own parameters. What was sent, the
 * answer or the error, and how long it took appear in the same place; a call worth keeping becomes a test. The tool
 * policy decides here as everywhere, a tool not known to only read is called after a question, and a try is not a test
 * result: it is in no list, rate, quality gate or release decision.
 */
export function TryTool({ projectKey, serverKey, environmentKey, policy, inputSchema, onClose }: {
  projectKey: string;
  serverKey: string;
  environmentKey: string;
  policy: Schemas["ToolPolicyDto"];
  inputSchema: unknown;
  onClose(): void;
}) {
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const me = useMe().data;
  const titleId = useId();
  const tool = policy.toolName;
  const fields = fieldsOf(inputSchema);
  const [typed, setTyped] = useState<Record<string, string>>({});
  const [pressed, setPressed] = useState(false);
  const [asking, setAsking] = useState(false);
  const { args, missing, invalid } = argumentsOf(fields, typed);
  const readOnly = policy.classification === "read-only";
  const changes = ["mutating", "external", "destructive"].includes(policy.classification);
  const notAllowed = policy.action !== "allow";
  const notPermitted = changes && !hasProject(me, projectKey, "executions.run-live-mutating");

  const start = useMutation({
    mutationFn: async (sent: Record<string, unknown>) => {
      const run = await unwrap(client.POST("/api/v1/projects/{projectKey}/tool-tries", {
        params: { path: { projectKey } },
        body: { server: serverKey, environment: environmentKey, tool, arguments: sent as never, confirmed: !readOnly },
      }));
      return { id: run.id, sent };
    },
    onSettled: () => setAsking(false),
  });
  const id = start.data?.id;
  const run = useQuery({
    queryKey: ["tool-try", projectKey, id],
    enabled: !!id,
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/executions/{executionId}", { params: { path: { projectKey, executionId: id! } } })),
    refetchInterval: (q) => (q.state.status === "error" || isOver(q.state.data) ? false : 700),
  });
  const over = isOver(run.data);
  const answer = useQuery({
    queryKey: ["tool-try-answer", projectKey, id],
    enabled: over,
    queryFn: () => readAnswer(client, projectKey, id!),
  });
  const cancel = useMutation({
    mutationFn: () => unwrap(client.POST("/api/v1/projects/{projectKey}/executions/{executionId}/cancel", { params: { path: { projectKey, executionId: id! } } })),
    onSuccess: () => run.refetch(),
  });
  const waiting = start.isPending || (!!id && !answer.data && !run.isError && !answer.isError);

  const submit = (e: FormEvent) => {
    e.preventDefault();
    setPressed(true);
    if (missing.length > 0 || invalid.length > 0 || waiting) return;
    if (readOnly) start.mutate(args);
    else setAsking(true);
  };

  return (
    <section className={styles.panel} aria-labelledby={titleId}>
      <div className={styles.head}>
        <h6 id={titleId} className={styles.title}>{t("try.title", { tool })}</h6>
        <span className={styles.grow} />
        <Button size="small" appearance="subtle" icon={<Dismiss16Regular />} onClick={onClose}>{t("try.close")}</Button>
      </div>
      {notAllowed || notPermitted ? (
        <MessageBar intent="warning" layout="multiline">
          <MessageBarBody>{t(notAllowed ? (policy.action === "stub" ? "try.stubbed" : "try.blocked") : "try.notPermitted")}</MessageBarBody>
        </MessageBar>
      ) : (
        <form className={styles.form} onSubmit={submit} aria-labelledby={titleId} noValidate>
          <p className={styles.note}>{t("try.hint", { server: serverKey, environment: environmentKey })}</p>
          {fields.length === 0 && <p className={styles.note}>{t("try.noValues")}</p>}
          {fields.length > 0 && (
            <div className={styles.fields}>
              {fields.map((field) => (
                <ValueInput key={field.name} field={field} value={typed[field.name] ?? ""} onChange={(value) => setTyped((s) => ({ ...s, [field.name]: value }))}
                  problem={!pressed ? undefined : missing.includes(field.name) ? t("try.required") : invalid.includes(field.name) ? t("try.invalid", { type: field.type }) : undefined} />
              ))}
            </div>
          )}
          <div className={styles.head}>
            <Button type="submit" appearance="primary" icon={<Play16Regular />} disabled={waiting}>{t("try.call")}</Button>
            {waiting && <Spinner size="tiny" label={t(run.data?.status === "running" ? "try.calling" : "try.waiting")} />}
          </div>
        </form>
      )}
      <ConfirmDialog open={asking} danger={changes} busy={start.isPending} title={t("try.confirm.title", { tool })} confirmLabel={t("try.confirm.button")}
        onConfirm={() => start.mutate(args)} onCancel={() => setAsking(false)}>
        <p>{t(changes ? "try.confirm.changes" : "try.confirm.unknown", { server: serverKey, environment: environmentKey, what: t(`servers.class.${policy.classification}` as MessageKey) })}</p>
        <span className={styles.label}>{t("try.confirm.values")}</span>
        <pre className={styles.pre} tabIndex={0} aria-label={t("try.confirm.values")}>{JSON.stringify(args, null, 2)}</pre>
      </ConfirmDialog>
      <WorkerWait waiting={!!id && !over && run.data?.status !== "running"} onGiveUp={() => cancel.mutate()} environment={{ projectKey, serverKey, environmentKey }} />
      {start.isError && <ErrorMessage error={start.error} />}
      {run.isError && <ErrorMessage error={run.error} />}
      {answer.isError && <ErrorMessage error={answer.error} />}
      {cancel.isError && <ErrorMessage error={cancel.error} />}
      {answer.data && start.data && <Answer key={id} projectKey={projectKey} serverKey={serverKey} tool={tool} sent={start.data.sent} call={answer.data.call} why={answer.data.why} />}
    </section>
  );
}

/** The recorded call, or why there is none: the server was not reached, the call was stopped. */
async function readAnswer(client: Client, projectKey: string, executionId: string): Promise<{ call: RecordedCall | undefined; why: string | null }> {
  const path = { projectKey, executionId, scenario: "tool-try", target: 0, trial: 1 };
  const { item, hasTrace } = await unwrap(client.GET("/api/v1/projects/{projectKey}/executions/{executionId}/items/{scenario}/{target}/{trial}", { params: { path } }));
  const document = hasTrace
    ? ((await unwrap(client.GET("/api/v1/projects/{projectKey}/executions/{executionId}/items/{scenario}/{target}/{trial}/trace", { params: { path } }))) as {
        trace?: { toolCalls?: RecordedCall[]; connectionError?: string; harnessError?: string };
      })
    : null;
  const trace = document?.trace;
  return { call: trace?.toolCalls?.[0], why: trace?.connectionError ?? trace?.harnessError ?? item.reason ?? null };
}

/** One parameter as a form field: a list for a fixed choice, a box for JSON, a line for everything else. */
function ValueInput({ field, value, problem, onChange }: { field: SchemaField; value: string; problem: string | undefined; onChange(value: string): void }) {
  const { t } = useI18n();
  const styles = useStyles();
  const choices = field.enum ?? (field.type === "boolean" ? [true, false] : undefined);
  const json = !choices && !["string", "integer", "number"].includes(field.type);
  return (
    <Field label={`${field.name} (${field.type})`} required={field.required} hint={field.description} className={json ? styles.wide : undefined}
      validationState={problem ? "error" : "none"} validationMessage={problem}>
      {choices ? (
        <Select value={value} onChange={(_, d) => onChange(d.value)}>
          <option value="">{t("try.notSent")}</option>
          {choices.map((c) => (
            <option key={String(c)} value={typeof c === "string" ? c : JSON.stringify(c)}>{String(c)}</option>
          ))}
        </Select>
      ) : json ? (
        <Textarea className={styles.mono} rows={3} resize="vertical" placeholder={field.type === "array" ? "[ ]" : "{ }"} value={value} onChange={(_, d) => onChange(d.value)} />
      ) : (
        <Input inputMode={field.type === "integer" ? "numeric" : field.type === "number" ? "decimal" : undefined} value={value} onChange={(_, d) => onChange(d.value)} />
      )}
    </Field>
  );
}

/** What the tool answered (as text, never as HTML: SECURITY T11), with what was sent and how long it took. */
function Answer({ projectKey, serverKey, tool, sent, call, why }: {
  projectKey: string; serverKey: string; tool: string; sent: Record<string, unknown>; call: RecordedCall | undefined; why: string | null;
}) {
  const { t } = useI18n();
  const styles = useStyles();
  const duration = useDuration();
  const reason = useReason();
  const me = useMe().data;
  const [toTest, setToTest] = useState(false);
  const outcome = outcomeOf(call);
  const ms = spanMs(call?.outcome?.latency);
  const text = (call?.outcome?.text ?? []).map(readable).join("\n");
  const body = call?.outcome?.protocolErrorCode != null ? `${call.outcome.protocolErrorCode}: ${call.outcome.protocolErrorMessage ?? ""}`
    : call?.outcome?.structuredContent != null ? JSON.stringify(call.outcome.structuredContent, null, 2) : text;
  return (
    <div className={styles.result} role="region" aria-label={t("try.result", { tool })}>
      <div className={styles.head} role="status">
        <Chip tone={outcomeTone[outcome]}>{t(`try.outcome.${outcome}` as MessageKey)}</Chip>
        {ms != null && outcome !== "not-called" && <span className={styles.note}>{t("try.took", { duration: duration(ms) })}</span>}
      </div>
      {outcome === "not-called" ? (
        <p className={styles.note}>{reason(call?.outcome?.text?.join("\n") || why) || t("try.noReason")}</p>
      ) : (
        <div className={styles.io}>
          <div className={styles.part}>
            <span className={styles.label}>{t("trace.arguments")}</span>
            <pre className={styles.pre} tabIndex={0} aria-label={t("trace.arguments")}>{JSON.stringify(call?.arguments ?? {}, null, 2)}</pre>
          </div>
          <div className={styles.part}>
            <span className={styles.label}>{t("trace.result")}</span>
            <pre className={styles.pre} tabIndex={0} aria-label={t("trace.result")}>{body || t("try.emptyAnswer")}</pre>
          </div>
        </div>
      )}
      {(outcome === "answered" || outcome === "refused") && hasProject(me, projectKey, "scenarios.edit") && (toTest
        ? <ToTest projectKey={projectKey} serverKey={serverKey} tool={tool} sent={sent} call={call} outcome={outcome} onCancel={() => setToTest(false)} />
        : <div><Button onClick={() => setToTest(true)}>{t("try.toTest")}</Button></div>)}
    </div>
  );
}

/** The call as a test: a person names it and says what to expect; nothing about the answer is expected on its own. */
function ToTest({ projectKey, serverKey, tool, sent, call, outcome, onCancel }: {
  projectKey: string; serverKey: string; tool: string; sent: Record<string, unknown>; call: RecordedCall | undefined; outcome: CallOutcome; onCancel(): void;
}) {
  const { t } = useI18n();
  const styles = useStyles();
  const client = useClient();
  const queryClient = useQueryClient();
  const simple = Object.values(sent).filter((v) => typeof v === "string" || typeof v === "number").slice(0, 3).join(", ");
  const [title, setTitle] = useState(simple ? `${tool}: ${simple}`.slice(0, 120) : tool);
  const [same, setSame] = useState(true);
  const [chosen, setChosen] = useState<string[]>([]);
  const [text, setText] = useState("");
  const values = outcome === "answered" ? answerValues(call) : [];
  // Said by the name the Tests page lists the server under, not by its key.
  const servers = useQuery({ queryKey: ["servers", projectKey], queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/servers", { params: { path: { projectKey } } })) });
  const nothing = !same && chosen.length === 0 && !text.trim();
  const save = useMutation({
    mutationFn: async () => {
      const base = suggestKey(serverKey, title);
      for (let n = 1; ; n++) {
        // The same call is often tried and kept twice: the second test gets a key of its own instead of an error.
        const key = n === 1 ? base : `${base.slice(0, 124)}-${n}`;
        const document = testOf({ server: serverKey, key, title: title.trim(), tool, args: sent, outcome, sameOutcome: same, values: values.filter(([name]) => chosen.includes(name)), text });
        try {
          return await unwrap(client.POST("/api/v1/projects/{projectKey}/scenarios", { params: { path: { projectKey } }, body: { content: JSON.stringify(document), origin: "manual" } }));
        } catch (e) {
          if (n < 20 && e instanceof ApiError && e.problem?.type?.endsWith(":scenario-exists")) continue;
          throw e;
        }
      }
    },
    onSuccess: () => queryClient.invalidateQueries({ predicate: (q) => q.queryKey[0] === "scenarios" && q.queryKey[1] === projectKey }),
  });
  if (save.isSuccess)
    return (
      <MessageBar intent="success">
        <MessageBarBody>
          {t("try.savedWhere", { server: servers.data?.find((s) => s.key === serverKey)?.name ?? serverKey, title: title.trim() })}{" "}
          <Link to={`/projects/${encodeURIComponent(projectKey)}/tests?server=${encodeURIComponent(serverKey)}&test=${encodeURIComponent(save.data.scenario)}`}>{t("try.showInTests")}</Link>
          {" · "}
          <Link to={`/projects/${encodeURIComponent(projectKey)}/scenarios/${encodeURIComponent(save.data.scenario)}`}>{t("try.openTest")}</Link>
        </MessageBarBody>
      </MessageBar>
    );
  return (
    <form className={styles.form} aria-label={t("try.toTest")} onSubmit={(e) => { e.preventDefault(); if (title.trim() && !nothing && !save.isPending) save.mutate(); }}>
      <p className={styles.note}>{t("try.toTest.hint")}</p>
      {hidesValues(call) && <MessageBar intent="warning" layout="multiline"><MessageBarBody>{t("try.toTest.hidden")}</MessageBarBody></MessageBar>}
      <Field label={t("try.toTest.name")} required className={styles.titleField}>
        <Input value={title} maxLength={200} onChange={(_, d) => setTitle(d.value)} />
      </Field>
      <div className={styles.checks} role="group" aria-label={t("try.toTest.expect")}>
        <span className={styles.label}>{t("try.toTest.expect")}</span>
        <Checkbox checked={same} onChange={(_, d) => setSame(!!d.checked)} label={t(outcome === "refused" ? "try.toTest.refused" : "try.toTest.answers")} />
        {values.map(([name, value]) => (
          <Checkbox key={name} checked={chosen.includes(name)} onChange={(_, d) => setChosen((c) => (d.checked ? [...c, name] : c.filter((x) => x !== name)))}
            label={t("try.toTest.value", { name, value: String(value) })} />
        ))}
      </div>
      <Field label={t("try.toTest.text")} className={styles.titleField}>
        <Input value={text} onChange={(_, d) => setText(d.value)} />
      </Field>
      <div className={styles.head}>
        <Button type="submit" appearance="primary" disabled={!title.trim() || nothing || save.isPending}>{t("try.toTest.save")}</Button>
        <Button onClick={onCancel}>{t("common.cancel")}</Button>
      </div>
      {save.isError && <ErrorMessage error={save.error} />}
    </form>
  );
}
