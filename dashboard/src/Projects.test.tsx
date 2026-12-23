import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { describe, expect, it } from "vitest";
import { createSentinelClient } from "@mcp-sentinel/api-client";
import { App } from "./App";

type Handler = (request: Request) => Response | Promise<Response>;
type Sent = { method: string; path: string; search: string; body: unknown };

function fakeApi(routes: Record<string, Handler>) {
  const sent: Sent[] = [];
  const fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = input instanceof Request ? input : new Request(input, init);
    const url = new URL(request.url);
    const path = decodeURIComponent(url.pathname);
    if (request.method !== "GET") {
      const text = await request.clone().text();
      sent.push({ method: request.method, path, search: url.search, body: text ? JSON.parse(text) : null });
    }
    const handler = routes[`${request.method} ${path}`];
    if (!handler) return Response.json({ type: "urn:mcp-sentinel:problem:not-found", status: 404 }, { status: 404 });
    return handler(request);
  };
  return { client: createSentinelClient({ baseUrl: "https://sentinel.test", fetch }), sent };
}

const me = (globalPermissions: string[], projectPermissions: string[] = []) => () =>
  Response.json({
    userId: "11111111-1111-4111-8111-111111111111", displayName: "Alice", email: null, authenticatedBy: "session", globalPermissions,
    projects: [{ projectKey: "pilot", permissions: projectPermissions }],
  });
const project = (status = "active") => ({ key: "pilot", name: "Acme pilot", teamKey: "acme", dataClassification: "internal", status, environments: [{ key: "public", isProductionLike: true }], etag: '"p"' });
const common: Record<string, Handler> = {
  "GET /bff/antiforgery": () => Response.json({ headerName: "X-XSRF-TOKEN", requestToken: "af" }),
  "GET /api/v1/projects/pilot": () => Response.json(project()),
  "GET /api/v1/projects/pilot/servers": () => Response.json([]),
  "GET /api/v1/projects/pilot/settings": () => Response.json({ rawCapturePercent: 10, tokenBudgetPerExecution: null, costBudgetPerExecution: null, currency: "USD" }),
  "GET /api/v1/roles": () => Response.json([
    { key: "viewer", name: "Viewer", scope: "project", permissions: [] },
    { key: "tester", name: "Tester", scope: "project", permissions: [] },
    { key: "platform-admin", name: "Platform admin", scope: "global", permissions: [] },
  ]),
};

const show = (client: ReturnType<typeof fakeApi>["client"], path: string, locale: "en" | "tr" = "en") =>
  render(
    <MemoryRouter initialEntries={[path]}>
      <App client={client} locale={locale} />
    </MemoryRouter>,
  );

