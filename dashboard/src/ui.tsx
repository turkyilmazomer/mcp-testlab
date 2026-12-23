import { Button, makeStyles, tokens } from "@fluentui/react-components";
import { useState } from "react";
import { useI18n } from "./i18n";
import type { MessageKey } from "./messages";

export { Code, Facts, Grid, Kbd, Muted, PageHeader, Panel, Section, Toolbar } from "./ds/layout";
export { Chip, Meter, StatCard, StatGrid, StatusDot, type Tone } from "./ds/status";
export { ConfirmDialog, EmptyState, ErrorMessage, LoadingState, toasterId, useNotify, useReturnFocus } from "./ds/feedback";
export { ButtonLink, Reveal } from "./ds/actions";
export { useFormat } from "./ds/format";
export { DataTable, type Column } from "./ds/table";

const useStyles = makeStyles({
  factValue: { margin: 0, overflowWrap: "anywhere" },
  guide: { display: "grid", gridTemplateColumns: "max-content 1fr", columnGap: tokens.spacingHorizontalL, rowGap: tokens.spacingVerticalXS, margin: 0 },
});

/**
 * A value the Api sends as a code (an outcome, a run status, a failure category) in words: "{group}.{value}" from the
 * catalog, or the code itself when the catalog has no entry for it (a value added later is still shown).
 */
export function useValueLabel() {
  const { t } = useI18n();
  return (group: "outcome" | "runStatus" | "failure", value: string) => {
    const key = `${group}.${value}`;
    const text = t(key as MessageKey);
    return text === key ? value : text;
  };
}

export const classifications = ["public", "internal", "confidential", "restricted"] as const;

/** "internal" → "Internal (company only)". */
export function useClassification() {
  const { t } = useI18n();
  return (value: string) => t(`classification.${value}` as MessageKey);
}

/** What each data class means, and what a provider's "highest data class" decides. */
export function ClassificationGuide({ forProviders = false }: { forProviders?: boolean }) {
  const { t } = useI18n();
  const styles = useStyles();
  return (
    <>
      <p>{forProviders ? t("classification.providerIntro") : t("classification.projectIntro")}</p>
      <dl className={styles.guide}>
        {classifications.map((c) => (
          <div key={c} style={{ display: "contents" }}>
            <dt>
              <strong>{t(`classification.${c}` as MessageKey)}</strong>
            </dt>
            <dd className={styles.factValue}>{t(`classification.${c}.means` as MessageKey)}</dd>
          </div>
        ))}
      </dl>
    </>
  );
}

const useCommandStyles = makeStyles({
  block: { display: "flex", alignItems: "flex-start", gap: tokens.spacingHorizontalS, margin: `${tokens.spacingVerticalXS} 0` },
  code: {
    flexGrow: 1, margin: 0, padding: tokens.spacingVerticalS, fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200,
    backgroundColor: tokens.colorNeutralBackground3, borderRadius: tokens.borderRadiusMedium, whiteSpace: "pre-wrap", overflowWrap: "anywhere",
  },
});

/** A command to type, in a box that keeps it on its own, with a button that copies it. */
export function CommandBlock({ command }: { command: string }) {
  const { t } = useI18n();
  const styles = useCommandStyles();
  const [copied, setCopied] = useState(false);
  const copy = async () => {
    await navigator.clipboard?.writeText(command);
    setCopied(true);
  };
  return (
    <div className={styles.block}>
      <pre className={styles.code}>
        <code>{command}</code>
      </pre>
      <Button size="small" onClick={() => void copy()} aria-label={`${t("common.copy")}: ${command}`}>
        {copied ? t("common.copied") : t("common.copy")}
      </Button>
    </div>
  );
}
