import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Skeleton,
  SkeletonItem,
  Toast,
  ToastBody,
  ToastTitle,
  makeStyles,
  mergeClasses,
  tokens,
  useToastController,
} from "@fluentui/react-components";
import { useLayoutEffect, useRef, type ReactNode } from "react";
import { ApiError } from "../api";
import { useI18n } from "../i18n";
import type { MessageKey } from "../messages";

const useStyles = makeStyles({
  empty: {
    display: "grid",
    justifyItems: "center",
    textAlign: "center",
    gap: tokens.spacingVerticalS,
    padding: `${tokens.spacingVerticalXXL} ${tokens.spacingHorizontalL}`,
    border: `1px dashed ${tokens.colorNeutralStroke1}`,
    borderRadius: tokens.borderRadiusLarge,
    color: tokens.colorNeutralForeground2,
  },
  emptyCompact: { padding: `${tokens.spacingVerticalL} ${tokens.spacingHorizontalL}` },
  emptyIcon: {
    display: "inline-flex",
    alignItems: "center",
    justifyContent: "center",
    width: "36px",
    height: "36px",
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground3,
    color: tokens.colorNeutralForeground2,
    fontSize: "20px",
  },
  emptyTitle: { margin: 0, fontWeight: tokens.fontWeightSemibold, color: tokens.colorNeutralForeground1 },
  emptyText: { margin: 0, maxWidth: "52ch", color: tokens.colorNeutralForeground3 },
  loading: { display: "grid", gap: tokens.spacingVerticalS, paddingBlock: tokens.spacingVerticalS },
  row: { display: "grid", gridTemplateColumns: "2fr 1fr 1fr 1fr", gap: tokens.spacingHorizontalL },
  hidden: { position: "absolute", width: "1px", height: "1px", overflow: "hidden", clip: "rect(0, 0, 0, 0)", whiteSpace: "nowrap" },
  detail: { display: "block", marginBlockStart: "2px", color: tokens.colorNeutralForeground3, fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200 },
});

/** Nothing to show yet: what this place is for and the one action that fills it. */
export function EmptyState({
  icon,
  title,
  children,
  action,
  compact,
}: {
  icon?: ReactNode;
  title: ReactNode;
  children?: ReactNode;
  action?: ReactNode;
  compact?: boolean;
}) {
  const styles = useStyles();
  return (
    <div className={mergeClasses(styles.empty, compact && styles.emptyCompact)}>
      {icon && (
        <span className={styles.emptyIcon} aria-hidden="true">
          {icon}
        </span>
      )}
      <p className={styles.emptyTitle}>{title}</p>
      {children && <p className={styles.emptyText}>{children}</p>}
      {action}
    </div>
  );
}

/** Skeleton rows while data loads; screen readers hear "Loading…". */
export function LoadingState({ rows = 4, label }: { rows?: number; label?: string }) {
  const styles = useStyles();
  const { t } = useI18n();
  return (
    <div className={styles.loading} role="status" aria-live="polite">
      <span className={styles.hidden}>{label ?? t("app.loading")}</span>
      <Skeleton aria-hidden="true">
        {Array.from({ length: rows }, (_, i) => (
          <div key={i} className={styles.row}>
            <SkeletonItem size={16} />
            <SkeletonItem size={16} />
            <SkeletonItem size={16} />
            <SkeletonItem size={16} />
          </div>
        ))}
      </Skeleton>
    </div>
  );
}

/**
 * A failed call in words: a known problem code in the reader's language, with the Api's own sentence as the detail
 * (it may name pools, scenarios …); otherwise the Api's sentence.
 */
export function ErrorMessage({ error, title }: { error: unknown; title?: ReactNode }) {
  const { t } = useI18n();
  const styles = useStyles();
  const detail = error instanceof Error ? error.message : String(error);
  const code = error instanceof ApiError ? error.problem?.type?.split(":").pop() : undefined;
  const known = code ? t(`problem.${code}` as MessageKey) : undefined;
  // The Api's own sentence is appended as detail because it often names what is wrong; where it only repeats the
  // explanation in English ("Four-eyes rule: …" under a Turkish text, 2026-12-21) it is left out.
  const repeats = code === "four-eyes";
  return (
    <MessageBar intent="error" layout="multiline">
      <MessageBarBody>
        {title && <MessageBarTitle>{title}</MessageBarTitle>}
        {known && known !== `problem.${code}` ? (
          <>
            {known} {!repeats && <small className={styles.detail}>{t("app.errorDetail", { detail })}</small>}
          </>
        ) : (
          t("app.error", { detail })
        )}
      </MessageBarBody>
    </MessageBar>
  );
}

