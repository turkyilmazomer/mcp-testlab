import { Button, Checkbox, Field, MessageBar, MessageBarBody, Textarea, makeStyles, mergeClasses, tokens } from "@fluentui/react-components";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { Link, useParams } from "react-router";
import { unwrap, useClient, useMe } from "../api";
import { useI18n } from "../i18n";
import { useSecondPersonNeeded } from "../installation";
import type { MessageKey } from "../messages";
import { diffLines, pretty, type Content } from "../scenarios/content";
import { Code, ConfirmDialog, ErrorMessage, LoadingState, PageHeader, Panel, Section } from "../ui";
import { BusinessView, CodeBlock, useScenario, useVersion } from "./ScenarioDetail";
import { StatusBadge } from "./Scenarios";

const useStyles = makeStyles({
  columns: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(min(24rem, 100%), 1fr))",
    gap: tokens.spacingHorizontalL,
    alignItems: "start",
  },
  columnTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold, display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS },
  subTitle: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  line: { display: "block", paddingInline: tokens.spacingHorizontalXS, minHeight: "1.55em" },
  added: { backgroundColor: tokens.colorPaletteGreenBackground1, color: tokens.colorPaletteGreenForeground1 },
  removed: { backgroundColor: tokens.colorPaletteRedBackground1, color: tokens.colorPaletteRedForeground1, textDecorationLine: "line-through" },
  gap: { color: tokens.colorNeutralForeground3, fontStyle: "italic" },
  decision: { display: "grid", gap: tokens.spacingVerticalM, maxWidth: "52rem" },
  checklist: { display: "grid", gap: "2px" },
  binds: { margin: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, overflowWrap: "anywhere" },
  actions: { display: "flex", gap: tokens.spacingHorizontalS, flexWrap: "wrap", alignItems: "center" },
  grow: { flexGrow: 1 },
  count: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, fontVariantNumeric: "tabular-nums" },
});

/** USER-WORKFLOWS §3.3 review checklist. Confirmed items are recorded with an approval (in its justification, which is audited). */
const checklist = ["behaviour", "criteria", "personalData", "sideEffects", "values"] as const;

type Action = "approve" | "reject" | "changes" | "comment";

/**
 * Review (USER-WORKFLOWS §3.1, §3.3): the version in review beside the previously approved one, its changes, a checklist,
 * and the decision. The decision binds to the content hash shown; four-eyes and the interactive-session rule are the Api's.
 */
