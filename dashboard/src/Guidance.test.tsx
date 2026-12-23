import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { describe, expect, it } from "vitest";
import { createSentinelClient } from "@mcp-sentinel/api-client";
import { App } from "./App";
import { addModel, keyFrom, parseService, serviceKey } from "./admin/ModelWizard";

type Handler = (request: Request) => Response | Promise<Response>;
type Sent = { method: string; path: string; body: unknown; ifMatch: string | null };

function fakeApi(routes: Record<string, Handler>) {
  const sent: Sent[] = [];
  const fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = input instanceof Request ? input : new Request(input, init);
    const path = decodeURIComponent(new URL(request.url).pathname);
    if (request.method !== "GET") {
      const text = await request.clone().text();
      sent.push({ method: request.method, path, body: text ? JSON.parse(text) : null, ifMatch: request.headers.get("If-Match") });
    }
    const handler = routes[`${request.method} ${path}`];
    if (!handler) return Response.json({ type: "urn:mcp-sentinel:problem:not-found", status: 404 }, { status: 404 });
    return handler(request);
  };
  return { client: createSentinelClient({ baseUrl: "https://sentinel.test", fetch }), sent };
}

const admin = ["teams.manage", "workers.manage", "network.manage", "providers.manage", "users.manage", "audit.read"];
const me = (globalPermissions: string[]) => () =>
  Response.json({ userId: "11111111-1111-4111-8111-111111111111", displayName: "Alice", email: null, authenticatedBy: "session", globalPermissions, projects: [] });
const exists = () => Response.json({ type: "urn:mcp-sentinel:problem:exists", status: 409 }, { status: 409 });
const ok = (body: unknown = {}) => () => Response.json(body);

const show = (client: ReturnType<typeof fakeApi>["client"], path: string, locale: "en" | "tr" = "en") =>
  render(
    <MemoryRouter initialEntries={[path]}>
      <App client={client} locale={locale} />
    </MemoryRouter>,
  );

const example = (overrides: Record<string, Handler> = {}): Record<string, Handler> => ({
  "GET /api/v1/me": me(admin),
  "GET /bff/antiforgery": ok({ headerName: "X-XSRF-TOKEN", requestToken: "af" }),
  "GET /bff/installation": ok({ exampleServerUrl: "http://fixture-mcp:8080/mcp" }),   // as the development stack is configured
  "POST /api/v1/teams": () => Response.json({}, { status: 201 }),
  "POST /api/v1/projects": () => Response.json({}, { status: 201 }),
  "POST /api/v1/worker-pools": exists,   // already there: kept
  "GET /api/v1/network-rules": ok([]),
  "POST /api/v1/network-rules": () => Response.json({}, { status: 201 }),
  "POST /api/v1/projects/ornek/servers": () => Response.json({}, { status: 201 }),
  "GET /api/v1/projects/ornek/servers/payments": ok({ key: "payments", name: "Payments (example)", status: "active", environments: [], etag: '"s"' }),
  "PUT /api/v1/projects/ornek/servers/payments/environments/dev": ok({}),
  "POST /api/v1/projects/ornek/servers/payments/environments/dev/discoveries": () => Response.json({ id: "d1" }, { status: 201 }),
  "GET /api/v1/projects/ornek/discoveries/d1": ok({ id: "d1", status: "completed", snapshot: { toolCount: 5 } }),
  "PUT /api/v1/projects/ornek/servers/payments/environments/dev/tool-policies/get_payment": ok({}),
  "POST /api/v1/projects/ornek/scenarios": () => Response.json({}, { status: 201 }),
  "POST /api/v1/projects/ornek/executions": () => Response.json({ id: "e1" }, { status: 201 }),
  ...overrides,
});

