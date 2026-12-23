import { useState } from "react";
import {
  MessageBar,
  MessageBarBody,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  makeStyles,
  mergeClasses,
  tokens,
} from "@fluentui/react-components";
import { Bot16Regular, DocumentSearch20Regular, Wrench16Regular } from "@fluentui/react-icons";
import { useQuery } from "@tanstack/react-query";
import { useParams } from "react-router";
import { ApiError, unwrap, useClient } from "../api";
import { useI18n } from "../i18n";
import { useEvidenceText, useReason } from "../reasons";
import { Chip, Code, DataTable, EmptyState, ErrorMessage, LoadingState, Muted, PageHeader, Section, useValueLabel, type Column } from "../ui";
import { OutcomeBadge, StatusBadge, useDuration } from "./Executions";

const useStyles = makeStyles({
  said: {
    margin: 0, padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalL}`, whiteSpace: "pre-wrap", overflowWrap: "anywhere",
    borderLeft: `3px solid ${tokens.colorBrandStroke1}`, backgroundColor: tokens.colorNeutralBackground2,
  },
  technical: {
    marginBlockStart: tokens.spacingVerticalXXL,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusLarge,
    padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`,
  },
  pre: {
    fontFamily: tokens.fontFamilyMonospace,
    fontSize: tokens.fontSizeBase200,
    lineHeight: tokens.lineHeightBase200,
    whiteSpace: "pre-wrap",
    overflowWrap: "anywhere",
    backgroundColor: tokens.colorNeutralBackground3,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    borderRadius: tokens.borderRadiusMedium,
    maxHeight: "320px",
    overflow: "auto",
    margin: 0,
  },
  serverLine: { margin: 0, color: tokens.colorNeutralForeground2, fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200 },
  timeline: { listStyleType: "none", margin: 0, padding: 0, display: "grid", gap: tokens.spacingVerticalM },
  step: {
    display: "grid",
    gap: tokens.spacingVerticalS,
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM} ${tokens.spacingVerticalM}`,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderLeft: `3px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground1,
    minWidth: 0,
  },
  model: { borderLeft: `3px solid ${tokens.colorBrandStroke2}` },
  error: { borderLeft: `3px solid ${tokens.colorPaletteRedBorder2}` },
  stepHead: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap", minWidth: 0 },
  stepIcon: { color: tokens.colorNeutralForeground3, flexShrink: 0 },
  stepTitle: {
    margin: 0,
    fontSize: tokens.fontSizeBase300,
    fontWeight: tokens.fontWeightSemibold,
    fontFamily: tokens.fontFamilyMonospace,
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalS,
    flexWrap: "wrap",
  },
  grow: { flexGrow: 1 },
  stepMeta: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, fontVariantNumeric: "tabular-nums", fontFamily: tokens.fontFamilyMonospace },
  io: {
    display: "grid",
    gap: tokens.spacingHorizontalM,
    gridTemplateColumns: "repeat(auto-fit, minmax(min(22rem, 100%), 1fr))",
    alignItems: "start",
  },
  ioPart: { display: "grid", gap: tokens.spacingVerticalXS, minWidth: 0, alignContent: "start" },
  ioLabel: {
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    textTransform: "uppercase",
    letterSpacing: "0.04em",
  },
  note: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  subTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  details: {
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    display: "grid",
    gap: tokens.spacingVerticalS,
  },
  summary: { cursor: "pointer", fontWeight: tokens.fontWeightSemibold },
  message: { display: "grid", gap: "2px" },
  mono: { fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200 },
  num: { fontVariantNumeric: "tabular-nums" },
  stack: { display: "grid", gap: tokens.spacingVerticalM },
});

