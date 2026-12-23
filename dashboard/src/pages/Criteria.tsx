import { makeStyles, tokens } from "@fluentui/react-components";
import { useQuery } from "@tanstack/react-query";
import { unwrap, useClient } from "../api";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";
import { useEvidenceText } from "../reasons";
import { Chip, EmptyState, ErrorMessage, LoadingState, Section, useValueLabel, type Tone } from "../ui";

const useStyles = makeStyles({
  scenarios: { display: "grid", gap: tokens.spacingVerticalM },
  scenario: {
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusLarge,
    backgroundColor: tokens.colorNeutralBackground1,
    overflow: "hidden",
  },
  head: {
    display: "flex",
    alignItems: "center",
    justifyContent: "space-between",
    gap: tokens.spacingHorizontalM,
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  title: { margin: 0, fontSize: tokens.fontSizeBase300, fontWeight: tokens.fontWeightSemibold },
  count: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, fontVariantNumeric: "tabular-nums", whiteSpace: "nowrap" },
  list: { listStyleType: "none", margin: 0, padding: 0 },
  criterion: {
    display: "grid",
    gridTemplateColumns: "minmax(7.5rem, max-content) minmax(0, 1fr)",
    gap: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalM}`,
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    ":first-child": { borderTop: "none" },
    alignItems: "start",
  },
  text: { display: "grid", gap: tokens.spacingVerticalXS, minWidth: 0 },
  hint: { color: tokens.colorNeutralForeground3 },
  none: { margin: 0, padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`, color: tokens.colorNeutralForeground3 },
  checks: { listStyleType: "none", margin: 0, padding: 0, display: "grid", gap: tokens.spacingVerticalXS },
  check: { display: "grid", gap: "2px", paddingInlineStart: tokens.spacingHorizontalM, borderLeft: `2px solid ${tokens.colorNeutralStroke2}` },
  assertion: { fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200 },
  trials: { listStyleType: "none", margin: 0, padding: 0, display: "grid", gap: "2px" },
  message: { whiteSpace: "pre-wrap", overflowWrap: "anywhere", fontSize: tokens.fontSizeBase200, color: tokens.colorNeutralForeground2 },
});

const tones: Record<string, Tone> = { passed: "good", failed: "bad", partial: "warn", manual: "info", "not-evaluated": "neutral" };

/**
 * Expected vs actual per acceptance criterion (USER-WORKFLOWS §3.5, tester lens): each criterion across the evaluated
 * trials, with its verifying assertions' outcome and message (expected and actual, masked) per trial.
 */
export function CriteriaSection({ projectKey, executionId, target }: { projectKey: string; executionId: string; target(ordinal: number): string }) {
  const { t } = useI18n();
  const label = useValueLabel();
  const evidenceText = useEvidenceText();
  const styles = useStyles();
  const client = useClient();
  const criteria = useQuery({
    queryKey: ["execution-criteria", projectKey, executionId],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}/executions/{executionId}/criteria", { params: { path: { projectKey, executionId } } })),
  });
  if (criteria.isPending) return <LoadingState rows={3} />;
  if (criteria.isError) return <ErrorMessage error={criteria.error} />;
  // Scenarios without criteria (tool tests usually have none) are counted, not listed one box each.
  const withCriteria = criteria.data.scenarios.filter((s) => s.criteria.length > 0);
  return (
    <Section id="criteria" title={t("results.criteria")} description={t("results.criteriaHint")}>
      {criteria.data.scenarios.length === 0 && <EmptyState compact title={t("results.noScenarios")} />}
      {criteria.data.scenarios.length > 0 && withCriteria.length === 0 && <p className={styles.none}>{t("results.noCriteriaAny")}</p>}
      {withCriteria.length > 0 && withCriteria.length < criteria.data.scenarios.length && (
        <p className={styles.none}>{t("results.someWithoutCriteria", { count: String(criteria.data.scenarios.length - withCriteria.length) })}</p>
      )}
      <div className={styles.scenarios}>
        {withCriteria.map((s) => {
          const heading = t("results.target", { scenario: s.title, target: target(s.targetOrdinal) });
          const met = s.criteria.filter((c) => c.outcome === "passed").length;
          return (
            <section key={`${s.scenario}/${s.targetOrdinal}`} aria-label={heading} className={styles.scenario}>
              <div className={styles.head}>
                <h3 className={styles.title}>{heading}</h3>
                {s.criteria.length > 0 && <span className={styles.count}>{t("results.metCount", { met, total: s.criteria.length })}</span>}
              </div>
              <ul className={styles.list}>
                {s.criteria.map((c) => (
                  <li key={c.id} className={styles.criterion}>
                    <span>
                      <Chip tone={tones[c.outcome] ?? "info"}>{t(`results.outcome.${c.outcome}` as MessageKey)}</Chip>
                    </span>
                    <div className={styles.text}>
                      <span>
                        {c.text}
                        {!c.manual && c.trialsEvaluated > 0 && <span className={styles.hint}> — {t("results.met", { met: c.trialsMet, total: c.trialsEvaluated })}</span>}
                      </span>
                      {c.checks.length > 0 && (
                        <ul className={styles.checks}>
                          {c.checks.map((check) => (
                            <li key={check.assertion} className={styles.check}>
                              <span>
                                <span className={styles.assertion}>{check.assertion}</span> <span className={styles.hint}>({check.type})</span>
                              </span>
                              <ul className={styles.trials}>
                                {check.trials.map((trial) => (
                                  <li key={trial.trial} className={styles.message}>
                                    {t("results.trial", { n: trial.trial, outcome: label("outcome", trial.outcome) })}
                                    {trial.message ? ` — ${evidenceText(trial.message)}` : ""}
                                  </li>
                                ))}
                              </ul>
                            </li>
                          ))}
                        </ul>
                      )}
                    </div>
                  </li>
                ))}
              </ul>
            </section>
          );
        })}
      </div>
    </Section>
  );
}
