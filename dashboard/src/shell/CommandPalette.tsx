import { Dialog, DialogSurface, makeStyles, mergeClasses, tokens } from "@fluentui/react-components";
import { ArrowRight16Regular, Folder20Regular, Rocket20Regular, Search20Regular } from "@fluentui/react-icons";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useMemo, useRef, useState, type ReactElement } from "react";
import { useLocation, useNavigate } from "react-router";
import { unwrap, useClient, type Schemas } from "../api";
import { useI18n } from "../i18n";
import { Kbd } from "../ui";
import { adminGroups, projectGroups, projectHref, projectKeyOf, workspaceItems } from "./navigation";

const useStyles = makeStyles({
  surface: { padding: 0, maxWidth: "600px", width: "calc(100vw - 32px)", overflow: "hidden", alignSelf: "flex-start", marginTop: "12vh" },
  inputRow: {
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalS,
    paddingInline: tokens.spacingHorizontalL,
    height: "48px",
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    color: tokens.colorNeutralForeground3,
  },
  input: {
    flexGrow: 1,
    border: "none",
    outlineStyle: "none",
    backgroundColor: "transparent",
    color: tokens.colorNeutralForeground1,
    fontFamily: "inherit",
    fontSize: tokens.fontSizeBase400,
    "::placeholder": { color: tokens.colorNeutralForeground3 },
  },
  list: { listStyleType: "none", margin: 0, padding: tokens.spacingVerticalXS, maxHeight: "50vh", overflowY: "auto" },
  group: {
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalS} ${tokens.spacingVerticalXXS}`,
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    letterSpacing: "0.06em",
    textTransform: "uppercase",
    color: tokens.colorNeutralForeground3,
  },
  option: {
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalS,
    height: "34px",
    paddingInline: tokens.spacingHorizontalS,
    borderRadius: tokens.borderRadiusMedium,
    cursor: "pointer",
    color: tokens.colorNeutralForeground2,
    "& svg": { color: tokens.colorNeutralForeground3, flexShrink: 0 },
  },
  active: { backgroundColor: tokens.colorSubtleBackgroundSelected, color: tokens.colorNeutralForeground1, "& svg": { color: tokens.colorBrandForeground1 } },
  hint: { marginLeft: "auto", color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200, fontFamily: tokens.fontFamilyMonospace },
  empty: { padding: tokens.spacingHorizontalL, color: tokens.colorNeutralForeground3, margin: 0 },
  footer: {
    display: "flex",
    gap: tokens.spacingHorizontalL,
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalL}`,
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase200,
  },
});

type Entry = { id: string; group: string; label: string; hint?: string; to: string; icon: ReactElement; keywords?: string };