describe("getting started", () => {
  it("sets up the example step by step, keeps what exists, and links the run", async () => {
    const { client, sent } = fakeApi(example());
    show(client, "/start");
    await waitFor(() => expect(screen.getByRole("button", { name: "Set up and run the example" })).toBeEnabled());   // once the installation has said where its example server is
    await userEvent.click(screen.getByRole("button", { name: "Set up and run the example" }));
    expect(await screen.findByRole("link", { name: "open the result" })).toHaveAttribute("href", "/projects/ornek/executions/e1");
    const steps = within(screen.getByRole("list", { name: "Example steps" })).getAllByRole("listitem").map((li) => li.textContent);
    expect(steps[2]).toMatch(/Already there$/);   // the pool existed
    expect(steps.every((s) => /(Done|Already there)$/.test(s!))).toBe(true);
    expect(screen.getByText("10 of 10 done")).toBeInTheDocument();
    expect(sent.map((s) => `${s.method} ${s.path}`)).toEqual([
      "POST /api/v1/teams", "POST /api/v1/projects", "POST /api/v1/worker-pools", "POST /api/v1/network-rules", "POST /api/v1/projects/ornek/servers",
      "PUT /api/v1/projects/ornek/servers/payments/environments/dev", "POST /api/v1/projects/ornek/servers/payments/environments/dev/discoveries",
      "PUT /api/v1/projects/ornek/servers/payments/environments/dev/tool-policies/get_payment", "POST /api/v1/projects/ornek/scenarios", "POST /api/v1/projects/ornek/executions",
    ]);
    expect(sent[3]!.body).toEqual({ purpose: "mcp", workerPool: "dev", hostPattern: "fixture-mcp", cidr: null, ports: "8080", allowHttp: true });
    expect(sent[5]!.body).toMatchObject({ connection: { transport: "streamable-http", url: "http://fixture-mcp:8080/mcp" }, defaultToolAction: "block", workerPool: "dev" });
    expect(sent[7]!.body).toEqual({ classification: "read-only", action: "allow", blockInvalidArguments: true });
    expect((sent[9]!.body as { scenarios: string[] }).scenarios[0]).toContain("call: get_payment");
  });

  it("says which step failed and where to look", async () => {
    const { client, sent } = fakeApi(example({ "GET /api/v1/projects/ornek/discoveries/d1": ok({ id: "d1", status: "failed", error: "Egress denied for fixture-mcp" }) }));
    show(client, "/start");
    await waitFor(() => expect(screen.getByRole("button", { name: "Set up and run the example" })).toBeEnabled());
    await userEvent.click(screen.getByRole("button", { name: "Set up and run the example" }));
    expect(await screen.findByText(/Discovery: .*Egress denied for fixture-mcp/)).toBeInTheDocument();
    expect(screen.getByText(/Administration → Workers/)).toBeInTheDocument();
    expect(sent.some((s) => s.path.endsWith("/executions"))).toBe(false);   // nothing after the failed step
  });

  it("runs the example on the one-machine package: its own example server, by number, in the pool that is there", async () => {
    // The package starts an example server on this machine and has the pool "local". The page assumed the development
    // stack: it made a pool "dev" nobody works for and waited (found 2026-12-20; the server is in the package since).
    const { client, sent } = fakeApi(example({
      "GET /bff/installation": ok({ exampleServerUrl: "http://127.0.0.1:8444/mcp" }),
      // A pool "dev" is there too, left by an earlier attempt, and nobody works in it: the pool with a live worker is taken.
      "GET /api/v1/worker-pools": ok([{ key: "dev", name: "dev", networkZone: "dev", enabled: true }, { key: "local", name: "This machine", networkZone: "local", enabled: true }]),
      "GET /api/v1/workers": ok([{ id: "w0", pool: "dev", live: false, runningJobs: 0 }, { id: "w1", pool: "local", live: true, runningJobs: 0 }]),
      "GET /api/v1/network-rules": ok([{ id: "n0", purpose: "mcp", workerPool: "local", hostPattern: null, cidr: "127.0.0.1/32", ports: "8099", allowHttp: true }]),   // a rule for another server here
    }));
    show(client, "/start");
    await waitFor(() => expect(screen.getByRole("textbox", { name: /MCP server URL/ })).toHaveValue("http://127.0.0.1:8444/mcp"));
    await waitFor(() => expect(screen.getByRole("textbox", { name: /Worker pool/ })).toHaveValue("local"));
    await userEvent.click(screen.getByRole("button", { name: "Set up and run the example" }));
    expect(await screen.findByRole("link", { name: "open the result" })).toBeInTheDocument();
    // Loopback is reached only through a rule that names the address as a range; the rule for the other port does not count.
    expect(sent.find((s) => s.path === "/api/v1/network-rules")!.body).toEqual({ purpose: "mcp", workerPool: "local", hostPattern: null, cidr: "127.0.0.1/32", ports: "8444", allowHttp: true });
    expect(sent.find((s) => s.method === "PUT" && s.path.endsWith("/environments/dev"))!.body).toMatchObject({ connection: { url: "http://127.0.0.1:8444/mcp" }, workerPool: "local" });
  });

  it("offers no example where no example server came with the installation", async () => {
    const { client, sent } = fakeApi(example({ "GET /bff/installation": ok({ exampleServerUrl: null }), "GET /api/v1/worker-pools": ok([{ key: "general", name: "General", networkZone: "dc", liveWorkers: 2 }]) }));
    show(client, "/start");
    expect(await screen.findByText(/came without an example server.*Follow the steps under “Test your own server” below instead/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Set up and run the example" })).not.toBeInTheDocument();
    expect(screen.getByRole("region", { name: "Test your own server" })).toBeInTheDocument();
    expect(sent).toHaveLength(0);
  });

  it("says nothing of the kind on the development installation, and lists the steps as the pages are named today", async () => {
    const { client } = fakeApi(example({ "GET /api/v1/worker-pools": ok([{ key: "dev", name: "Dev", networkZone: "dev", liveWorkers: 1 }]) }));
    show(client, "/start");
    const own = within(await screen.findByRole("region", { name: "Test your own server" }));
    await waitFor(() => expect(screen.getByRole("textbox", { name: /Worker pool/ })).toHaveValue("dev"));
    expect(screen.queryByText(/came without an example server/)).not.toBeInTheDocument();
    // Four steps, the way the menu goes; what an administrator sets up once is a list of its own.
    const steps = own.getAllByRole("listitem").map((li) => li.textContent!);
    expect(steps).toHaveLength(4);
    expect(steps[0]).toMatch(/Create a project; a name is enough/);
    expect(steps[1]).toMatch(/Its tools are fetched when you save; allow the ones tests may call/);
    expect(steps[2]).toMatch(/press “Details” to read each one and approve it/);
    expect(steps[3]).toMatch(/Tick the tests and press “Run”/);
    const once = within(screen.getByRole("region", { name: "What the installation needs" }));
    expect(once.getByRole("link", { name: "AI models" })).toHaveAttribute("href", "/admin/providers");
    expect(once.getByRole("link", { name: "Workers" })).toHaveAttribute("href", "/admin/workers");
  });

  it("explains the words in Turkish and tells a non-administrator what to do", async () => {
    const { client } = fakeApi({ "GET /api/v1/me": me([]) });
    show(client, "/start", "tr");
    expect(await screen.findByRole("heading", { name: "Başlarken", level: 1 })).toBeInTheDocument();
    expect(screen.getByText("Yapay zekâ servisi")).toBeInTheDocument();
    expect(screen.getByText(/Örneği kurmak için platform yöneticisi yetkisi gerekir/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Örneği kur ve çalıştır" })).not.toBeInTheDocument();
  });
});

describe("network rules", () => {
  it("adds a rule for a pool and removes one", async () => {
    const rules = [{ id: "r1", workerPool: null, purpose: "llm", hostPattern: "llm.internal", cidr: null, ports: "443", allowHttp: false }];
    const { client, sent } = fakeApi({
      "GET /api/v1/me": me(admin),
      "GET /bff/antiforgery": ok({ headerName: "X-XSRF-TOKEN", requestToken: "af" }),
      "GET /api/v1/network-rules": () => Response.json(rules),
      "POST /api/v1/network-rules": () => Response.json({}, { status: 201 }),
      "DELETE /api/v1/network-rules/r1": () => new Response(null, { status: 204 }),
    });
    show(client, "/admin/network-rules");
    await userEvent.click(await screen.findByRole("button", { name: "New network rule" }));
    const form = screen.getByRole("form", { name: "Add rule" });
    await userEvent.type(within(form).getByRole("textbox", { name: /Worker pool/ }), "orders-zone");
    await userEvent.type(within(form).getByRole("textbox", { name: /^Host/ }), "mcp.example.com");
    await userEvent.click(within(form).getByRole("button", { name: "Add rule" }));
    await waitFor(() => expect(sent.some((s) => s.method === "POST")).toBe(true));
    expect(sent.find((s) => s.method === "POST")!.body).toEqual({ purpose: "mcp", workerPool: "orders-zone", hostPattern: "mcp.example.com", cidr: null, ports: "443", allowHttp: false });
    expect(screen.getByRole("cell", { name: "every pool" })).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Remove rule for llm.internal" }));
    expect(sent.some((s) => s.method === "DELETE")).toBe(false);   // asks first: workers lose the target at once
    await userEvent.click(within(await screen.findByRole("alertdialog", { name: "Remove rule for llm.internal" })).getByRole("button", { name: "Remove" }));
    await waitFor(() => expect(sent.some((s) => s.method === "DELETE" && s.path.endsWith("/r1"))).toBe(true));
  });
});

describe("model providers", () => {
  it("says when a provider is needed, adds one and allows a model", async () => {
    const providers: { key: string; type: string; networkLocation: string; maxDataClassification: string; enabled: boolean }[] = [];
    const { client, sent } = fakeApi({
      "GET /api/v1/me": me(admin),
      "GET /bff/antiforgery": ok({ headerName: "X-XSRF-TOKEN", requestToken: "af" }),
      "GET /api/v1/model-providers": () => Response.json(providers),
      "GET /api/v1/allowed-models/all": ok([]),
      "POST /api/v1/model-providers": async (request) => {
        const body = (await request.json()) as { key: string; type: string };
        providers.push({ key: body.key, type: body.type, networkLocation: "on-prem", maxDataClassification: "internal", enabled: true });
        return Response.json({}, { status: 201 });
      },
      "POST /api/v1/model-providers/gateway/models": () => Response.json({}, { status: 201 }),
    });
    show(client, "/admin/providers");
    // One thing to do on the page: the form at its top. The two forms that add the same thing in two steps are in a
    // part that is closed until a person opens it, and the page says what a service and a model are.
    expect(await screen.findByRole("heading", { name: "AI models", level: 1 })).toBeInTheDocument();
    expect(screen.getByText(/A service is where a model runs.*A model is the name of one model on that service/)).toBeInTheDocument();
    expect(await screen.findByRole("form", { name: "Add an AI model" })).toBeVisible();   // no service yet: the form is there without asking
    const byHand = screen.getByText("Add by hand (rarely needed)");
    expect(byHand.closest("details")).not.toHaveAttribute("open");
    await userEvent.click(byHand);
    expect(byHand.closest("details")).toHaveAttribute("open");
    expect(screen.getByText(/The form at the top of this page adds the service and its model for you/)).toBeInTheDocument();
    const form = screen.getByRole("form", { name: "Add service" });
    await userEvent.type(within(form).getByRole("textbox", { name: /^Key/ }), "My Gate");
    expect(within(form).getByRole("textbox", { name: /^Key/ })).toHaveValue("my-gate");   // capitals and spaces are made a key while typing, not refused afterwards
    await userEvent.clear(within(form).getByRole("textbox", { name: /^Key/ }));
    await userEvent.type(within(form).getByRole("textbox", { name: /^Key/ }), "gateway");
    await userEvent.type(within(form).getByRole("textbox", { name: /Base URL/ }), "http://llm.internal/v1");
    await userEvent.click(within(form).getByRole("button", { name: "Add service" }));
    const allow = await screen.findByRole("form", { name: "Add model" });
    await userEvent.selectOptions(within(allow).getByRole("combobox", { name: "Service" }), "gateway");
    await userEvent.type(within(allow).getByRole("textbox", { name: /Model id/ }), "qwen3:8b");
    await userEvent.click(within(allow).getByRole("button", { name: "Add model" }));
    await waitFor(() => expect(sent.some((s) => s.path.endsWith("/gateway/models"))).toBe(true));
    expect(sent[0]!.body).toEqual({ key: "gateway", type: "openai-compatible", baseUrl: "http://llm.internal/v1", credentialSecretName: null, networkLocation: "on-prem", maxDataClassification: "internal" });
    expect(sent[1]!.body).toEqual({ modelId: "qwen3:8b", capabilityOverrides: null, pricing: null });
    const classes = screen.getByRole("region", { name: "Data classes" });
    expect(within(classes).getByText(/highest data class is the most sensitive class a project may send to it/)).toBeInTheDocument();
    expect(within(classes).getByText("Restricted")).toBeInTheDocument();
    // One list: the service once, with what it may receive, and its models under it.
    const service = await screen.findByRole("region", { name: "gateway" });
    expect(within(service).getByText(/Internal/)).toBeInTheDocument();
    expect(screen.queryByText(/Allowed models/)).not.toBeInTheDocument();
  });
});

describe("disabling and deleting AI models", () => {
  const routes = (state: { providers: Record<string, unknown>[]; models: Record<string, unknown>[] }) => ({
    "GET /api/v1/me": me(admin),
    "GET /bff/antiforgery": ok({ headerName: "X-XSRF-TOKEN", requestToken: "af" }),
    "GET /api/v1/model-providers": () => Response.json(state.providers),
    "GET /api/v1/allowed-models/all": () => Response.json(state.models),
    "PUT /api/v1/model-providers/minimax": async (r: Request) => Response.json({ ...state.providers[0], ...((await r.json()) as object) }),
    "PUT /api/v1/allowed-models/am2": async (r: Request) => Response.json({ ...state.models[1], ...((await r.json()) as object) }),
    "DELETE /api/v1/model-providers/minimax": () => { state.providers.splice(0, 1); state.models.splice(0, 1); return new Response(null, { status: 204 }); },
    "DELETE /api/v1/allowed-models/am2": () => { state.models.splice(state.models.findIndex((m) => m.id === "am2"), 1); return new Response(null, { status: 204 }); },
  });
  const provider = (key: string, enabled = true) => ({ key, type: "openai-compatible", baseUrl: `https://${key}.example/v1`, credentialSecretName: `LLM_${key.toUpperCase()}`, networkLocation: "external", maxDataClassification: "internal", enabled });
  const model = (id: string, providerKey: string, modelId: string, enabled = true) =>
    ({ id, providerKey, modelId, enabled, networkLocation: "external", maxDataClassification: "internal", verifiedCapabilities: {}, capabilitiesVerifiedUtc: null, capabilityOverrides: {}, pricing: { inputPerMTok: 1 } });

  it("disables a service and enables a disabled model again, keeping what else they have", async () => {
    const state = { providers: [provider("minimax"), provider("local")], models: [model("am1", "minimax", "MiniMax-M4"), model("am2", "local", "qwen3:8b", false)] };
    const { client, sent } = fakeApi(routes(state));
    show(client, "/admin/providers");
    // Each service once, its models under it: not a list of services and another of "allowed" models.
    const minimax = await screen.findByRole("region", { name: "minimax" });
    expect(within(within(minimax).getByRole("list", { name: "Models of minimax" })).getByText("MiniMax-M4")).toBeInTheDocument();
    expect(within(minimax).queryByText("qwen3:8b")).not.toBeInTheDocument();
    expect(within(screen.getByRole("region", { name: "local" })).getByText("qwen3:8b")).toBeInTheDocument();
    expect(screen.queryByRole("table")).not.toBeInTheDocument();
    await userEvent.click(within(minimax).getByRole("button", { name: "Disable: minimax" }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toMatchObject({ method: "PUT", path: "/api/v1/model-providers/minimax" });
    expect(sent[0]!.body).toEqual({ baseUrl: "https://minimax.example/v1", credentialSecretName: "LLM_MINIMAX", networkLocation: "external", maxDataClassification: "internal", enabled: false });
    expect(await screen.findByText(/minimax is disabled/)).toBeInTheDocument();

    // A disabled model is still listed here (projects do not see it) and can be enabled again.
    await userEvent.click(screen.getByRole("button", { name: "Enable: qwen3:8b" }));
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent[1]).toMatchObject({ method: "PUT", path: "/api/v1/allowed-models/am2", body: { enabled: true, capabilityOverrides: {}, pricing: { inputPerMTok: 1 } } });
  });

  it("deletes a service with its models, and a model, only after asking", async () => {
    const state = { providers: [provider("minimax"), provider("local")], models: [model("am1", "minimax", "MiniMax-M4"), model("am2", "local", "qwen3:8b")] };
    const { client, sent } = fakeApi(routes(state));
    show(client, "/admin/providers", "tr");
    await userEvent.click(await screen.findByRole("button", { name: "Sil: minimax" }));
    const dialog = await screen.findByRole("alertdialog", { name: "minimax servisi silinsin mi?" });
    expect(within(dialog).getByText(/Servisin 1 modeli ve kayıtlı token'ı da silinir/)).toBeInTheDocument();
    expect(within(dialog).getByText(/Geçmiş test sonuçları olduğu gibi kalır/)).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole("button", { name: "Vazgeç" }));
    expect(sent).toHaveLength(0);                                                                          // nothing without a yes
    // Let the focus library finish with the closed dialog before the next one opens (as in Servers.test.tsx).
    await waitFor(() => expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument());
    await new Promise((resolve) => setTimeout(resolve, 400));

    await userEvent.click(screen.getByRole("button", { name: "Sil: minimax" }));
    await userEvent.click(within(await screen.findByRole("alertdialog")).getByRole("button", { name: "Sil" }));
    await waitFor(() => expect(sent.map((s) => `${s.method} ${s.path}`)).toEqual(["DELETE /api/v1/model-providers/minimax"]));
    expect(await screen.findByText("minimax silindi.")).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole("button", { name: "Sil: MiniMax-M4" })).not.toBeInTheDocument());
    await waitFor(() => expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument());
    await new Promise((resolve) => setTimeout(resolve, 400));

    await userEvent.click(screen.getByRole("button", { name: "Sil: qwen3:8b" }));
    expect(await screen.findByRole("alertdialog", { name: "qwen3:8b modeli silinsin mi?" })).toBeInTheDocument();
    await userEvent.click(within(screen.getByRole("alertdialog")).getByRole("button", { name: "Sil" }));
    await waitFor(() => expect(sent.map((s) => `${s.method} ${s.path}`)).toEqual(["DELETE /api/v1/model-providers/minimax", "DELETE /api/v1/allowed-models/am2"]));
  });
});

describe("a model service that asks for a key", () => {
  type Stored = { key: string; type: string; baseUrl: string | null; credentialSecretName: string | null; networkLocation: string; maxDataClassification: string; enabled: boolean };
  const gateway: Stored = { key: "gateway", type: "openai-compatible", baseUrl: "https://ai.example/v1", credentialSecretName: null, networkLocation: "on-prem", maxDataClassification: "internal", enabled: true };

  it("stores the typed key encrypted under the provider's name and ties it to the provider's address, without keeping it in the page", async () => {
    const providers: Stored[] = [];
    const { client, sent } = fakeApi({
      "GET /api/v1/me": me(admin),
      "GET /bff/antiforgery": ok({ headerName: "X-XSRF-TOKEN", requestToken: "af" }),
      "GET /api/v1/model-providers": () => Response.json(providers),
      "GET /api/v1/allowed-models/all": ok([]),
      "PUT /api/v1/secrets/LLM_AI_GATEWAY": () => Response.json({ name: "LLM_AI_GATEWAY", scope: "global", version: 1, description: null, createdUtc: "2026-12-20T10:00:00Z", rotatedUtc: null }),
      "POST /api/v1/model-providers": async (request) => {
        providers.push({ ...gateway, ...((await request.json()) as Partial<Stored>) });
        return Response.json({}, { status: 201 });
      },
      "GET /api/v1/model-providers/ai-gateway/credential-binding": ok([]),
      "POST /api/v1/model-providers/ai-gateway/credential-binding": () => Response.json({ secretName: "LLM_AI_GATEWAY", boundHost: "ai.example", boundByUserId: "u1", boundUtc: "2026-12-20T10:00:00Z", invalidatedUtc: null }, { status: 201 }),
    });
    show(client, "/admin/providers");
    await userEvent.click(await screen.findByText("Add by hand (rarely needed)"));
    const form = screen.getByRole("form", { name: "Add service" });
    await userEvent.type(within(form).getByRole("textbox", { name: /^Key/ }), "ai-gateway");
    await userEvent.type(within(form).getByRole("textbox", { name: /Base URL/ }), "https://ai.example");
    const typed = within(form).getByLabelText(/API key \(token\) of the service/);
    expect(typed).toHaveAttribute("type", "password");
    await userEvent.type(typed, "s3cr3t-token");
    await userEvent.click(within(form).getByRole("button", { name: "Add service" }));

    await waitFor(() => expect(sent).toHaveLength(3));
    expect(sent.map((s) => `${s.method} ${s.path}`)).toEqual([
      "PUT /api/v1/secrets/LLM_AI_GATEWAY",                                     // first the key, so the provider never names a secret that is not there
      "POST /api/v1/model-providers",
      "POST /api/v1/model-providers/ai-gateway/credential-binding",              // the key is sent to this provider's address only
    ]);
    expect(sent[0]!.body).toMatchObject({ value: "s3cr3t-token" });
    expect(sent[1]!.body).toMatchObject({ key: "ai-gateway", baseUrl: "https://ai.example", credentialSecretName: "LLM_AI_GATEWAY" });
    expect(within(await screen.findByRole("region", { name: "ai-gateway" })).getByText(/stored/)).toBeInTheDocument();
    expect(typed).toHaveValue("");                                              // not kept in the page
    expect(document.body.innerHTML).not.toContain("s3cr3t-token");
  });

  it("changes the key of a provider, gives one to a provider that had none, and binds only when it is not bound yet", async () => {
    const providers: Stored[] = [{ ...gateway, credentialSecretName: "LLM_GATEWAY" }, { ...gateway, key: "local", credentialSecretName: null }];
    const bound: Record<string, boolean> = { gateway: true, local: false };
    const binding = (provider: string): Handler => () => Response.json(bound[provider] ? [{ secretName: providers.find((p) => p.key === provider)!.credentialSecretName, boundHost: "ai.example", boundByUserId: "u1", boundUtc: "2026-12-19T10:00:00Z", invalidatedUtc: null }] : []);
    const { client, sent } = fakeApi({
      "GET /api/v1/me": me(admin),
      "GET /bff/antiforgery": ok({ headerName: "X-XSRF-TOKEN", requestToken: "af" }),
      "GET /api/v1/model-providers": () => Response.json(providers),
      "GET /api/v1/allowed-models/all": ok([]),
      "PUT /api/v1/secrets/LLM_GATEWAY": () => Response.json({}),
      "PUT /api/v1/secrets/LLM_LOCAL": () => Response.json({}),
      "PUT /api/v1/model-providers/local": async (request) => {
        Object.assign(providers[1]!, (await request.json()) as Partial<Stored>);
        return Response.json({});
      },
      "GET /api/v1/model-providers/gateway/credential-binding": binding("gateway"),
      "GET /api/v1/model-providers/local/credential-binding": binding("local"),
      "POST /api/v1/model-providers/local/credential-binding": () => { bound.local = true; return Response.json({}, { status: 201 }); },
    });
    show(client, "/admin/providers");

    await userEvent.click(await screen.findByRole("button", { name: "Change the key: gateway" }));
    let dialog = await screen.findByRole("alertdialog", { name: "API key of gateway" });
    expect(within(dialog).getByRole("button", { name: "Save the key" })).toBeDisabled();   // nothing typed: nothing to store
    await userEvent.type(within(dialog).getByLabelText(/API key \(token\) of the service/), "new-token");
    await userEvent.click(within(dialog).getByRole("button", { name: "Save the key" }));
    await waitFor(() => expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument());
    expect(sent.map((s) => `${s.method} ${s.path}`)).toEqual(["PUT /api/v1/secrets/LLM_GATEWAY"]);   // already bound: not bound a second time
    await new Promise((resolve) => setTimeout(resolve, 400));   // let the focus library finish with the closed dialog before the next one opens (see Executions.test.tsx)
    expect(sent[0]!.body).toMatchObject({ value: "new-token" });

    await userEvent.click(screen.getByRole("button", { name: "Add a key: local" }));
    dialog = await screen.findByRole("alertdialog", { name: "API key of local" });
    await userEvent.type(within(dialog).getByLabelText(/API key \(token\) of the service/), "first-token");
    await userEvent.click(within(dialog).getByRole("button", { name: "Save the key" }));
    await waitFor(() => expect(sent).toHaveLength(4));
    expect(sent.slice(1).map((s) => `${s.method} ${s.path}`)).toEqual([
      "PUT /api/v1/secrets/LLM_LOCAL", "PUT /api/v1/model-providers/local", "POST /api/v1/model-providers/local/credential-binding",
    ]);
    expect(sent[2]!.body).toEqual({ baseUrl: "https://ai.example/v1", credentialSecretName: "LLM_LOCAL", networkLocation: "on-prem", maxDataClassification: "internal", enabled: true });   // nothing else of the provider changes
    expect(document.body.innerHTML).not.toContain("first-token");
  });
});

describe("adding an AI model in one go", () => {
  const routes = (state: { rules: object[]; providers: Record<string, unknown>[]; allowed: object[]; configured: object[]; bound: boolean }) => ({
    "GET /api/v1/me": me(admin),
    "GET /bff/antiforgery": ok({ headerName: "X-XSRF-TOKEN", requestToken: "af" }),
    "GET /api/v1/projects": ok([{ key: "stock", name: "Stock", teamKey: "t", dataClassification: "internal", status: "active", environments: [], etag: "x" }]),
    "GET /api/v1/model-providers": () => Response.json(state.providers),
    "GET /api/v1/allowed-models/all": () => Response.json(state.allowed),
    "GET /api/v1/network-rules": () => Response.json(state.rules),
    "POST /api/v1/network-rules": async (r: Request) => { state.rules.push({ id: "n1", ...((await r.json()) as object) }); return Response.json({}, { status: 201 }); },
    "PUT /api/v1/secrets/LLM_AIGATEWAY": ok({}),
    "POST /api/v1/model-providers": async (r: Request) => { state.providers.push({ enabled: true, ...((await r.json()) as object) }); return Response.json({}, { status: 201 }); },
    "GET /api/v1/model-providers/aigateway/credential-binding": () => Response.json(state.bound ? [{ secretName: "LLM_AIGATEWAY", boundHost: "h", boundByUserId: "u", boundUtc: "2026-12-20T10:00:00Z", invalidatedUtc: null }] : []),
    "POST /api/v1/model-providers/aigateway/credential-binding": () => { state.bound = true; return Response.json({}, { status: 201 }); },
    "POST /api/v1/model-providers/aigateway/models": async (r: Request) => {
      const model = { id: "am1", providerKey: "aigateway", modelId: ((await r.json()) as { modelId: string }).modelId, enabled: true, networkLocation: "on-prem", maxDataClassification: "internal" };
      state.allowed.push(model);
      return Response.json(model, { status: 201 });
    },
    "GET /api/v1/projects/stock/model-configurations": () => Response.json(state.configured),
    "POST /api/v1/projects/stock/model-configurations": async (r: Request) => {
      const body = (await r.json()) as { key: string; allowedModelId: string; parameters: object };
      state.configured.push({ key: body.key, status: "active", currentVersion: 1, versions: [{ version: 1, allowedModelId: body.allowedModelId, parameters: body.parameters }] });
      return Response.json({}, { status: 201 });
    },
    "POST /api/v1/projects/stock/model-configurations/qwen3-27b/versions": ok({}),
  });

  it("takes the service's address, its token and the model's name, and does the four things in order", async () => {
    const state = { rules: [] as object[], providers: [] as Record<string, unknown>[], allowed: [] as object[], configured: [] as object[], bound: false };
    const { client, sent } = fakeApi(routes(state));
    show(client, "/admin/providers");
    const form = await screen.findByRole("form", { name: "Add an AI model" });
    // The address as it was given, with what a library would add at its end.
    await userEvent.type(within(form).getByRole("textbox", { name: /Address of the AI service/ }), "https://aigateway.example.internal/chat/completions");
    await userEvent.type(within(form).getByRole("textbox", { name: /Name of the model/ }), "Qwen3-27B");
    await userEvent.type(within(form).getByLabelText(/API key \(token\) of the service/), " s3cr3t ");
    await userEvent.selectOptions(await within(form).findByRole("combobox", { name: /Add it to a project/ }), "stock");
    await userEvent.click(within(form).getByRole("button", { name: "Add the model" }));

    const steps = await within(form).findByRole("list", { name: "What is being done" });
    await waitFor(() => expect(within(steps).getAllByRole("listitem").map((li) => li.textContent)).toEqual([
      "Workers may reach aigateway.example.internal:443 — done",
      "The service is registered as aigateway, with its token — done",
      "The model Qwen3-27B is added — done",
      "The model is added to the project stock — done",
    ]));
    expect(sent.map((s) => `${s.method} ${s.path}`)).toEqual([
      "POST /api/v1/network-rules",
      "PUT /api/v1/secrets/LLM_AIGATEWAY",
      "POST /api/v1/model-providers",
      "POST /api/v1/model-providers/aigateway/credential-binding",
      "POST /api/v1/model-providers/aigateway/models",
      "POST /api/v1/projects/stock/model-configurations",
    ]);
    expect(sent[0]!.body).toEqual({ purpose: "llm", workerPool: null, hostPattern: "aigateway.example.internal", cidr: null, ports: "443", allowHttp: false });
    expect(sent[1]!.body).toMatchObject({ value: "s3cr3t" });                                   // spaces around a pasted token are not part of it
    expect(sent[2]!.body).toEqual({ key: "aigateway", type: "openai-compatible", baseUrl: "https://aigateway.example.internal", credentialSecretName: "LLM_AIGATEWAY", networkLocation: "on-prem", maxDataClassification: "internal" });
    expect(sent[4]!.body).toEqual({ modelId: "Qwen3-27B", capabilityOverrides: null, pricing: null });   // the model's name exactly as typed
    expect(sent[5]!.body).toEqual({ key: "qwen3-27b", allowedModelId: "am1", parameters: { temperature: 0 } });
    expect(within(form).getByRole("link", { name: "Tests" })).toHaveAttribute("href", "/projects/stock/tests");
    expect(within(form).getByLabelText(/API key \(token\) of the service/)).toHaveValue("");     // not kept in the page
    expect(document.body.innerHTML).not.toContain("s3cr3t");

    // Run again for the same model: nothing is made a second time.
    sent.length = 0;
    await userEvent.click(within(form).getByRole("button", { name: "Add the model" }));
    await waitFor(() => expect(within(steps).getAllByRole("listitem").map((li) => li.textContent!.split(" — ")[1])).toEqual(["was there already", "was there already", "was there already", "was there already"]));
    expect(sent).toHaveLength(0);
  });

  it("says which step failed and keeps what was done", async () => {
    const state = { rules: [] as object[], providers: [] as Record<string, unknown>[], allowed: [] as object[], configured: [] as object[], bound: false };
    const { client } = fakeApi({ ...routes(state),
      "POST /api/v1/model-providers/aigateway/models": () => Response.json({ type: "urn:mcp-sentinel:problem:invalid-model", title: "invalid-model", status: 400, detail: "The provider does not know this model." }, { status: 400 }),
    });
    show(client, "/admin/providers");
    const form = await screen.findByRole("form", { name: "Add an AI model" });
    expect(within(form).getByRole("button", { name: "Add the model" })).toBeDisabled();           // nothing to add yet
    await userEvent.type(within(form).getByRole("textbox", { name: /Address of the AI service/ }), "aigateway");
    expect(within(form).getByText(/This is not an address/)).toBeInTheDocument();
    await userEvent.clear(within(form).getByRole("textbox", { name: /Address of the AI service/ }));
    await userEvent.type(within(form).getByRole("textbox", { name: /Address of the AI service/ }), "https://aigateway.example.internal");
    await userEvent.type(within(form).getByRole("textbox", { name: /Name of the model/ }), "nope");
    await userEvent.click(within(form).getByRole("button", { name: "Add the model" }));
    expect(await within(form).findByText(/The provider does not know this model/)).toBeInTheDocument();
    expect(within(within(form).getByRole("list", { name: "What is being done" })).getAllByRole("listitem").map((li) => li.textContent!.split(" — ")[1])).toEqual(["done", "done", "failed"]);
    expect(state.providers).toHaveLength(1);
  });

  it("names a service given by number after its whole address, and does not speak of a token nobody gave", async () => {
    const state = { rules: [] as object[], providers: [] as Record<string, unknown>[], allowed: [] as object[], configured: [] as object[], bound: false };
    const { client, sent } = fakeApi({ ...routes(state),
      "POST /api/v1/model-providers/ai-127-0-0-1/models": () => Response.json({ id: "am2" }, { status: 201 }),
    });
    show(client, "/admin/providers");
    const form = await screen.findByRole("form", { name: "Add an AI model" });
    await userEvent.type(within(form).getByRole("textbox", { name: /Address of the AI service/ }), "http://127.0.0.1:11434/v1");
    await userEvent.type(within(form).getByRole("textbox", { name: /Name of the model/ }), "qwen3:8b");
    await userEvent.click(within(form).getByRole("button", { name: "Add the model" }));
    const steps = await within(form).findByRole("list", { name: "What is being done" });
    await waitFor(() => expect(within(steps).getAllByRole("listitem").map((li) => li.textContent)).toEqual([
      "Workers may reach 127.0.0.1:11434 — done",
      "The service is registered as ai-127-0-0-1 — done",          // "127" was the name, and "with its token" was said without one
      "The model qwen3:8b is added — done",
    ]));
    expect(sent.find((s) => s.method === "POST" && s.path === "/api/v1/model-providers")!.body).toMatchObject({ key: "ai-127-0-0-1", credentialSecretName: null });
    expect(sent.some((s) => s.path.includes("/secrets/") || s.path.includes("credential-binding"))).toBe(false);
  });

  it("reads an address the way people write it, and makes a key of a name", () => {
    expect(parseService(" http://127.0.0.1:11434/v1/ ")).toEqual({ baseUrl: "http://127.0.0.1:11434/v1", host: "127.0.0.1", port: "11434", http: true, ip: true });
    expect(parseService("https://ai.example/CHAT/COMPLETIONS/")).toMatchObject({ baseUrl: "https://ai.example", port: "443", http: false, ip: false });
    expect([parseService("ai.example"), parseService("ftp://ai.example"), parseService("")]).toEqual([null, null, null]);
    expect([keyFrom("AI-Gateway_Dev", "x"), keyFrom("ai", "model-service"), keyFrom("Qwen 3:27b!", "model"), keyFrom("şğı", "model")]).toEqual(["ai-gateway_dev", "model-service", "qwen-3-27b", "model"]);
  });

  it("names a service after whose it is, not after a generic first part of its address", () => {
    const key = (url: string) => serviceKey(parseService(url)!);
    expect([key("https://api.minimax.io/v1"), key("https://aigateway.example.internal"), key("http://host.docker.internal:11434/v1"), key("https://llm.corp.internal/v1"),
      key("http://localhost:11434"), key("https://ai.example"), key("http://127.0.0.1:11434")])
      .toEqual(["minimax", "aigateway", "host", "corp", "localhost", "model-service", "ai-127-0-0-1"]);
  });

  it("moves a project's model setting to a model that was deleted and added again, and leaves one that still works", async () => {
    const posted: [string, unknown][] = [];
    const configured = (allowedModelId: string) => [{ key: "minimax-m4", status: "active", currentVersion: 1, versions: [{ version: 1, allowedModelId, parameters: { temperature: 1 } }] }];
    const fake = (models: object[], configurations: object[]) => ({
      GET: async (path: string) => ({ data: path.endsWith("/model-configurations") ? configurations : path.endsWith("/all") ? models : [], response: new Response() }),
      PUT: async () => ({ data: {}, response: new Response() }),
      POST: async (path: string, init: { body: unknown }) => { posted.push([path, init.body]); return { data: { id: "new" }, response: new Response() }; },
    });
    const answers = { service: parseService("https://api.minimax.io/v1")!, key: "minimax", token: "", model: "MiniMax-M4", location: "external", project: "stock" };

    await addModel(fake([], configured("deleted")) as never, answers, () => undefined);
    expect(posted.at(-1)).toEqual(["/api/v1/projects/{projectKey}/model-configurations/{key}/versions", { allowedModelId: "new", parameters: { temperature: 1 } }]);

    posted.length = 0;
    const other = { id: "other", providerKey: "gateway", modelId: "MiniMax-M4", enabled: true };
    await addModel(fake([other], configured("other")) as never, answers, () => undefined);
    expect(posted.map(([path]) => path)).not.toContain("/api/v1/projects/{projectKey}/model-configurations/{key}/versions");
  });

  it("allows a service given by its address, loopback included, as a range", async () => {
    const posted: unknown[] = [];
    const client = { GET: async () => ({ data: [], response: new Response() }), PUT: async () => ({ data: {}, response: new Response() }),
      POST: async (path: string, init: { body: unknown }) => { posted.push([path, init.body]); return { data: { id: "am9" }, response: new Response() }; } };
    await addModel(client as never, { service: parseService("http://127.0.0.1:11434/v1")!, key: "local", token: "", model: "qwen3:8b", location: "on-prem", project: "" }, () => undefined);
    expect(posted[0]).toEqual(["/api/v1/network-rules", { purpose: "llm", workerPool: null, hostPattern: null, cidr: "127.0.0.1/32", ports: "11434", allowHttp: true }]);
    expect(posted.map((p) => (p as [string])[0])).toEqual(["/api/v1/network-rules", "/api/v1/model-providers", "/api/v1/model-providers/{providerKey}/models"]);   // no token, no project: neither a secret nor a project's model
  });
});

describe("users", () => {
  it("explains where people come from and gives and takes platform roles", async () => {
    const { client, sent } = fakeApi({
      "GET /api/v1/me": me(admin),
      "GET /bff/antiforgery": ok({ headerName: "X-XSRF-TOKEN", requestToken: "af" }),
      "GET /api/v1/users": ok([{ id: "u7", displayName: "Ayşe", email: "ayse@example.com", status: "active", lastLoginUtc: null }]),
      "GET /api/v1/role-assignments": ok([{ id: "g1", role: "auditor", projectKey: null, userId: "u7", userName: "Ayşe", teamKey: null, grantedUtc: "2026-12-18T10:00:00Z" }]),
      "GET /api/v1/roles": ok([
        { key: "platform-admin", name: "Platform admin", scope: "global", permissions: [] },
        { key: "auditor", name: "Auditor", scope: "global", permissions: [] },
        { key: "viewer", name: "Viewer", scope: "project", permissions: [] },
      ]),
      "POST /api/v1/role-assignments": () => Response.json({}, { status: 201 }),
      "DELETE /api/v1/role-assignments/g1": () => new Response(null, { status: 204 }),
    });
    show(client, "/admin/users");
    expect(await screen.findByText(/People are not created here/)).toBeInTheDocument();
    const grant = await screen.findByRole("combobox", { name: "Give Ayşe a platform role" });
    expect(within(grant).queryByRole("option", { name: "Viewer" })).not.toBeInTheDocument();   // project roles belong to projects
    expect(within(grant).queryByRole("option", { name: "Auditor" })).not.toBeInTheDocument();  // she has it already
    await userEvent.selectOptions(grant, "platform-admin");
    await waitFor(() => expect(sent.some((s) => s.method === "POST")).toBe(true));
    expect(sent.find((s) => s.method === "POST")!.body).toEqual({ role: "platform-admin", userId: "u7", teamKey: null });
    await userEvent.click(screen.getByRole("button", { name: "Remove Auditor from Ayşe" }));
    expect(sent.some((s) => s.method === "DELETE")).toBe(false);   // asks first
    await userEvent.click(within(await screen.findByRole("alertdialog", { name: "Remove Auditor from Ayşe" })).getByRole("button", { name: "Remove" }));
    await waitFor(() => expect(sent.some((s) => s.method === "DELETE" && s.path.endsWith("/g1"))).toBe(true));
  });
});

describe("users: search and disabling", () => {
  it("searches people on the Api and asks before disabling someone", async () => {
    const people = [
      { id: "u7", displayName: "Ayşe", email: "ayse@example.com", status: "active", lastLoginUtc: null },
      { id: "u8", displayName: "Burak", email: "burak@example.com", status: "disabled", lastLoginUtc: null },
    ];
    const searches: (string | null)[] = [];
    const { client, sent } = fakeApi({
      "GET /api/v1/me": me(admin),
      "GET /bff/antiforgery": ok({ headerName: "X-XSRF-TOKEN", requestToken: "af" }),
      "GET /api/v1/users": (request) => {
        const q = new URL(request.url).searchParams.get("search");
        searches.push(q);
        return Response.json(q ? people.filter((p) => p.displayName.toLowerCase().includes(q.toLowerCase())) : people);
      },
      "GET /api/v1/role-assignments": ok([]),
      "GET /api/v1/roles": ok([]),
      "POST /api/v1/users/u7/disable": ok({}),
      "POST /api/v1/users/u8/enable": ok({}),
    });
    show(client, "/admin/users");
    const table = await screen.findByRole("table", { name: "Users" });
    expect(within(table).getByText("Burak")).toBeInTheDocument();
    expect(within(within(table).getByRole("row", { name: /Burak/ })).getByText("disabled")).toBeInTheDocument();

    await userEvent.type(screen.getByRole("searchbox", { name: "Search by name or e-mail" }), "ay");
    await waitFor(() => expect(within(screen.getByRole("table", { name: "Users" })).queryByText("Burak")).not.toBeInTheDocument());
    expect(searches.at(-1)).toBe("ay");   // found by the Api, not only among the loaded rows
    expect(within(screen.getByRole("table", { name: "Users" })).getByText("Ayşe")).toBeInTheDocument();

    // Disabling ends sessions and tokens: it asks first. Enabling is immediate.
    await userEvent.click(screen.getByRole("button", { name: "Disable Ayşe" }));
    expect(sent.some((s) => s.path.endsWith("/disable"))).toBe(false);
    await userEvent.click(within(await screen.findByRole("alertdialog", { name: "Disable Ayşe?" })).getByRole("button", { name: "Disable" }));
    await waitFor(() => expect(sent.some((s) => s.method === "POST" && s.path === "/api/v1/users/u7/disable")).toBe(true));

    await userEvent.clear(screen.getByRole("searchbox", { name: "Search by name or e-mail" }));
    await userEvent.click(await screen.findByRole("button", { name: "Enable Burak" }));
    await waitFor(() => expect(sent.some((s) => s.method === "POST" && s.path === "/api/v1/users/u8/enable")).toBe(true));
  });
});

describe("audit log", () => {
  const event = (sequence: number, action: string) => ({
    sequence, occurredUtc: "2026-12-18T10:00:00Z", actorType: "user", actorId: "u1", actorDisplay: "Alice", onBehalfOfUserId: null, action,
    entityType: action.split(".")[0], entityId: "x", projectKey: "pilot", outcome: "success", correlationId: null, sourceAddress: "10.0.0.1",
    changes: { name: "Acme pilot" }, hash: "h",
  });

  it("filters, pages back and describes each record in words", async () => {
    const queries: URLSearchParams[] = [];
    const { client } = fakeApi({
      "GET /api/v1/me": me(admin),
      "GET /bff/antiforgery": ok({ headerName: "X-XSRF-TOKEN", requestToken: "af" }),
      "GET /api/v1/projects": ok([{ key: "pilot", name: "Acme pilot", teamKey: "t", dataClassification: "internal", status: "active", environments: [], etag: '"p"' }]),
      "GET /api/v1/audit-events": (request) => {
        const q = new URL(request.url).searchParams;
        queries.push(q);
        return q.get("before")
          ? Response.json({ items: [event(1, "project.created")], nextBefore: null })
          : Response.json({ items: [event(3, "scenario.submitted"), event(2, "worker.drained")], nextBefore: 2 });
      },
    });
    show(client, "/admin/audit", "tr");
    expect(await screen.findByText("Test: onaya gönderildi")).toBeInTheDocument();
    expect(screen.getByText("Worker: boşaltıldı")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Daha eski kayıtları göster" }));
    expect(await screen.findByText("Proje: oluşturuldu")).toBeInTheDocument();
    expect(queries.at(-1)!.get("before")).toBe("2");
    expect(screen.queryByRole("button", { name: "Daha eski kayıtları göster" })).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "Göster #3" }));
    expect(screen.getByText(/"name": "Acme pilot"/)).toBeInTheDocument();

    const form = screen.getByRole("form", { name: "Denetim kaydını filtrele" });
    await userEvent.selectOptions(within(form).getByRole("combobox", { name: "Proje" }), "pilot");
    await userEvent.selectOptions(within(form).getByRole("combobox", { name: "Kayıt türü" }), "scenario");
    await userEvent.click(within(form).getByRole("button", { name: "Göster" }));
    await waitFor(() => expect(queries.at(-1)!.get("project")).toBe("pilot"));
    expect(queries.at(-1)!.get("entityType")).toBe("scenario");
    expect(queries.at(-1)!.get("before")).toBeNull();   // a new filter starts from the newest
  });

  it("opens filtered to the project the link came from", async () => {
    const queries: URLSearchParams[] = [];
    const { client } = fakeApi({
      "GET /api/v1/me": me(admin),
      "GET /api/v1/projects": ok([{ key: "pilot", name: "Acme pilot", teamKey: "t", dataClassification: "internal", status: "active", environments: [], etag: '"p"' }]),
      "GET /api/v1/audit-events": (request) => {
        queries.push(new URL(request.url).searchParams);
        return Response.json({ items: [event(5, "server.updated")], nextBefore: null });
      },
    });
    show(client, "/admin/audit?project=pilot");
    await userEvent.click(await screen.findByRole("button", { name: "Show #5" }));
    expect(queries[0]!.get("project")).toBe("pilot");
    expect(screen.getByRole("combobox", { name: "Project" })).toHaveValue("pilot");
    expect(screen.getByText("server.updated", { selector: "dd span" })).toBeInTheDocument();   // the raw action, in monospace
    expect(screen.getByText("h", { selector: "dd span" })).toBeInTheDocument();   // the event's hash
    expect(screen.queryByRole("button", { name: "Show older records" })).not.toBeInTheDocument();
  });
});