/**
 * Gives the keyboard focus back when a dialog closes: to the control that opened it, or — when that control is gone
 * or disabled by what the dialog did — to the page's main region. The dialogs here are mounted only while open (see
 * below), so Fluent's own hand-back never runs: without this the focus fell to the top of the page after every
 * confirmation, and a person using the keyboard or a screen reader lost their place (WCAG 2.4.3).
 */
export function useReturnFocus(open: boolean) {
  const opener = useRef<HTMLElement | null>(null);
  const wasOpen = useRef(false);
  // Noted while rendering, not in an effect: a dialog whose field takes the focus as it is mounted (autoFocus) has it
  // before any effect runs, and the "opener" would then be a field of the dialog itself.
  if (open && !wasOpen.current && opener.current === null) {
    const active = document.activeElement;
    opener.current = active instanceof HTMLElement && active !== document.body ? active : null;
  }
  useLayoutEffect(() => {
    if (!open && wasOpen.current) {
      const element = opener.current;
      opener.current = null;
      const usable = element !== null && element.isConnected && !element.matches(":disabled");
      (usable ? element : document.getElementById("content"))?.focus();
      if (usable) followIfItGoes(element);
    }
    wasOpen.current = open;
  }, [open]);
}

/**
 * What a confirmation does often removes or disables the very control that asked for it a moment later: the row of a
 * deleted item, a "cancel" button once the cancellation is requested. The browser then drops the focus to the top of
 * the page. Until the person moves on (or ten seconds pass), the control is watched; when it goes while it still
 * holds the focus, the focus moves to the page's main region instead of nowhere.
 */
function followIfItGoes(element: HTMLElement) {
  const stop = () => {
    observer.disconnect();
    document.removeEventListener("focusin", movedOn, true);
    window.clearTimeout(timer);
  };
  const observer = new MutationObserver(() => {
    if (element.isConnected && !element.matches(":disabled")) return;
    stop();
    const active = document.activeElement;
    if (active === null || active === document.body || active === element) document.getElementById("content")?.focus();
  });
  const movedOn = (event: FocusEvent) => {
    if (event.target !== element) stop();
  };
  const timer = window.setTimeout(stop, 10_000);
  observer.observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ["disabled"] });
  document.addEventListener("focusin", movedOn, true);
}

/** A modal question before something that cannot be undone. The confirm button names the action. */
export function ConfirmDialog({
  open,
  title,
  children,
  confirmLabel,
  onConfirm,
  onCancel,
  danger = true,
  busy,
}: {
  open: boolean;
  title: ReactNode;
  children?: ReactNode;
  confirmLabel: string;
  onConfirm(): void;
  onCancel(): void;
  danger?: boolean;
  busy?: boolean;
}) {
  const { t } = useI18n();
  useReturnFocus(open);
  // Mounted only while open: a mounted Fluent Dialog makes Tabster add focusable helpers to <body> for every page.
  if (!open) return null;
  return (
    <Dialog open={open} onOpenChange={(_, d) => !d.open && onCancel()} modalType="alert">
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{title}</DialogTitle>
          {children && <DialogContent>{children}</DialogContent>}
          <DialogActions>
            <Button appearance="secondary" onClick={onCancel}>
              {t("common.cancel")}
            </Button>
            <Button appearance="primary" className={danger ? "sentinel-danger" : undefined} onClick={onConfirm} disabled={busy}>
              {confirmLabel}
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

export const toasterId = "sentinel-toaster";

/** Short confirmations ("Saved", "Copied") in the corner; errors stay inline next to what failed. */
export function useNotify() {
  const { dispatchToast } = useToastController(toasterId);
  return (text: ReactNode, intent: "success" | "info" | "warning" | "error" = "success", body?: ReactNode) =>
    dispatchToast(
      <Toast>
        <ToastTitle>{text}</ToastTitle>
        {body && <ToastBody>{body}</ToastBody>}
      </Toast>,
      { intent, timeout: 4000 },
    );
}
