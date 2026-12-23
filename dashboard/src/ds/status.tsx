import { Badge, makeStyles, mergeClasses, tokens } from "@fluentui/react-components";
import type { ReactNode } from "react";
import { Link } from "react-router";

export type Tone = "good" | "warn" | "bad" | "neutral" | "info";

const toneColor = {
  good: "success",
  warn: "warning",
  bad: "danger",
  neutral: "subtle",
  info: "brand",
} as const;

const useChipStyles = makeStyles({
  neutral: { backgroundColor: tokens.colorNeutralBackground5, color: tokens.colorNeutralForeground2 },
});

/** A small status label. Tint, rounded rectangle: one shape for every status in the product. */
export function Chip({ tone, children, className }: { tone: Tone; children: ReactNode; className?: string }) {
  const chip = useChipStyles();
  return (
    <Badge appearance="tint" shape="rounded" color={toneColor[tone]} className={mergeClasses("sentinel-soft", tone === "neutral" && chip.neutral, className)}>
      {children}
    </Badge>
  );
}

const useStyles = makeStyles({
  dot: { display: "inline-flex", alignItems: "center", gap: "6px", whiteSpace: "nowrap" },
  mark: { width: "8px", height: "8px", borderRadius: "50%", flexShrink: 0 },
  ring: { boxShadow: `0 0 0 3px ${tokens.colorNeutralBackground3}` },
  good: { backgroundColor: tokens.colorStatusSuccessForeground1 },
  warn: { backgroundColor: tokens.colorStatusWarningForeground1 },
  bad: { backgroundColor: tokens.colorStatusDangerForeground1 },
  neutral: { backgroundColor: tokens.colorNeutralForeground4 },
  info: { backgroundColor: tokens.colorBrandForeground1 },

  stat: {
    display: "grid",
    gap: "6px",
    alignContent: "start",
    padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`,
    minWidth: 0,
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusLarge,
    textDecoration: "none",
    color: "inherit",
  },
  statLink: { ":hover": { border: `1px solid ${tokens.colorNeutralStroke1Hover}`, backgroundColor: tokens.colorNeutralBackground1Hover } },
  statLabel: {
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalXS,
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightMedium,
  },
  statValue: {
    fontSize: "24px",
    lineHeight: "30px",
    fontWeight: tokens.fontWeightSemibold,
    letterSpacing: "-0.02em",
    fontVariantNumeric: "tabular-nums",
    display: "flex",
    alignItems: "baseline",
    gap: tokens.spacingHorizontalS,
  },
  statUnit: { fontSize: tokens.fontSizeBase300, color: tokens.colorNeutralForeground3, fontWeight: tokens.fontWeightRegular },
  statHint: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, display: "flex", alignItems: "center", gap: "6px", flexWrap: "wrap" },
  valueGood: { color: tokens.colorStatusSuccessForeground1 },
  valueBad: { color: tokens.colorStatusDangerForeground1 },
  valueWarn: { color: tokens.colorStatusWarningForeground1 },
  statGrid: { display: "grid", gap: tokens.spacingHorizontalM, gridTemplateColumns: "repeat(auto-fill, minmax(min(10rem, 100%), 1fr))" },

  meter: { display: "flex", height: "6px", borderRadius: "3px", overflow: "hidden", backgroundColor: tokens.colorNeutralBackground5 },
});

/** A coloured dot with its meaning in words beside it (colour is never the only signal). */
export function StatusDot({ tone, children, className }: { tone: Tone; children: ReactNode; className?: string }) {
  const styles = useStyles();
  return (
    <span className={mergeClasses(styles.dot, className)}>
      <span className={mergeClasses(styles.mark, styles.ring, styles[tone])} aria-hidden="true" />
      {children}
    </span>
  );
}

/** One key number: label, value, a hint below it. Links when `to` is given. */
export function StatCard({
  label,
  value,
  unit,
  hint,
  icon,
  tone,
  to,
  children,
}: {
  label: ReactNode;
  value: ReactNode;
  unit?: ReactNode;
  hint?: ReactNode;
  icon?: ReactNode;
  tone?: Tone;
  to?: string;
  children?: ReactNode;
}) {
  const styles = useStyles();
  const valueTone = tone === "good" ? styles.valueGood : tone === "bad" ? styles.valueBad : tone === "warn" ? styles.valueWarn : undefined;
  const body = (
    <>
      <span className={styles.statLabel}>
        {icon}
        {label}
      </span>
      <span className={mergeClasses(styles.statValue, valueTone)}>
        {value}
        {unit && <span className={styles.statUnit}>{unit}</span>}
      </span>
      {hint && <span className={styles.statHint}>{hint}</span>}
      {children}
    </>
  );
  return to ? (
    <Link to={to} className={mergeClasses(styles.stat, styles.statLink)}>
      {body}
    </Link>
  ) : (
    <div className={styles.stat}>{body}</div>
  );
}

export function StatGrid({ children, label }: { children: ReactNode; label?: string }) {
  return (
    <div className={useStyles().statGrid} role={label ? "group" : undefined} aria-label={label}>
      {children}
    </div>
  );
}

/** A thin bar split into coloured parts (passed / failed / errored …). */
export function Meter({ parts, label }: { parts: { value: number; color: string; label: string }[]; label: string }) {
  const styles = useStyles();
  const total = parts.reduce((s, p) => s + p.value, 0);
  return (
    <div className={styles.meter} role="img" aria-label={label}>
      {total > 0 &&
        parts.filter((p) => p.value > 0).map((p) => <span key={p.label} style={{ width: `${(p.value / total) * 100}%`, backgroundColor: p.color }} />)}
    </div>
  );
}
