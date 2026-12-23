import { Button, MessageBar, MessageBarActions, MessageBarBody, Tab, TabList, makeStyles, mergeClasses, tokens } from "@fluentui/react-components";
import { ArrowSync16Regular, Checkmark16Regular, Copy16Regular, Delete16Regular, Send16Regular, Warning16Regular } from "@fluentui/react-icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState, type ReactNode } from "react";
import { Link, useNavigate, useParams, useSearchParams } from "react-router";
import { hasProject, unwrap, useClient, useMe, type Schemas } from "../api";
import { useI18n } from "../i18n";
import { useSecondPersonNeeded } from "../installation";
import type { MessageKey } from "../messages";
import { approveNow } from "../scenarios/approve";
import { assertionKey, assertions, confirmAssertions, criteria, describe, input, metadata, pretty, show, steps, type Content, summarize } from "../scenarios/content";
import {
  ButtonLink,
  Chip,
  Code,
  DataTable,
  EmptyState,
  ErrorMessage,
  Facts,
  LoadingState,
  PageHeader,
  Panel,
  Section,
  useFormat,
  useNotify,
  type Column,
  type Tone,
} from "../ui";
import { DeleteTest } from "./DeleteTest";
import { RunTest } from "./RunTest";
import { StatusBadge } from "./Scenarios";
import { kindOfCategory, rememberKind } from "./testKind";

type Version = Schemas["ScenarioVersionDto"];
type VersionSummary = Schemas["ScenarioVersionSummaryDto"];

