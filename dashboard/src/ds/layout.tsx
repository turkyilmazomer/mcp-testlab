import { makeStyles, mergeClasses, tokens } from "@fluentui/react-components";
import { useId, type ReactNode } from "react";
import { Link } from "react-router";
import { ArrowLeft16Regular } from "@fluentui/react-icons";

/**
 * Page structure. A page is: a header (title, one sentence, actions), then sections separated by space and a hairline —
 * not a stack of boxes. A Panel is used only where a group of controls belongs together (a form, a card in a grid).
 */
const useStyles = makeStyles({
  header: {
    display: "flex",
    alignItems: "flex-start",
    justifyContent: "space-between",
    gap: tokens.spacingHorizontalL,
    flexWrap: "wrap",
    marginBlockEnd: tokens.spacingVerticalL,
  },
  headerText: { display: "grid", gap: tokens.spacingVerticalXS, minWidth: 0, flex: "1 1 24rem" },
  title: {
    margin: 0,
    fontSize: tokens.fontSizeBase600,
    lineHeight: tokens.lineHeightBase600,
    fontWeight: tokens.fontWeightSemibold,
    letterSpacing: "-0.01em",
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalS,
    flexWrap: "wrap",
  },
  intro: { margin: 0, color: tokens.colorNeutralForeground2, maxWidth: "80ch" },
  meta: { display: "flex", flexWrap: "wrap", alignItems: "center", gap: tokens.spacingHorizontalS, color: tokens.colorNeutralForeground3 },
  actions: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  back: {
    display: "inline-flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalXS,
    color: tokens.colorNeutralForeground3,
    textDecoration: "none",
    fontSize: tokens.fontSizeBase200,
    marginBlockEnd: tokens.spacingVerticalXS,
    ":hover": { color: tokens.colorNeutralForeground1 },
  },
  section: { display: "grid", gap: tokens.spacingVerticalM, marginBlockStart: tokens.spacingVerticalXXL, alignContent: "start", minWidth: 0 },
  sectionFirst: { marginBlockStart: 0 },
  sectionHead: { display: "flex", alignItems: "flex-end", justifyContent: "space-between", gap: tokens.spacingHorizontalM, flexWrap: "wrap" },
  sectionTitle: {
    margin: 0,
    fontSize: tokens.fontSizeBase400,
    lineHeight: tokens.lineHeightBase400,
    fontWeight: tokens.fontWeightSemibold,
    border: "none",
    padding: 0,
  },
  sectionDescription: { margin: 0, color: tokens.colorNeutralForeground2, fontSize: tokens.fontSizeBase200, overflowWrap: "anywhere" },
  panel: {
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusLarge,
    padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL}`,
    backgroundColor: tokens.colorNeutralBackground1,
    display: "grid",
    gap: tokens.spacingVerticalS,
    alignContent: "start",
    minWidth: 0,
  },
  flush: { padding: 0, overflow: "hidden" },
  toolbar: { display: "flex", alignItems: "flex-end", gap: tokens.spacingHorizontalS, flexWrap: "wrap" },
  grow: { flexGrow: 1 },
  grid: { display: "grid", gap: tokens.spacingHorizontalM, minWidth: 0 },
  facts: {
    display: "grid",
    gridTemplateColumns: "max-content minmax(0, 1fr)",
    columnGap: tokens.spacingHorizontalL,
    rowGap: tokens.spacingVerticalXS,
    margin: 0,
  },
  factLabel: { color: tokens.colorNeutralForeground3 },
  factValue: { margin: 0, overflowWrap: "anywhere" },
  code: {
    fontFamily: tokens.fontFamilyMonospace,
    fontSize: "0.92em",
    backgroundColor: tokens.colorNeutralBackground3,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusSmall,
    paddingInline: "4px",
    overflowWrap: "anywhere",
  },
  mono: { fontFamily: tokens.fontFamilyMonospace, fontSize: "0.92em", overflowWrap: "anywhere" },
  muted: { color: tokens.colorNeutralForeground3 },
  kbd: {
    fontFamily: tokens.fontFamilyBase,
    fontSize: tokens.fontSizeBase100,
    lineHeight: "16px",
    minWidth: "16px",
    textAlign: "center",
    paddingInline: "4px",
    borderRadius: tokens.borderRadiusSmall,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    color: tokens.colorNeutralForeground3,
    backgroundColor: tokens.colorNeutralBackground3,
  },
});

/** A page's title, the one sentence that says what the page is for, and its actions on the right. */
export function PageHeader({
  title,
  intro,
  action,
  meta,
  back,
}: {
  title: ReactNode;
  intro?: ReactNode;
  action?: ReactNode;
  meta?: ReactNode;
  back?: { to: string; label: string };
}) {
  const styles = useStyles();
  return (
    <header className={styles.header}>
      <div className={styles.headerText}>
        {back && (
          <Link className={styles.back} to={back.to}>
            <ArrowLeft16Regular aria-hidden="true" />
            {back.label}
          </Link>
        )}
        <h1 className={styles.title}>{title}</h1>
        {meta && <div className={styles.meta}>{meta}</div>}
        {intro && <p className={styles.intro}>{intro}</p>}
      </div>
      {action && <div className={styles.actions}>{action}</div>}
    </header>
  );
}

/** A titled part of a page: a small heading, an optional description and actions, then the content. No box. */
export function Section({
  title,
  description,
  actions,
  children,
  id,
  first,
  className,
  level = 2,
}: {
  title?: ReactNode;
  description?: ReactNode;
  actions?: ReactNode;
  children?: ReactNode;
  id?: string;
  first?: boolean;
  className?: string;
  level?: 2 | 3;
}) {
  const styles = useStyles();
  const Heading = level === 2 ? "h2" : "h3";
  const generated = useId();
  const headingId = id ? `${id}-title` : generated;
  return (
    <section className={mergeClasses("sentinel-section", styles.section, first && styles.sectionFirst, className)} aria-labelledby={title ? headingId : undefined} id={id}>
      {(title || actions) && (
        <div className={styles.sectionHead}>
          <div>
            {title && (
              <Heading id={headingId} className={styles.sectionTitle}>
                {title}
              </Heading>
            )}
            {description && <p className={styles.sectionDescription}>{description}</p>}
          </div>
          {actions && <div className={styles.toolbar}>{actions}</div>}
        </div>
      )}
      {children}
    </section>
  );
}

export function Panel({
  children,
  className,
  label,
  labelledBy,
  flush,
  as = "section",
}: {
  children: ReactNode;
  className?: string;
  label?: string;
  labelledBy?: string;
  flush?: boolean;
  as?: "section" | "div";
}) {
  const styles = useStyles();
  const Element = as;
  return (
    <Element className={mergeClasses("sentinel-panel", styles.panel, flush && styles.flush, className)} aria-label={label} aria-labelledby={labelledBy}>
      {children}
    </Element>
  );
}

/** A row of filters and actions above a list. */
export function Toolbar({ children, className }: { children: ReactNode; className?: string }) {
  const styles = useStyles();
  return <div className={mergeClasses(styles.toolbar, className)}>{children}</div>;
}

/** A responsive grid: `min` is the smallest column width. */
export function Grid({ children, min = "16rem", className }: { children: ReactNode; min?: string; className?: string }) {
  const styles = useStyles();
  return (
    <div className={mergeClasses(styles.grid, className)} style={{ gridTemplateColumns: `repeat(auto-fill, minmax(min(${min}, 100%), 1fr))` }}>
      {children}
    </div>
  );
}

/** Label: value pairs (a server's address, sign-in, pool …). */
export function Facts({ items, className }: { items: [ReactNode, ReactNode][]; className?: string }) {
  const styles = useStyles();
  return (
    <dl className={mergeClasses(styles.facts, className)}>
      {items.map(([label, value], i) => (
        <div key={i} style={{ display: "contents" }}>
          <dt className={styles.factLabel}>{label}</dt>
          <dd className={styles.factValue}>{value}</dd>
        </div>
      ))}
    </dl>
  );
}

/** An identifier, hash or key in monospace. */
export function Code({ children, plain }: { children: ReactNode; plain?: boolean }) {
  const styles = useStyles();
  return <code className={plain ? styles.mono : styles.code}>{children}</code>;
}

export function Muted({ children }: { children: ReactNode }) {
  return <span className={useStyles().muted}>{children}</span>;
}

export function Kbd({ children }: { children: ReactNode }) {
  return <kbd className={useStyles().kbd}>{children}</kbd>;
}
