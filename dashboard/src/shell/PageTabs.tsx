import { makeStyles, mergeClasses, tokens } from "@fluentui/react-components";
import { Link } from "react-router";

const useStyles = makeStyles({
  tabs: {
    display: "flex",
    flexWrap: "wrap",   // never a sideways scroll
    gap: tokens.spacingHorizontalXS,
    listStyleType: "none",
    margin: `0 0 ${tokens.spacingVerticalL}`,
    padding: 0,
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
  },
  tab: {
    display: "inline-flex",
    alignItems: "center",
    height: "34px",
    paddingInline: tokens.spacingHorizontalS,
    marginBottom: "-1px",
    borderBottom: "2px solid transparent",
    color: tokens.colorNeutralForeground3,
    textDecoration: "none",
    whiteSpace: "nowrap",
    fontWeight: tokens.fontWeightMedium,
    ":hover": { color: tokens.colorNeutralForeground1 },
    ":focus-visible": { outline: `2px solid ${tokens.colorBrandStroke1}`, outlineOffset: "-2px", borderRadius: tokens.borderRadiusSmall },
  },
  current: { color: tokens.colorNeutralForeground1, borderBottomColor: tokens.colorBrandStroke1 },
});

/** The pages of one subject as tabs above the content; a subject with a single page has none. */
export function PageTabs({ label, tabs }: { label: string; tabs: { to: string; label: string; current: boolean }[] }) {
  const styles = useStyles();
  if (tabs.length < 2) return null;
  return (
    <nav aria-label={label}>
      <ul className={styles.tabs}>
        {tabs.map((tab) => (
          <li key={tab.to}>
            <Link className={mergeClasses(styles.tab, tab.current && styles.current)} to={tab.to} aria-current={tab.current ? "page" : undefined}>
              {tab.label}
            </Link>
          </li>
        ))}
      </ul>
    </nav>
  );
}
