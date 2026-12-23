import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { describe, expect, it, vi } from "vitest";
import { createSentinelClient } from "@mcp-sentinel/api-client";
import { App } from "./App";
import { discoveryError } from "./pages/Servers";

type Handler = (request: Request) => Response | Promise<Response>;

function fakeApi(routes: Record<string, Handler>) {
  const requests: { method: string; path: string; body: string; ifMatch: string | null }[] = [];
  const fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = input instanceof Request ? input : new Request(input, init);
    const path = decodeURIComponent(new URL(request.url).pathname);
    if (request.method !== "GET") requests.push({ method: request.method, path, body: await request.clone().text(), ifMatch: request.headers.get("If-Match") });
    const handler = routes[`${request.method} ${path}`];
    if (!handler) return Response.json({ type: "urn:mcp-sentinel:problem:not-found", status: 404 }, { status: 404 });
    return handler(request);
  };
  return { client: createSentinelClient({ baseUrl: "https://sentinel.test", fetch }), requests };
}

const me = (permissions: string[], globalPermissions: string[] = []) => () =>
  Response.json({ userId: "u1", displayName: "Ayşe", email: null, authenticatedBy: "session", globalPermissions, projects: [{ projectKey: "pilot", permissions }] });

const base = "/api/v1/projects/pilot";
const all = ["project.read", "servers.read", "servers.manage", "secrets.bind", "toolpolicy.manage", "discovery.run"];
const environment = {
  environment: "public", isProductionLike: true, transport: "streamable-http", connection: { url: "https://mcp.example/mcp" }, dataClassification: "internal",
  effectiveClassification: "internal", defaultToolAction: "block", maxParallelItems: 4, endpointHost: "mcp.example", etag: '"e1"', workerPool: "general",
};

function routes(extra: Record<string, Handler> = {}, permissions = all): Record<string, Handler> {
  return {
    "GET /api/v1/me": me(permissions),
    "GET /bff/antiforgery": () => Response.json({ headerName: "X-XSRF-TOKEN", requestToken: "af" }),
    [`GET ${base}`]: () => Response.json({ key: "pilot", name: "Acme pilot", teamKey: "t", dataClassification: "internal", status: "active", environments: [{ key: "public", isProductionLike: true }], etag: '"p"' }),
    [`GET ${base}/servers`]: () => Response.json([{ key: "acme", name: "Acme MCP", status: "active", environments: [environment], etag: '"s"' }]),
    [`GET ${base}/secrets`]: () => Response.json([{ name: "PARTNER_OAUTH", scope: "project", version: 1, description: "sign-in", createdUtc: "2026-12-18T10:00:00Z", rotatedUtc: null }]),
    [`GET ${base}/servers/acme/environments/public/secret-bindings`]: () => Response.json([]),
    [`GET ${base}/servers/acme/environments/public/tool-policies`]: () =>
      Response.json([{ toolName: "search_payments", classification: "unknown", action: "block", blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null, suggestedClassification: "read-only" }]),
    ...extra,
  };
}

const show = (client: ReturnType<typeof fakeApi>["client"], path = "/projects/pilot/servers") =>
  render(
    <MemoryRouter initialEntries={[path]}>
      <App client={client} locale="en" />
    </MemoryRouter>,
  );