export function ReviewPage() {
  const { projectKey = "", scenarioKey = "", number = "" } = useParams();
  const { t } = useI18n();
  const me = useMe().data;
  const styles = useStyles();
  const client = useClient();
  const queryClient = useQueryClient();
  const scenario = useScenario(projectKey, scenarioKey);
  const version = useVersion(projectKey, scenarioKey, Number(number));
  const approvedNumber = scenario.data?.approvedVersion ?? undefined;
  const approved = useVersion(projectKey, scenarioKey, approvedNumber !== undefined && approvedNumber !== Number(number) ? approvedNumber : undefined);
  const [checked, setChecked] = useState<Set<string>>(new Set());
  const [comment, setComment] = useState("");
  const secondPerson = useSecondPersonNeeded();
  const [problem, setProblem] = useState<MessageKey | null>(null);
  const [confirmReject, setConfirmReject] = useState(false);

  const path = { projectKey, scenarioKey, number: Number(number) };
  const done = () => queryClient.invalidateQueries({ predicate: (q) => q.queryKey[1] === projectKey });
  const decide = useMutation({
    mutationFn: async (action: Action) => {
      const v = version.data!;
      if (action === "approve") {
        const confirmed = checked.size > 0 ? `Checklist confirmed: ${checklist.filter((c) => checked.has(c)).join(", ")}.` : "Approved without the checklist (no second person is required on this installation).";
        return unwrap(client.POST("/api/v1/projects/{projectKey}/scenarios/{scenarioKey}/versions/{number}/approve", {
          params: { path }, body: { contentHash: v.contentHash, justification: comment.trim() ? `${comment.trim()}\n${confirmed}` : confirmed },
        }));
      }
      if (action === "reject")
        return unwrap(client.POST("/api/v1/projects/{projectKey}/scenarios/{scenarioKey}/versions/{number}/reject", {
          params: { path }, body: { contentHash: v.contentHash, justification: comment.trim() },
        }));
      return unwrap(client.POST("/api/v1/projects/{projectKey}/scenarios/{scenarioKey}/versions/{number}/reviews", {
        params: { path }, body: { decision: action === "changes" ? "changes-requested" : "comment", comment: comment.trim() },
      }));
    },
    onSuccess: () => {
      setComment("");
      setConfirmReject(false);
      return done();
    },
  });

  const act = (action: Action) => {
    // The checklist is what a second reader vouches for; where one person writes and approves it is an aid, not a gate.
    if (action === "approve" && secondPerson && checked.size < checklist.length) return setProblem("review.checklistNeeded");
    if (action !== "approve" && !comment.trim()) return setProblem("review.commentNeeded");
    setProblem(null);
    // Rejecting ends this version for good: ask first.
    if (action === "reject") return setConfirmReject(true);
    decide.mutate(action);
  };

  const scenarioHref = `/projects/${encodeURIComponent(projectKey)}/scenarios/${encodeURIComponent(scenarioKey)}`;
  const title = t("review.title", { key: scenarioKey, number });
  if (scenario.isPending || version.isPending)
    return (
      <>
        <PageHeader title={title} back={{ to: scenarioHref, label: scenarioKey }} />
        <LoadingState rows={6} />
      </>
    );
  if (scenario.isError || version.isError)
    return (
      <>
        <PageHeader title={title} back={{ to: scenarioHref, label: scenarioKey }} />
        <ErrorMessage error={scenario.error ?? version.error} />
      </>
    );
  const v = version.data;
  // Four-eyes: the author and the last editor of a version cannot decide on it; say so before they try.
  const mine = secondPerson && !!me && (v.createdBy.id === me.userId || v.lastEditedBy.id === me.userId);
  const content = v.content as Content;
  const backTo = `${scenarioHref}?v=${v.number}`;
  const diff = approved.data ? diffLines(pretty(approved.data.content as Content), pretty(content)) : null;
  const changed = diff ? diff.filter((l) => l.op !== " ").length : 0;
  // Unchanged lines are shown only near a change (two lines of context); a gap marks what is left out.
  const shown = diff?.map((line, i, all) => ({ line, keep: line.op !== " " || all.slice(Math.max(0, i - 2), i + 3).some((x) => x.op !== " ") }));

  return (
    <>
      <PageHeader
        back={{ to: backTo, label: scenarioKey }}
        title={
          <>
            {t("review.title", { key: scenarioKey, number: v.number })} <StatusBadge label={v.state} />
          </>
        }
        meta={
          <>
            <span>{t("scenario.contentHash")}</span>
            <Code>{v.contentHash}</Code>
          </>
        }
      />
      {v.state !== "in-review" && (
        <MessageBar intent="info">
          <MessageBarBody>{t("review.notInReview", { number: v.number, state: v.state })}</MessageBarBody>
        </MessageBar>
      )}

      {approvedNumber === undefined || approvedNumber === v.number ? (
        <Section first={v.state === "in-review"} title={t("review.content")} description={t("review.firstVersion")}>
          <BusinessView content={content} />
        </Section>
      ) : (
        <Section first={v.state === "in-review"} title={t("review.changesTitle", { number: approvedNumber })}>
          {approved.isPending && <LoadingState rows={6} />}
          {approved.isError && <ErrorMessage error={approved.error} />}
          {approved.data && (
            <>
              <div className={styles.columns}>
                <Panel label={t("scenario.versionNumber", { number: approvedNumber })}>
                  <h3 className={styles.columnTitle}>
                    {t("scenario.versionNumber", { number: approvedNumber })} <StatusBadge label="approved" />
                  </h3>
                  <BusinessView content={approved.data.content as Content} level={4} />
                </Panel>
                <Panel label={t("scenario.versionNumber", { number: v.number })}>
                  <h3 className={styles.columnTitle}>
                    {t("scenario.versionNumber", { number: v.number })} <StatusBadge label={v.state} />
                  </h3>
                  <BusinessView content={content} level={4} />
                </Panel>
              </div>
              <div className={styles.actions}>
                <h3 className={styles.subTitle}>{t("scenario.technical")}</h3>
                <span className={styles.count}>{t("review.changedLines", { count: changed })}</span>
              </div>
              <CodeBlock code={diff!.map((l) => `${l.op} ${l.text}`).join("\n")} label={t("review.compare", { number: approvedNumber })} format="diff">
                {shown!.map(({ line, keep }, i) =>
                  keep ? (
                    <span key={i} className={mergeClasses(styles.line, line.op === "+" && styles.added, line.op === "-" && styles.removed)}>
                      {line.op} {line.text}
                    </span>
                  ) : shown![i - 1]?.keep !== false ? (
                    <span key={i} className={mergeClasses(styles.line, styles.gap)} aria-hidden="true">
                      ⋯
                    </span>
                  ) : null,
                )}
              </CodeBlock>
            </>
          )}
        </Section>
      )}

      {v.state === "in-review" && (
        <Section title={t("review.decision")} description={t("review.decisionHint")}>
          {mine && (
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>{t("review.fourEyesMine")}</MessageBarBody>
            </MessageBar>
          )}
          <Panel>
            <div className={styles.decision}>
              <h3 className={styles.subTitle}>{t(secondPerson ? "review.checklist" : "review.checklistOptional")}</h3>
              <div className={styles.checklist}>
                {checklist.map((item) => (
                  <Checkbox
                    key={item}
                    label={t(`review.check.${item}` as MessageKey)}
                    checked={checked.has(item)}
                    onChange={(_, d) =>
                      setChecked((prev) => {
                        const next = new Set(prev);
                        if (d.checked) next.add(item);
                        else next.delete(item);
                        return next;
                      })
                    }
                  />
                ))}
              </div>
              <Field label={t("review.comment")}>
                <Textarea value={comment} onChange={(_, d) => setComment(d.value)} resize="vertical" rows={3} />
              </Field>
              <p className={styles.binds}>{t("review.bindsTo", { hash: v.contentHash })}</p>
              <div className={styles.actions}>
                <Button appearance="primary" disabled={decide.isPending} onClick={() => act("approve")}>
                  {t("review.approve")}
                </Button>
                <Button disabled={decide.isPending} onClick={() => act("changes")}>
                  {t("review.requestChanges")}
                </Button>
                <Button appearance="subtle" disabled={decide.isPending} onClick={() => act("comment")}>
                  {t("review.addComment")}
                </Button>
                <span className={styles.grow} />
                <Button disabled={decide.isPending} onClick={() => act("reject")}>
                  {t("review.reject")}
                </Button>
              </div>
              {problem && (
                <MessageBar intent="warning">
                  <MessageBarBody>{t(problem)}</MessageBarBody>
                </MessageBar>
              )}
            </div>
          </Panel>
        </Section>
      )}
      {decide.isSuccess && (
        <MessageBar intent="success">
          <MessageBarBody>
            {t("review.done")} <Link to={backTo}>{scenarioKey}</Link>
          </MessageBarBody>
        </MessageBar>
      )}
      {decide.isError && <ErrorMessage error={decide.error} />}

      <ConfirmDialog
        open={confirmReject}
        title={t("review.rejectTitle", { number: v.number })}
        confirmLabel={t("review.reject")}
        busy={decide.isPending}
        onConfirm={() => decide.mutate("reject")}
        onCancel={() => setConfirmReject(false)}
      >
        {t("review.rejectText")}
      </ConfirmDialog>
    </>
  );
}
