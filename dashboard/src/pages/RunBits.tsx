import type { Schemas } from "../api";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";
import { StatusDot } from "../ui";
import { OutcomeBadge, terminal } from "./Executions";

/** A run's outcome once it ended, its progress word while it goes on. */
export function RunState({ run }: { run: Schemas["ExecutionSummaryDto"] }) {
  const { t } = useI18n();
  if (terminal(run.status)) return <OutcomeBadge value={run.verdict} />;
  return <StatusDot tone="info">{t(`runStatus.${run.status}` as MessageKey)}</StatusDot>;
}

/** "3 of 4 passed", and how many could not be evaluated when there are any: words, not "3 ✓ · 1 ✗ · 0 ! / 4". */
export function Counts({ run }: { run: Schemas["ExecutionSummaryDto"] }) {
  const { t } = useI18n();
  const c = run.counters;
  return (
    <span title={t("executions.counters", { ...c })}>
      {t("runs.passedOf", { passed: c.passed, total: c.total })}
      {c.errored > 0 && ` · ${t("runs.errored", { count: c.errored })}`}
    </span>
  );
}
