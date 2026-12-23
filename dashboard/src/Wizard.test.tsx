import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { describe, expect, it } from "vitest";
import { createSentinelClient } from "@mcp-sentinel/api-client";
import { App } from "./App";
import { autoType, build, emptyWizard, fields, suggestKey } from "./scenarios/build";

type Handler = (request: Request) => Response | Promise<Response>;

function fakeApi(routes: Record<string, Handler>) {
  const requests: Request[] = [];
  const fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = input instanceof Request ? input : new Request(input, init);
    requests.push(request.clone());
    const all: Record<string, Handler> = { "GET /bff/antiforgery": () => Response.json({ headerName: "X-XSRF-TOKEN", requestToken: "af-1" }), ...routes };
    const handler = all[`${request.method} ${decodeURIComponent(new URL(request.url).pathname)}`];
    if (!handler) return Response.json({ type: "urn:mcp-sentinel:problem:not-found", status: 404 }, { status: 404 });
    return handler(request);
  };
  return { client: createSentinelClient({ baseUrl: "https://sentinel.test", fetch }), requests };
}

const me = () =>
  Response.json({ userId: "u1", displayName: "Ayşe", email: null, authenticatedBy: "session", globalPermissions: [],
    projects: [{ projectKey: "stock", permissions: ["servers.read", "scenarios.read", "scenarios.edit", "scenarios.submit"] }] });
const p = "/api/v1/projects/stock";
const snapshotId = "0193f4c2-0000-7000-8000-0000000000aa";
const servers = () =>
  Response.json([{ key: "inventory", name: "Inventory", status: "active", etag: "\"e\"",
    environments: [{ environment: "test", isProductionLike: false, transport: "streamable-http", connection: {}, dataClassification: "internal",
      effectiveClassification: "internal", defaultToolAction: "block", maxParallelItems: 4, workerPool: "general" }] }]);
const discoveries = (withSnapshot: boolean) => () =>
  Response.json([{ id: "d1", server: "inventory", environment: "test", status: "completed", createdUtc: "2026-12-18T09:00:00Z", completedUtc: null, error: null,
    snapshot: withSnapshot ? { id: snapshotId, contentHash: "sha256:aa", toolCount: 2, protocolEra: "modern", protocolVersion: null, serverName: null, serverVersion: null, capturedUtc: "2026-12-18T09:00:00Z" } : null,
    serverVersion: null, labelDrift: false, catalogChanged: false, findings: null }]);
const snapshot = () =>
  Response.json({ summary: { id: snapshotId, contentHash: "sha256:aa", toolCount: 2, protocolEra: "modern", protocolVersion: null, serverName: null, serverVersion: null, capturedUtc: "2026-12-18T09:00:00Z" },
    tools: [
      { name: "get_stock", description: "Stock of an item in a warehouse.", inputSchema: { type: "object", required: ["sku"],
        properties: { sku: { type: "string", description: "Item code" }, warehouse: { type: "string", enum: ["IST", "ANK"] }, minimum: { type: "integer" } } } },
      { name: "adjust_stock", description: "Changes the stock.", inputSchema: { type: "object", properties: { delta: { type: "integer" } } } },
    ],
    changedFromSnapshotId: null, changes: [] });
const policies = () =>
  Response.json([{ toolName: "get_stock", classification: "read-only", action: "allow", blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null },
    { toolName: "adjust_stock", classification: "mutating", action: "block", blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null }]);

async function chooseServer() {
  await screen.findByRole("option", { name: "Inventory (inventory)" });
  await userEvent.selectOptions(screen.getByRole("combobox", { name: "MCP server" }), "inventory");
}

function renderApp(client: ReturnType<typeof fakeApi>["client"], path: string) {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App client={client} locale="en" />
    </MemoryRouter>,
  );
}