describe("servers and secrets", () => {
  const discovery = (over: Record<string, unknown>) => ({ id: "d1", server: "acme", environment: "public", status: "completed", createdUtc: "2026-12-18T10:00:00Z",
    completedUtc: "2026-12-18T10:00:05Z", error: null, snapshot: { id: "s1", toolCount: 9 }, serverVersion: null, labelDrift: false, catalogChanged: false, findings: null, ...over });

  it("adds a server with its address and a new secret in one step, and fetches its tools at once", async () => {
    const { client, requests } = fakeApi(routes({
      [`GET ${base}/servers`]: () => Response.json([]),
      [`POST ${base}/servers`]: () => Response.json({ key: "gh", name: "GitHub", status: "active", environments: [], etag: '"g"' }, { status: 201 }),
      [`PUT ${base}/secrets/GH_TOKEN`]: () => Response.json({ name: "GH_TOKEN", scope: "project", version: 1, description: null, createdUtc: "2026-12-22T10:00:00Z", rotatedUtc: null }),
      [`PUT ${base}/servers/gh/environments/public`]: () => Response.json({ ...environment, connection: { url: "https://api.example/mcp" } }),
      [`GET ${base}/servers/gh/environments/public/secret-bindings`]: () => Response.json([]),
      [`POST ${base}/servers/gh/environments/public/secret-bindings`]: () => Response.json({ secretName: "GH_TOKEN" }, { status: 201 }),
      [`POST ${base}/servers/gh/environments/public/discoveries`]: () => Response.json({ id: "d7", server: "gh", environment: "public", status: "pending", createdUtc: "2026-12-22T10:00:00Z" }, { status: 202 }),
    }));
    show(client);
    const form = await screen.findByRole("form", { name: "Register server" });
    await userEvent.type(within(form).getByRole("textbox", { name: /Name/ }), "GitHub");
    // The key comes from the name; a person who wants another one finds it under "More settings".
    await userEvent.click(within(form).getByText("More settings"));
    expect(within(form).getByRole("textbox", { name: /Key/ })).toHaveValue("github");
    await userEvent.clear(within(form).getByRole("textbox", { name: /Key/ }));
    await userEvent.type(within(form).getByRole("textbox", { name: /Key/ }), "gh");
    await userEvent.type(within(form).getByRole("textbox", { name: /URL/ }), "https://api.example/mcp");
    await userEvent.selectOptions(within(form).getByRole("combobox", { name: "Authentication" }), "bearer");
    await userEvent.selectOptions(within(form).getByRole("combobox", { name: /Secret/ }), "__new__");
    await userEvent.type(within(form).getByLabelText(/Secret value/), "s3cr3t");
    expect(within(form).getByRole("textbox", { name: /Saved as/ })).toHaveAttribute("placeholder", "GH_TOKEN");
    // A name the project already uses would replace that secret: refused, not overwritten.
    await userEvent.type(within(form).getByRole("textbox", { name: /Saved as/ }), "partner_oauth");
    expect(within(form).getByText(/already has a secret with this name/)).toBeInTheDocument();
    expect(within(form).getByRole("button", { name: "Add server and connect" })).toBeDisabled();
    await userEvent.clear(within(form).getByRole("textbox", { name: /Saved as/ }));
    await userEvent.click(within(form).getByRole("button", { name: "Add server and connect" }));
    await waitFor(() => expect(requests.some((r) => r.path.endsWith("/discoveries"))).toBe(true));
    // In this order: the server, the secret, the connection naming it, the binding, then the tools.
    expect(requests.filter((r) => r.method !== "GET").map((r) => `${r.method} ${r.path.replace(base, "")}`)).toEqual([
      "POST /servers", "PUT /secrets/GH_TOKEN", "PUT /servers/gh/environments/public", "POST /servers/gh/environments/public/secret-bindings",
      "POST /servers/gh/environments/public/discoveries",
    ]);
    expect(JSON.parse(requests.find((r) => r.path.endsWith("/secrets/GH_TOKEN"))!.body)).toEqual({ value: "s3cr3t", description: null });
    expect(JSON.parse(requests.find((r) => r.method === "PUT" && r.path.endsWith("/environments/public"))!.body).connection)
      .toEqual({ transport: "streamable-http", url: "https://api.example/mcp", auth: { type: "bearer", token: "${secret:GH_TOKEN}" } });
  });

  it("allows a new server's address in the network rules by itself, for who may manage them", async () => {
    const { client, requests } = fakeApi(routes({
      "GET /api/v1/me": () => Response.json({ userId: "u1", displayName: "Ayşe", email: null, authenticatedBy: "session", globalPermissions: ["network.manage"], projects: [{ projectKey: "pilot", permissions: all }] }),
      [`GET ${base}/servers`]: () => Response.json([]),
      [`POST ${base}/servers`]: () => Response.json({ key: "gh", name: "GitHub", status: "active", environments: [], etag: '"g"' }, { status: 201 }),
      [`PUT ${base}/servers/github/environments/public`]: () => Response.json({ ...environment, connection: { url: "http://mcp.intranet.example:8080/mcp" } }),
      "GET /api/v1/network-rules": () => Response.json([]),
      "POST /api/v1/network-rules": () => Response.json({ id: "n1" }, { status: 201 }),
      [`POST ${base}/servers/github/environments/public/discoveries`]: () => Response.json({ id: "d7", server: "github", environment: "public", status: "pending", createdUtc: "2026-12-22T10:00:00Z" }, { status: 202 }),
    }));
    show(client);
    const form = await screen.findByRole("form", { name: "Register server" });
    await userEvent.type(within(form).getByRole("textbox", { name: /Name/ }), "GitHub");
    await userEvent.type(within(form).getByRole("textbox", { name: /URL/ }), "http://mcp.intranet.example:8080/mcp");
    await userEvent.click(within(form).getByRole("button", { name: "Add server and connect" }));
    await waitFor(() => expect(requests.some((r) => r.path.endsWith("/discoveries"))).toBe(true));
    const sent = requests.filter((r) => r.method !== "GET").map((r) => r.path);
    expect(sent.indexOf("/api/v1/network-rules")).toBeLessThan(sent.findIndex((x) => x.endsWith("/discoveries")));   // before the first connection
    expect(JSON.parse(requests.find((r) => r.method === "POST" && r.path === "/api/v1/network-rules")!.body))
      .toEqual({ purpose: "mcp", workerPool: null, hostPattern: "mcp.intranet.example", cidr: null, ports: "8080", allowHttp: true });
  });

  it("shows in red a server that stopped answering, whatever the last connection said", async () => {
    const health = { status: "down", checkedUtc: new Date().toISOString(), sinceUtc: new Date(Date.now() - 180_000).toISOString(), error: "Connection refused" };
    const { client } = fakeApi(routes({
      [`GET ${base}/servers`]: () => Response.json([{ key: "acme", name: "Acme MCP", status: "active", environments: [{ ...environment, health }], etag: '"s"' }]),
      [`GET ${base}/servers/acme/discoveries`]: () => Response.json([discovery({})]),
    }));
    show(client);
    const panel = await screen.findByRole("region", { name: /Environment public/ });
    expect(await within(panel).findByText(/Cannot connect: the server stopped answering 3 min/)).toBeInTheDocument();
    expect(within(panel).getByText("What came back: Connection refused")).toBeInTheDocument();
    expect(within(screen.getByRole("region", { name: /^Acme MCP/ })).getByText("Cannot connect")).toBeInTheDocument();
  });

  it("shows a server that answers again as up, though its last connection failed", async () => {
    const health = { status: "up", checkedUtc: "2026-12-18T12:00:00Z", sinceUtc: "2026-12-18T11:30:00Z", error: null };
    const { client } = fakeApi(routes({
      [`GET ${base}/servers`]: () => Response.json([{ key: "acme", name: "Acme MCP", status: "active", environments: [{ ...environment, health }], etag: '"s"' }]),
      [`GET ${base}/servers/acme/discoveries`]: () => Response.json([discovery({ status: "failed", createdUtc: "2026-12-18T11:00:00Z", completedUtc: "2026-12-18T11:00:05Z", snapshot: null, error: "Connection refused" })]),
    }));
    show(client);
    const panel = await screen.findByRole("region", { name: /Environment public/ });
    expect(await within(panel).findByText(/^Up, checked/)).toBeInTheDocument();
    expect(within(screen.getByRole("region", { name: /^Acme MCP/ })).getByText("Connected")).toBeInTheDocument();
    expect(within(panel).queryByText(/could not connect/)).not.toBeInTheDocument();
  });

  it("says whether the last try reached the server, and why it did not", async () => {
    let answer = [discovery({})];
    const { client } = fakeApi(routes({ [`GET ${base}/servers/acme/discoveries`]: () => Response.json(answer) }));
    const first = show(client);
    const environment = await screen.findByRole("region", { name: /Environment public/ });
    expect(await within(environment).findByText(/Last connected .* · 9 tool\(s\) fetched/)).toBeInTheDocument();
    expect(within(screen.getByRole("region", { name: /^Acme MCP/ })).getByText("Connected")).toBeInTheDocument();
    first.unmount();

    answer = [discovery({ id: "d2", status: "failed", createdUtc: "2026-12-18T11:00:00Z", snapshot: null, error: "HTTP 401 Unauthorized" }), discovery({})];
    show(client);
    const failed = await screen.findByRole("region", { name: /Environment public/ });
    expect(await within(failed).findByText(/Last try .* could not connect/)).toBeInTheDocument();
    expect(within(failed).getByText(/did not accept the sign-in: the token or header is wrong or has expired/)).toBeInTheDocument();
    expect(within(failed).getByText("What came back: HTTP 401 Unauthorized")).toBeInTheDocument();
    expect(within(screen.getByRole("region", { name: /^Acme MCP/ })).getByText("Could not connect")).toBeInTheDocument();
  });

  it("shows what the server offers besides its tools: instructions, capabilities, resources, templates and prompts", async () => {
    const offerings = {
      capabilities: { tools: {}, resources: { subscribe: true }, prompts: {} },
      instructions: "Use receipt_finder only when the user asks.",
      resources: [{ uri: "file:///fares.md", name: "fares", mimeType: "text/markdown", description: "Fare rules" }], resourcesMore: true,
      resourceTemplates: [{ uriTemplate: "receipt://{code}", name: "receipt" }],
      prompts: [{ name: "repeat", description: "Repeat a payment", arguments: [{ name: "receipt", required: true }, { name: "date" }] }],
    };
    const { client } = fakeApi(routes({ [`GET ${base}/servers/acme/discoveries`]: () => Response.json([discovery({ findings: { rules: [], lint: [], offerings } })]) }));
    show(client);
    const summary = await screen.findByText("What the server offers besides its tools: 2 resource(s), 1 prompt(s)");
    await userEvent.click(summary);
    expect(screen.getByText("Use receipt_finder only when the user asks.")).toBeInTheDocument();
    expect(["prompts", "resources", "tools"].every((c) => screen.getByText(c))).toBe(true);
    const resources = screen.getByRole("table", { name: "Resources (1)" });
    expect(within(resources).getByText("file:///fares.md")).toBeInTheDocument();
    expect(screen.getByText(/the first page; the server has more/)).toBeInTheDocument();
    expect(within(screen.getByRole("table", { name: "Resource templates (1)" })).getByText("receipt://{code}")).toBeInTheDocument();
    expect(within(screen.getByRole("table", { name: "Prompts (1)" })).getByText("receipt *, date")).toBeInTheDocument();
  });

  it("says which screen part shows a tool's result, warns when it is not a resource, and whether each resource could be read", async () => {
    const offerings = {
      capabilities: { tools: {}, resources: {} },
      resources: [
        { uri: "ui://widget/status.html", name: "status", mimeType: "text/html", read: { ok: true, parts: 1, characters: 2048, bytes: 0, mimeType: "text/html" } },
        { uri: "ui://widget/gone.html", name: "gone", read: { ok: false, error: "Resource not found" } },
      ],
    };
    const { client } = fakeApi(routes({
      [`GET ${base}/servers/acme/discoveries`]: () => Response.json([discovery({ snapshot: { id: "s1", toolCount: 2 }, findings: { rules: [], lint: [], offerings } })]),
      [`GET ${base}/servers/acme/catalog-snapshots/s1`]: () => Response.json({ summary: {}, changedFromSnapshotId: null, changes: [], tools: [
        { name: "search_payments", description: "Search.", inputSchema: {}, _meta: { ui: { resourceUri: "ui://widget/status.html" } } },
        { name: "pay", description: "Pay.", inputSchema: {}, _meta: { "openai/outputTemplate": "ui://widget/missing.html" } },
      ] }),
      [`GET ${base}/servers/acme/environments/public/tool-policies`]: () => Response.json([
        { toolName: "search_payments", classification: "read-only", action: "allow", blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null, suggestedClassification: null },
        { toolName: "pay", classification: "external", action: "block", blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null, suggestedClassification: null },
      ]),
    }));
    show(client);
    const list = await screen.findByRole("list", { name: "Tools of acme in public" });
    expect(within(within(list).getByRole("listitem", { name: "search_payments" })).getByText("Its result is shown with the screen part ui://widget/status.html")).toBeInTheDocument();
    expect(within(within(list).getByRole("listitem", { name: "pay" })).getByText(/that part is not among the server's resources/)).toBeInTheDocument();
    await userEvent.click(screen.getByText(/What the server offers besides its tools/));
    const resources = screen.getByRole("table", { name: "Resources (2)" });
    expect(within(resources).getByText("read · 2.0 KB")).toBeInTheDocument();
    expect(within(resources).getByText("could not be read: Resource not found")).toBeInTheDocument();
  });

  it("asks for a new fetch when the last one was made before this was kept", async () => {
    const { client } = fakeApi(routes({ [`GET ${base}/servers/acme/discoveries`]: () => Response.json([discovery({ findings: { rules: [], lint: [] } })]) }));
    show(client);
    expect(await screen.findByText(/is shown after the next “Connect and refresh”/)).toBeInTheDocument();
  });

  it("offers only the secrets not bound here yet", async () => {
    const binding = { secretName: "PARTNER_OAUTH", boundHost: "mcp.example", boundByUserId: "u1", boundUtc: "2026-12-18T11:00:00Z", invalidatedUtc: null };
    const { client } = fakeApi(routes({ [`GET ${base}/servers/acme/environments/public/secret-bindings`]: () => Response.json([binding]) }));
    show(client);
    expect(await screen.findByText("Every secret of this project is already bound to this environment.")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Bind" })).not.toBeInTheDocument();
  });

  it("closes and opens a server's card, also when it is the only one", async () => {
    const { client } = fakeApi(routes());
    show(client);
    const toggle = await screen.findByRole("button", { name: "Acme MCP" });
    expect(toggle).toHaveAttribute("aria-expanded", "true");
    expect(screen.getByRole("region", { name: /Environment public/ })).toBeInTheDocument();
    await userEvent.click(toggle);
    expect(toggle).toHaveAttribute("aria-expanded", "false");
    expect(screen.queryByRole("region", { name: /Environment public/ })).not.toBeInTheDocument();
    await userEvent.click(toggle);
    expect(screen.getByRole("region", { name: /Environment public/ })).toBeInTheDocument();
  });

  it("connects an environment with OAuth: no secret to choose, the platform keeps the sign-in", async () => {
    const { client, requests } = fakeApi(routes({ [`PUT ${base}/servers/acme/environments/public`]: () => Response.json(environment) }));
    show(client);
    await userEvent.click(await screen.findByRole("button", { name: "Edit connection" }));
    const form = screen.getByRole("form", { name: "Connection of acme in public" });
    await userEvent.selectOptions(within(form).getByRole("combobox", { name: "Authentication" }), "oauth");
    // No commands to type and no secret to pick: after saving, "Sign in to the server" does the rest.
    expect(within(form).getByText(/press “Sign in to the server”/)).toBeInTheDocument();
    expect(within(form).queryByText(/sentinel auth/)).not.toBeInTheDocument();
    expect(within(form).queryByRole("combobox", { name: /Secret/ })).not.toBeInTheDocument();
    await userEvent.type(within(form).getByRole("textbox", { name: /Scopes/ }), "payments:search");
    await userEvent.click(within(form).getByRole("button", { name: "Save connection" }));
    await waitFor(() => expect(requests.some((r) => r.method === "PUT")).toBe(true));
    await new Promise((resolve) => setTimeout(resolve, 100));
    expect(requests.filter((r) => r.path.endsWith("/discoveries"))).toHaveLength(0);   // an OAuth server signs in first
    const put = requests.find((r) => r.method === "PUT")!;
    expect(put.ifMatch).toBe('"e1"');
    expect(JSON.parse(put.body)).toEqual({
      connection: { transport: "streamable-http", url: "https://mcp.example/mcp", auth: { type: "oauth", scopes: ["payments:search"] } },
      dataClassification: "internal", defaultToolAction: "block", maxParallelItems: 4, workerPool: "general",
    });
  });

  it("binds the secret chosen for a connection when the connection is saved, once", async () => {
    let bound = false;
    const saved = { ...environment, connection: { url: "https://mcp.example/mcp", auth: { type: "header", header: "api_token", value: "${secret:PARTNER_OAUTH}" } } };
    const { client, requests } = fakeApi(routes({
      [`PUT ${base}/servers/acme/environments/public`]: () => Response.json(saved),
      [`GET ${base}/servers/acme/environments/public/secret-bindings`]: () =>
        // A binding to the address the connection had before is no binding to this one: the platform invalidated it.
        Response.json([
          { secretName: "PARTNER_OAUTH", boundHost: "old.example", boundByUserId: "u1", boundUtc: "2026-12-19T11:00:00Z", invalidatedUtc: "2026-12-20T10:00:00Z" },
          ...(bound ? [{ secretName: "PARTNER_OAUTH", boundHost: "mcp.example", boundByUserId: "u1", boundUtc: "2026-12-20T11:00:00Z", invalidatedUtc: null }] : []),
        ]),
      [`POST ${base}/servers/acme/environments/public/discoveries`]: () => Response.json({ id: "d9", server: "acme", environment: "public", status: "pending", createdUtc: "2026-12-20T11:00:00Z" }, { status: 202 }),
      [`POST ${base}/servers/acme/environments/public/secret-bindings`]: () => {
        bound = true;
        return Response.json({ secretName: "PARTNER_OAUTH", boundHost: "mcp.example", boundByUserId: "u1", boundUtc: "2026-12-20T11:00:00Z", invalidatedUtc: null }, { status: 201 });
      },
    }));
    show(client);
    const save = async () => {
      await userEvent.click(await screen.findByRole("button", { name: "Edit connection" }));
      const form = screen.getByRole("form", { name: "Connection of acme in public" });
      await userEvent.selectOptions(within(form).getByRole("combobox", { name: "Authentication" }), "header");
      await userEvent.clear(within(form).getByRole("textbox", { name: /Header name/ }));
      await userEvent.type(within(form).getByRole("textbox", { name: /Header name/ }), "api_token");   // an underscore is a header character
      await userEvent.selectOptions(within(form).getByRole("combobox", { name: /Secret/ }), "PARTNER_OAUTH");
      await userEvent.click(within(form).getByRole("button", { name: "Save and connect" }));
    };
    await save();
    // The person chose the secret for this address: it is bound with the save, not asked for again further down.
    const binds = () => requests.filter((r) => r.method === "POST" && r.path.endsWith("/secret-bindings"));
    await waitFor(() => expect(binds()).toHaveLength(1));
    expect(JSON.parse(binds()[0]!.body)).toEqual({ secretName: "PARTNER_OAUTH" });
    expect(requests.findIndex((r) => r.method === "PUT")).toBeLessThan(requests.indexOf(binds()[0]!));   // after the address is saved
    // Then the tools are fetched at once.
    await waitFor(() => expect(requests.filter((r) => r.method === "POST" && r.path.endsWith("/discoveries"))).toHaveLength(1));
    expect(requests.indexOf(binds()[0]!)).toBeLessThan(requests.findIndex((r) => r.path.endsWith("/discoveries")));
    expect(JSON.parse(requests.find((r) => r.method === "PUT")!.body).connection.auth).toEqual({ type: "header", header: "api_token", value: "${secret:PARTNER_OAUTH}" });

    await save();   // saved again while it is bound: not bound a second time
    await waitFor(() => expect(requests.filter((r) => r.method === "PUT")).toHaveLength(2));
    await new Promise((resolve) => setTimeout(resolve, 100));
    expect(binds()).toHaveLength(1);
  });

  it("says when the secret of a connection is not bound and binds it with one click; a secret that does not exist is named", async () => {
    const withToken = (name: string) => ({ ...environment, connection: { url: "https://mcp.example/mcp", auth: { type: "bearer", token: "${secret:" + name + "}" } } });
    const known = fakeApi(routes({
      [`GET ${base}/servers`]: () => Response.json([{ key: "acme", name: "Acme MCP", status: "active", environments: [withToken("PARTNER_OAUTH")], etag: '"s"' }]),
      [`POST ${base}/servers/acme/environments/public/secret-bindings`]: () => Response.json({ secretName: "PARTNER_OAUTH", boundHost: "mcp.example", boundByUserId: "u1", boundUtc: "2026-12-20T11:00:00Z", invalidatedUtc: null }, { status: 201 }),
    }));
    const first = show(known.client);
    expect(await screen.findByText(/This connection uses the secret PARTNER_OAUTH, but it is not bound to this environment/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Bind PARTNER_OAUTH" }));
    await waitFor(() => expect(known.requests.some((r) => r.method === "POST" && r.path.endsWith("/secret-bindings"))).toBe(true));
    expect(JSON.parse(known.requests.find((r) => r.method === "POST")!.body)).toEqual({ secretName: "PARTNER_OAUTH" });
    first.unmount();

    const unknown = fakeApi(routes({
      [`GET ${base}/servers`]: () => Response.json([{ key: "acme", name: "Acme MCP", status: "active", environments: [withToken("NOT_THERE")], etag: '"s"' }]),
    }));
    show(unknown.client);
    expect(await screen.findByText(/names the secret NOT_THERE, which does not exist in this project/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Bind NOT_THERE" })).not.toBeInTheDocument();
  });

  it("puts a platform's refusal of a discovery into words", () => {
    const words: Record<string, string> = { "problem.secret-not-bound": "The secret this connection uses is not bound." };
    const t = (key: string) => words[key] ?? key;
    expect(discoveryError("platform: secret-not-bound", t as never)).toBe("The secret this connection uses is not bound.");
    expect(discoveryError("platform: something-new", t as never)).toBe("platform: something-new");                 // no words for it: as reported
    expect(discoveryError("HttpRequestException: 401 (Unauthorized)", t as never)).toBe("HttpRequestException: 401 (Unauthorized)");
  });

  it("sends the browser to the server's sign-in page once a worker has prepared it", async () => {
    const assign = vi.fn();
    vi.stubGlobal("location", { ...window.location, assign });
    const oauth = { ...environment, connection: { url: "https://mcp.example/mcp", auth: { type: "oauth", scopes: ["payments:search"], refreshToken: "${secret:OAUTH_ACME_PUBLIC}" } } };
    let polls = 0;
    const signIn = (status: string, authorizationUrl: string | null = null) =>
      Response.json({ id: "s1", server: "acme", environment: "public", status, authorizationUrl, secretName: "OAUTH_ACME_PUBLIC", error: null, createdUtc: "2026-12-19T10:00:00Z", completedUtc: null });
    const { client, requests } = fakeApi(routes({
      [`GET ${base}/servers`]: () => Response.json([{ key: "acme", name: "Acme MCP", status: "active", environments: [oauth], etag: '"s"' }]),
      [`POST ${base}/servers/acme/environments/public/oauth-sign-ins`]: () => signIn("preparing"),
      [`GET ${base}/oauth-sign-ins/s1`]: () => (++polls < 2 ? signIn("preparing") : signIn("awaiting-user", "https://login.example/authorize?state=x")),
    }));
    try {
      show(client);
      expect(await screen.findByText(/Not signed in yet/)).toBeInTheDocument();
      await userEvent.click(screen.getByRole("button", { name: "Sign in to the server" }));
      await waitFor(() => expect(assign).toHaveBeenCalledWith("https://login.example/authorize?state=x"), { timeout: 5000 });
      expect(requests.map((r) => `${r.method} ${r.path}`)).toEqual([`POST ${base}/servers/acme/environments/public/oauth-sign-ins`]);
    } finally {
      vi.unstubAllGlobals();
    }
  });

  it("explains a known problem in the reader's words and keeps the Api's sentence as the detail", async () => {
    const oauth = { ...environment, connection: { url: "https://mcp.example/mcp", auth: { type: "oauth", refreshToken: "${secret:OAUTH_ACME_PUBLIC}" } } };
    const { client } = fakeApi(routes({
      [`GET ${base}/servers`]: () => Response.json([{ key: "acme", name: "Acme MCP", status: "active", environments: [oauth], etag: '"s"' }]),
      [`POST ${base}/servers/acme/environments/public/oauth-sign-ins`]: () => Response.json({ type: "urn:mcp-sentinel:problem:no-worker-pool", status: 400, title: "Bad Request",
        detail: "Choose which worker pool runs the sign-in (Edit connection → Worker pool): dev, partner." }, { status: 400 }),
    }));
    show(client);
    await userEvent.click(await screen.findByRole("button", { name: "Sign in to the server" }));
    expect(await screen.findByText(/Choose which worker pool reaches this server: Edit connection → Worker pool\./)).toBeInTheDocument();
    expect(screen.getByText(/Details: .*dev, partner\./)).toBeInTheDocument();
  });

  it("finishes the sign-in when the browser comes back, and says when someone else started it", async () => {
    let status = "exchanging";
    const answer = () => Response.json({ id: "s1", server: "acme", environment: "public", status, authorizationUrl: null, secretName: "OAUTH_ACME_PUBLIC", error: null,
      createdUtc: "2026-12-19T10:00:00Z", completedUtc: null });
    const { client, requests } = fakeApi(routes({
      [`POST ${base}/oauth-sign-ins/s1/confirm`]: answer,
      [`GET ${base}/oauth-sign-ins/s1`]: () => { status = "completed"; return answer(); },
    }));
    show(client, "/projects/pilot/oauth/s1");
    expect(await screen.findByText("Signed in. Tests of acme (public) now use this sign-in.", {}, { timeout: 5000 })).toBeInTheDocument();
    expect(requests.filter((r) => r.path.endsWith("/confirm"))).toHaveLength(1);
    expect(screen.getByRole("link", { name: "Back to the servers" })).toHaveAttribute("href", "/projects/pilot/servers");
  });

  it("does not let another person finish someone's sign-in", async () => {
    const { client } = fakeApi(routes({
      [`POST ${base}/oauth-sign-ins/s1/confirm`]: () => Response.json({ type: "urn:mcp-sentinel:problem:not-your-sign-in", status: 403, title: "Forbidden" }, { status: 403 }),
    }));
    show(client, "/projects/pilot/oauth/s1");
    expect(await screen.findByText(/Someone else started this sign-in/)).toBeInTheDocument();
  });

  it("deletes a server after a confirmation, also one with test history, and an archived one", async () => {
    let servers = [{ key: "acme", name: "Acme MCP", status: "archived", environments: [environment], etag: '"s"' }];
    const { client, requests } = fakeApi(routes({
      [`GET ${base}/servers`]: () => Response.json(servers),
      [`DELETE ${base}/servers/acme`]: () => { servers = []; return new Response(null, { status: 204 }); },
    }));
    show(client);
    const archived = await screen.findByRole("region", { name: "Archived servers (1)" });
    await userEvent.click(within(archived).getByRole("button", { name: "Delete" }));
    const confirm = await screen.findByRole("alertdialog", { name: "Delete Acme MCP?" });
    expect(within(confirm).getByText(/everything about it.*its runs with their results.*cannot be undone/)).toBeInTheDocument();
    expect(within(confirm).queryByRole("button", { name: "Archive" })).not.toBeInTheDocument();   // no archiving first
    expect(requests).toHaveLength(0);   // nothing is sent before confirming
    await userEvent.click(within(confirm).getByRole("button", { name: "Delete for good" }));
    await waitFor(() => expect(requests.map((r) => `${r.method} ${r.path}`)).toEqual([`DELETE ${base}/servers/acme`]));
    await waitFor(() => expect(screen.queryByRole("region", { name: "Archived servers (1)" })).not.toBeInTheDocument());
  });

  it("asks before deleting, and cancelling sends nothing; there is no archiving", async () => {
    const { client, requests } = fakeApi(routes());
    show(client);
    await userEvent.click(await screen.findByRole("button", { name: "Delete" }));
    expect(screen.queryByRole("button", { name: "Archive" })).not.toBeInTheDocument();
    await userEvent.click(within(await screen.findByRole("alertdialog", { name: "Delete Acme MCP?" })).getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument());
    expect(requests).toHaveLength(0);
  });

  it("unbinds a secret only after confirming", async () => {
    const binding = { secretName: "PARTNER_OAUTH", boundHost: "mcp.example", boundByUserId: "u1", boundUtc: "2026-12-18T11:00:00Z", invalidatedUtc: null };
    const { client, requests } = fakeApi(routes({
      [`GET ${base}/servers/acme/environments/public/secret-bindings`]: () => Response.json([binding]),
      [`DELETE ${base}/servers/acme/environments/public/secret-bindings/PARTNER_OAUTH`]: () => new Response(null, { status: 204 }),
    }));
    show(client);
    await userEvent.click(await screen.findByRole("button", { name: "Unbind PARTNER_OAUTH" }));
    const dialog = await screen.findByRole("alertdialog", { name: "Unbind PARTNER_OAUTH?" });
    expect(within(dialog).getByText(/Tests in public can no longer use PARTNER_OAUTH/)).toBeInTheDocument();
    expect(requests).toHaveLength(0);
    await userEvent.click(within(dialog).getByRole("button", { name: "Unbind" }));
    await waitFor(() => expect(requests.map((r) => `${r.method} ${r.path}`)).toEqual([`DELETE ${base}/servers/acme/environments/public/secret-bindings/PARTNER_OAUTH`]));
  });

  it("changes the value of a stored secret under its own name, without the spaces a paste brings along", async () => {
    const { client, requests } = fakeApi(routes({
      [`PUT ${base}/secrets/PARTNER_OAUTH`]: () => Response.json({ name: "PARTNER_OAUTH", scope: "project", version: 2, description: "sign-in", createdUtc: "2026-12-18T10:00:00Z", rotatedUtc: "2026-12-20T11:00:00Z" }),
    }));
    show(client, "/projects/pilot/secrets");
    await userEvent.click(await screen.findByRole("button", { name: "Change the value: PARTNER_OAUTH" }));
    const form = screen.getByRole("form", { name: "Save secret" });
    expect(screen.getByRole("heading", { name: "A new value for PARTNER_OAUTH" })).toBeInTheDocument();
    const name = within(form).getByRole("textbox", { name: /^Name/ });
    expect(name).toHaveValue("PARTNER_OAUTH");                 // the name is given, not typed again (a typing mistake made a second secret)
    expect(name).toHaveAttribute("readonly");
    expect(within(form).getByRole("button", { name: "Save secret" })).toBeDisabled();
    const value = within(form).getByRole("textbox", { name: /^Value/ });
    await userEvent.click(value);
    await userEvent.paste("  new-token-value\n");
    await userEvent.click(within(form).getByRole("button", { name: "Save secret" }));
    expect(await screen.findByText("Secret PARTNER_OAUTH saved (version 2).")).toBeInTheDocument();
    const sent = requests.find((r) => r.method === "PUT")!;
    expect(sent.path).toBe(`${base}/secrets/PARTNER_OAUTH`);
    expect(JSON.parse(sent.body)).toEqual({ value: "new-token-value", description: "sign-in" });   // the edges of the paste are cut off; the description stays
    expect(screen.getByRole("heading", { name: "Save secret" })).toBeInTheDocument();              // back to the form for a new secret, with what was saved said in it
    await userEvent.click(screen.getByRole("button", { name: "Close" }));
    expect(screen.queryByRole("form", { name: "Save secret" })).not.toBeInTheDocument();
  });

  it("finds a tool by name or description when a server has many, and counts the ones to classify", async () => {
    const names = ["search_payments", "create_refund", "cancel_payment", "get_payment", "list_customers", "get_balance", "export_report", "fee_table", "refund_limits"];
    const { client } = fakeApi(routes({
      [`GET ${base}/servers/acme/environments/public/tool-policies`]: () =>
        Response.json(names.map((toolName, i) => ({ toolName, classification: i < 3 ? "unknown" : "read-only", action: "block", blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null }))),
      [`GET ${base}/servers/acme/discoveries`]: () => Response.json([{ id: "d1", server: "acme", environment: "public", status: "completed", createdUtc: "2026-12-18T10:00:00Z", completedUtc: "2026-12-18T10:00:05Z", error: null, snapshot: { id: "s1", toolCount: 9 }, serverVersion: null, labelDrift: false, catalogChanged: false, findings: null }]),
      [`GET ${base}/servers/acme/catalog-snapshots/s1`]: () => Response.json({ summary: {}, changedFromSnapshotId: null, changes: [], tools: [{ name: "fee_table", description: "Shows the fee brackets of a payment.", inputSchema: {} }] }),
    }));
    show(client);
    const list = await screen.findByRole("list", { name: "Tools of acme in public" });
    expect(within(list).getAllByRole("listitem")).toHaveLength(9);
    expect(screen.getByText("3 to classify")).toBeInTheDocument();
    const search = screen.getByRole("searchbox", { name: "Search the tools of acme in public" });
    await userEvent.type(search, "refund");
    expect(within(list).getAllByRole("listitem").map((i) => i.getAttribute("aria-labelledby"))).toEqual(["tool-create_refund", "tool-refund_limits"]);
    expect(screen.getByText("2 of 9 rows")).toBeInTheDocument();
    await userEvent.clear(search);
    await userEvent.type(search, "fee brackets");   // the description counts too
    expect(within(list).getByRole("listitem", { name: "fee_table" })).toBeInTheDocument();
    expect(within(list).getAllByRole("listitem")).toHaveLength(1);
  });

  it("keeps a secret write-only, binds it and classifies a discovered tool", async () => {
    const { client, requests } = fakeApi(routes({
      [`PUT ${base}/secrets/PARTNER_OAUTH`]: () => Response.json({ name: "PARTNER_OAUTH", scope: "project", version: 2, description: null, createdUtc: "2026-12-18T10:00:00Z", rotatedUtc: "2026-12-18T11:00:00Z" }),
      [`POST ${base}/servers/acme/environments/public/secret-bindings`]: () => Response.json({ secretName: "PARTNER_OAUTH", boundHost: "mcp.example", boundByUserId: "u1", boundUtc: "2026-12-18T11:00:00Z", invalidatedUtc: null }, { status: 201 }),
      [`PUT ${base}/servers/acme/environments/public/tool-policies/search_payments`]: () => Response.json({}),
    }));
    const secretsPage = show(client, "/projects/pilot/secrets");
    expect(await screen.findByRole("heading", { name: "Secrets", level: 1 })).toBeInTheDocument();
    await userEvent.click(await screen.findByRole("button", { name: "New secret" }));
    const secretForm = screen.getByRole("form", { name: "Save secret" });
    await userEvent.type(within(secretForm).getByRole("textbox", { name: /^Name/ }), "PARTNER_OAUTH");
    const value = within(secretForm).getByRole("textbox", { name: /^Value/ });
    await userEvent.click(value);
    await userEvent.paste('{"refreshToken":"super-secret"}');
    await userEvent.click(within(secretForm).getByRole("button", { name: "Save secret" }));
    expect(await screen.findByText("Secret PARTNER_OAUTH saved (version 2).")).toBeInTheDocument();
    expect(value).toHaveValue("");   // not kept in the page
    expect(screen.queryByText(/super-secret/)).not.toBeInTheDocument();
    expect(JSON.parse(requests.find((r) => r.path.endsWith("/secrets/PARTNER_OAUTH"))!.body).value).toBe('{"refreshToken":"super-secret"}');
    secretsPage.unmount();

    show(client);
    await userEvent.selectOptions(await screen.findByRole("combobox", { name: "Bind a secret" }), "PARTNER_OAUTH");
    await userEvent.click(screen.getByRole("button", { name: "Bind" }));
    await waitFor(() => expect(requests.some((r) => r.path.endsWith("/secret-bindings"))).toBe(true));
    expect(JSON.parse(requests.find((r) => r.path.endsWith("/secret-bindings"))!.body)).toEqual({ secretName: "PARTNER_OAUTH" });

    expect(screen.getByText(/server suggests read-only/)).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Classification of search_payments" }), "read-only");
    await waitFor(() => expect(requests.some((r) => r.path.endsWith("/tool-policies/search_payments"))).toBe(true));
    expect(JSON.parse(requests.find((r) => r.path.endsWith("/tool-policies/search_payments"))!.body)).toEqual({
      classification: "read-only", action: "block", blockInvalidArguments: true,
    });
  });

  it("has an AI model suggest what each tool does, shows who suggested what and why, and takes all suggestions on request", async () => {
    const policy = (toolName: string, extra: Record<string, unknown> = {}) =>
      ({ toolName, classification: "unknown", action: "block", blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null, suggestedClassification: null, suggestionReason: null, suggestionSource: null, ...extra });
    let suggestedNow = false;
    const { client, requests } = fakeApi(routes({
      [`GET ${base}/model-configurations`]: () => Response.json([{ key: "qwen", status: "active", currentVersion: 1, versions: [] }]),
      [`GET ${base}/servers/acme/environments/public/tool-policies`]: () => Response.json(suggestedNow
        ? [policy("search_payments", { suggestedClassification: "read-only", suggestionSource: "annotations" }),
           policy("create_payment_link", { suggestedClassification: "mutating", suggestionReason: "Creates a payment link for the customer.", suggestionSource: "model: ollama qwen3:8b" }),
           policy("mystery_tool")]   // the model had nothing usable for it: it stays for a person
        : [policy("search_payments", { suggestedClassification: "read-only", suggestionSource: "annotations" }), policy("create_payment_link"), policy("mystery_tool")]),
      [`POST ${base}/servers/acme/environments/public/tool-classification-suggestions`]: () =>
        Response.json({ id: "c1", server: "acme", environment: "public", status: "pending", template: "tool-classification@1", scenarios: [], result: null, error: null }, { status: 201 }),
      [`GET ${base}/generation-requests/c1`]: () => {
        suggestedNow = true;
        return Response.json({ id: "c1", server: "acme", environment: "public", status: "completed", template: "tool-classification@1", scenarios: [], error: null,
          result: { draftsCreated: 1, draftsDiscarded: 0, generator: "ollama qwen3:8b", modelCalls: 1, repairRounds: 0, notes: [], discarded: [] } });
      },
      [`PUT ${base}/servers/acme/environments/public/tool-policies/search_payments`]: () => Response.json({}),
      [`PUT ${base}/servers/acme/environments/public/tool-policies/create_payment_link`]: () => Response.json({}),
      [`PUT ${base}/servers/acme/environments/public/tool-policies/mystery_tool`]: () => Response.json({}),
    }));
    show(client);
    expect(await screen.findByText(/It reads their names and descriptions and suggests; it runs none/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Ask AI what each tool does" }));
    expect(await screen.findByText(/Done: the result is in “The AI's review of the tools” below/, {}, { timeout: 5000 })).toBeInTheDocument();
    // The result is said where it is looked for: how many it read and what is left to decide.
    expect(await screen.findByText(/The AI read 1 tool\(s\) and agrees with your decision on 0\./)).toBeInTheDocument();
    expect(screen.getByText(/For 1 tool\(s\) nobody has decided yet its suggestion stands next to the tool/)).toBeInTheDocument();
    const asked = requests.find((r) => r.path.endsWith("/tool-classification-suggestions"))!;
    expect(JSON.parse(asked.body)).toEqual({ model: "qwen", language: "en" });

    // Who suggested, and the model's reason; the server's own hint keeps its wording.
    expect(await screen.findByText(/AI suggests: changes data/)).toBeInTheDocument();
    expect(screen.getByText(/Creates a payment link for the customer\./)).toBeInTheDocument();
    expect(screen.getByText(/server suggests read-only/)).toBeInTheDocument();

    // One click takes over every suggestion of the still unclassified tools; what happens in tests stays as it was.
    expect(screen.getByText(/A tool wrongly called read-only can change data in a test/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Use all 2 suggestions" }));
    await waitFor(() => expect(requests.filter((r) => r.method === "PUT")).toHaveLength(2));
    const sent = Object.fromEntries(requests.filter((r) => r.method === "PUT").map((r) => [r.path.split("/").pop()!, JSON.parse(r.body)]));
    expect(sent).toEqual({
      search_payments: { classification: "read-only", action: "block", blockInvalidArguments: true },
      create_payment_link: { classification: "mutating", action: "block", blockInvalidArguments: true },
    });
  });

  it("shows where the AI sees a decided tool otherwise, with its reason, and takes its view on request", async () => {
    const policy = (toolName: string, classification: string, suggested: string, reason: string | null = null) =>
      ({ toolName, classification, action: "allow", blockInvalidArguments: true, confirmedByUserId: "u1", confirmedUtc: "2026-12-21T10:00:00Z",
        suggestedClassification: suggested, suggestionReason: reason, suggestionSource: "model: minimax" });
    const { client, requests } = fakeApi(routes({
      [`GET ${base}/model-configurations`]: () => Response.json([{ key: "minimax", status: "active", currentVersion: 1, versions: [] }]),
      [`GET ${base}/servers/acme/environments/public/tool-policies`]: () => Response.json([
        policy("search_payments", "read-only", "read-only"), policy("add_message", "read-only", "mutating", "Posts a message on the customer's behalf.")]),
      [`PUT ${base}/servers/acme/environments/public/tool-policies/add_message`]: () => Response.json({}),
    }));
    show(client);
    const review = await screen.findByText("The AI's review of the tools");
    const box = review.closest("[role='group'], .fui-MessageBar") as HTMLElement ?? document.body;
    expect(within(box).getByText(/The AI read 2 tool\(s\) and agrees with your decision on 1\./)).toBeInTheDocument();
    expect(within(box).getByText(/On 1 tool\(s\) it thinks otherwise/)).toBeInTheDocument();
    const differ = screen.getByRole("list", { name: "Tools the AI sees differently" });
    expect(within(differ).getByText(/The AI thinks otherwise: changes data \(your decision: read-only\)/)).toBeInTheDocument();
    expect(within(differ).getByText(/Posts a message on the customer's behalf/)).toBeInTheDocument();
    // The tool's own card says it too.
    const card = screen.getByRole("listitem", { name: "add_message" });
    expect(within(card).getByText(/The AI thinks otherwise/)).toBeInTheDocument();
    await userEvent.click(within(differ).getByRole("button", { name: "Use the suggestion" }));
    await waitFor(() => expect(requests.filter((r) => r.method === "PUT")).toHaveLength(1));
    expect(JSON.parse(requests.find((r) => r.method === "PUT")!.body)).toEqual({ classification: "mutating", action: "allow", blockInvalidArguments: true });
  });

  it("says where tools are decided that none is really called in tests, and allows the read-only ones only after a question", async () => {
    const state: Record<string, { classification: string; action: string }> = {
      search_payments: { classification: "read-only", action: "block" }, payment_status: { classification: "read-only", action: "block" }, create_refund: { classification: "mutating", action: "block" },
    };
    const policies = () => Response.json(Object.entries(state).map(([toolName, s]) => ({ toolName, ...s, blockInvalidArguments: true, confirmedByUserId: "u1", confirmedUtc: "2026-12-19T12:57:00Z", suggestedClassification: null })));
    const put = (tool: string): Handler => async (r) => {
      const body = await r.json();
      state[tool] = { classification: body.classification, action: body.action };
      return Response.json({});
    };
    const { client, requests } = fakeApi(routes({
      [`GET ${base}/servers/acme/environments/public/tool-policies`]: policies,
      [`PUT ${base}/servers/acme/environments/public/tool-policies/search_payments`]: put("search_payments"),
      [`PUT ${base}/servers/acme/environments/public/tool-policies/payment_status`]: put("payment_status"),
      [`PUT ${base}/servers/acme/environments/public/tool-policies/create_refund`]: put("create_refund"),
    }));
    show(client);
    // Every tool has been classified, and still no test could call one.
    expect(await screen.findByText(/Tests may not call any of these 3 tools yet, so they give no result\./)).toBeInTheDocument();
    expect(screen.getByText(/Under “In tests”, choose “allow” for the tools tests may really call/)).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "Allow the 2 read-only tool(s) in tests" }));
    const dialog = await screen.findByRole("alertdialog", { name: "Allow 2 read-only tool(s) in tests?" });
    expect(within(dialog).getByText(/Tests will really call these tools on the server/)).toBeInTheDocument();
    expect(within(dialog).getAllByRole("listitem").map((li) => li.textContent)).toEqual(["search_payments", "payment_status"]);   // the tool that changes data is not among them
    await userEvent.click(within(dialog).getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument());
    expect(requests.filter((r) => r.method === "PUT")).toHaveLength(0);
    await new Promise((resolve) => setTimeout(resolve, 400));   // let the focus library finish with the closed dialog before the next one opens (see Executions.test.tsx)

    await userEvent.click(screen.getByRole("button", { name: "Allow the 2 read-only tool(s) in tests" }));
    await userEvent.click(within(await screen.findByRole("alertdialog")).getByRole("button", { name: "Allow" }));
    await waitFor(() => expect(requests.filter((r) => r.method === "PUT")).toHaveLength(2));
    expect(state).toEqual({
      search_payments: { classification: "read-only", action: "allow" }, payment_status: { classification: "read-only", action: "allow" },
      create_refund: { classification: "mutating", action: "block" },   // untouched: a person decides that one
    });
    await waitFor(() => expect(screen.queryByText(/choose “allow” for the tools/)).not.toBeInTheDocument());   // nothing left to warn about
    expect(screen.queryByRole("button", { name: /read-only tool\(s\) in tests/ })).not.toBeInTheDocument();
  });

  it("names the read-only tools that are still blocked when others are allowed, and offers a reader no button", async () => {
    const policy = (toolName: string, classification: string, action: string) => ({ toolName, classification, action, blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null, suggestedClassification: null });
    const { client } = fakeApi(routes({
      [`GET ${base}/servers/acme/environments/public/tool-policies`]: () => Response.json([policy("search_payments", "read-only", "allow"), policy("payment_status", "read-only", "block"), policy("create_refund", "mutating", "block")]),
    }, ["project.read", "servers.read"]));
    show(client);
    expect(await screen.findByText(/1 tool\(s\) are read-only by your choice but still blocked in tests/)).toBeInTheDocument();
    expect(screen.queryByText(/may not call any of these/)).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /read-only tool\(s\) in tests/ })).not.toBeInTheDocument();
  });

  it("does not warn when a tool is only imitated in tests and the others are blocked on purpose", async () => {
    const policy = (toolName: string, classification: string, action: string) => ({ toolName, classification, action, blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null, suggestedClassification: null });
    const { client } = fakeApi(routes({
      [`GET ${base}/servers/acme/environments/public/tool-policies`]: () => Response.json([policy("refund", "destructive", "stub"), policy("create_refund", "mutating", "block")]),
    }));
    show(client);
    expect(await screen.findByRole("combobox", { name: "Classification of refund" })).toBeInTheDocument();
    expect(screen.queryByText(/choose “allow” for the tools/)).not.toBeInTheDocument();
  });

  it("offers no AI suggestions to someone who may not decide about tools, and says where to choose a model when there is none", async () => {
    const readOnly = fakeApi(routes({ [`GET ${base}/model-configurations`]: () => Response.json([{ key: "qwen", status: "active", currentVersion: 1, versions: [] }]) }, ["project.read", "servers.read"]));
    const page = show(readOnly.client);
    expect(await screen.findByText(/server suggests read-only/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Ask AI what each tool does" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Use all/ })).not.toBeInTheDocument();
    page.unmount();

    const { client } = fakeApi(routes({ [`GET ${base}/model-configurations`]: () => Response.json([]) }));
    show(client);
    expect(await screen.findByText(/This project has no model yet/)).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Project settings → AI models" })).toHaveAttribute("href", "/projects/pilot/settings#models");
    expect(screen.queryByRole("button", { name: "Ask AI what each tool does" })).not.toBeInTheDocument();
  });

  it("lists the tools with their descriptions and parameters from the latest discovery", async () => {
    const { client } = fakeApi(routes({
      [`GET ${base}/servers/acme/discoveries`]: () => Response.json([{ id: "d1", server: "acme", environment: "public", status: "completed", createdUtc: "2026-12-18T10:00:00Z", completedUtc: "2026-12-18T10:00:05Z", error: null, snapshot: { id: "s1", toolCount: 1 }, serverVersion: null, labelDrift: false, catalogChanged: false, findings: null }]),
      [`GET ${base}/servers/acme/catalog-snapshots/s1`]: () => Response.json({ summary: {}, changedFromSnapshotId: null, changes: [], tools: [
        { name: "search_payments", description: "Search payments between two dates.", inputSchema: { properties: {
          origin: { type: "string", description: "Airport code" }, date: { type: "string", format: "date" }, cabin: { type: "string", enum: ["economy", "business"] },
        }, required: ["origin"] } },
      ] }),
    }));
    show(client);
    expect(await screen.findByText("Search payments between two dates.")).toBeInTheDocument();
    const list = screen.getByRole("list", { name: "Tools of acme in public" });
    const tool = within(list).getByRole("listitem", { name: "search_payments" });
    // One row per parameter, with headed columns: name, type, required, description.
    const params = within(tool).getByRole("table", { name: "Parameters of search_payments" });
    expect(within(params).getAllByRole("columnheader").map((h) => h.textContent)).toEqual(["Parameter", "Type", "Required", "Description"]);
    expect(within(params).getAllByRole("row").slice(1).map((r) => [...r.querySelectorAll("td")].map((c) => c.textContent))).toEqual([
      ["origin", "string", "Yes", "Airport code"],
      ["date", "string (date)", "No", ""],
      ["cabin", "string", "No", "One of: economy, business."],
    ]);
    // Each decision says what it is about, and the guide explains the choices in plain words.
    expect([...within(tool).getByRole("combobox", { name: "Classification of search_payments" }).querySelectorAll("option")].map((o) => o.textContent))
      .toEqual(["not classified", "read-only", "changes data", "has side effects", "deletes data"]);   // a tool that sends an SMS is none of the others
    expect(within(tool).getByText("What it does")).toBeInTheDocument();
    expect(within(tool).getByText("During tests")).toBeInTheDocument();
    expect(within(tool).getByText("Stop the model's faulty calls")).toBeInTheDocument();
    expect(screen.getByText("What do these settings mean?")).toBeInTheDocument();
    expect(screen.getByText(/the tool is not called; a prepared answer from the test is returned/)).toBeInTheDocument();
  });

  it("folds a long tool description, applies the server's suggestion and renames the server", async () => {
    const long = "Add a new message to an EXISTING case. ".repeat(12).trim();
    const { client, requests } = fakeApi(routes({
      [`GET ${base}/servers/acme/discoveries`]: () => Response.json([{ id: "d1", server: "acme", environment: "public", status: "completed", createdUtc: "2026-12-18T10:00:00Z", completedUtc: "2026-12-18T10:00:05Z", error: null, snapshot: { id: "s1", toolCount: 1 }, serverVersion: null, labelDrift: false, catalogChanged: false, findings: null }]),
      [`GET ${base}/servers/acme/catalog-snapshots/s1`]: () => Response.json({ summary: {}, changedFromSnapshotId: null, changes: [], tools: [{ name: "search_payments", description: long, inputSchema: {} }] }),
      [`PUT ${base}/servers/acme/environments/public/tool-policies/search_payments`]: () => Response.json({}),
      [`PUT ${base}/servers/acme`]: () => Response.json({ key: "acme", name: "Acme payments", status: "active", environments: [environment], etag: '"s2"' }),
    }));
    show(client);
    const tool = await screen.findByRole("listitem", { name: "search_payments" });
    expect(within(tool).queryByText(long)).not.toBeInTheDocument();
    await userEvent.click(within(tool).getByRole("button", { name: "Show more" }));
    expect(within(tool).getByText(long, { exact: false })).toBeInTheDocument();

    await userEvent.click(within(tool).getByRole("button", { name: "Use the suggestion" }));
    await waitFor(() => expect(requests.some((r) => r.path.endsWith("/tool-policies/search_payments"))).toBe(true));
    expect(JSON.parse(requests.find((r) => r.path.endsWith("/tool-policies/search_payments"))!.body).classification).toBe("read-only");

    // Only the display name changes; the key the scenarios use stays.
    await userEvent.click(screen.getByRole("button", { name: "Rename or change key" }));
    const form = screen.getByRole("form", { name: "Rename acme" });
    expect(within(form).getByText(/The key \(acme\) can change only while the server has no tests or results/)).toBeInTheDocument();
    const name = within(form).getByRole("textbox", { name: /Name/ });
    await userEvent.clear(name);
    await userEvent.type(name, "Acme payments");
    await userEvent.click(within(form).getByRole("button", { name: "Save name" }));
    await waitFor(() => expect(requests.some((r) => r.method === "PUT" && r.path === `${base}/servers/acme`)).toBe(true));
    const put = requests.find((r) => r.method === "PUT" && r.path === `${base}/servers/acme`)!;
    expect(put.ifMatch).toBe('"s"');
    expect(JSON.parse(put.body)).toEqual({ name: "Acme payments", key: null });   // the key was left as it was
  });

  it("folds servers when there are several and finds one by name, key or address", async () => {
    const server = (key: string, name: string, url: string) => ({ key, name, status: "active", environments: [{ ...environment, connection: { url } }], etag: '"s"' });
    const { client } = fakeApi(routes({
      [`GET ${base}/servers`]: () => Response.json([
        server("acme", "Acme MCP", "https://mcp.example/mcp"), server("crm", "CRM tools", "https://crm.example/mcp"),
        server("legal", "Legal portal", "https://legal.example/mcp"), server("pay", "Payments", "https://payments.example/mcp"),
      ]),
    }));
    show(client);
    const toggle = await screen.findByRole("button", { name: "Legal portal" });
    expect(toggle).toHaveAttribute("aria-expanded", "false");
    expect(screen.queryByRole("button", { name: "Edit connection" })).not.toBeInTheDocument();   // all folded
    await userEvent.click(toggle);
    expect(toggle).toHaveAttribute("aria-expanded", "true");
    expect(screen.getAllByRole("button", { name: "Edit connection" })).toHaveLength(1);

    await userEvent.type(screen.getByRole("searchbox", { name: "Find a server" }), "payments.example");
    expect(screen.getByRole("button", { name: "Payments" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Acme MCP" })).not.toBeInTheDocument();
    await userEvent.clear(screen.getByRole("searchbox", { name: "Find a server" }));
    await userEvent.type(screen.getByRole("searchbox", { name: "Find a server" }), "nothing-like-this");
    expect(screen.getByText("No server matches.")).toBeInTheDocument();
  });

  it("changes the key of a server and says in words when it already has tests", async () => {
    let answer = () => Response.json({ type: "urn:mcp-sentinel:problem:server-in-use", status: 409, title: "Conflict", detail: "Server 'acme' already has test history." }, { status: 409 });
    const { client, requests } = fakeApi(routes({ [`PUT ${base}/servers/acme`]: () => answer() }, all));
    show(client, "/projects/pilot/servers");
    await userEvent.click(await screen.findByRole("button", { name: "Rename or change key" }));
    const form = screen.getByRole("form", { name: "Rename acme" });
    const key = within(form).getByRole("textbox", { name: /^Key/ });
    await userEvent.clear(key);
    await userEvent.type(key, "acme-payments");
    await userEvent.click(within(form).getByRole("button", { name: "Save name" }));
    expect(await within(form).findByText(/already has tests or results, so its key cannot change/)).toBeInTheDocument();
    expect(JSON.parse(requests.find((r) => r.method === "PUT")!.body)).toEqual({ name: "Acme MCP", key: "acme-payments" });
    answer = () => Response.json({ key: "acme-payments", name: "Acme MCP", status: "active", environments: [environment], etag: '"s2"' });
    await userEvent.click(within(form).getByRole("button", { name: "Save name" }));
    await waitFor(() => expect(requests.filter((r) => r.method === "PUT")).toHaveLength(2));
  });

  // Found by a first-time walk through the page: "5 tools fetched" stood beside "no tool is known" until a reload.
  it("shows the tools of a fetch that was over before the page could follow it, without a reload", async () => {
    let fetched = false;
    let asked = 0;
    const { client } = fakeApi(routes({
      [`GET ${base}/servers/acme/environments/public/tool-policies`]: () => {
        asked++;
        return Response.json(fetched ? [{ toolName: "search_payments", classification: "unknown", action: "block", blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null, suggestedClassification: null }] : []);
      },
      [`GET ${base}/servers/acme/discoveries`]: () => Response.json(fetched ? [discovery({ id: "d9" })] : [discovery({ id: "d9", status: "running", completedUtc: null, snapshot: null })]),
      [`GET ${base}/discoveries/d9`]: () => { fetched = true; return Response.json(discovery({ id: "d9" })); },
    }));
    show(client);
    expect(await screen.findByRole("combobox", { name: "Classification of search_payments" }, { timeout: 8000 })).toBeInTheDocument();
    expect(asked).toBeGreaterThan(1);
    expect(screen.queryByText("No tool is known yet")).not.toBeInTheDocument();
  }, 15000);

  describe("an address the workers may not reach yet", () => {
    const refused = "Could not establish an MCP session (streamable-http): Egress denied: no mcp network rule allows mcp.example:8443.";
    const blocked = (globalPermissions: string[], extra: Record<string, Handler> = {}) => fakeApi(routes({
      "GET /api/v1/me": me(all, globalPermissions),
      [`GET ${base}/servers`]: () => Response.json([{ key: "acme", name: "Acme MCP", status: "active", environments: [{ ...environment, connection: { url: "https://mcp.example:8443/mcp" } }], etag: '"s"' }]),
      [`GET ${base}/servers/acme/discoveries`]: () => Response.json([discovery({ status: "failed", snapshot: null, error: refused })]),
      [`GET ${base}/servers/acme/environments/public/tool-policies`]: () => Response.json([]),
      "GET /api/v1/network-rules": () => Response.json([{ id: "r1", purpose: "mcp", workerPool: "general", hostPattern: "mcp.example", cidr: null, ports: "443", allowHttp: false }]),
      "POST /api/v1/network-rules": () => Response.json({}, { status: 201 }),
      [`POST ${base}/servers/acme/environments/public/discoveries`]: () => Response.json(discovery({ id: "d8", status: "pending", snapshot: null }), { status: 202 }),
      ...extra,
    }));

    it("is allowed where the refusal is read, exactly that host and port, and tried again", async () => {
      const { client, requests } = blocked(["network.manage"]);
      show(client);
      await userEvent.click(await screen.findByRole("button", { name: "Allow mcp.example:8443 and try again" }));
      await waitFor(() => expect(requests.map((r) => `${r.method} ${r.path}`)).toEqual(["POST /api/v1/network-rules", `POST ${base}/servers/acme/environments/public/discoveries`]));
      // Nothing wider than the address itself; the rule for the same host's port 443 does not cover it.
      expect(JSON.parse(requests[0]!.body)).toEqual({ purpose: "mcp", workerPool: "general", hostPattern: "mcp.example", cidr: null, ports: "8443", allowHttp: false });
    });

    it("is said with what to ask for to someone who may not write network rules", async () => {
      const { client, requests } = blocked([]);
      show(client);
      expect(await screen.findByText(/Ask a platform administrator for a network rule: purpose MCP server, pool general, address mcp\.example:8443/)).toBeInTheDocument();
      expect(screen.queryByRole("button", { name: /^Allow mcp\.example/ })).not.toBeInTheDocument();
      expect(requests).toHaveLength(0);
    });
  });

  it("tells what to do when no tool is known yet", async () => {
    const { client } = fakeApi(routes({ [`GET ${base}/servers/acme/environments/public/tool-policies`]: () => Response.json([]) }));
    show(client);
    expect(await screen.findByText("No tool is known yet")).toBeInTheDocument();
    expect(screen.getByText("Once the connection works, the server's tools are listed here.")).toBeInTheDocument();
  });

  it("shows a reader the configuration without any way to change it", async () => {
    const { client } = fakeApi(routes({}, ["project.read", "servers.read"]));
    show(client);
    const environment = await screen.findByRole("region", { name: /Environment public/ });
    expect(within(environment).getByText("https://mcp.example/mcp")).toBeInTheDocument();
    expect(within(environment).getByText("streamable-http")).toBeInTheDocument();
    expect(within(environment).getByText("· No authentication")).toBeInTheDocument();
    expect(within(environment).getByText("Internal")).toBeInTheDocument();
    expect(within(environment).getByText(/Not tried yet/)).toBeInTheDocument();   // an address alone is not a connection
    expect(screen.queryByRole("button", { name: "Edit connection" })).not.toBeInTheDocument();
    expect(screen.queryByRole("form", { name: "Register server" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Add server" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Bind" })).not.toBeInTheDocument();
    expect(await screen.findByRole("combobox", { name: "Classification of search_payments" })).toBeDisabled();
  });
});