describe("projects", () => {
  it("creates a project with a new team and production-like environments, then opens it", async () => {
    const { client, sent } = fakeApi({
      ...common,
      "GET /api/v1/me": me(["teams.manage"], ["project.read"]),
      "GET /api/v1/projects": () => Response.json([project(), { ...project("archived"), key: "old", name: "Old smoke" }]),
      "GET /api/v1/teams": () => Response.json([]),
      "POST /api/v1/teams": () => Response.json({}, { status: 201 }),
      "POST /api/v1/projects": () => Response.json(project(), { status: 201 }),
      "GET /api/v1/projects/pilot/members": () => Response.json([]),
    });
    show(client, "/projects");   // the address of the earlier list: the projects are on the home page now
    expect(await screen.findByRole("heading", { name: "Home", level: 1 })).toBeInTheDocument();
    expect(await screen.findByRole("link", { name: "Acme pilot" })).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Old smoke" })).not.toBeInTheDocument();   // archived: hidden until asked
    await userEvent.click(screen.getByRole("checkbox", { name: "Show archived projects (1)" }));
    expect(screen.getByRole("link", { name: "Old smoke" })).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "New project" }));
    const form = screen.getByRole("form", { name: "New project" });
    await userEvent.type(within(form).getByRole("textbox", { name: /^Name/ }), "Acme pilot");
    expect(within(form).getByText("Its key in addresses and on the command line: acme-pilot")).toBeInTheDocument();
    // Everything but the name has a default, folded until someone wants to change it.
    await userEvent.click(within(form).getByText("More settings"));
    await userEvent.clear(within(form).getByRole("textbox", { name: /^Key/ }));
    await userEvent.type(within(form).getByRole("textbox", { name: /^Key/ }), "pilot");
    await userEvent.clear(within(form).getByRole("textbox", { name: /^Environments/ }));
    await userEvent.type(within(form).getByRole("textbox", { name: /^Environments/ }), "test");
    await userEvent.type(within(form).getByRole("textbox", { name: /Production-like/ }), "public");
    await userEvent.click(within(form).getByRole("button", { name: "Create and add a server" }));
    expect(await screen.findByRole("heading", { name: "MCP servers", level: 1 })).toBeInTheDocument();   // the next thing to do
    expect(sent.map((s) => `${s.method} ${s.path}`)).toEqual(["POST /api/v1/teams", "POST /api/v1/projects"]);
    expect(sent[1]!.body).toEqual({
      key: "pilot", name: "Acme pilot", teamKey: "pilot", dataClassification: "internal", ownerUserId: "11111111-1111-4111-8111-111111111111",
      environments: [{ key: "test", isProductionLike: false }, { key: "public", isProductionLike: true }],
    });
  });

  it("creates a project from nothing but its name", async () => {
    const { client, sent } = fakeApi({
      ...common,
      "GET /api/v1/me": me(["teams.manage"], ["project.read"]),
      "GET /api/v1/projects": () => Response.json([]),
      "GET /api/v1/teams": () => Response.json([]),
      "POST /api/v1/teams": () => Response.json({}, { status: 201 }),
      "POST /api/v1/projects": () => Response.json(project(), { status: 201 }),
    });
    show(client, "/");
    await userEvent.click(await screen.findByRole("button", { name: "Create a project" }));
    const form = screen.getByRole("form", { name: "New project" });
    const create = within(form).getByRole("button", { name: "Create and add a server" });
    expect(create).toBeDisabled();
    await userEvent.type(within(form).getByRole("textbox", { name: /^Name/ }), "Stok servisi");
    await userEvent.click(create);
    expect(await screen.findByRole("heading", { name: "MCP servers", level: 1 })).toBeInTheDocument();
    expect(sent.map((s) => s.body)).toEqual([
      { key: "stok-servisi", name: "Stok servisi", externalGroupId: null },
      { key: "stok-servisi", name: "Stok servisi", teamKey: "stok-servisi", dataClassification: "internal", ownerUserId: "11111111-1111-4111-8111-111111111111", environments: [{ key: "dev", isProductionLike: false }] },
    ]);
  });

  it("finds a project by name, key or team in the list, once there are many", async () => {
    const { client } = fakeApi({
      ...common,
      "GET /api/v1/me": me([], ["project.read"]),
      "GET /api/v1/projects": () => Response.json([project(), { ...project(), key: "billing", name: "Billing", teamKey: "finance" },
        ...[1, 2, 3, 4, 5, 6, 7].map((n) => ({ ...project(), key: `crm-${n}`, name: `CRM ${n}`, teamKey: "sales" }))]),
    });
    show(client, "/");
    const table = await screen.findByRole("table", { name: "Projects" });
    expect(within(table).getAllByRole("link").map((l) => l.textContent)).toEqual(["Acme pilot", "Billing", "CRM 1", "CRM 2", "CRM 3", "CRM 4", "CRM 5", "CRM 6", "CRM 7"]);
    expect(screen.queryByRole("button", { name: "New project" })).not.toBeInTheDocument();   // needs teams.manage
    await userEvent.type(screen.getByRole("searchbox", { name: "Search projects" }), "finance");
    expect(within(table).getAllByRole("link").map((l) => l.textContent)).toEqual(["Billing"]);
    expect(screen.getByText("1 of 9 rows")).toBeInTheDocument();
  });

  it("frames every project page with the way back and the sections", async () => {
    const { client } = fakeApi({ ...common, "GET /api/v1/me": me([], ["project.read"]), "GET /api/v1/projects/pilot/members": () => Response.json([]) });
    show(client, "/projects/pilot/servers");
    const crumbs = await screen.findByRole("navigation", { name: "You are here" });
    expect(within(crumbs).getByRole("link", { name: "Home" })).toHaveAttribute("href", "/");
    expect(await within(crumbs).findByRole("link", { name: "Acme pilot" })).toHaveAttribute("href", "/projects/pilot");
    const tabs = screen.getByRole("navigation", { name: "Project sections" });
    expect(within(tabs).getByRole("link", { name: "Servers" })).toHaveAttribute("aria-current", "page");
    // In the order the work flows, each name once: the servers, their tests, the results, the quality of a version.
    expect(within(tabs).getAllByRole("link").map((l) => `${l.textContent} ${l.getAttribute("href")}`)).toEqual([
      "Summary /projects/pilot", "Servers /projects/pilot/servers", "Tests /projects/pilot/tests", "Results /projects/pilot/executions",
      "Quality /projects/pilot/releases", "Settings /projects/pilot/settings",
    ]);
    expect(screen.queryByRole("navigation", { name: /^Pages of/ })).not.toBeInTheDocument();   // one page: no tabs
    await userEvent.click(within(tabs).getByRole("link", { name: "Quality" }));
    const pages = await screen.findByRole("navigation", { name: "Pages of Quality" });
    expect(within(pages).getAllByRole("link").map((l) => l.textContent)).toEqual(["Release decision", "Test sets", "Quality gate"]);
    expect(within(pages).getByRole("link", { name: "Release decision" })).toHaveAttribute("aria-current", "page");
  });

  it("adds a person with a project role and removes a member", async () => {
    const members = [{ id: "a1", role: "viewer", projectKey: "pilot", userId: "u9", userName: "Bob", teamKey: null, grantedUtc: "2026-12-18T10:00:00Z" }];
    const { client, sent } = fakeApi({
      ...common,
      "GET /api/v1/me": me([], ["project.read", "members.manage", "project.manage"]),
      "GET /api/v1/projects": () => Response.json([]),
      "GET /api/v1/projects/pilot/members": () => Response.json(members),
      "GET /api/v1/projects/pilot/member-candidates": () => Response.json({ users: [{ id: "u7", displayName: "Ayşe", email: "ayse@example.com" }], teams: ["acme"] }),
      "POST /api/v1/projects/pilot/members": () => Response.json({}, { status: 201 }),
      "DELETE /api/v1/projects/pilot/members/a1": () => new Response(null, { status: 204 }),
      "POST /api/v1/projects/pilot/archive": () => Response.json(project("archived")),
    });
    show(client, "/projects/pilot/settings");
    await userEvent.click(await screen.findByRole("button", { name: "Add a person or team" }));
    const form = screen.getByRole("form", { name: "Add to the project" });
    await waitFor(() => expect(within(form).getByRole("option", { name: "Ayşe (ayse@example.com)" })).toBeInTheDocument());
    await userEvent.selectOptions(within(form).getByRole("combobox", { name: "Person or team" }), "user:u7");
    await userEvent.selectOptions(within(form).getByRole("combobox", { name: "Role" }), "tester");
    expect(within(form).queryByRole("option", { name: "Platform admin" })).not.toBeInTheDocument();   // project roles only
    await userEvent.click(within(form).getByRole("button", { name: "Add to the project" }));
    await waitFor(() => expect(sent.some((s) => s.path.endsWith("/members") && s.method === "POST")).toBe(true));
    expect(sent.find((s) => s.method === "POST")!.body).toEqual({ role: "tester", userId: "u7", teamKey: null });
    await userEvent.click(screen.getByRole("button", { name: "Remove Bob from the project" }));
    const remove = await screen.findByRole("alertdialog", { name: "Remove Bob from the project?" });
    expect(sent.some((s) => s.method === "DELETE")).toBe(false);   // not before confirming
    await userEvent.click(within(remove).getByRole("button", { name: "Remove" }));
    await waitFor(() => expect(sent.some((s) => s.method === "DELETE" && s.path.endsWith("/members/a1"))).toBe(true));
  });

  it("hands the project to another team in its general settings", async () => {
    const { client, sent } = fakeApi({
      ...common,
      "GET /api/v1/me": me([], ["project.read", "project.manage", "members.manage"]),
      "GET /api/v1/projects": () => Response.json([]),
      "GET /api/v1/projects/pilot/members": () => Response.json([]),
      "GET /api/v1/projects/pilot/member-candidates": () => Response.json({ users: [], teams: ["acme", "platform"] }),
      "PUT /api/v1/projects/pilot": () => Response.json({ ...project(), teamKey: "platform" }),
    });
    show(client, "/projects/pilot/settings");
    const form = await screen.findByRole("form", { name: "General" });
    await waitFor(() => expect(within(form).getByRole("option", { name: "platform" })).toBeInTheDocument());
    expect(within(form).getByText(/To delete a team, first give its projects to another team here/)).toBeInTheDocument();
    await userEvent.selectOptions(within(form).getByRole("combobox", { name: /Team/ }), "platform");
    await userEvent.click(within(form).getByRole("button", { name: "Save" }));
    await waitFor(() => expect(sent.some((s) => s.method === "PUT")).toBe(true));
    expect(sent.find((s) => s.method === "PUT")!.body).toEqual({ name: "Acme pilot", dataClassification: "internal", teamKey: "platform" });
    expect(await within(form).findByText("Saved.")).toBeInTheDocument();
  });

  it("lets the project owner choose an AI model for the project from the allowed ones", async () => {
    const allowed = (id: string, modelId: string, enabled = true) => ({ id, providerKey: "local-ollama", modelId, enabled, networkLocation: "on-premise", maxDataClassification: "confidential",
      verifiedCapabilities: {}, capabilitiesVerifiedUtc: null, capabilityOverrides: {}, pricing: {} });
    let added = false;
    const { client, sent } = fakeApi({
      ...common,
      "GET /api/v1/me": me([], ["project.read", "project.manage"]),
      "GET /api/v1/projects": () => Response.json([]),
      "GET /api/v1/projects/pilot/members": () => Response.json([]),
      "GET /api/v1/projects/pilot/member-candidates": () => Response.json({ users: [], teams: ["acme"] }),
      "GET /api/v1/allowed-models": () => Response.json([allowed("m-1", "qwen3:8b"), allowed("m-2", "old-model", false)]),
      "GET /api/v1/projects/pilot/model-configurations": () => Response.json(added
        ? [{ key: "qwen3-8b", status: "active", currentVersion: 1, versions: [{ version: 1, allowedModelId: "m-1", providerKey: "local-ollama", modelId: "qwen3:8b", parameters: {}, contentHash: "h", createdByUserId: "u", createdUtc: "2026-12-19T10:00:00Z" }] }]
        : []),
      "POST /api/v1/projects/pilot/model-configurations": () => { added = true; return Response.json({ key: "qwen3-8b", status: "active", currentVersion: 1, versions: [] }, { status: 201 }); },
    });
    show(client, "/projects/pilot/settings");
    expect(await screen.findByText("No model is chosen for this project yet.")).toBeInTheDocument();
    const form = await screen.findByRole("form", { name: "Add a model to the project" });
    expect(within(form).getByRole("option", { name: "local-ollama / qwen3:8b" })).toBeInTheDocument();
    expect(within(form).queryByRole("option", { name: /old-model/ })).not.toBeInTheDocument();   // switched off by the administrator
    await userEvent.selectOptions(within(form).getByRole("combobox", { name: /Thinking/ }), "off");
    await userEvent.click(within(form).getByRole("button", { name: "Add the model" }));
    await waitFor(() => expect(sent.some((s) => s.method === "POST" && s.path.endsWith("/model-configurations"))).toBe(true));
    expect(sent.find((s) => s.method === "POST" && s.path.endsWith("/model-configurations"))!.body).toEqual({ key: "qwen3-8b", allowedModelId: "m-1", parameters: { temperature: 0, reasoning: "off" } });
    const list = await screen.findByRole("list", { name: "AI models" });
    expect(within(list).getByText("qwen3-8b")).toBeInTheDocument();
    expect(within(list).getByText("local-ollama / qwen3:8b")).toBeInTheDocument();
  });

  it("shows the project's models to a member who may not change them, and says when no model is allowed at all", async () => {
    const { client } = fakeApi({
      ...common,
      "GET /api/v1/me": me([], ["project.read"]),
      "GET /api/v1/projects": () => Response.json([]),
      "GET /api/v1/projects/pilot/members": () => Response.json([]),
      "GET /api/v1/projects/pilot/model-configurations": () => Response.json([]),
      // The list of allowed models is open to everyone; whether the form shows is decided by project.manage alone.
      "GET /api/v1/allowed-models": () => Response.json([{ id: "m-1", providerKey: "local-ollama", modelId: "qwen3:8b", enabled: true, networkLocation: "on-premise",
        maxDataClassification: "confidential", verifiedCapabilities: {}, capabilitiesVerifiedUtc: null, capabilityOverrides: {}, pricing: {} }]),
    });
    show(client, "/projects/pilot/settings");
    expect(await screen.findByText("No model is chosen for this project yet.")).toBeInTheDocument();
    await new Promise((r) => setTimeout(r, 150));   // time for a wrongly started query to answer
    expect(screen.queryByRole("form", { name: "Add a model to the project" })).not.toBeInTheDocument();
  });

  it("deletes a team only after confirmation and explains why one with projects cannot go", async () => {
    let refuse = true;
    const { client, sent } = fakeApi({
      ...common,
      "GET /api/v1/me": me(["teams.manage"]),
      "GET /api/v1/projects": () => Response.json([]),
      "GET /api/v1/teams": () => Response.json([{ key: "acme", name: "Acme", externalGroupId: null, memberCount: 2 }]),
      "DELETE /api/v1/teams/acme": () => refuse
        ? Response.json({ type: "urn:mcp-sentinel:problem:team-has-projects", status: 409, title: "Conflict", detail: "Team 'acme' owns 1 project(s) (pilot)." }, { status: 409 })
        : new Response(null, { status: 204 }),
    });
    show(client, "/admin/teams");
    await userEvent.click(await screen.findByRole("button", { name: "Delete" }));
    const confirm = await screen.findByRole("alertdialog", { name: "Delete Acme?" });
    expect(within(confirm).getByText(/2 membership\(s\)/)).toBeInTheDocument();
    expect(sent.some((s) => s.method === "DELETE")).toBe(false);   // not before confirming
    await userEvent.click(within(confirm).getByRole("button", { name: "Delete for good" }));
    expect(await within(confirm).findByText(/This team still owns projects. Delete them first, or give them to another team/)).toBeInTheDocument();
    expect(within(confirm).getByText(/\(pilot\)/)).toBeInTheDocument();
    refuse = false;
    await userEvent.click(within(confirm).getByRole("button", { name: "Delete for good" }));
    await waitFor(() => expect(sent.filter((s) => s.method === "DELETE")).toHaveLength(2));
  });

  it("deletes the project, archived too, only after its key is typed", async () => {
    const { client, sent } = fakeApi({
      ...common,
      "GET /api/v1/me": me([], ["project.read", "project.manage"]),
      "GET /api/v1/projects": () => Response.json([]),
      "GET /api/v1/projects/pilot": () => Response.json(project("archived")),
      "GET /api/v1/projects/pilot/members": () => Response.json([]),
      "DELETE /api/v1/projects/pilot": () => new Response(null, { status: 204 }),
    });
    show(client, "/projects/pilot/settings", "tr");
    expect(await screen.findByRole("heading", { name: "Projeyi sil" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Arşivle" })).not.toBeInTheDocument();   // no archiving: in use or deleted
    await userEvent.click(screen.getByRole("button", { name: "Sil" }));
    const dialog = await screen.findByRole("alertdialog", { name: "Acme pilot silinsin mi?" });
    const confirm = within(dialog).getByRole("button", { name: "Kalıcı olarak sil" });
    expect(confirm).toBeDisabled();
    await userEvent.type(within(dialog).getByRole("textbox", { name: /Onaylamak için projenin anahtarını yazın: pilot/ }), "pilo");
    expect(confirm).toBeDisabled();
    await userEvent.type(within(dialog).getByRole("textbox", { name: /anahtarını yazın/ }), "t");
    expect(sent.some((s) => s.method === "DELETE")).toBe(false);   // not before confirming
    await userEvent.click(confirm);
    expect(await screen.findByRole("heading", { name: "MCP sunucunuzu test edin", level: 1 })).toBeInTheDocument();
    expect(sent.filter((s) => s.method === "DELETE").map((s) => s.path + s.search)).toEqual(["/api/v1/projects/pilot?confirm=pilot"]);
  });

  it("shows how far the setup has come, the servers with their tools and the latest runs", async () => {
    const environment = {
      environment: "public", isProductionLike: true, transport: "streamable-http", connection: { url: "https://mcp.example/mcp", auth: { type: "oauth" } }, dataClassification: "internal",
      effectiveClassification: "internal", defaultToolAction: "block", maxParallelItems: 4, endpointHost: "mcp.example", etag: '"e1"', workerPool: null,
    };
    const { client } = fakeApi({
      ...common,
      "GET /api/v1/me": me([], ["project.read"]),
      "GET /api/v1/projects/pilot/servers": () => Response.json([{ key: "acme", name: "Acme MCP", status: "active", environments: [environment], etag: '"s"' }]),
      "GET /api/v1/projects/pilot/servers/acme/environments/public/tool-policies": () => Response.json([
        { toolName: "search_payments", classification: "read-only", action: "allow", blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null },
        { toolName: "create_refund", classification: "unknown", action: "block", blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null },
      ]),
      "GET /api/v1/projects/pilot/scenarios": () => Response.json([]),
      "GET /api/v1/projects/pilot/executions": () => Response.json({ items: [], nextBefore: null }),
    });
    show(client, "/projects/pilot");
    // One tool may be called, so the server and its tools are ready; what comes next explains itself, the rest is an outlook.
    const setup = await screen.findByRole("region", { name: "Getting the project ready: 2 of 4 steps done" });
    expect(within(setup).getAllByRole("listitem").map((li) => li.querySelector("p")!.textContent)).toEqual([
      "Connect an MCP server (done)", "Decide which tools tests may call (done)", "Write and approve tests", "Run the tests",
    ]);
    expect(within(setup).getAllByRole("link").map((l) => `${l.textContent} ${l.getAttribute("href")}`)).toEqual(["Go to tests /projects/pilot/tests"]);
    const servers = screen.getByRole("table", { name: "MCP servers" });
    const row = within(servers).getByRole("row", { name: /Acme MCP/ });
    expect(within(row).getByRole("link", { name: "Acme MCP" })).toHaveAttribute("href", "/projects/pilot/servers?server=acme");
    expect(row).toHaveTextContent("1 of 2 allowed in tests");
    expect(row).toHaveTextContent("not run yet");
    expect(screen.queryByRole("table", { name: "Latest test results" })).not.toBeInTheDocument();   // no empty table: the steps say what to do
  });

  it("does not call a project ready whose tools are all blocked, and drops the steps once tests have run", async () => {
    const environment = {
      environment: "public", isProductionLike: true, transport: "streamable-http", connection: { url: "https://mcp.example/mcp" }, dataClassification: "internal",
      effectiveClassification: "internal", defaultToolAction: "block", maxParallelItems: 4, endpointHost: "mcp.example", etag: '"e1"', workerPool: null,
    };
    let runs: unknown[] = [];
    const { client } = fakeApi({
      ...common,
      "GET /api/v1/me": me([], ["project.read"]),
      "GET /api/v1/projects/pilot/servers": () => Response.json([{ key: "acme", name: "Acme MCP", status: "active", environments: [environment], etag: '"s"' }]),
      "GET /api/v1/projects/pilot/servers/acme/environments/public/tool-policies": () => Response.json([
        { toolName: "search_payments", classification: "read-only", action: "block", blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null }]),
      "GET /api/v1/projects/pilot/scenarios": () => Response.json([]),
      "GET /api/v1/projects/pilot/executions": () => Response.json({ items: runs, nextBefore: null }),
    });
    const first = show(client, "/projects/pilot");
    const setup = await screen.findByRole("region", { name: "Getting the project ready: 1 of 4 steps done" });
    expect(within(setup).getByText(/every tool is blocked: tests there cannot give a result/)).toBeInTheDocument();
    expect(screen.getByText("all 1 blocked in tests")).toBeInTheDocument();
    first.unmount();

    runs = [{ id: "e1", kind: "ad-hoc", status: "completed", server: "acme", environment: "public", counters: { total: 2, completed: 2, passed: 1, failed: 1, errored: 0 }, createdUtc: "2026-12-18T10:00:00Z", verdict: "failed" }];
    show(client, "/projects/pilot");
    expect(await screen.findByRole("table", { name: "Latest test results" })).toHaveTextContent("1 of 2 passed");
    expect(screen.queryByRole("region", { name: /Getting the project ready/ })).not.toBeInTheDocument();
  });

  it("explains how test sets work before listing them", async () => {
    const { client } = fakeApi({
      ...common,
      "GET /api/v1/me": me([], ["project.read"]),
      "GET /api/v1/projects/pilot/datasets": () => Response.json([]),
    });
    show(client, "/projects/pilot/datasets");
    const how = await screen.findByRole("region", { name: "How test sets work" });
    expect(within(how).getByText(/Publish the draft: the version is frozen/)).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Test sets", level: 1 })).toBeInTheDocument();
    expect(within(screen.getByRole("navigation", { name: "Pages of Quality" })).getByRole("link", { name: "Test sets" })).toHaveAttribute("aria-current", "page");
  });

  // Every address that existed before the pages were put in order still opens what it showed (bookmarks, links in chats).
  it.each([
    ["library", "Tests"], ["scenarios", "Tests"], ["suites", "Tests"], ["insights", "Runs"], ["go-live", "Release decision"], ["tools", "MCP servers"],
  ])("leads the earlier address /%s to %s", async (path, title) => {
    const { client } = fakeApi({ ...common, "GET /api/v1/me": me([], ["project.read", "results.read", "scenarios.read"]) });
    show(client, `/projects/pilot/${path}`);
    expect(await screen.findByRole("heading", { name: title, level: 1 })).toBeInTheDocument();
  });

  // A page used now and then has its way back to the page it is reached from, and that page's section stays marked.
  it.each([["coverage", "Tests", "tests"], ["trends", "Test sets", "datasets"], ["catalog-impact", "Servers", "servers"]])("gives /%s its way back to %s", async (path, back, to) => {
    const { client } = fakeApi({ ...common, "GET /api/v1/me": me([], ["project.read", "results.read", "scenarios.read"]) });
    show(client, `/projects/pilot/${path}`);
    const main = await screen.findByRole("main");
    expect(await within(main).findByRole("link", { name: back })).toHaveAttribute("href", `/projects/pilot/${to}`);
    expect(within(main).queryByRole("navigation", { name: /^Pages of/ })).not.toBeInTheDocument();
  });

  it("shows run results in Turkish words, not as codes", async () => {
    const run = (id: string, status: string, verdict: string | null) => ({
      id, kind: "ad-hoc", status, server: "acme", environment: "public", counters: { total: 1, completed: 1, passed: 1, failed: 0, errored: 0 }, createdUtc: "2026-12-18T10:00:00Z", verdict,
    });
    const { client } = fakeApi({
      ...common,
      "GET /api/v1/me": me([], ["project.read"]),
      "GET /api/v1/projects/pilot/scenarios": () => Response.json([]),
      "GET /api/v1/projects/pilot/executions": () => Response.json({ items: [run("e1", "completed", "passed"), run("e2", "completed", "failed"), run("e3", "running", null)], nextBefore: null }),
    });
    show(client, "/projects/pilot", "tr");
    const runs = await screen.findByRole("table", { name: "Son test sonuçları" });
    expect(within(runs).getByText("geçti")).toBeInTheDocument();
    expect(within(runs).getByText("kaldı")).toBeInTheDocument();
    expect(within(runs).getByText("çalışıyor")).toBeInTheDocument();
    expect(within(runs).queryByText("passed")).not.toBeInTheDocument();
  });
});