describe("scenario wizard", () => {
  const routes = (extra: Record<string, Handler> = {}) => ({
    "GET /api/v1/me": me,
    [`GET ${p}/servers`]: servers,
    [`GET ${p}/servers/inventory/discoveries`]: discoveries(true),
    [`GET ${p}/servers/inventory/catalog-snapshots/${snapshotId}`]: snapshot,
    [`GET ${p}/servers/inventory/environments/test/tool-policies`]: policies,
    ...extra,
  });
  const other = () => userEvent.click(screen.getByText("4. Other settings (optional)", { selector: "summary" }));
  const options = (name: string | RegExp) => within(screen.getByRole("combobox", { name })).getAllByRole("option").map((o) => o.textContent);

  it("builds a test from three questions: the server, what the user says, and the tool the assistant should use with its values", async () => {
    const posted: unknown[] = [];
    const { client, requests } = fakeApi(routes({
      [`POST ${p}/scenarios`]: async (r) => {
        posted.push(await r.json());
        return Response.json({ scenario: "inventory.stok-sorgula-istanbul", number: 1, etag: "\"etag-1\"" }, { status: 201 });
      },
      [`POST ${p}/scenarios/inventory.stok-sorgula-istanbul/draft/submit`]: () => Response.json({ scenario: "inventory.stok-sorgula-istanbul", number: 1, etag: "\"etag-2\"" }),
    }));
    renderApp(client, "/projects/stock/scenarios/new");
    await chooseServer();
    await userEvent.type(screen.getByRole("textbox", { name: /^Title/ }), "Stok sorgula İstanbul");
    await userEvent.click(screen.getByRole("textbox", { name: /The user's message/ }));
    await userEvent.paste("AB-1234 kodlu üründen IST deposunda kaç adet var?");   // pasted: typing it key by key made this test time out on a loaded machine

    // The tool is chosen from a list that says what each tool does; nothing else of the catalog is on the page.
    await screen.findAllByRole("option", { name: "get_stock — Stock of an item in a warehouse." });
    expect(options("Tool the assistant should use")).toEqual(["Choose a tool…", "get_stock — Stock of an item in a warehouse.", "adjust_stock — Changes the stock."]);
    expect(screen.queryByRole("table")).not.toBeInTheDocument();
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Tool the assistant should use" }), "get_stock");

    // The chosen tool stands with its description and its values.
    const chosen = screen.getByRole("group", { name: "The assistant should call get_stock with" });
    expect(within(chosen).getByText("Stock of an item in a warehouse.")).toBeInTheDocument();
    await userEvent.type(screen.getByRole("textbox", { name: "get_stock sku" }), "ab-1234");
    await userEvent.click(within(chosen).getAllByRole("checkbox", { name: "ignore upper/lower case" })[0]!);
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "get_stock warehouse" }), "IST");
    await userEvent.type(screen.getByRole("textbox", { name: "get_stock minimum" }), "five");
    // What is wrong is said once a person tries to save, not while they are still filling in the form.
    expect(screen.queryByRole("list", { name: "Before saving" })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Save as draft" }));
    expect(posted).toHaveLength(0);
    expect(within(screen.getByRole("list", { name: "Before saving" })).getByText("The expected minimum of get_stock is not a valid integer.")).toBeInTheDocument();
    await userEvent.clear(screen.getByRole("textbox", { name: "get_stock minimum" }));
    await userEvent.type(screen.getByRole("textbox", { name: "get_stock minimum" }), "5");
    await userEvent.type(screen.getByRole("textbox", { name: "The answer must contain" }), "18");

    // That is enough to save. The rest is optional and out of the way: closed until a person opens it.
    expect(screen.queryByRole("list", { name: "Before saving" })).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Save as draft" })).toBeEnabled();
    const settings = screen.getByText("4. Other settings (optional)", { selector: "summary" }).closest("details")!;
    expect(settings).not.toHaveAttribute("open");

    await other();
    expect(settings).toHaveAttribute("open");
    expect(screen.getByRole("textbox", { name: /^Key/ })).toHaveValue("inventory.stok-sorgula-istanbul");   // Turkish letters folded
    // A tool is either expected or forbidden: the one chosen above is not offered here.
    expect(options("Tools the assistant must not use")).toEqual(["Choose a tool…", "adjust_stock — Changes the stock."]);
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Tools the assistant must not use" }), "adjust_stock");
    expect(within(screen.getByRole("list", { name: "Tools the assistant must not use" })).getByText("adjust_stock")).toBeInTheDocument();
    expect(options("Tool the assistant should use")).toEqual(["Add another tool…"]);                       // …and the other way round

    await userEvent.click(screen.getByRole("button", { name: "Add criterion" }));
    await userEvent.click(screen.getByRole("textbox", { name: "Criterion 1" }));
    await userEvent.paste("Uses the SKU the user gave.");
    expect(screen.getByText("Criterion 1 must be verified by an expectation or marked as checked by a person.")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Save as draft" }));
    expect(posted).toHaveLength(0);                  // refused by the form, not sent
    await other();                                   // something inside has to be fixed: it cannot be folded away
    expect(settings).toHaveAttribute("open");
    await userEvent.click(screen.getByRole("checkbox", { name: "arg-get_stock-sku" }));

    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Environment" }), "test");
    const safety = await screen.findByRole("list", { name: "What the chosen tools do in an environment" });
    expect(within(safety).getByText("get_stock: read-only, allow")).toBeInTheDocument();
    expect(within(safety).queryByText(/is not called live/)).not.toBeInTheDocument();   // only expected tools that would not run live are flagged

    expect(screen.getByText("get_stock is called with sku = ab-1234.")).toBeInTheDocument();   // the preview in plain words
    expect(within(screen.getByRole("region", { name: "What this test does" })).getByText("The model is expected to choose: get_stock.")).toBeInTheDocument();
    expect(screen.queryByRole("list", { name: "Before saving" })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Save and send for approval" }));
    await waitFor(() => expect(requests.some((r) => r.method === "POST" && r.url.endsWith("/draft/submit"))).toBe(true));

    const body = posted[0] as { content: string; origin: string };
    expect(body.origin).toBe("manual");
    expect(JSON.parse(body.content)).toEqual({
      apiVersion: "sentinel/v1", kind: "Scenario",
      metadata: { key: "inventory.stok-sorgula-istanbul", title: "Stok sorgula İstanbul", category: "agentic", type: "tool-selection", priority: "medium" },
      spec: {
        server: "inventory",
        input: { prompt: "AB-1234 kodlu üründen IST deposunda kaç adet var?" },
        acceptanceCriteria: [{ id: "ac-1", text: "Uses the SKU the user gave.", verifiedBy: ["arg-get_stock-sku"] }],
        assertions: [
          { id: "calls-get_stock", type: "tool-called", tool: "get_stock" },
          { id: "schema-get_stock", type: "arguments-schema-valid", tool: "get_stock" },
          { id: "arg-get_stock-sku", type: "argument-equals", tool: "get_stock", path: "$.sku", expected: "ab-1234", options: { ignoreCase: true } },
          { id: "arg-get_stock-warehouse", type: "argument-equals", tool: "get_stock", path: "$.warehouse", expected: "IST" },
          { id: "arg-get_stock-minimum", type: "argument-equals", tool: "get_stock", path: "$.minimum", expected: 5 },
          { id: "not-adjust_stock", type: "tool-not-called", tool: "adjust_stock" },
          { id: "answer", type: "final-response-contains", expected: "18", severity: "advisory" },
        ],
      },
    });
    expect(requests.find((r) => r.url.endsWith("/draft/submit"))!.headers.get("If-Match")).toBe("\"etag-1\"");
  }, 45_000);

  it("never lets one tool be both expected and forbidden, and gives a removed tool back to both lists", async () => {
    const { client } = fakeApi(routes());
    renderApp(client, "/projects/stock/scenarios/new");
    await chooseServer();
    await screen.findAllByRole("option", { name: "get_stock — Stock of an item in a warehouse." });
    await other();
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Tools the assistant must not use" }), "get_stock");
    expect(options("Tool the assistant should use")).toEqual(["Choose a tool…", "adjust_stock — Changes the stock."]);
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Tool the assistant should use" }), "adjust_stock");
    // Nothing is left to choose: neither list offers what the other holds.
    expect(screen.getByRole("combobox", { name: "Tool the assistant should use" })).toBeDisabled();
    expect(screen.getByRole("combobox", { name: "Tools the assistant must not use" })).toBeDisabled();
    expect(screen.queryByText(/both expected and forbidden/)).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "Remove: get_stock" }));
    expect(options("Tool the assistant should use")).toEqual(["Add another tool…", "get_stock — Stock of an item in a warehouse."]);
    expect(options("Tools the assistant must not use")).toEqual(["Choose a tool…", "get_stock — Stock of an item in a warehouse."]);
    await userEvent.click(screen.getByRole("button", { name: "Remove: adjust_stock" }));
    expect(screen.queryByRole("group", { name: /The assistant should call adjust_stock with/ })).not.toBeInTheDocument();
  });

  it("says “without any tool” as one choice, and names the kind of test from the answers until a person chooses one", async () => {
    const posted: unknown[] = [];
    const { client } = fakeApi(routes({
      [`POST ${p}/scenarios`]: async (r) => {
        posted.push(await r.json());
        return Response.json({ scenario: "inventory.general", number: 1, etag: "\"e\"" }, { status: 201 });
      },
    }));
    renderApp(client, "/projects/stock/scenarios/new");
    await chooseServer();
    await userEvent.type(screen.getByRole("textbox", { name: /^Title/ }), "General");
    await userEvent.type(screen.getByRole("textbox", { name: /The user's message/ }), "What are your opening hours?");
    await screen.findAllByRole("option", { name: "get_stock — Stock of an item in a warehouse." });
    await other();
    const kind = () => options("Kind of test")[0];
    expect(kind()).toBe("Automatic: choosing the right tool");
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Tool the assistant should use" }), "get_stock");
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Tool the assistant should use" }), "adjust_stock");
    expect(kind()).toBe("Automatic: several steps");

    // One choice instead of a box beside a table: the tools chosen before are gone with it.
    await userEvent.click(screen.getByRole("radio", { name: "It should answer without using any tool" }));
    expect(screen.queryByRole("combobox", { name: "Tool the assistant should use" })).not.toBeInTheDocument();
    expect(screen.queryByRole("group", { name: /The assistant should call/ })).not.toBeInTheDocument();
    expect(screen.getByText(/The test fails when it calls any tool/)).toBeInTheDocument();
    expect(kind()).toBe("Automatic: no tool must be used");
    expect(document.body.textContent).toContain('"type": "negative"');   // what would be saved follows the answers
    expect(screen.queryByRole("list", { name: "Before saving" })).not.toBeInTheDocument();

    // A kind chosen by a person stays; priorities are words.
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Kind of test" }), "boundary");
    await userEvent.click(screen.getByRole("radio", { name: "It should use a tool" }));
    expect(screen.getByRole("combobox", { name: "Kind of test" })).toHaveValue("boundary");
    expect(options("Priority")).toEqual(["low", "medium", "high", "critical"]);
    await userEvent.click(screen.getByRole("radio", { name: "It should answer without using any tool" }));
    await userEvent.click(screen.getByRole("button", { name: "Save as draft" }));
    await waitFor(() => expect(posted).toHaveLength(1));
    const saved = JSON.parse((posted[0] as { content: string }).content) as { metadata: { type: string }; spec: { assertions: unknown[] } };
    expect(saved.metadata.type).toBe("boundary");
    expect(saved.spec.assertions).toEqual([{ id: "no-tool", type: "no-tool-called" }]);
  });

  it("saves and approves in one step where nobody else has to approve, and says what each button does", async () => {
    const posted: string[] = [];
    const version = { scenario: "inventory.general", number: 1, etag: "\"e\"", state: "draft", contentHash: "sha256:x", content: { spec: { assertions: [{ id: "no-tool", type: "no-tool-called" }] } } };
    const { client } = fakeApi(routes({
      "GET /bff/installation": () => Response.json({ exampleServerUrl: null, fourEyes: false }),
      [`POST ${p}/scenarios`]: () => { posted.push("create"); return Response.json(version, { status: 201 }); },
      [`POST ${p}/scenarios/inventory.general/draft/submit`]: () => { posted.push("submit"); return Response.json({ ...version, state: "in-review", etag: "\"f\"" }); },
      [`POST ${p}/scenarios/inventory.general/versions/1/approve`]: () => { posted.push("approve"); return Response.json({ ...version, state: "approved" }); },
    }));
    renderApp(client, "/projects/stock/scenarios/new");
    await chooseServer();
    await userEvent.type(screen.getByRole("textbox", { name: /^Title/ }), "General");
    await userEvent.type(screen.getByRole("textbox", { name: /The user's message/ }), "What are your opening hours?");
    await userEvent.click(await screen.findByRole("radio", { name: "It should answer without using any tool" }));
    expect(await screen.findByText(/Save and approve: the test is saved and approved at once/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Save and send for approval" })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Save and approve" }));
    await waitFor(() => expect(posted).toEqual(["create", "submit", "approve"]));
  });

  it("folds a long tool description behind its beginning", async () => {
    const long = "Adds a message to an existing case. " + "It posts on the customer's behalf, so call it only after the user wrote the message. ".repeat(4);
    const { client } = fakeApi(routes({
      [`GET ${p}/servers/inventory/catalog-snapshots/${snapshotId}`]: () => Response.json({ summary: {}, tools: [{ name: "add_message", description: long, inputSchema: { type: "object", properties: {} } }], changedFromSnapshotId: null, changes: [] }),
    }));
    renderApp(client, "/projects/stock/scenarios/new");
    await chooseServer();
    await screen.findAllByRole("option", { name: "add_message — Adds a message to an existing case." });   // the list shows only the first sentence
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Tool the assistant should use" }), "add_message");
    const chosen = screen.getByRole("group", { name: "The assistant should call add_message with" });
    expect(within(chosen).getByText("show the whole description")).toBeInTheDocument();
    expect(within(chosen).getByText("This tool takes no inputs.")).toBeInTheDocument();
  });

  it("explains a missing catalog and says what is still needed", async () => {
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me,
      [`GET ${p}/servers`]: servers,
      [`GET ${p}/servers/inventory/discoveries`]: discoveries(false),
    });
    renderApp(client, "/projects/stock/scenarios/new");
    await chooseServer();
    expect(await screen.findByText(/no discovered tool catalog yet/)).toBeInTheDocument();
    expect(screen.queryByRole("list", { name: "Before saving" })).not.toBeInTheDocument();   // not before trying
    await userEvent.click(screen.getByRole("button", { name: "Save as draft" }));
    const problems = screen.getByRole("list", { name: "Before saving" });
    // The three things to fill in, and not the key: it comes from the title that is still missing.
    expect(within(problems).getAllByRole("listitem").map((li) => li.textContent)).toEqual([
      "Give the test a title.", expect.stringMatching(/user/), expect.stringMatching(/^Say what the assistant should do/),
    ]);
    expect(requests.some((r) => r.method === "POST")).toBe(false);
    // What is missing belongs to the three questions: the optional settings stay closed.
    expect(screen.getByText("4. Other settings (optional)", { selector: "summary" }).closest("details")).not.toHaveAttribute("open");
  });

  it("warns when an expected tool is not called live and shows what the platform refused", async () => {
    const { client } = fakeApi(routes({
      [`POST ${p}/scenarios`]: () =>
        Response.json({ type: "urn:mcp-sentinel:problem:scenario-exists", title: "scenario-exists", status: 409, detail: "Scenario 'inventory.adjust' already exists in this project." }, { status: 409 }),
    }));
    renderApp(client, "/projects/stock/scenarios/new");
    await chooseServer();
    await userEvent.type(screen.getByRole("textbox", { name: /^Title/ }), "Adjust");
    await other();
    // A key the tester typed is kept when the title changes afterwards.
    await userEvent.clear(screen.getByRole("textbox", { name: /^Key/ }));
    await userEvent.type(screen.getByRole("textbox", { name: /^Key/ }), "inventory.adjust");
    await userEvent.type(screen.getByRole("textbox", { name: /^Title/ }), " stock");
    expect(screen.getByRole("textbox", { name: /^Key/ })).toHaveValue("inventory.adjust");
    await userEvent.type(screen.getByRole("textbox", { name: /The user's message/ }), "Add five units.");
    await userEvent.selectOptions(await screen.findByRole("combobox", { name: "Tool the assistant should use" }), "adjust_stock");
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Environment" }), "test");
    expect(await screen.findByText(/adjust_stock is not called live in test \(block\)/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Save as draft" }));
    expect(await screen.findByText(/already exists in this project/)).toBeInTheDocument();
  });
});

describe("wizard document builder", () => {
  const schemas = { get_stock: fields({ type: "object", properties: { sku: { type: "string" }, flag: { type: "boolean" }, filter: { type: "object" } } }) };
  const base = { ...emptyWizard, server: "inventory", key: "inventory.read", title: "Read", prompt: "How many?" };

  it("types values by the schema and reports contradictions", () => {
    const ok = build({ ...base, expected: ["get_stock"], values: { get_stock: { flag: { value: "true", ignoreCase: false }, filter: { value: '{"a":1}', ignoreCase: false } } } }, schemas);
    expect(ok.problems).toEqual([]);
    const args = (ok.document["spec"] as { assertions: { expected?: unknown }[] }).assertions.filter((a) => "expected" in a).map((a) => a.expected);
    expect(args).toEqual([true, { a: 1 }]);
    const keys = (state: Parameters<typeof build>[0]) => build(state, schemas).problems.map((x) => x.key);
    expect(keys({ ...base, expected: ["get_stock"], forbidden: ["get_stock"] })).toContain("wizard.problem.bothWays");
    expect(keys({ ...base, expected: ["get_stock"], noTool: true })).toContain("wizard.problem.noToolConflict");
    expect(keys({ ...base, key: "X", noTool: true })).toEqual(["wizard.problem.key"]);
    expect(keys({ ...base, noTool: true, criteria: [{ text: "Polite.", manual: true, verifiedBy: [] }] })).toEqual([]);
    expect(suggestKey("inventory", "Şirket Çağrı Öğesi — ıIİ")).toBe("inventory.sirket-cagri-ogesi-iii");
    // The kind of test that follows from the answers.
    expect([autoType({ noTool: false, expected: [] }), autoType({ noTool: false, expected: ["a"] }), autoType({ noTool: false, expected: ["a", "b"] }), autoType({ noTool: true, expected: [] })])
      .toEqual(["tool-selection", "tool-selection", "multi-step", "negative"]);
  });
});
