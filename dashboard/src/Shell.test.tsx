import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { afterEach, describe, expect, it, vi } from "vitest";
import { createSentinelClient } from "@mcp-sentinel/api-client";
import { App } from "./App";
import { scriptOf } from "./shell/version";

type Handler = (request: Request) => Response | Promise<Response>;

function fakeApi(routes: Record<string, Handler>) {
  const requests: string[] = [];
  const fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = input instanceof Request ? input : new Request(input, init);
    const url = new URL(request.url);
    requests.push(`${request.method} ${url.pathname}${url.search}`);
    const handler = routes[`${request.method} ${decodeURIComponent(url.pathname)}`];
    if (!handler) return Response.json({ type: "urn:mcp-sentinel:problem:not-found", status: 404 }, { status: 404 });
    return handler(request);
  };
  return { client: createSentinelClient({ baseUrl: "https://sentinel.test", fetch }), requests };
}

const me = (globalPermissions: string[] = [], projects: { projectKey: string; permissions: string[] }[] = []) => () =>
  Response.json({ userId: "u1", displayName: "Ayşe Yılmaz", email: "ayse@example.com", authenticatedBy: "session", globalPermissions, projects, localAccount: false });
const project = (key: string, name: string, status = "active") => ({
  key, name, teamKey: "team", dataClassification: "internal", status, environments: [{ key: "dev", isProductionLike: false }, { key: "prod", isProductionLike: true }], etag: '"p"',
});
const environment = (env: string) => ({
  environment: env, isProductionLike: env === "prod", transport: "streamable-http", connection: { url: `https://${env}.example/mcp` }, dataClassification: "internal",
  effectiveClassification: "internal", defaultToolAction: "block", maxParallelItems: 4, endpointHost: `${env}.example`, etag: '"e"', workerPool: null,
});
const hoursAgo = (h: number) => new Date(Date.now() - h * 3600_000).toISOString();
const run = (id: string, verdict: string | null, status = "completed", counters = { total: 4, completed: 4, passed: 3, failed: 1, errored: 0 }, gateVerdict: string | null = null) => ({
  id, kind: "ad-hoc", status, server: "inv", environment: "dev", counters, createdUtc: hoursAgo(Number(id.slice(1))), verdict, gateVerdict,
});

const show = (client: ReturnType<typeof fakeApi>["client"], path: string, locale: "en" | "tr" = "en") =>
  render(
    <MemoryRouter initialEntries={[path]}>
      <App client={client} locale={locale} />
    </MemoryRouter>,
  );

afterEach(() => localStorage.clear());

