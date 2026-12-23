import {
  Avatar,
  Button,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  Menu,
  MenuDivider,
  MenuGroup,
  MenuGroupHeader,
  MenuItem,
  MenuList,
  MenuPopover,
  MenuTrigger,
  Select,
  Toaster,
  Tooltip,
  makeStaticStyles,
  makeStyles,
  mergeClasses,
  tokens,
} from "@fluentui/react-components";
import {
  Checkmark16Regular,
  ChevronUpDown16Regular,
  Navigation20Regular,
  PanelLeftContract20Regular,
  PanelLeftExpand20Regular,
  Person20Regular,
  Rocket20Regular,
  Search20Regular,
  SignOut20Regular,
  WeatherMoon20Regular,
  WeatherSunny20Regular,
} from "@fluentui/react-icons";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState, type ReactNode } from "react";
import { Link, NavLink, useLocation, useNavigate } from "react-router";
import { unwrap, useClient, type Schemas } from "../api";
import { useI18n } from "../i18n";
import { useNewerDashboard } from "./version";
import type { Locale, MessageKey } from "../messages";
import { useThemeMode } from "../theme";
import { Kbd, toasterId, useReturnFocus } from "../ui";
import { CommandPalette } from "./CommandPalette";
import { Logo } from "./Logo";
import { adminGroups, locateInAdmin, locateInProject, projectGroups, projectHref, projectKeyOf, workspaceItems, type NavItem } from "./navigation";

/**
 * Content-level typography and tables for every page, at the lowest specificity (`:where`), so a component's own class
 * always wins. Pages written with plain h1/h2/p/table get the product's look without styling themselves.
 */