/** Ctrl/⌘ K: jump to any page or project by typing a few letters. */
export function CommandPalette({ open, onClose, me }: { open: boolean; onClose(): void; me: Schemas["MeResponse"] }) {
  const styles = useStyles();
  const { t } = useI18n();
  const client = useClient();
  const navigate = useNavigate();
  const location = useLocation();
  const [query, setQuery] = useState("");
  const [active, setActive] = useState(0);
  const listRef = useRef<HTMLUListElement>(null);
  const projects = useQuery({ queryKey: ["projects"], queryFn: () => unwrap(client.GET("/api/v1/projects")), enabled: open });
  const current = projectKeyOf(location.pathname);

  useEffect(() => {
    if (open) {
      setQuery("");
      setActive(0);
    }
  }, [open]);

  const entries = useMemo<Entry[]>(() => {
    const pages = t("palette.pages");
    const list: Entry[] = [
      ...workspaceItems.map((i) => ({ id: `w:${i.to}`, group: pages, label: t(i.label), to: i.to, icon: i.icon, keywords: i.keywords })),
      ...adminGroups(me).flatMap((g) => g.items).map((i) => ({ id: `a:${i.to}`, group: t("nav.admin"), label: t(i.label), to: i.to, icon: i.icon, keywords: i.keywords })),
      { id: "w:/start", group: pages, label: t("nav.start"), to: "/start", icon: <Rocket20Regular />, keywords: "example help" },
    ];
    if (current)
      for (const g of projectGroups)
        for (const item of g.items.filter((i) => i.path !== "scenarios"))
          list.push({
            id: `p:${item.path}`,
            group: t("palette.thisProject", { project: current }),
            label: t(item.label),
            hint: t(g.label) !== t(item.label) ? t(g.label) : undefined,
            to: projectHref(current, item.path),
            icon: g.icon,
          });
    for (const p of projects.data ?? [])
      if (p.status !== "archived")
        list.push({ id: `project:${p.key}`, group: t("nav.projects"), label: p.name, hint: p.key, to: projectHref(p.key, ""), icon: <Folder20Regular /> });
    return list;
  }, [t, me, current, projects.data]);

  const q = query.trim().toLocaleLowerCase();
  const matches = q ? entries.filter((e) => `${e.label} ${e.hint ?? ""} ${e.keywords ?? ""}`.toLocaleLowerCase().includes(q)) : entries;
  const index = Math.min(active, Math.max(0, matches.length - 1));

  const go = (entry: Entry | undefined) => {
    if (!entry) return;
    onClose();
    navigate(entry.to);
  };

  useEffect(() => {
    listRef.current?.querySelector(`[data-index="${index}"]`)?.scrollIntoView?.({ block: "nearest" });
  }, [index]);

  let lastGroup = "";
  return (
    <Dialog open={open} onOpenChange={(_, d) => !d.open && onClose()}>
      <DialogSurface className={styles.surface} aria-label={t("palette.title")}>
        <div className={styles.inputRow}>
          <Search20Regular aria-hidden="true" />
          <input
            className={styles.input}
            autoFocus
            role="combobox"
            aria-expanded="true"
            aria-controls="palette-list"
            aria-activedescendant={matches[index] ? `palette-${index}` : undefined}
            aria-label={t("palette.title")}
            placeholder={t("palette.placeholder")}
            value={query}
            onChange={(e) => {
              setQuery(e.target.value);
              setActive(0);
            }}
            onKeyDown={(e) => {
              if (e.key === "ArrowDown") {
                e.preventDefault();
                setActive(Math.min(index + 1, matches.length - 1));
              } else if (e.key === "ArrowUp") {
                e.preventDefault();
                setActive(Math.max(index - 1, 0));
              } else if (e.key === "Enter") {
                e.preventDefault();
                go(matches[index]);
              }
            }}
          />
        </div>
        <ul id="palette-list" role="listbox" aria-label={t("palette.results")} className={styles.list} ref={listRef}>
          {matches.map((entry, i) => {
            const header = entry.group !== lastGroup ? entry.group : null;
            lastGroup = entry.group;
            return (
              <li key={entry.id} role="presentation">
                {header && (
                  <div className={styles.group} role="presentation">
                    {header}
                  </div>
                )}
                <div
                  id={`palette-${i}`}
                  data-index={i}
                  role="option"
                  aria-selected={i === index}
                  className={mergeClasses(styles.option, i === index && styles.active)}
                  onMouseMove={() => setActive(i)}
                  onClick={() => go(entry)}
                >
                  {entry.icon}
                  <span>{entry.label}</span>
                  {entry.hint && <span className={styles.hint}>{entry.hint}</span>}
                  {i === index && <ArrowRight16Regular aria-hidden="true" />}
                </div>
              </li>
            );
          })}
        </ul>
        {matches.length === 0 && <p className={styles.empty}>{t("palette.noResults")}</p>}
        <div className={styles.footer} aria-hidden="true">
          <span>
            <Kbd>↑</Kbd> <Kbd>↓</Kbd> {t("palette.move")}
          </span>
          <span>
            <Kbd>↵</Kbd> {t("palette.open")}
          </span>
          <span>
            <Kbd>Esc</Kbd> {t("palette.close")}
          </span>
        </div>
      </DialogSurface>
    </Dialog>
  );
}