describe("shell", () => {
  it("collapses the sidebar to icons, keeps every link's name, and remembers it", async () => {
    const { client } = fakeApi({ "GET /api/v1/me": me(["audit.read"]), "GET /api/v1/projects": () => Response.json([]) });
    show(client, "/");
    const nav = await screen.findByRole("navigation", { name: "Main" });
    expect(within(nav).getByRole("link", { name: "Home" })).toHaveAttribute("aria-current", "page");
    await userEvent.click(screen.getByRole("button", { name: "Collapse the sidebar" }));
    expect(within(nav).getByRole("link", { name: "Audit log" })).toHaveAttribute("href", "/admin/audit");
    expect(within(nav).getByRole("button", { name: "Expand the sidebar" })).toBeInTheDocument();
    expect(localStorage.getItem("sentinel.sidebar")).toBe("collapsed");
  });

  it("shows the project's sections in the sidebar and switches project from there", async () => {
    const { client } = fakeApi({
      "GET /api/v1/me": me([], [{ projectKey: "inv", permissions: ["project.read"] }, { projectKey: "pay", permissions: ["project.read"] }]),
      "GET /api/v1/projects": () => Response.json([project("inv", "Inventory"), project("pay", "Payments")]),
      "GET /api/v1/projects/inv": () => Response.json(project("inv", "Inventory")),
      "GET /api/v1/projects/inv/servers": () => Response.json([]),
      "GET /api/v1/projects/pay": () => Response.json(project("pay", "Payments")),
    });
    show(client, "/projects/inv/tools");
    const sections = await screen.findByRole("navigation", { name: "Project sections" });
    // The page listing every tool again is gone (2026-12-22); its address leads to the servers, where the tools are.
    expect(await screen.findByRole("heading", { name: "MCP servers", level: 1 })).toBeInTheDocument();
    expect(within(sections).getByRole("link", { name: "Servers" })).toHaveAttribute("aria-current", "page");
    expect(within(sections).queryByRole("link", { name: "Tools" })).not.toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "All tools" })).not.toBeInTheDocument();
    expect(within(sections).getByRole("link", { name: "Tests" })).toHaveAttribute("href", "/projects/inv/tests");
    expect(within(sections).queryByRole("link", { name: "Advanced" })).not.toBeInTheDocument();
    const crumbs = screen.getByRole("navigation", { name: "You are here" });
    expect(await within(crumbs).findByRole("link", { name: "Inventory" })).toHaveAttribute("href", "/projects/inv");

    await userEvent.click(await screen.findByTitle("Switch project (current: Inventory)"));
    await userEvent.click(await screen.findByRole("menuitem", { name: /Payments/ }));
    expect(await screen.findByRole("heading", { name: /Payments/, level: 1 })).toBeInTheDocument();
  });

  it("jumps to a page with the command palette (Ctrl K, type, Enter)", async () => {
    const { client } = fakeApi({
      "GET /api/v1/me": me(["workers.manage"]),
      "GET /api/v1/projects": () => Response.json([project("inv", "Inventory")]),
      "GET /api/v1/workers": () => Response.json([]),
      "GET /api/v1/worker-pools": () => Response.json([]),
      "GET /api/v1/worker-keys": () => Response.json([]),
      "GET /api/v1/projects/inv/executions": () => Response.json({ items: [], nextBefore: null }),
      "GET /api/v1/projects/inv/servers": () => Response.json([]),
    });
    show(client, "/");
    await screen.findByRole("heading", { name: "Home", level: 1 });
    await userEvent.keyboard("{Control>}k{/Control}");
    const input = await screen.findByRole("combobox", { name: "Go to" });
    await userEvent.type(input, "work");
    expect(screen.getByRole("option", { name: /Workers/ })).toHaveAttribute("aria-selected", "true");
    await userEvent.keyboard("{Enter}");
    await waitFor(() => expect(screen.queryByRole("combobox", { name: "Go to" })).not.toBeInTheDocument());
    const crumbs = screen.getByRole("navigation", { name: "You are here" });
    expect(within(crumbs).getByText("Workers")).toHaveAttribute("aria-current", "page");
  });

  it("finds a project by name in the palette", async () => {
    const { client } = fakeApi({
      "GET /api/v1/me": me(),
      "GET /api/v1/projects": () => Response.json([project("inv", "Inventory"), project("pay", "Payments")]),
      "GET /api/v1/projects/inv/executions": () => Response.json({ items: [], nextBefore: null }),
      "GET /api/v1/projects/pay/executions": () => Response.json({ items: [], nextBefore: null }),
      "GET /api/v1/projects/pay": () => Response.json(project("pay", "Payments")),
    });
    show(client, "/");
    // Closing the palette without going anywhere gives the focus back to the search button.
    const search = await screen.findByRole("button", { name: "Search or jump to…" });
    await userEvent.click(search);
    await screen.findByRole("combobox", { name: "Go to" });
    await userEvent.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("combobox", { name: "Go to" })).not.toBeInTheDocument());
    expect(search).toHaveFocus();
    await new Promise((resolve) => setTimeout(resolve, 400));   // the focus library's delayed pass (see Executions.test.tsx)

    await userEvent.click(search);
    await userEvent.type(await screen.findByRole("combobox", { name: "Go to" }), "paym");
    await userEvent.click(await screen.findByRole("option", { name: /Payments/ }));
    expect(await screen.findByRole("heading", { name: /Payments/, level: 1 })).toBeInTheDocument();
  });

  it("switches between the dark and the light theme and remembers it", async () => {
    const { client } = fakeApi({ "GET /api/v1/me": me(), "GET /api/v1/projects": () => Response.json([]) });
    show(client, "/projects");
    await userEvent.click(await screen.findByRole("button", { name: "Switch to the light theme" }));
    expect(localStorage.getItem("sentinel.theme")).toBe("light");
    expect(document.documentElement.style.colorScheme).toBe("light");
    await userEvent.click(screen.getByRole("button", { name: "Switch to the dark theme" }));
    expect(localStorage.getItem("sentinel.theme")).toBe("dark");
  });

  it("says when the dashboard was updated after the tab was opened, and stays quiet otherwise", async () => {
    // The tab loaded one build; the Api now serves another (a tab left open over an update).
    const loaded = document.createElement("script");
    loaded.type = "module";
    loaded.setAttribute("src", "/assets/index-old111.js");
    document.head.append(loaded);
    let served = "/assets/index-old111.js";
    const asked: string[] = [];
    vi.stubGlobal("fetch", async (input: RequestInfo | URL) => {
      asked.push(String(input));
      return new Response(`<!doctype html><html><head><script type="module" src="${served}"></script></head><body></body></html>`, { headers: { "Content-Type": "text/html" } });
    });
    try {
      const { client } = fakeApi({ "GET /api/v1/me": me(), "GET /api/v1/projects": () => Response.json([]) });
      show(client, "/nowhere");
      await screen.findByRole("heading", { name: "Not found", level: 1 });
      document.dispatchEvent(new Event("visibilitychange"));   // the person comes back to the tab: same build, nothing said
      await waitFor(() => expect(asked).toEqual(["/"]));
      expect(screen.queryByText(/has been updated since this tab was opened/)).not.toBeInTheDocument();

      served = "/assets/index-new222.js";
      document.dispatchEvent(new Event("visibilitychange"));
      expect(await screen.findByText(/has been updated since this tab was opened/)).toBeInTheDocument();
      expect(screen.getByRole("button", { name: "Reload the page" })).toBeInTheDocument();
      expect(scriptOf('<script type="module" crossorigin src="/assets/index-Ab_9.js"></script>')).toBe("/assets/index-Ab_9.js");
      expect(scriptOf("<html></html>")).toBeNull();
    } finally {
      vi.unstubAllGlobals();
      loaded.remove();
    }
  });

  it("shows a not-found page inside the shell for an unknown address", async () => {
    const { client } = fakeApi({ "GET /api/v1/me": me(), "GET /api/v1/projects": () => Response.json([]) });
    show(client, "/nowhere");
    expect(await screen.findByRole("heading", { name: "Not found", level: 1 })).toBeInTheDocument();
    expect(screen.getByText("Page not found.")).toBeInTheDocument();
  });
});