const useGlobalStyles = makeStaticStyles(`
  :where(.sentinel-main) :where(h1) { font-size: ${tokens.fontSizeBase600}; line-height: ${tokens.lineHeightBase600}; font-weight: ${tokens.fontWeightSemibold}; letter-spacing: -0.01em; margin: 0 0 ${tokens.spacingVerticalM}; }
  :where(.sentinel-main) :where(h2) { font-size: ${tokens.fontSizeBase400}; line-height: ${tokens.lineHeightBase400}; font-weight: ${tokens.fontWeightSemibold}; margin: ${tokens.spacingVerticalXXL} 0 ${tokens.spacingVerticalS}; }
  :where(.sentinel-main) :where(h3) { font-size: ${tokens.fontSizeBase300}; line-height: ${tokens.lineHeightBase300}; font-weight: ${tokens.fontWeightSemibold}; margin: ${tokens.spacingVerticalL} 0 ${tokens.spacingVerticalXS}; }
  :where(.sentinel-main) :where(h4) { font-size: ${tokens.fontSizeBase300}; font-weight: ${tokens.fontWeightSemibold}; margin: ${tokens.spacingVerticalM} 0 ${tokens.spacingVerticalXXS}; }
  :where(.sentinel-main) :where(p, li, dd) { line-height: ${tokens.lineHeightBase300}; }
  :where(.sentinel-main) :where(p) { max-width: 85ch; margin-block: ${tokens.spacingVerticalS}; }
  :where(.sentinel-main) :where(ul, ol) { padding-inline-start: ${tokens.spacingHorizontalXL}; }
  :where(.sentinel-main) :where(code, pre, kbd, samp) { font-family: ${tokens.fontFamilyMonospace}; }
  :where(.sentinel-main) :where(pre) { background: ${tokens.colorNeutralBackground3}; border: 1px solid ${tokens.colorNeutralStroke2}; border-radius: ${tokens.borderRadiusMedium}; padding: ${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}; overflow-x: auto; font-size: ${tokens.fontSizeBase200}; }
  :where(.sentinel-main) :where(summary) { cursor: pointer; color: ${tokens.colorNeutralForeground2}; }
  :where(.sentinel-main) :where(hr) { border: none; border-top: 1px solid ${tokens.colorNeutralStroke2}; margin-block: ${tokens.spacingVerticalL}; }
  :where(.sentinel-main) :where(a:not([class])) { color: ${tokens.colorBrandForegroundLink}; text-decoration: underline; text-decoration-color: color-mix(in srgb, currentColor 40%, transparent); text-underline-offset: 2px; }
  :where(.sentinel-main) :where(a:not([class])):hover { color: ${tokens.colorBrandForegroundLinkHover}; text-decoration-color: currentColor; }
  :where(.sentinel-main) :where(td a:not([class]), th a:not([class])) { text-decoration: none; font-weight: ${tokens.fontWeightMedium}; }
  :where(.sentinel-main) :where(td a:not([class])):hover { text-decoration: underline; }
  .sentinel-main .fui-Table:not(.sentinel-chart-table) { border: 1px solid ${tokens.colorNeutralStroke2}; border-radius: ${tokens.borderRadiusLarge}; border-collapse: separate; border-spacing: 0; background: ${tokens.colorNeutralBackground1}; overflow: hidden; }
  .sentinel-main .sentinel-table-frame .fui-Table { border: none; border-radius: 0; }
  .sentinel-main .fui-TableHeader .fui-TableRow { background: ${tokens.colorNeutralBackground3}; }
  .sentinel-main .fui-TableRow { border-bottom: none; }
  .sentinel-main .fui-TableHeaderCell, .sentinel-main .fui-TableCell { border-bottom: 1px solid ${tokens.colorNeutralStroke2}; }
  .sentinel-main .fui-TableBody .fui-TableRow:last-child .fui-TableCell { border-bottom: none; }
  .sentinel-main .fui-TableHeaderCell { color: ${tokens.colorNeutralForeground2}; font-size: ${tokens.fontSizeBase200}; font-weight: ${tokens.fontWeightSemibold}; height: 40px; }
  .sentinel-main .fui-TableCell { height: 44px; padding-block: 6px; vertical-align: middle; font-variant-numeric: tabular-nums; }
  .sentinel-main .fui-Table + .fui-Table, .sentinel-main .fui-Table + p, .sentinel-main p + .fui-Table { margin-top: ${tokens.spacingVerticalM}; }
  .sentinel-main .fui-MessageBar { margin-block: ${tokens.spacingVerticalS}; }
  .fui-FluentProvider .fui-Badge { border-radius: ${tokens.borderRadiusSmall}; font-weight: ${tokens.fontWeightMedium}; }
  .fui-FluentProvider .fui-Badge.sentinel-soft { border-color: transparent; }
  .sentinel-main .fui-Table { table-layout: auto; }
  :where(.sentinel-main) :where(.fui-Field) { min-width: 0; }
  :where(.sentinel-main) :where(.fui-Select) { min-width: 0; max-width: 100%; }
  :where(.sentinel-main) :where(.fui-Select__select) { min-width: 0; max-width: 100%; text-overflow: ellipsis; }
  .sentinel-main .sentinel-end .fui-TableHeaderCell__button { justify-content: flex-end; width: 100%; }
  .sentinel-danger.fui-Button { background-color: ${tokens.colorPaletteRedBackground3}; color: #fff; }
  .sentinel-danger.fui-Button:hover { background-color: ${tokens.colorPaletteRedForeground1}; color: #fff; }
`);

const SIDEBAR_KEY = "sentinel.sidebar";