/** The masked item evaluation the worker stored (engine ItemEvaluation, camelCase JSON). Only the fields shown here. */
interface TraceDocument {
  outcome?: string;
  /** Set when the capture policy left the raw protocol messages out (DATABASE-DESIGN §9). */
  capture?: { rawMessages?: boolean; droppedMessages?: number; reason?: string };
  outcomeReason?: string;
  failureCategories?: string[];
  trace?: {
    server?: { era?: string; protocolVersion?: string; name?: string; version?: string; transport?: string };
    toolCalls?: ToolCall[];
    modelCalls?: ModelCall[];
    messages?: { sequence: number; direction: string; layer: string; text: string }[];
    finalResponse?: string;
    termination?: string;
    harnessError?: string;
    connectionError?: string;
    skipReason?: string;
    serverInitiated?: { method: string; message?: string | null }[];
  };
}

interface ToolCall {
  sequence: number;
  toolName: string;
  origin: string;
  stepId?: string;
  arguments?: unknown;
  decision?: string;
  outcome?: { isError?: boolean; text?: string[]; structuredContent?: unknown; protocolErrorCode?: number; protocolErrorMessage?: string; timedOut?: boolean; latency?: string };
}

interface ModelCall {
  sequence: number;
  providerModelId?: string;
  stopReason?: string;
  inputTokens?: number;
  outputTokens?: number;
  latency?: string;
  toolCallsRequested?: number;
  text?: string;
}

type Assertion = { assertion: string; type: string; blocking: boolean; outcome: string; message?: string | null };