describe("home", () => {
  const server = (key: string, name: string, environments: ReturnType<typeof environment>[]) => ({ key, name, status: "active", environments, etag: '"s"' });
  const attention = async () => within(await screen.findByRole("list", { name: "Needs attention" })).getAllByRole("listitem").map((l) => l.textContent);

  it("lists what a person has to act on, each with the way to it, and nothing that is already over", async () => {
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["workers.manage", "audit.read"]),
      "GET /api/v1/projects": () => Response.json([project("inv", "Inventory"), project("new", "New one"), project("old", "Old", "archived")]),
      "GET /api/v1/projects/inv/executions": () =>
        Response.json({
          items: [
            run("e3", null, "running", { total: 4, completed: 1, passed: 1, failed: 0, errored: 0 }),
            run("e1", "failed", "completed", { total: 4, completed: 4, passed: 3, failed: 1, errored: 0 }, "failed"),
            run("e2", "passed", "completed", { total: 4, completed: 4, passed: 4, failed: 0, errored: 0 }, "passed"),
          ],
          nextBefore: null,
        }),
      "GET /api/v1/projects/new/executions": () => Response.json({ items: [], nextBefore: null }),
      "GET /api/v1/projects/new/servers": () => Response.json([]),
      "GET /api/v1/projects/inv/servers": () => Response.json([server("inv", "Inventory MCP", [environment("dev"), environment("prod")])]),
      "GET /api/v1/projects/inv/servers/inv/discoveries": () => Response.json([
        { id: "d2", environment: "prod", status: "failed", error: "refused", createdUtc: hoursAgo(1), completedUtc: hoursAgo(1), snapshot: null },
        { id: "d1", environment: "dev", status: "completed", error: null, createdUtc: hoursAgo(2), completedUtc: hoursAgo(2), snapshot: null },
      ]),
      "GET /api/v1/workers": () => Response.json([
        { id: "w2", pool: "dev", clientId: "c", instanceName: "b", version: "1", status: "active", registeredUtc: hoursAgo(5), lastHeartbeatUtc: hoursAgo(3), currentLoad: 0, runningJobs: 0, live: false },
      ]),
    });
    show(client, "/");
    await waitFor(async () => expect(await attention()).toEqual([
      expect.stringMatching(/^No worker is running/),
      expect.stringMatching(/^Inventory MCP \(dev\): the last run failed/),
      expect.stringMatching(/^Inventory MCP \(prod\).*connect/),
      expect.stringMatching(/^New one has no MCP server yet\./),
    ]));
    const list = within(screen.getByRole("list", { name: "Needs attention" }));
    expect(list.getByRole("link", { name: "See the result" })).toHaveAttribute("href", "/projects/inv/executions/e1");
    expect(list.getByRole("link", { name: "See why" })).toHaveAttribute("href", "/projects/inv/servers?server=inv");
    expect(list.getByRole("link", { name: "Add a server" })).toHaveAttribute("href", "/projects/new/servers");

    const projects = screen.getByRole("table", { name: "Projects" });
    expect(within(projects).getByRole("row", { name: /Inventory/ })).toHaveTextContent("87.5%");   // 7 of 8 finished results; the running one is left out
    expect(within(projects).getByRole("row", { name: /New one/ })).toHaveTextContent("not run yet");
    const runs = screen.getByRole("table", { name: "Recent runs" });
    expect(within(runs).getByText("3 of 4 passed")).toBeInTheDocument();
    expect(requests.some((r) => r.startsWith("GET /api/v1/projects/old/"))).toBe(false);   // archived projects are not loaded
  });

  it("says so when nothing needs attention", async () => {
    const { client } = fakeApi({
      "GET /api/v1/me": me(),
      "GET /api/v1/projects": () => Response.json([project("inv", "Inventory")]),
      // The failure before the last good run is history, not work.
      "GET /api/v1/projects/inv/executions": () => Response.json({ items: [
        run("e2", "passed", "completed", { total: 1, completed: 1, passed: 1, failed: 0, errored: 0 }, "passed"),
        run("e1", "failed", "completed", { total: 1, completed: 1, passed: 0, failed: 1, errored: 0 }, "failed"),
      ], nextBefore: null }),
      "GET /api/v1/projects/inv/servers": () => Response.json([server("inv", "Inventory MCP", [environment("dev")])]),
      "GET /api/v1/projects/inv/servers/inv/discoveries": () => Response.json([]),
    });
    show(client, "/");
    expect(await screen.findByText("Nothing needs attention: every server is reachable and its last run passed.")).toBeInTheDocument();
    expect(screen.queryByRole("list", { name: "Needs attention" })).not.toBeInTheDocument();
  });

  it("does not ask for workers or the audit log without the permissions", async () => {
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(),
      "GET /api/v1/projects": () => Response.json([project("inv", "Inventory")]),
      "GET /api/v1/projects/inv/executions": () => Response.json({ items: [], nextBefore: null }),
      "GET /api/v1/projects/inv/servers": () => Response.json([server("inv", "Inventory MCP", [environment("dev")])]),
      "GET /api/v1/projects/inv/servers/inv/discoveries": () => Response.json([]),
    });
    show(client, "/");
    expect(await screen.findByText("Nothing needs attention. No test has been run yet.")).toBeInTheDocument();
    expect(requests.some((r) => r.includes("/api/v1/workers") || r.includes("/api/v1/audit-events"))).toBe(false);
  });

  it("offers the two ways to begin when there is no project: an own server or the example", async () => {
    const { client } = fakeApi({ "GET /api/v1/me": me(["teams.manage"]), "GET /api/v1/projects": () => Response.json([]) });
    show(client, "/", "tr");
    expect(await screen.findByRole("heading", { name: "MCP sunucunuzu test edin", level: 1 })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Proje oluştur" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Örneği aç" })).toHaveAttribute("href", "/start");
  });

  it("tells someone who may not create a project whom to ask", async () => {
    const { client } = fakeApi({ "GET /api/v1/me": me(), "GET /api/v1/projects": () => Response.json([]) });
    show(client, "/");
    expect(await screen.findByText("You are not in a project yet")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Create a project" })).not.toBeInTheDocument();
  });
});
