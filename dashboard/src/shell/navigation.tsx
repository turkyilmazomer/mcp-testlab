import {
  Beaker20Regular,
  BrainCircuit20Regular,
  ClipboardTask20Regular,
  DeveloperBoard20Regular,
  Gauge20Regular,
  Globe20Regular,
  History20Regular,
  Home20Regular,
  PeopleTeam20Regular,
  Person20Regular,
  Server20Regular,
  Settings20Regular,
  ShieldCheckmark20Regular,
} from "@fluentui/react-icons";
import type { ReactElement } from "react";
import { hasGlobal, type Schemas } from "../api";
import type { MessageKey } from "../messages";

export type NavItem = { to: string; label: MessageKey; icon: ReactElement; end?: boolean; keywords?: string };

/** The way in: what needs attention, the projects and the latest runs. Getting started is linked from there and from the user menu. */
export const workspaceItems: NavItem[] = [
  { to: "/", label: "nav.overview", icon: <Home20Regular />, end: true, keywords: "dashboard overview projects" },
];

export type AdminGroup = { label: MessageKey; icon: ReactElement; items: NavItem[] };

/**
 * Administration in four subjects, each page only with its global permission (the Api enforces it regardless). Two pages
 * about the same subject are tabs of it: who works here (users, teams), and what tests run on (workers, network rules).
 */
export function adminGroups(me: Schemas["MeResponse"]): AdminGroup[] {
  const all: { label: MessageKey; icon: ReactElement; items: (NavItem & { permission: string })[] }[] = [
    {
      label: "nav.people",
      icon: <PeopleTeam20Regular />,
      items: [
        { to: "/admin/users", label: "nav.users", icon: <Person20Regular />, permission: "users.manage" },
        { to: "/admin/teams", label: "nav.teams", icon: <PeopleTeam20Regular />, permission: "teams.manage" },
      ],
    },
    { label: "nav.providers", icon: <BrainCircuit20Regular />, items: [{ to: "/admin/providers", label: "nav.providers", icon: <BrainCircuit20Regular />, permission: "providers.manage", keywords: "models llm" }] },
    {
      label: "nav.infrastructure",
      icon: <DeveloperBoard20Regular />,
      items: [
        { to: "/admin/workers", label: "nav.workers", icon: <DeveloperBoard20Regular />, permission: "workers.manage", keywords: "pools keys" },
        { to: "/admin/network-rules", label: "nav.network", icon: <Globe20Regular />, permission: "network.manage", keywords: "egress policies" },
      ],
    },
    { label: "nav.audit", icon: <History20Regular />, items: [{ to: "/admin/audit", label: "nav.audit", icon: <History20Regular />, permission: "audit.read", keywords: "events log" }] },
  ];
  return all.map((g) => ({ ...g, items: g.items.filter((i) => hasGlobal(me, i.permission)) })).filter((g) => g.items.length > 0);
}

/** The administration subject a path belongs to, and its page. */
export function locateInAdmin(pathname: string, me: Schemas["MeResponse"]) {
  for (const group of adminGroups(me))
    for (const item of group.items) if (pathname === item.to || pathname.startsWith(`${item.to}/`)) return { group, item };
  return undefined;
}

/**
 * `hidden`: belongs to the group without being a tab of its own; `tab`: the page it is reached from, marked as the
 * current tab, with the way back to it.
 */
type Section = { path: string; label: MessageKey; hidden?: boolean; tab?: string };
export type ProjectGroup = { key: string; label: MessageKey; icon: ReactElement; items: Section[] };

/**
 * A project's pages in the order the work flows: the MCP servers, their tests, the results,
 * and the quality of a version. No name appears twice, and there is no "Advanced": a page used now and then is reached
 * from the page it belongs to. The first page of a group is where the group leads; two or more visible ones are tabs.
 */
export const projectGroups: ProjectGroup[] = [
  { key: "overview", label: "projectNav.overview", icon: <Gauge20Regular />, items: [{ path: "", label: "projectNav.overview" }] },
  {
    key: "servers",
    label: "projectNav.servers",
    icon: <Server20Regular />,
    items: [
      { path: "servers", label: "projectNav.servers" },
      { path: "catalog-impact", label: "projectNav.catalogImpact", hidden: true, tab: "servers" },
    ],
  },
  {
    key: "tests",
    label: "projectNav.tests",
    icon: <Beaker20Regular />,
    items: [
      { path: "tests", label: "projectNav.tests" },
      { path: "scenarios", label: "projectNav.test", hidden: true, tab: "tests" },
      { path: "coverage", label: "projectNav.coverage", hidden: true, tab: "tests" },
      { path: "work", label: "projectNav.work", hidden: true, tab: "tests" },
    ],
  },
  {
    key: "results",
    label: "projectNav.results",
    icon: <ClipboardTask20Regular />,
    items: [
      { path: "executions", label: "projectNav.runs" },
      { path: "triage", label: "projectNav.triage" },
    ],
  },
  {
    key: "quality",
    label: "projectNav.quality",
    icon: <ShieldCheckmark20Regular />,
    items: [
      { path: "releases", label: "projectNav.releases" },
      { path: "datasets", label: "projectNav.datasets" },
      { path: "gates", label: "projectNav.gates" },
      { path: "run", label: "projectNav.run", hidden: true, tab: "datasets" },
      { path: "trends", label: "projectNav.trends", hidden: true, tab: "datasets" },
    ],
  },
  {
    key: "settings",
    label: "projectNav.settings",
    icon: <Settings20Regular />,
    items: [
      { path: "settings", label: "projectNav.settingsGeneral" },
      { path: "secrets", label: "projectNav.secrets" },
    ],
  },
];

/** Addresses of earlier versions and where what they showed is now (path in the project → path in the project). */
export const movedPages: Record<string, string> = {
  tools: "servers", library: "tests", scenarios: "tests", suites: "tests", insights: "executions", "go-live": "releases",
};

export const projectBase = (projectKey: string) => `/projects/${encodeURIComponent(projectKey)}`;
export const projectHref = (projectKey: string, path: string) => (path === "" ? projectBase(projectKey) : `${projectBase(projectKey)}/${path}`);

/** The project key in a path like /projects/{key}/…, or undefined. */
export function projectKeyOf(pathname: string): string | undefined {
  const m = /^\/projects\/([^/]+)/.exec(pathname);
  return m ? decodeURIComponent(m[1]!) : undefined;
}

/** Where a project path is: its group, its page, whether it is deeper than that page (a detail), and the page it is reached from. */
export function locateInProject(pathname: string, projectKey: string) {
  const base = projectBase(projectKey);
  const rest = pathname.startsWith(base) ? pathname.slice(base.length) : "";
  const first = rest.replace(/^\//, "").split("/")[0] ?? "";
  const group = projectGroups.find((g) => g.items.some((i) => i.path === first)) ?? projectGroups[0]!;
  const item = group.items.find((i) => i.path === first) ?? group.items[0]!;
  const deeper = pathname.replace(/\/$/, "") !== projectHref(projectKey, first);
  const parent = item.tab ? group.items.find((i) => i.path === item.tab) : undefined;
  return { group, item, deeper, parent };
}