export function ExecutionItemPage() {
  const reason = useReason();
  const evidenceText = useEvidenceText();
  const styles = useStyles();
  const valueLabel = useValueLabel();
  const duration = useDuration();
  const { projectKey = "", executionId = "", scenario = "", target = "0", trial = "1" } = useParams();
  const client = useClient();
  const { t, formatDateTime } = useI18n();
  const path = { projectKey, executionId, scenario, target: Number(target), trial: Number(trial) };
  const detail = useQuery({
    queryKey: ["execution-item", path],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/executions/{executionId}/items/{scenario}/{target}/{trial}", { params: { path } })),
  });
  const trace = useQuery({
    queryKey: ["execution-trace", path],
    queryFn: async () =>
      (await unwrap(client.GET("/api/v1/projects/{projectKey}/executions/{executionId}/items/{scenario}/{target}/{trial}/trace", { params: { path } }))) as TraceDocument,
    enabled: !!detail.data?.hasTrace,
  });
  const back = { to: `/projects/${encodeURIComponent(projectKey)}/executions/${executionId}`, label: t("item.backTo") };
  const [technical, setTechnical] = useState(false);

  if (detail.isPending)
    return (
      <>
        <PageHeader title={t("item.title", { scenario, trial })} back={back} />
        <LoadingState rows={6} />
      </>
    );
  if (detail.isError) return <ErrorMessage error={detail.error} />;
  const { item, attempts, assertions } = detail.data;
  const title = detail.data.title || item.scenario;

  const assertionColumns: Column<Assertion>[] = [
    {
      key: "assertion",
      header: t("item.assertion"),
      sort: (a) => a.assertion,
      cell: (a) => (
        <>
          <span className={styles.mono}>{a.assertion}</span>
          {!a.blocking && <Muted>{` (${t("item.advisory")})`}</Muted>}
        </>
      ),
    },
    { key: "outcome", header: t("execution.outcome"), sort: (a) => a.outcome, cell: (a) => <OutcomeBadge value={a.outcome} /> },
    { key: "message", header: t("item.message"), wrap: true, cell: (a) => evidenceText(a.message) },
  ];

  return (
    <>
      <PageHeader
        back={back}
        title={
          <>
            <span>{title}{item.trial > 1 ? ` — ${t("item.trialNumber", { trial: item.trial })}` : ""}</span>
            {item.outcome ? <OutcomeBadge value={item.outcome} /> : <StatusBadge status={item.status} />}
          </>
        }
        meta={
          <>
            <Chip tone="neutral">{item.modelConfiguration ?? t("executions.noModel")}</Chip>
            <span className={styles.mono}>{item.scenario}</span>
            {item.durationMs != null && <span>{duration(item.durationMs)}</span>}
            {item.failureCategory && <Chip tone="bad">{valueLabel("failure", item.failureCategory)}</Chip>}
            {item.completedUtc && <span>{t("item.completedAt", { when: formatDateTime(item.completedUtc) })}</span>}
          </>
        }
        intro={item.reason ? reason(item.reason) : undefined}
      />

      {/* What the model was asked: the record showed what it did, not what it had been told. */}
      {detail.data.userInput && (
        <Section title={t("item.userSays")} id="input">
          <blockquote className={styles.said}>{detail.data.userInput}</blockquote>
        </Section>
      )}

      <Section title={t("item.assertions")} id="assertions">
        {assertions.length === 0 ? (
          <EmptyState compact title={t("item.noAssertions")} />
        ) : (
          <DataTable rows={assertions} columns={assertionColumns} rowKey={(a) => a.assertion} label={t("item.assertions")} pageSize={50} />
        )}
      </Section>

      <Section title={t("item.trace")} id="trace" description={t("item.traceHint")}>
        {!detail.data.hasTrace && <EmptyState compact icon={<DocumentSearch20Regular />} title={t("item.noTraceTitle")}>{t("item.noTrace")}</EmptyState>}
        {trace.isPending && detail.data.hasTrace && <LoadingState rows={4} />}
        {trace.isError &&
          (trace.error instanceof ApiError && trace.error.status === 403 ? (
            <MessageBar intent="info">
              <MessageBarBody>{t("item.traceForbidden")}</MessageBarBody>
            </MessageBar>
          ) : (
            <ErrorMessage error={trace.error} />
          ))}
        {trace.data && <TraceView document={trace.data} />}
      </Section>

      {/* Who ran it, on which attempt, against which catalogue, and the protocol as it went over the wire: for whoever
          investigates the platform, not for reading a test's result. Closed until opened. */}
      <details className={styles.technical} open={technical}>
        <summary
          className={styles.summary}
          onClick={(e) => {
            e.preventDefault();
            setTechnical(!technical);
          }}
        >
          {t("item.technical")}
        </summary>
        {trace.data && <TraceTechnical document={trace.data} />}
      <Section title={t("item.attempts")} id="attempts">
        <Table aria-label={t("item.attempts")} size="small">
          <TableHeader>
            <TableRow>
              <TableHeaderCell>#</TableHeaderCell>
              <TableHeaderCell>{t("executions.status")}</TableHeaderCell>
              <TableHeaderCell>{t("item.worker")}</TableHeaderCell>
              <TableHeaderCell>{t("item.started")}</TableHeaderCell>
              <TableHeaderCell>{t("execution.duration")}</TableHeaderCell>
              <TableHeaderCell>{t("item.catalog")}</TableHeaderCell>
            </TableRow>
          </TableHeader>
          <TableBody>
            {attempts.map((a) => (
              <TableRow key={a.number}>
                <TableCell className={styles.num}>{a.number}</TableCell>
                <TableCell>{valueLabel("runStatus", a.status)}</TableCell>
                <TableCell>
                  <Code plain>{a.worker}</Code>
                </TableCell>
                <TableCell>{formatDateTime(a.startedUtc)}</TableCell>
                <TableCell className={styles.num}>{a.endedUtc ? duration(new Date(a.endedUtc).getTime() - new Date(a.startedUtc).getTime()) : "—"}</TableCell>
                <TableCell>{a.catalogHash ? <Code plain>{a.catalogHash}</Code> : <Muted>—</Muted>}</TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </Section>
      </details>
    </>
  );
}

const failedCall = (call: ToolCall) => !!call.outcome?.isError || call.outcome?.protocolErrorCode != null || !!call.outcome?.timedOut;

/**
 * Developer lens on one trace: tool calls and model turns in order, then the raw protocol messages. Everything a
 * server or model produced is rendered as text (SECURITY T11) — never as HTML.
 */
function TraceView({ document }: { document: TraceDocument }) {
  const styles = useStyles();
  const { t } = useI18n();
  const trace = document.trace ?? {};
  const steps = [
    ...(trace.toolCalls ?? []).map((call) => ({ sequence: call.sequence, call })),
    ...(trace.modelCalls ?? []).map((model) => ({ sequence: model.sequence, model })),
  ].sort((a, b) => a.sequence - b.sequence);

  return (
    <div className={styles.stack}>
            {trace.connectionError && <Problem label={t("trace.connectionError")} text={trace.connectionError} />}
      {trace.harnessError && <Problem label={t("trace.harnessError")} text={trace.harnessError} />}
      {trace.skipReason && <p className={styles.note}>{t("trace.skipped", { reason: trace.skipReason })}</p>}

      {steps.length > 0 && (
        <ol className={styles.timeline} aria-label={t("item.steps")}>
          {steps.map((s) =>
            "call" in s && s.call ? (
              <li key={`t${s.sequence}`}>
                <ToolStep call={s.call} />
              </li>
            ) : "model" in s && s.model ? (
              <li key={`m${s.sequence}`}>
                <ModelStep model={s.model} />
              </li>
            ) : null,
          )}
        </ol>
      )}

      {/* The answer the person would have read; left out when it is word for word the model's last step above. */}
      {trace.finalResponse && trace.finalResponse.trim() !== ((trace.modelCalls ?? []).slice().sort((a, b) => b.sequence - a.sequence)[0]?.text ?? "").trim() && (
        <div className={styles.ioPart}>
          <h3 className={styles.subTitle}>{t("trace.finalResponse")}</h3>
          <pre className={styles.pre}>{trace.finalResponse}</pre>
        </div>
      )}
    </div>
  );
}

/** What only someone looking into the platform needs from a trace: the server's identity, how the run ended, the raw messages. */
function TraceTechnical({ document }: { document: TraceDocument }) {
  const styles = useStyles();
  const { t } = useI18n();
  const trace = document.trace ?? {};
  return (
    <div className={styles.stack}>
      {trace.server && (
        <p className={styles.serverLine}>
          {t("trace.server", { name: trace.server.name ?? "?", version: trace.server.version ?? "", transport: trace.server.transport ?? "", protocol: trace.server.protocolVersion ?? "?" })}
        </p>
      )}
      {trace.termination && <p className={styles.note}>{t("trace.termination", { termination: trace.termination })}</p>}
      {/* What the server sent on its own (2026-12-22): a question to the user, declined by the test client; a changed list. */}
      {!!trace.serverInitiated?.length && (
        <MessageBar intent="warning" layout="multiline">
          <MessageBarBody>
            <strong>{t("trace.serverInitiated")}</strong>
            <ul>
              {trace.serverInitiated.map((m, i) => (
                <li key={i}>
                  {m.method === "elicitation/create"
                    ? t("trace.serverAsked", { question: m.message ?? "" })
                    : m.method.endsWith("/list_changed")
                      ? t("trace.listChanged", { list: m.method.split("/")[1] ?? "" })
                      : t("trace.serverRequest", { method: m.method })}
                </li>
              ))}
            </ul>
          </MessageBarBody>
        </MessageBar>
      )}
      {document.capture?.rawMessages === false && (
        <p className={styles.note}>{t("trace.notCaptured", { count: document.capture.droppedMessages ?? 0, reason: document.capture.reason ?? "" })}</p>
      )}
      {!!trace.messages?.length && (
        <details className={styles.details}>
          <summary className={styles.summary}>{t("trace.messages", { count: trace.messages.length })}</summary>
          {trace.messages.map((m) => (
            <div key={m.sequence} className={styles.message}>
              <span className={styles.stepMeta}>{`#${m.sequence} ${m.direction === "out" ? "→" : "←"} ${m.layer}`}</span>
              <pre className={styles.pre}>{m.text}</pre>
            </div>
          ))}
        </details>
      )}
    </div>
  );
}

/** "00:00:12.3645232" as the worker records a span → milliseconds. */
const spanMs = (span: string | null | undefined) => {
  const m = /^(\d+):(\d+):(\d+(?:\.\d+)?)$/.exec(span ?? "");
  return m ? Math.round((Number(m[1]) * 3600 + Number(m[2]) * 60 + Number(m[3])) * 1000) : null;
};

function ToolStep({ call }: { call: ToolCall }) {
  const styles = useStyles();
  const { t } = useI18n();
  const failed = failedCall(call);
  const duration = useDuration();
  const decision = call.decision ?? "live";
  return (
    <section className={mergeClasses(styles.step, failed && styles.error)}>
      <div className={styles.stepHead}>
        <Wrench16Regular className={styles.stepIcon} aria-hidden="true" />
        <h3 className={styles.stepTitle}>
          {t("trace.toolCall", { sequence: call.sequence, tool: call.toolName })}{" "}
          {decision !== "live" && <Chip tone="warn">{t(decision === "blocked" ? "trace.decision.blocked" : "trace.decision.stub")}</Chip>}
          {failed && (
            <>
              {" "}
              <Chip tone="bad">{t("trace.error")}</Chip>
            </>
          )}
        </h3>
        <span className={styles.grow} />
        {spanMs(call.outcome?.latency) != null && <span className={styles.stepMeta}>{duration(spanMs(call.outcome?.latency))}</span>}
      </div>
      <div className={styles.io}>
        <div className={styles.ioPart}>
          <span className={styles.ioLabel}>{t("trace.arguments")}</span>
          <Json value={call.arguments ?? {}} />
        </div>
        <div className={styles.ioPart}>
          <span className={styles.ioLabel}>{t("trace.result")}</span>
          {call.outcome?.protocolErrorCode != null && <Json value={{ code: call.outcome.protocolErrorCode, message: call.outcome.protocolErrorMessage }} />}
          {call.outcome?.timedOut && <p className={styles.note}>{t("trace.timedOut")}</p>}
          {/* A server often sends the same answer twice, as text and as data: the data once, the text when there is no data. */}
          {call.outcome?.structuredContent != null ? <Json value={call.outcome.structuredContent} /> : !!call.outcome?.text?.length && <pre className={styles.pre}>{call.outcome.text.join("\n")}</pre>}
        </div>
      </div>
    </section>
  );
}

function ModelStep({ model }: { model: ModelCall }) {
  const styles = useStyles();
  const { t } = useI18n();
  const duration = useDuration();
  const meta = spanMs(model.latency) != null ? duration(spanMs(model.latency)) : "";
  const detail = [model.providerModelId, model.stopReason, model.inputTokens != null ? t("trace.tokens", { input: model.inputTokens, output: model.outputTokens ?? "?" }) : null].filter(Boolean).join(" · ");
  return (
    <section className={mergeClasses(styles.step, styles.model)}>
      <div className={styles.stepHead}>
        <Bot16Regular className={styles.stepIcon} aria-hidden="true" />
        <h3 className={styles.stepTitle} title={detail}>{t(model.toolCallsRequested ? "trace.modelAsked" : "trace.modelAnswered", { sequence: model.sequence, count: model.toolCallsRequested ?? 0 })}</h3>
        <span className={styles.grow} />
        {meta && <span className={styles.stepMeta}>{meta}</span>}
      </div>
      {model.text && <pre className={styles.pre}>{model.text}</pre>}
    </section>
  );
}

function Json({ value }: { value: unknown }) {
  const styles = useStyles();
  return <pre className={styles.pre}>{JSON.stringify(value, null, 2)}</pre>;
}

function Problem({ label, text }: { label: string; text: string }) {
  return (
    <MessageBar intent="warning">
      <MessageBarBody>
        <strong>{label}</strong> {text}
      </MessageBarBody>
    </MessageBar>
  );
}