const useStyles = makeStyles({
  layout: {
    display: "grid",
    gap: tokens.spacingHorizontalXL,
    gridTemplateColumns: "minmax(0, 1fr) minmax(17rem, 21rem)",
    alignItems: "start",
    "@media (max-width: 1100px)": { gridTemplateColumns: "minmax(0, 1fr)" },
  },
  main: { minWidth: 0 },
  side: { display: "grid", gap: tokens.spacingVerticalM, alignContent: "start", minWidth: 0 },
  panelTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  facts: { fontSize: tokens.fontSizeBase200 },
  meta: { color: tokens.colorNeutralForeground3 },
  small: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },

  business: { display: "grid", gap: tokens.spacingVerticalL, minWidth: 0 },
  about: {
    display: "grid", gap: tokens.spacingVerticalXS, padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`,
    backgroundColor: tokens.colorNeutralBackground2, border: `1px solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusLarge,
  },
  aboutText: { margin: 0 },
  aboutSteps: { margin: 0, paddingInlineStart: tokens.spacingHorizontalXL, display: "grid", gap: "2px" },
  lead: { margin: 0, color: tokens.colorNeutralForeground2 },
  part: { display: "grid", gap: tokens.spacingVerticalXS, minWidth: 0 },
  partTitle: {
    margin: 0,
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground3,
    textTransform: "uppercase",
    letterSpacing: "0.04em",
  },
  inline: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  quote: {
    margin: 0,
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    borderLeft: `3px solid ${tokens.colorBrandStroke1}`,
    backgroundColor: tokens.colorNeutralBackground2,
    borderRadius: `0 ${tokens.borderRadiusMedium} ${tokens.borderRadiusMedium} 0`,
    whiteSpace: "pre-wrap",
    maxWidth: "none",
  },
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
    display: "grid",
    gap: "2px",
    padding: `6px ${tokens.spacingHorizontalM}`,
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    ":first-child": { borderTop: "none" },
  },
  rowHead: { display: "flex", alignItems: "baseline", gap: tokens.spacingHorizontalS, flexWrap: "wrap", justifyContent: "space-between" },
  rowText: { minWidth: 0, overflowWrap: "anywhere" },
  rowMeta: { display: "inline-flex", alignItems: "center", gap: tokens.spacingHorizontalXS, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  unconfirmedRow: { backgroundColor: tokens.colorPaletteYellowBackground1 },
  unconfirmed: {
    display: "inline-flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalXS,
    color: tokens.colorPaletteMarigoldForeground1,
    fontWeight: tokens.fontWeightSemibold,
    fontSize: tokens.fontSizeBase200,
  },
  comment: { margin: 0, whiteSpace: "pre-wrap", overflowWrap: "anywhere", maxWidth: "none" },

  code: { border: `1px solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusLarge, overflow: "hidden", minWidth: 0, backgroundColor: tokens.colorNeutralBackground3 },
  codeBar: {
    display: "flex",
    alignItems: "center",
    justifyContent: "space-between",
    gap: tokens.spacingHorizontalS,
    padding: `2px ${tokens.spacingHorizontalS} 2px ${tokens.spacingHorizontalM}`,
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground2,
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase200,
  },
  pre: {
    margin: 0,
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    border: "none",
    borderRadius: 0,
    backgroundColor: "transparent",
    fontFamily: tokens.fontFamilyMonospace,
    fontSize: tokens.fontSizeBase200,
    lineHeight: "1.55",
    whiteSpace: "pre",
    overflow: "auto",
    maxWidth: "none",
  },
});

/** Content (a scenario document, a diff) in a monospace block with its format named above it and a copy button. */
export function CodeBlock({ code, label, format = "JSON", maxHeight = "36rem", children }: { code: string; label: string; format?: string; maxHeight?: string; children?: ReactNode }) {
  const { t } = useI18n();
  const styles = useStyles();
  const [copied, setCopied] = useState(false);
  const copy = async () => {
    await navigator.clipboard?.writeText(code);
    setCopied(true);
    window.setTimeout(() => setCopied(false), 2000);
  };
  return (
    <div className={styles.code}>
      <div className={styles.codeBar}>
        <span>{format}</span>
        <Button size="small" appearance="subtle" icon={copied ? <Checkmark16Regular /> : <Copy16Regular />} onClick={() => void copy()} aria-label={`${t("common.copy")}: ${label}`}>
          {copied ? t("common.copied") : t("common.copy")}
        </Button>
      </div>
      <pre className={styles.pre} style={{ maxHeight }} role="region" aria-label={label} tabIndex={0}>
        {children ?? <code>{code}</code>}
      </pre>
    </div>
  );
}

export function useScenario(projectKey: string, key: string) {
  const client = useClient();
  return useQuery({
    queryKey: ["scenario", projectKey, key],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/scenarios/{scenarioKey}", { params: { path: { projectKey, scenarioKey: key } } })),
  });
}

export function useVersion(projectKey: string, key: string, number: number | undefined) {
  const client = useClient();
  return useQuery({
    queryKey: ["scenario-version", projectKey, key, number],
    enabled: number !== undefined,
    queryFn: () =>
      unwrap(client.GET("/api/v1/projects/{projectKey}/scenarios/{scenarioKey}/versions/{number}", {
        params: { path: { projectKey, scenarioKey: key, number: number! } },
      })),
  });
}

/**
 * The tester lens of a version (ARCHITECTURE §14): what the user says, the criteria and each expectation in plain words.
 * `level` is the heading level of its parts (h3 under a page section, h4 inside a titled column).
 */
export function BusinessView({ content, level = 3, onConfirm, confirming, onApprove }: {
  content: Content;
  level?: 3 | 4;
  /** Given on a draft the person may edit: confirms one generated expectation (its key) or all of them. */
  onConfirm?: (which: string | "all") => void;
  confirming?: boolean;
  /** Given where the reader may approve the test at once: the one button beside the expectations then does that. */
  onApprove?: () => void;
}) {
  const { t } = useI18n();
  const styles = useStyles();
  const H = level === 3 ? "h3" : "h4";
  const m = metadata(content);
  const all = assertions(content);
  const said = input(content).filter((m) => m.text.trim());
  const calls = steps(content);
  const acceptance = criteria(content);
  const about = summarize(content);
  const names = (tools: string[]) => tools.join(", ");
  return (
    <div className={styles.business}>
      {/* First, in a few sentences: what kind of test this is, what happens when it runs and what decides its result. */}
      <section className={styles.about} aria-label={t("scenario.about")}>
        <H className={styles.partTitle}>{t("scenario.about")}</H>
        <p className={styles.aboutText}>
          {about.category === "agentic" ? t("scenario.about.assistant") : about.category === "protocol" ? t("scenario.about.protocol") : t("scenario.about.tool")}
        </p>
        <ol className={styles.aboutSteps}>
          {about.category === "agentic" && <li>{t("scenario.about.asked")}</li>}
          {about.category === "agentic" && about.expected.length > 0 && <li>{t("scenario.about.expects", { tools: names(about.expected) })}</li>}
          {about.category === "agentic" && about.forbidden.length > 0 && <li>{t("scenario.about.forbids", { tools: names(about.forbidden) })}</li>}
          {about.category !== "agentic" && about.called.length > 0 && <li>{t("scenario.about.calls", { tools: names(about.called) })}</li>}
          <li>{t("scenario.about.checked", { count: all.length })}</li>
        </ol>
        <p className={styles.aboutText}>
          {about.decisive > 0 ? t("scenario.about.verdict", { count: about.decisive }) : t("scenario.about.noVerdict")}
          {about.advisory > 0 && <> {t("scenario.about.advisory", { count: about.advisory })}</>}
          {about.unconfirmed > 0 && <> {t("scenario.about.unconfirmed", { count: about.unconfirmed })}</>}
        </p>
      </section>
      {m.description && <p className={styles.lead}>{m.description}</p>}
      {m.requirements.length > 0 && (
        <div className={styles.inline}>
          <span className={styles.small}>{t("scenario.requirements")}</span>
          {m.requirements.map((r) => (
            <Code key={r}>{r}</Code>
          ))}
        </div>
      )}
      {said.length > 0 && (
        <section className={styles.part}>
          <H className={styles.partTitle}>{t("scenario.userSays")}</H>
          {said.map((message, i) => (
            <p key={i} className={styles.quote} lang="und">
              {message.role === "user" ? "" : `${message.role}: `}
              {message.text}
            </p>
          ))}
        </section>
      )}
      {calls.length > 0 && (
        <section className={styles.part}>
          <H className={styles.partTitle}>{t("scenario.steps")}</H>
          <ol className={styles.rows}>
            {calls.map((s) => (
              <li key={s.id} className={styles.row}>
                <span className={styles.rowHead}>
                  <span className={styles.rowText}>{t("scenario.call", { tool: s.call, arguments: show(s.arguments ?? {}) })}</span>
                  <span className={styles.rowMeta}>
                    <Code plain>{s.id}</Code>
                  </span>
                </span>
              </li>
            ))}
          </ol>
        </section>
      )}
      {acceptance.length > 0 && (
        <section className={styles.part}>
          <H className={styles.partTitle}>{t("scenario.criteria")}</H>
          <ul className={styles.rows}>
            {acceptance.map((c) => (
              <li key={c.id} className={styles.row}>
                <span className={styles.rowHead}>
                  <span className={styles.rowText}>{c.text}</span>
                  <span className={styles.rowMeta}>
                    <Code plain>{c.id}</Code>
                  </span>
                </span>
                <span className={styles.small} title={c.manual ? undefined : c.verifiedBy.join(", ")}>
                  — {c.manual ? t("scenario.manual") : t("scenario.verifiedByCount", { count: c.verifiedBy.length })}
                </span>
              </li>
            ))}
          </ul>
        </section>
      )}
      <section className={styles.part}>
        <H className={styles.partTitle}>{t("scenario.expectations")}</H>
        {all.length === 0 && <p className={styles.lead}>{t("scenario.noExpectations")}</p>}
        {onConfirm && all.some((a) => a.confirmed === false) && (
          <MessageBar intent="warning" layout="multiline">
            <MessageBarBody>{t(onApprove ? "scenario.unconfirmedOneStep" : "scenario.unconfirmedCount", { count: all.filter((a) => a.confirmed === false).length })}</MessageBarBody>
            <MessageBarActions>
              {onApprove
                ? <Button size="small" appearance="primary" disabled={confirming} onClick={onApprove}>{t("scenario.approveNow")}</Button>
                : <Button size="small" appearance="primary" disabled={confirming} onClick={() => onConfirm("all")}>{t("scenario.confirmAll")}</Button>}
            </MessageBarActions>
          </MessageBar>
        )}
        <ul aria-label={t("scenario.expectations")} className={styles.rows} hidden={all.length === 0}>
          {all.map((a) => (
            <li key={`${a.step ?? ""}/${a.id}`} className={mergeClasses(styles.row, a.confirmed === false && styles.unconfirmedRow)}>
              <span className={styles.rowHead}>
                <span className={styles.rowText}>{describe(a, t)}</span>
                <span className={styles.rowMeta}>
                  {a.severity === "advisory" && (
                    <span title={t("scenario.advisoryMeans")}>
                      <Chip tone="neutral">{t("scenario.advisory")}</Chip>
                    </span>
                  )}
                  <Code plain>{a.step ? `${a.step}/${a.id}` : a.id}</Code>
                </span>
              </span>
              {a.confirmed === false && (
                <span className={styles.unconfirmed}>
                  <Warning16Regular aria-hidden="true" /> {t("scenario.unconfirmed")}
                  {onConfirm && (
                    <Button size="small" disabled={confirming} onClick={() => onConfirm(assertionKey(a))}
                      aria-label={t("scenario.confirmOneOf", { id: a.step ? `${a.step}/${a.id}` : a.id })}>
                      {t("scenario.confirmOne")}
                    </Button>
                  )}
                </span>
              )}
            </li>
          ))}
        </ul>
      </section>
    </div>
  );
}

const reviewTone: Record<string, Tone> = { "changes-requested": "warn", comment: "neutral", approve: "good", approved: "good", reject: "bad", rejected: "bad" };

export function ScenarioDetailPage() {
  const { projectKey = "", scenarioKey = "" } = useParams();
  const [params, setParams] = useSearchParams();
  const { t, formatDateTime } = useI18n();
  // A value the Api sends as a code (generated, medium, agentic) in words; a value without a text is shown as it is.
  const word = (group: string, value: string) => {
    const key = `${group}.${value}`;
    const text = t(key as MessageKey);
    return text === key ? value : text;
  };
  const f = useFormat();
  const notify = useNotify();
  const styles = useStyles();
  const client = useClient();
  const queryClient = useQueryClient();
  const me = useMe().data;
  const [tab, setTab] = useState<"business" | "technical">("business");
  const scenario = useScenario(projectKey, scenarioKey);
  const latest = scenario.data?.versions[0]?.number;
  const wanted = Number(params.get("v")) || latest;
  const version = useVersion(projectKey, scenarioKey, wanted);
  const path = { projectKey, scenarioKey };
  const refresh = () => queryClient.invalidateQueries({ predicate: (q) => q.queryKey[1] === projectKey });
  const listHref = `/projects/${encodeURIComponent(projectKey)}/tests${scenario.data ? `?server=${encodeURIComponent(scenario.data.server)}` : ""}`;

  const submit = useMutation({
    mutationFn: (v: Version) =>
      unwrap(client.POST("/api/v1/projects/{projectKey}/scenarios/{scenarioKey}/draft/submit", { params: { path }, headers: { "If-Match": v.etag } })),
    onSuccess: () => {
      notify(t("scenario.submitted"));
      return refresh();
    },
  });
  // A person confirms generated expectations by saving the draft with confirmed: true (audited as an edit by them).
  const confirm = useMutation({
    mutationFn: ({ v, which }: { v: Version; which: string | "all" }) =>
      unwrap(client.PUT("/api/v1/projects/{projectKey}/scenarios/{scenarioKey}/draft", {
        params: { path }, headers: { "If-Match": v.etag },
        body: { content: JSON.stringify(confirmAssertions(v.content as Content, which === "all" ? "all" : new Set([which]))) },
      })),
    onSuccess: () => {
      notify(t("scenario.confirmedNow"));
      return refresh();
    },
  });
  // One person's installation: reading and approving is one action (confirm what is unconfirmed, submit, approve).
  const secondPerson = useSecondPersonNeeded();
  const approve = useMutation({
    mutationFn: (v: Version) => approveNow(client, projectKey, scenarioKey, v),
    onSuccess: () => {
      notify(t("scenario.approvedNow"));
      return refresh();
    },
  });
  const revise = useMutation({
    mutationFn: () => unwrap(client.POST("/api/v1/projects/{projectKey}/scenarios/{scenarioKey}/revisions", { params: { path } })),
    onSuccess: (v) => {
      notify(t("scenario.revised", { number: v.number }));
      setParams({ v: String(v.number) });
      return refresh();
    },
  });

  // Going back to the tests opens the tab this test is in.
  const category = version.data?.category;
  useEffect(() => {
    if (category) rememberKind(projectKey, kindOfCategory(category));
  }, [category, projectKey]);

  const [deleting, setDeleting] = useState(false);
  const navigate = useNavigate();
  const back = { to: listHref, label: t("projectNav.tests") };
  if (scenario.isPending)
    return (
      <>
        <PageHeader title={scenarioKey} back={back} />
        <LoadingState rows={6} />
      </>
    );
  if (scenario.isError)
    return (
      <>
        <PageHeader title={scenarioKey} back={back} />
        <ErrorMessage error={scenario.error} />
      </>
    );
  const s = scenario.data;
  const v = version.data;
  const content = (v?.content ?? {}) as Content;
  const m = metadata(content);
  const current = s.versions[0];
  const isCurrent = v?.number === current?.number;
  // Expectations the AI wrote that decide the result and that no person has confirmed yet: the platform refuses to send
  // such a draft for review, so the page says it before the click instead of after.
  const unconfirmed = v?.state === "draft" ? assertions(content).filter((a) => a.confirmed === false && a.severity !== "advisory").length : 0;
  const maySubmit = !!v && isCurrent && v.state === "draft" && s.status === "active" && hasProject(me, projectKey, "scenarios.submit");

  const mayApproveNow = !!v && isCurrent && !secondPerson && s.status === "active" && (v.state === "draft" || v.state === "in-review")
    && hasProject(me, projectKey, "scenarios.approve") && (v.state === "in-review" || hasProject(me, projectKey, "scenarios.submit"));
  const actions = v && isCurrent && (
    <>
      {mayApproveNow && (
        <Button size="small" appearance="primary" icon={<Checkmark16Regular />} disabled={approve.isPending} onClick={() => approve.mutate(v)}>
          {t("scenario.approveNow")}
        </Button>
      )}
      {["approved", "rejected", "superseded"].includes(v.state) && s.status === "active" && hasProject(me, projectKey, "scenarios.edit") && (
        <Button size="small" icon={<ArrowSync16Regular />} disabled={revise.isPending} onClick={() => revise.mutate()}>
          {t("scenario.newRevision")}
        </Button>
      )}
      {v.state === "draft" && s.status === "active" && hasProject(me, projectKey, "scenarios.submit") && (
        <Button size="small" appearance={mayApproveNow ? "secondary" : "primary"} icon={<Send16Regular />} disabled={submit.isPending || unconfirmed > 0} onClick={() => submit.mutate(v)}>
          {t("scenario.submit")}
        </Button>
      )}
      {v.state === "in-review" && hasProject(me, projectKey, "scenarios.approve") && (
        <ButtonLink appearance="primary" to={`/projects/${encodeURIComponent(projectKey)}/scenarios/${encodeURIComponent(s.key)}/versions/${v.number}/review`}>
          {t("scenario.openReview")}
        </ButtonLink>
      )}
    </>
  );

  const versionColumns: Column<VersionSummary>[] = [
    {
      key: "number",
      header: t("scenarios.version"),
      sort: (x) => x.number,
      cell: (x) => (
        <span className={styles.inline}>
          <Link to={`?v=${x.number}`} aria-current={x.number === v?.number ? "page" : undefined}>
            {t("scenario.versionNumber", { number: x.number })}
          </Link>
          {x.number === v?.number && <Chip tone="info">{t("scenario.shown")}</Chip>}
        </span>
      ),
    },
    { key: "state", header: t("scenario.state"), sort: (x) => x.state, cell: (x) => <StatusBadge label={x.state} /> },
    { key: "origin", header: t("scenario.origin"), sort: (x) => x.origin, cell: (x) => word("scenario.origin", x.origin) },
    { key: "by", header: t("scenario.createdBy"), sort: (x) => x.createdBy.displayName, cell: (x) => x.createdBy.displayName, minor: true },
    {
      key: "created",
      header: t("scenario.created"),
      sort: (x) => x.createdUtc,
      cell: (x) => <span title={formatDateTime(x.createdUtc)}>{f.relative(x.createdUtc)}</span>,
    },
    { key: "hash", header: t("scenario.contentHash"), cell: (x) => <span className={styles.small}><Code plain>{x.contentHash.slice(0, 19)}…</Code></span>, minor: true },
  ];

  return (
    <>
      <PageHeader
        back={back}
        title={
          <>
            {v ? m.title : s.key} <StatusBadge label={s.label} />
          </>
        }
        meta={
          <>
            <Code>{s.key}</Code>
            <span>{s.server}</span>
            {v && <span>{t("scenario.viewing", { number: v.number, state: word("label", v.state).toLocaleLowerCase() })}</span>}
          </>
        }
        action={
          <>
            {actions}
            {v && s.status === "active" && (
              <RunTest key={v.number} projectKey={projectKey} server={s.server} scenario={s.key} version={v.number} assistant={v.category === "agentic"} primary={v.state === "approved"} />
            )}
            {hasProject(me, projectKey, "scenarios.deprecate") && (
              <Button size="small" appearance="subtle" icon={<Delete16Regular />} onClick={() => setDeleting(true)}>{t("tests.delete")}</Button>
            )}
          </>
        }
      />
      <DeleteTest projectKey={projectKey} test={deleting ? { key: s.key, title: m.title || s.key } : null} onClose={() => setDeleting(false)} onDeleted={() => navigate(listHref)} />
      {s.deprecationReason && (
        <MessageBar intent="warning">
          <MessageBarBody>{t("scenario.deprecatedNote", { reason: s.deprecationReason })}</MessageBarBody>
        </MessageBar>
      )}
      {maySubmit && (
        <MessageBar intent={unconfirmed > 0 && !mayApproveNow ? "warning" : "info"} layout="multiline">
          <MessageBarBody>
            {mayApproveNow ? t("scenario.oneStepMeans") : <>{t("scenario.submitMeans")} {unconfirmed > 0 && <strong>{t("scenario.submitBlocked", { count: unconfirmed })}</strong>}</>}
          </MessageBarBody>
        </MessageBar>
      )}
      {submit.isError && <ErrorMessage error={submit.error} />}
      {confirm.isError && <ErrorMessage error={confirm.error} />}
      {approve.isError && <ErrorMessage error={approve.error} />}
      {secondPerson && version.data?.state === "in-review" && me && (version.data.createdBy.id === me.userId || version.data.lastEditedBy.id === me.userId) && (
        <MessageBar intent="info" layout="multiline">
          <MessageBarBody>{t("review.fourEyesMine")}</MessageBarBody>
        </MessageBar>
      )}
      {revise.isError && <ErrorMessage error={revise.error} />}

      <div className={styles.layout}>
        <div className={styles.main}>
          <Section
            first
            title={t("scenario.content")}
            actions={
              v && (
                <TabList size="small" selectedValue={tab} onTabSelect={(_, d) => setTab(d.value as "business" | "technical")}>
                  <Tab value="business">{t("scenario.business")}</Tab>
                  <Tab value="technical">{t("scenario.technical")}</Tab>
                </TabList>
              )
            }
          >
            {version.isPending && <LoadingState rows={6} />}
            {version.isError && <ErrorMessage error={version.error} />}
            {v && (tab === "business" ? (
              <BusinessView content={content}
                onConfirm={isCurrent && v.state === "draft" && s.status === "active" && hasProject(me, projectKey, "scenarios.edit")
                  ? (which) => confirm.mutate({ v, which }) : undefined}
                confirming={confirm.isPending || approve.isPending}
                onApprove={mayApproveNow ? () => approve.mutate(v) : undefined} />
            ) : <CodeBlock code={pretty(content)} label={t("scenario.technical")} />)}
          </Section>

          {v && (
            <Section title={t("scenario.reviews")}>
              {v.reviews.length === 0 && !v.decision ? (
                <EmptyState compact title={t("scenario.noReviews")} />
              ) : (
                <ul className={styles.rows}>
                  {v.reviews.map((r, i) => (
                    <li key={i} className={styles.row}>
                      <span className={styles.rowHead}>
                        <span className={styles.inline}>
                          <Chip tone={reviewTone[r.decision] ?? "neutral"}>{r.decision}</Chip>
                          <strong>{r.reviewer.displayName}</strong>
                        </span>
                        <span className={styles.rowMeta} title={formatDateTime(r.createdUtc)}>
                          {f.relative(r.createdUtc)}
                        </span>
                      </span>
                      {r.comment && <p className={styles.comment}>{r.comment}</p>}
                    </li>
                  ))}
                  {v.decision && (
                    <li className={styles.row}>
                      <span className={styles.inline}>
                        <Chip tone={reviewTone[v.decision.decision] ?? "info"}>{v.decision.decision}</Chip>
                        <strong>
                          {t("scenario.decision", { decision: v.decision.decision, user: v.decision.decidedBy.displayName, when: formatDateTime(v.decision.decidedUtc) })}
                        </strong>
                      </span>
                      {v.decision.justification && <p className={styles.comment}>{v.decision.justification}</p>}
                    </li>
                  )}
                </ul>
              )}
            </Section>
          )}

          <Section title={t("scenario.versions")}>
            <DataTable rows={s.versions} columns={versionColumns} rowKey={(x) => String(x.number)} label={t("scenario.versions")} pageSize={10} />
          </Section>
        </div>

        <aside className={styles.side} aria-label={t("scenario.details")}>
          <Panel>
            <h2 className={styles.panelTitle}>{t("scenario.details")}</h2>
            <Facts
              className={styles.facts}
              items={[
                [t("scenarios.server"), <Code plain key="server">{s.server}</Code>],
                ...(v
                  ? ([
                      [t("scenarios.version"), t("scenario.versionNumber", { number: v.number })],
                      [t("scenario.state"), <StatusBadge key="state" label={v.state} />],
                      [t("scenario.origin"), word("scenario.origin", v.origin)],
                      [t("scenario.type"), word("scenario.type", v.type)],
                      [t("scenario.priority"), word("scenario.priority", v.priority)],
                      [t("scenario.category"), word("scenario.category", v.category)],
                      [t("scenario.createdBy"), v.createdBy.displayName],
                      [t("scenario.created"), formatDateTime(v.createdUtc)],
                      ...(v.submittedUtc ? [[t("scenario.submittedAt"), formatDateTime(v.submittedUtc)] as [ReactNode, ReactNode]] : []),
                      ...(v.decidedUtc ? [[t("scenario.decidedAt"), formatDateTime(v.decidedUtc)] as [ReactNode, ReactNode]] : []),
                    ] as [ReactNode, ReactNode][])
                  : []),
                [t("scenarios.approved"), s.approvedVersion == null ? "—" : t("scenario.versionNumber", { number: s.approvedVersion })],
                ...(v && v.tags.length > 0 ? [[t("scenarios.tags"), v.tags.join(", ")] as [ReactNode, ReactNode]] : []),
                ...(v ? [[t("scenario.contentHash"), <Code plain key="hash">{v.contentHash}</Code>] as [ReactNode, ReactNode]] : []),
              ]}
            />
          </Panel>
        </aside>
      </div>
    </>
  );
}
