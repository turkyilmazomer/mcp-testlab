import { Button, makeStyles, tokens, type ButtonProps } from "@fluentui/react-components";
import { Add16Regular } from "@fluentui/react-icons";
import { useState, type MouseEvent, type ReactNode } from "react";
import { useHref, useLinkClickHandler } from "react-router";
import { useI18n } from "../i18n";

/** A link that looks like a button (a page's main action that leads somewhere): one element, router navigation. */
export function ButtonLink({
  to,
  children,
  appearance = "secondary",
  size = "small",
  icon,
  className,
}: {
  to: string;
  children?: ReactNode;
  appearance?: ButtonProps["appearance"];
  size?: ButtonProps["size"];
  icon?: ButtonProps["icon"];
  className?: string;
}) {
  const href = useHref(to);
  const onClick = useLinkClickHandler<HTMLAnchorElement>(to);
  return (
    <Button as="a" href={href} onClick={(e: MouseEvent<HTMLAnchorElement>) => onClick(e)} appearance={appearance} size={size} icon={icon} className={className}>
      {children}
    </Button>
  );
}

const useRevealStyles = makeStyles({
  open: { display: "grid", gap: tokens.spacingVerticalS, justifyItems: "start", "& > :first-child": { width: "100%" } },
  closed: { marginBlock: tokens.spacingVerticalS },
});

/**
 * A form that adds something, behind one button until it is wanted (lists stood beside forms
 * nobody had asked for). The same on every page; `open` shows it without the button, e.g. when the list is empty.
 */
export function Reveal({ label, open = false, onClose, children }: { label: string; open?: boolean; onClose?: () => void; children: ReactNode }) {
  const styles = useRevealStyles();
  const { t } = useI18n();
  const [asked, setAsked] = useState(open);
  // Once shown it stays until it is closed: adding the first one ends "the list is empty", and the form with what it
  // just did (the steps, "saved") must not vanish at that moment.
  if (open && !asked) setAsked(true);
  if (!open && !asked)
    return (
      <div className={styles.closed}>
        <Button icon={<Add16Regular />} onClick={() => setAsked(true)}>{label}</Button>
      </div>
    );
  return (
    <div className={styles.open}>
      {children}
      {(asked || onClose) && (
        <Button appearance="subtle" onClick={() => { setAsked(false); onClose?.(); }}>{t("common.close")}</Button>
      )}
    </div>
  );
}