const useStyles = makeStyles({
  app: { display: "flex", minHeight: "100vh", backgroundColor: tokens.colorNeutralBackground2, color: tokens.colorNeutralForeground1 },
  skip: {
    position: "absolute",
    left: "-10000px",
    ":focus": { left: tokens.spacingHorizontalM, top: tokens.spacingVerticalM, zIndex: 100, backgroundColor: tokens.colorNeutralBackground1, padding: tokens.spacingHorizontalS },
  },
  sidebar: {
    width: "256px",
    "@media (min-width: 1900px)": { width: "296px" },
    flexShrink: 0,
    position: "sticky",
    top: 0,
    height: "100vh",
    display: "flex",
    flexDirection: "column",
    borderRight: `1px solid ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground2,
    zIndex: 20,
    "@media (max-width: 899px)": {
      position: "fixed",
      left: 0,
      transform: "translateX(-100%)",
      transitionProperty: "transform",
      transitionDuration: "150ms",
      boxShadow: tokens.shadow28,
      "@media (prefers-reduced-motion: reduce)": { transitionDuration: "0ms" },
    },
  },
  sidebarOpen: { "@media (max-width: 899px)": { transform: "translateX(0)" } },
  collapsed: { "@media (min-width: 900px)": { width: "56px" } },
  backdrop: {
    display: "none",
    "@media (max-width: 899px)": { display: "block", position: "fixed", inset: 0, zIndex: 19, backgroundColor: "rgba(0,0,0,0.5)", border: "none" },
  },
  brandRow: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS, height: "48px", paddingInline: "14px", flexShrink: 0 },
  brandName: { fontWeight: tokens.fontWeightSemibold, fontSize: tokens.fontSizeBase300, letterSpacing: "-0.01em", whiteSpace: "nowrap", flexGrow: 1 },
  scroll: { flexGrow: 1, overflowY: "auto", overflowX: "hidden", paddingInline: tokens.spacingHorizontalS, paddingBlockEnd: tokens.spacingVerticalM },
  groupLabel: {
    margin: `${tokens.spacingVerticalL} 0 ${tokens.spacingVerticalXS}`,
    paddingInline: "8px",
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    letterSpacing: "0.06em",
    textTransform: "uppercase",
    color: tokens.colorNeutralForeground3,
  },
  expand: { width: "100%", minWidth: 0, marginBlockStart: tokens.spacingVerticalXS },
  rule: { margin: `${tokens.spacingVerticalM} 8px`, border: "none", borderTop: `1px solid ${tokens.colorNeutralStroke2}` },
  list: { listStyleType: "none", margin: 0, padding: 0, display: "grid", gap: "1px" },
  item: {
    display: "flex",
    alignItems: "center",
    gap: "10px",
    height: "36px",
    paddingInline: "10px",
    borderRadius: tokens.borderRadiusMedium,
    color: tokens.colorNeutralForeground2,
    textDecoration: "none",
    fontSize: tokens.fontSizeBase300,
    whiteSpace: "nowrap",
    overflow: "hidden",
    "& svg": { flexShrink: 0, color: tokens.colorNeutralForeground3 },
    ":hover": { backgroundColor: tokens.colorSubtleBackgroundHover, color: tokens.colorNeutralForeground1 },
    ":focus-visible": { outline: `2px solid ${tokens.colorBrandStroke1}`, outlineOffset: "-2px" },
    "&[aria-current=page]": {
      backgroundColor: tokens.colorSubtleBackgroundSelected,
      color: tokens.colorNeutralForeground1,
      fontWeight: tokens.fontWeightMedium,
      "& svg": { color: tokens.colorBrandForeground1 },
    },
  },
  itemCollapsed: { "@media (min-width: 900px)": { justifyContent: "center", paddingInline: 0 } },
  label: { overflow: "hidden", textOverflow: "ellipsis" },
  hideCollapsed: { "@media (min-width: 900px)": { display: "none" } },
  switcher: {
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalS,
    width: "100%",
    minHeight: "46px",
    paddingInline: "6px",
    marginBlockEnd: tokens.spacingVerticalXS,
    borderRadius: tokens.borderRadiusMedium,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
    cursor: "pointer",
    textAlign: "start",
    fontFamily: "inherit",
    fontSize: tokens.fontSizeBase300,
    ":hover": { backgroundColor: tokens.colorNeutralBackground1Hover },
    ":focus-visible": { outline: `2px solid ${tokens.colorBrandStroke1}` },
  },
  switcherText: { display: "grid", minWidth: 0, flexGrow: 1, lineHeight: tokens.lineHeightBase200 },
  switcherName: { fontWeight: tokens.fontWeightMedium, overflow: "hidden", textOverflow: "ellipsis", whiteSpace: "nowrap" },
  switcherKey: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase100, fontFamily: tokens.fontFamilyMonospace },
  projectMark: {
    width: "22px",
    height: "22px",
    borderRadius: tokens.borderRadiusSmall,
    display: "inline-flex",
    alignItems: "center",
    justifyContent: "center",
    flexShrink: 0,
    backgroundColor: tokens.colorBrandBackground2,
    color: tokens.colorBrandForeground2,
    fontWeight: tokens.fontWeightSemibold,
    fontSize: tokens.fontSizeBase200,
    textTransform: "uppercase",
  },
  footer: {
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    padding: tokens.spacingHorizontalS,
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalXS,
    flexShrink: 0,
  },
  footerCollapsed: { "@media (min-width: 900px)": { flexDirection: "column" } },
  me: { display: "flex", alignItems: "center", gap: tokens.spacingHorizontalS, minWidth: 0, flexGrow: 1, padding: "4px 6px" },
  meText: { display: "grid", minWidth: 0, lineHeight: tokens.lineHeightBase200 },
  meName: {
    fontWeight: tokens.fontWeightMedium,
    overflow: "hidden",
    textOverflow: "ellipsis",
    whiteSpace: "nowrap",
    color: tokens.colorNeutralForeground1,
    textDecoration: "none",
    ":hover": { textDecoration: "underline" },
    ":focus-visible": { outline: `2px solid ${tokens.colorBrandStroke1}`, borderRadius: tokens.borderRadiusSmall },
  },
  meSub: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase100, overflow: "hidden", textOverflow: "ellipsis", whiteSpace: "nowrap" },
  column: { flexGrow: 1, minWidth: 0, display: "flex", flexDirection: "column" },
  topbar: {
    position: "sticky",
    top: 0,
    zIndex: 10,
    height: "48px",
    flexShrink: 0,
    display: "flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalS,
    paddingInline: tokens.spacingHorizontalL,
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  menuButton: { "@media (min-width: 900px)": { display: "none" } },
  crumbs: { flexGrow: 1, minWidth: 0 },
  crumbList: { display: "flex", alignItems: "center", gap: "6px", listStyleType: "none", margin: 0, padding: 0, minWidth: 0, whiteSpace: "nowrap" },
  crumb: { display: "inline-flex", alignItems: "center", gap: "6px", minWidth: 0, color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase300 },
  crumbLink: {
    color: tokens.colorNeutralForeground3,
    textDecoration: "none",
    overflow: "hidden",
    textOverflow: "ellipsis",
    ":hover": { color: tokens.colorNeutralForeground1 },
  },
  crumbCurrent: { color: tokens.colorNeutralForeground1, fontWeight: tokens.fontWeightMedium, overflow: "hidden", textOverflow: "ellipsis" },
  crumbSep: { color: tokens.colorNeutralForeground4 },
  crumbHideSmall: { "@media (max-width: 599px)": { display: "none" } },
  search: {
    display: "inline-flex",
    alignItems: "center",
    gap: tokens.spacingHorizontalS,
    height: "34px",
    minWidth: "15rem",
    paddingInline: "10px 6px",
    borderRadius: tokens.borderRadiusMedium,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground3,
    fontFamily: "inherit",
    fontSize: tokens.fontSizeBase300,
    cursor: "pointer",
    ":hover": { border: `1px solid ${tokens.colorNeutralStroke1Hover}`, color: tokens.colorNeutralForeground2 },
    ":focus-visible": { outline: `2px solid ${tokens.colorBrandStroke1}` },
    "@media (max-width: 699px)": { minWidth: "auto" },
  },
  searchText: {
    flexGrow: 1,
    textAlign: "start",
    "@media (max-width: 699px)": { position: "absolute", width: "1px", height: "1px", overflow: "hidden", clip: "rect(0, 0, 0, 0)", whiteSpace: "nowrap" },
  },
  searchKbd: { "@media (max-width: 699px)": { display: "none" } },
  language: { width: "7.5rem" },
  main: {
    flexGrow: 1,
    width: "100%",
    maxWidth: "1440px",
    "@media (min-width: 1900px)": { maxWidth: "2080px" },
    marginInline: "auto",
    boxSizing: "border-box",
    padding: `${tokens.spacingVerticalXL} ${tokens.spacingHorizontalXXXL} ${tokens.spacingVerticalXXXL}`,
    outlineStyle: "none",
    "@media (max-width: 899px)": { padding: `${tokens.spacingVerticalL} ${tokens.spacingHorizontalL}` },
  },
});

export function Shell({ me, children }: { me: Schemas["MeResponse"]; children: ReactNode }) {
  useGlobalStyles();
  const styles = useStyles();
  const { t } = useI18n();
  const newer = useNewerDashboard();
  const location = useLocation();
  const [collapsed, setCollapsed] = useState(() => globalThis.localStorage?.getItem(SIDEBAR_KEY) === "collapsed");
  const [mobileOpen, setMobileOpen] = useState(false);
  const [paletteOpen, setPaletteOpen] = useState(false);
  useReturnFocus(paletteOpen);

  useEffect(() => setMobileOpen(false), [location.pathname]);
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.metaKey || e.ctrlKey) && e.key.toLowerCase() === "k") {
        e.preventDefault();
        setPaletteOpen((open) => !open);
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);

  const toggleCollapsed = () => {
    setCollapsed((c) => {
      globalThis.localStorage?.setItem(SIDEBAR_KEY, c ? "expanded" : "collapsed");
      return !c;
    });
  };

  return (
    <div className={styles.app}>
      <a className={styles.skip} href="#content">
        {t("app.skipToContent")}
      </a>
      <Sidebar me={me} collapsed={collapsed} open={mobileOpen} onToggle={toggleCollapsed} />
      {mobileOpen && <button type="button" className={styles.backdrop} aria-label={t("nav.close")} onClick={() => setMobileOpen(false)} />}
      <div className={styles.column}>
        <Topbar me={me} onMenu={() => setMobileOpen(true)} onSearch={() => setPaletteOpen(true)} />
        <main id="content" className={mergeClasses("sentinel-main", styles.main)} tabIndex={-1}>
          {newer && (
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>{t("app.newVersion")}</MessageBarBody>
              <MessageBarActions>
                <Button size="small" appearance="primary" onClick={() => window.location.reload()}>
                  {t("app.reload")}
                </Button>
              </MessageBarActions>
            </MessageBar>
          )}
          {children}
        </main>
      </div>
      {paletteOpen && <CommandPalette open onClose={() => setPaletteOpen(false)} me={me} />}
      <Toaster toasterId={toasterId} position="bottom-end" pauseOnHover />
    </div>
  );
}

function useSignOut() {
  const client = useClient();
  const queryClient = useQueryClient();
  return async () => {
    await client.POST("/bff/logout");
    client.resetAntiforgery();
    queryClient.clear();
    window.location.assign("/");
  };
}

/** The project the sidebar shows: the one in the address, else the last one opened (while the user still has it). */
function useCurrentProject(me: Schemas["MeResponse"]) {
  const location = useLocation();
  const fromPath = projectKeyOf(location.pathname);
  const [remembered, setRemembered] = useState(() => globalThis.localStorage?.getItem("sentinel.project") ?? undefined);
  useEffect(() => {
    if (fromPath && fromPath !== remembered) {
      globalThis.localStorage?.setItem("sentinel.project", fromPath);
      setRemembered(fromPath);
    }
  }, [fromPath, remembered]);
  if (fromPath) return fromPath;
  return remembered && me.projects.some((p) => p.projectKey === remembered) ? remembered : undefined;
}

function useProjectName(projectKey: string | undefined) {
  const client = useClient();
  const project = useQuery({
    queryKey: ["project", projectKey],
    queryFn: () => unwrap(client.GET("/api/v1/projects/{projectKey}", { params: { path: { projectKey: projectKey! } } })),
    enabled: !!projectKey,
  });
  return project.data?.name ?? projectKey;
}

function Sidebar({ me, collapsed, open, onToggle }: { me: Schemas["MeResponse"]; collapsed: boolean; open: boolean; onToggle(): void }) {
  const styles = useStyles();
  const { t } = useI18n();
  const location = useLocation();
  const signOut = useSignOut();
  const admin = adminGroups(me);
  const adminHere = locateInAdmin(location.pathname, me);
  const projectKey = useCurrentProject(me);
  const where = projectKey ? locateInProject(location.pathname, projectKey) : undefined;
  const inProject = !!projectKeyOf(location.pathname);

  return (
    <aside className={mergeClasses(styles.sidebar, collapsed && styles.collapsed, open && styles.sidebarOpen)}>
      <div className={styles.brandRow}>
        <Logo />
        <span className={mergeClasses(styles.brandName, collapsed && styles.hideCollapsed)}>{t("app.title")}</span>
        <Tooltip content={collapsed ? t("nav.expand") : t("nav.collapse")} relationship="label" positioning="after">
          <Button
            appearance="subtle"
            size="small"
            className={collapsed ? styles.hideCollapsed : undefined}
            icon={<PanelLeftContract20Regular />}
            onClick={onToggle}
          />
        </Tooltip>
      </div>
      <nav aria-label={t("nav.label")} className={styles.scroll}>
        {collapsed && (
          <Tooltip content={t("nav.expand")} relationship="label" positioning="after">
            <Button appearance="subtle" icon={<PanelLeftExpand20Regular />} onClick={onToggle} className={styles.expand} />
          </Tooltip>
        )}
        <NavList items={workspaceItems} collapsed={collapsed} />

        {projectKey && where && (
          <>
            <GroupLabel collapsed={collapsed}>{t("nav.group.project")}</GroupLabel>
            {!collapsed && <ProjectSwitcher projectKey={projectKey} me={me} />}
            <nav aria-label={t("projectNav.sections")}>
              <ul className={styles.list}>
                {projectGroups.map((g) => {
                  const current = inProject && g === where.group;
                  const label = t(g.label);
                  const link = (
                    <Link
                      to={projectHref(projectKey, g.items[0]!.path)}
                      className={mergeClasses(styles.item, collapsed && styles.itemCollapsed)}
                      aria-current={current ? "page" : undefined}
                      aria-label={collapsed ? label : undefined}
                    >
                      {g.icon}
                      <span className={mergeClasses(styles.label, collapsed && styles.hideCollapsed)}>{label}</span>
                    </Link>
                  );
                  return (
                    <li key={g.key}>
                      {collapsed ? (
                        <Tooltip content={label} relationship="description" positioning="after">
                          {link}
                        </Tooltip>
                      ) : (
                        link
                      )}
                    </li>
                  );
                })}
              </ul>
            </nav>
          </>
        )}

        {admin.length > 0 && (
          <>
            <GroupLabel collapsed={collapsed}>{t("nav.admin")}</GroupLabel>
            <NavList items={admin.map((g) => ({ to: g.items[0]!.to, label: g.label, icon: g.icon, current: adminHere?.group.label === g.label }))} collapsed={collapsed} />
          </>
        )}
      </nav>
      <div className={mergeClasses(styles.footer, collapsed && styles.footerCollapsed)}>
        <div className={styles.me}>
          <Avatar name={me.displayName} size={24} color="colorful" aria-hidden="true" />
          <span className={mergeClasses(styles.meText, collapsed && styles.hideCollapsed)}>
            <NavLink className={styles.meName} to="/account" aria-label={t("account.linkLabel", { name: me.displayName })}>
              {me.displayName}
            </NavLink>
            <span className={styles.meSub}>{me.email ?? t(me.localAccount ? "shell.localAccount" : "shell.companyAccount")}</span>
          </span>
        </div>
        {me.authenticatedBy === "session" && (
          <Tooltip content={t("app.signOut")} relationship="label">
            <Button appearance="subtle" size="small" icon={<SignOut20Regular />} onClick={() => void signOut()} />
          </Tooltip>
        )}
      </div>
    </aside>
  );
}

function GroupLabel({ children, collapsed }: { children: ReactNode; collapsed: boolean }) {
  const styles = useStyles();
  return collapsed ? <hr className={styles.rule} /> : <div className={styles.groupLabel}>{children}</div>;
}

function NavList({ items, collapsed }: { items: (NavItem & { current?: boolean })[]; collapsed: boolean }) {
  const styles = useStyles();
  const { t } = useI18n();
  return (
    <ul className={styles.list}>
      {items.map((item) => {
        const label = t(item.label);
        const link = (
          <NavLink
            to={item.to}
            end={item.end}
            aria-current={item.current ? "page" : undefined}
            className={mergeClasses(styles.item, collapsed && styles.itemCollapsed)}
            aria-label={collapsed ? label : undefined}
          >
            {item.icon}
            <span className={mergeClasses(styles.label, collapsed && styles.hideCollapsed)}>{label}</span>
          </NavLink>
        );
        return (
          <li key={item.to}>
            {collapsed ? (
              <Tooltip content={label} relationship="description" positioning="after">
                {link}
              </Tooltip>
            ) : (
              link
            )}
          </li>
        );
      })}
    </ul>
  );
}

function ProjectSwitcher({ projectKey, me }: { projectKey: string; me: Schemas["MeResponse"] }) {
  const styles = useStyles();
  const { t } = useI18n();
  const client = useClient();
  const navigate = useNavigate();
  const name = useProjectName(projectKey);
  const [open, setOpen] = useState(false);
  const projects = useQuery({ queryKey: ["projects"], queryFn: () => unwrap(client.GET("/api/v1/projects")), enabled: open });
  const list = (projects.data ?? []).filter((p) => p.status !== "archived");
  const known = list.length > 0 ? list.map((p) => ({ key: p.key, name: p.name })) : me.projects.map((p) => ({ key: p.projectKey, name: p.projectKey }));

  return (
    <Menu open={open} onOpenChange={(_, d) => setOpen(d.open)} positioning="below-start">
      <MenuTrigger disableButtonEnhancement>
        <button type="button" className={styles.switcher} title={t("nav.switchProject", { project: name ?? projectKey })}>
          <span className={styles.projectMark} aria-hidden="true">
            {(name ?? projectKey).slice(0, 1)}
          </span>
          <span className={styles.switcherText}>
            <span className={styles.switcherName}>{name}</span>
            <span className={styles.switcherKey}>{projectKey}</span>
          </span>
          <ChevronUpDown16Regular aria-hidden="true" />
        </button>
      </MenuTrigger>
      <MenuPopover>
        <MenuList>
          <MenuGroup>
            <MenuGroupHeader>{t("nav.projects")}</MenuGroupHeader>
            {known.map((p) => (
              <MenuItem
                key={p.key}
                icon={p.key === projectKey ? <Checkmark16Regular /> : <span />}
                onClick={() => navigate(projectHref(p.key, ""))}
                secondaryContent={p.key !== p.name ? p.key : undefined}
              >
                {p.name}
              </MenuItem>
            ))}
          </MenuGroup>
          <MenuDivider />
          <MenuItem onClick={() => navigate("/")}>{t("nav.allProjects")}</MenuItem>
        </MenuList>
      </MenuPopover>
    </Menu>
  );
}

function Topbar({ me, onMenu, onSearch }: { me: Schemas["MeResponse"]; onMenu(): void; onSearch(): void }) {
  const styles = useStyles();
  const { t, locale, setLocale } = useI18n();
  const { mode, setMode } = useThemeMode();
  const signOut = useSignOut();
  const navigate = useNavigate();
  const mac = typeof navigator !== "undefined" && /Mac|iPhone|iPad/.test(navigator.platform ?? "");

  return (
    <header className={styles.topbar}>
      <Button appearance="subtle" className={styles.menuButton} icon={<Navigation20Regular />} aria-label={t("nav.open")} onClick={onMenu} />
      <Breadcrumbs me={me} />
      <button type="button" className={styles.search} onClick={onSearch} title={t("shell.search")} aria-keyshortcuts={mac ? "Meta+K" : "Control+K"}>
        <Search20Regular aria-hidden="true" />
        <span className={styles.searchText}>{t("shell.searchShort")}</span>
        <span className={styles.searchKbd} aria-hidden="true">
          <Kbd>{mac ? "⌘" : "Ctrl"}</Kbd> <Kbd>K</Kbd>
        </span>
      </button>
      <Select className={styles.language} size="small" aria-label={t("app.language")} value={locale} onChange={(_, d) => setLocale(d.value as Locale)}>
        <option value="en">English</option>
        <option value="tr">Türkçe</option>
      </Select>
      <Tooltip content={mode === "dark" ? t("shell.theme.toLight") : t("shell.theme.toDark")} relationship="label">
        <Button appearance="subtle" icon={mode === "dark" ? <WeatherSunny20Regular /> : <WeatherMoon20Regular />} onClick={() => setMode(mode === "dark" ? "light" : "dark")} />
      </Tooltip>
      <Menu positioning="below-end">
        <MenuTrigger disableButtonEnhancement>
          <Tooltip content={t("shell.userMenu")} relationship="label">
            <Button appearance="subtle" icon={<Avatar name={me.displayName} size={24} color="colorful" aria-hidden="true" />} />
          </Tooltip>
        </MenuTrigger>
        <MenuPopover>
          <MenuList>
            <MenuGroup>
              <MenuGroupHeader>{me.displayName}</MenuGroupHeader>
              <MenuItem icon={<Person20Regular />} onClick={() => navigate("/account")}>
                {t("account.title")}
              </MenuItem>
              <MenuItem icon={<Rocket20Regular />} onClick={() => navigate("/start")}>
                {t("nav.start")}
              </MenuItem>
            </MenuGroup>
            {me.authenticatedBy === "session" && (
              <>
                <MenuDivider />
                <MenuItem icon={<SignOut20Regular />} onClick={() => void signOut()}>
                  {t("app.signOut")}
                </MenuItem>
              </>
            )}
          </MenuList>
        </MenuPopover>
      </Menu>
    </header>
  );
}

type Crumb = { label: string; to?: string };

/** Where you are: Projects › project › group › page, or the workspace/administration page. */
function Breadcrumbs({ me }: { me: Schemas["MeResponse"] }) {
  const styles = useStyles();
  const { t } = useI18n();
  const location = useLocation();
  const projectKey = projectKeyOf(location.pathname);
  const name = useProjectName(projectKey);
  const crumbs: Crumb[] = [];

  if (projectKey) {
    const { group, item, deeper, parent } = locateInProject(location.pathname, projectKey);
    crumbs.push({ label: t("nav.overview"), to: "/" });
    if (group.key === "overview" && !deeper) crumbs.push({ label: name ?? projectKey });
    else {
      crumbs.push({ label: name ?? projectKey, to: projectHref(projectKey, "") });
      const g = t(group.label);
      const i = t(item.label);
      const from = parent ?? group.items[0]!;
      if (g !== i) crumbs.push({ label: g, to: projectHref(projectKey, from.path) });
      if (parent && t(parent.label) !== g) crumbs.push({ label: t(parent.label), to: projectHref(projectKey, parent.path) });
      // A single test has no list page of its own: its name is the page's title, "Test" is where one is.
      crumbs.push({ label: i, to: deeper && item.path !== "scenarios" ? projectHref(projectKey, item.path) : undefined });
    }
  } else {
    const path = location.pathname.replace(/\/$/, "") || "/";
    const known: Record<string, MessageKey> = { "/": "nav.overview", "/start": "nav.start", "/account": "account.title" };
    const admin = locateInAdmin(path, me);
    if (admin) {
      crumbs.push({ label: t("nav.admin") });
      if (admin.group.label !== admin.item.label) crumbs.push({ label: t(admin.group.label) });
      crumbs.push({ label: t(admin.item.label) });
    } else if (known[path]) crumbs.push({ label: t(known[path]!) });
  }

  return (
    <nav aria-label={t("projectNav.breadcrumb")} className={styles.crumbs}>
      <ol className={styles.crumbList}>
        {crumbs.map((c, i) => {
          const last = i === crumbs.length - 1;
          return (
            <li key={i} className={mergeClasses(styles.crumb, !last && styles.crumbHideSmall)}>
              {i > 0 && (
                <span className={mergeClasses(styles.crumbSep, styles.crumbHideSmall)} aria-hidden="true">
                  /
                </span>
              )}
              {c.to ? (
                <Link className={styles.crumbLink} to={c.to}>
                  {c.label}
                </Link>
              ) : (
                <span className={last ? styles.crumbCurrent : undefined} aria-current={last ? "page" : undefined}>
                  {c.label}
                </span>
              )}
            </li>
          );
        })}
      </ol>
    </nav>
  );
}
