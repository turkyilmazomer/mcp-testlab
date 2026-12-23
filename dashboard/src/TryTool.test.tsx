import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { describe, expect, it } from "vitest";
import { createSentinelClient } from "@mcp-sentinel/api-client";
import { App } from "./App";
import { fields } from "./scenarios/build";
import { answerValues, argumentsOf, outcomeOf } from "./scenarios/tryTool";

type Handler = (request: Request) => Response | Promise<Response>;
const base = "/api/v1/projects/pilot";
const item = `${base}/executions/x1/items/tool-try/0/1`;
const everything = ["project.read", "servers.read", "results.read", "results.read-raw", "executions.run", "executions.run-live-mutating", "scenarios.edit"];
const schema = {
  type: "object", required: ["sku"],
  properties: {
    sku: { type: "string", description: "Stock code" }, limit: { type: "integer" }, exact: { type: "boolean" }, warehouse: { type: "string", enum: ["IST", "ESB"] },
    note: { anyOf: [{ type: "string" }, { type: "null" }] }, filter: { type: "object" },
  },
};

function show(options: { policy?: Record<string, unknown>; permissions?: string[]; outcome?: Record<string, unknown> | null; extra?: Record<string, Handler> } = {}) {
  const sent: { method: string; path: string; body: { [k: string]: unknown } }[] = [];
  let polls = 0;   // the answer is shown as soon as the call has a result, before the run itself is closed
  const routes: Record<string, Handler> = {
    "GET /api/v1/me": () => Response.json({ userId: "u1", displayName: "Ayşe", email: null, authenticatedBy: "session", globalPermissions: [], projects: [{ projectKey: "pilot", permissions: options.permissions ?? everything }] }),
    "GET /bff/antiforgery": () => Response.json({ headerName: "X-XSRF-TOKEN", requestToken: "af" }),
    [`GET ${base}`]: () => Response.json({ key: "pilot", name: "Pilot", teamKey: "t", dataClassification: "internal", status: "active", environments: [{ key: "dev", isProductionLike: false }], etag: '"p"' }),
    [`GET ${base}/servers`]: () => Response.json([{ key: "stock", name: "Stock", status: "active", etag: '"s"', environments: [{ environment: "dev", isProductionLike: false, transport: "streamable-http",
      connection: { url: "https://stock.example/mcp" }, dataClassification: "internal", effectiveClassification: "internal", defaultToolAction: "block", maxParallelItems: 4, endpointHost: "stock.example", etag: '"e"', workerPool: "general" }] }]),
    [`GET ${base}/servers/stock/environments/dev/tool-policies`]: () => Response.json([{ toolName: "get_stock", classification: "read-only", action: "allow", blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null, suggestedClassification: null, ...options.policy }]),
    [`GET ${base}/servers/stock/discoveries`]: () => Response.json([{ id: "d1", server: "stock", environment: "dev", status: "completed", createdUtc: "2026-12-22T10:00:00Z", completedUtc: "2026-12-22T10:00:05Z", error: null, snapshot: { id: "s1", toolCount: 1 }, findings: null }]),
    [`GET ${base}/servers/stock/catalog-snapshots/s1`]: () => Response.json({ id: "s1", tools: [{ name: "get_stock", description: "Reads stock", inputSchema: schema }] }),
    [`POST ${base}/tool-tries`]: () => Response.json({ id: "x1", status: "pending" }, { status: 201 }),
    [`GET ${base}/executions/x1`]: () => Response.json({ id: "x1", status: "running", counters: { total: 1, completed: ++polls > 1 ? 1 : 0, passed: 0, failed: 0, errored: 0 } }),
    [`GET ${item}`]: () => Response.json({ item: { reason: null }, attempts: [], assertions: [], hasTrace: true }),
    [`GET ${item}/trace`]: () => Response.json({ trace: options.outcome === null ? { toolCalls: [], connectionError: "Connection refused" } : {
      toolCalls: [{ sequence: 1, toolName: "get_stock", origin: "step", decision: "live", arguments: { sku: "AB-1234" },
        outcome: options.outcome ?? { isError: false, text: ["{}"], structuredContent: { sku: "AB-1234", quantity: 18, owner: "[masked:email]", rows: [1] }, latency: "00:00:00.0420000" } }] } }),
    ...options.extra,
  };
  const fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = input instanceof Request ? input : new Request(input, init);
    const path = decodeURIComponent(new URL(request.url).pathname);
    if (request.method !== "GET") sent.push({ method: request.method, path, body: JSON.parse((await request.clone().text()) || "{}") });
    return routes[`${request.method} ${path}`]?.(request) ?? Response.json({ type: "urn:mcp-sentinel:problem:not-found", status: 404 }, { status: 404 });
  };
  render(
    <MemoryRouter initialEntries={["/projects/pilot/servers"]}>
      <App client={createSentinelClient({ baseUrl: "https://sentinel.test", fetch })} locale="en" />
    </MemoryRouter>,
  );
  return { sent, tries: () => sent.filter((r) => r.path.endsWith("/tool-tries")) };
}

const openPanel = async () => {
  await userEvent.click(await screen.findByRole("button", { name: "Try get_stock" }));
  return screen.findByRole("region", { name: "Try get_stock" });
};

describe("trying a tool", () => {
  it("sends the typed values as their types and shows what was sent, the answer and the time in the same place", async () => {
    const { tries } = show();
    const panel = await openPanel();
    // A missing value and one of the wrong type are said at the field, and nothing is sent.
    await userEvent.type(within(panel).getByRole("textbox", { name: /^limit/ }), "many");
    await userEvent.click(within(panel).getByRole("button", { name: "Call the tool" }));
    expect(within(panel).getByText("This value is required.")).toBeInTheDocument();
    expect(within(panel).getByText("This is not a valid integer.")).toBeInTheDocument();
    expect(tries()).toHaveLength(0);

    await userEvent.type(within(panel).getByRole("textbox", { name: /^sku/ }), "AB-1234");
    await userEvent.clear(within(panel).getByRole("textbox", { name: /^limit/ }));
    await userEvent.type(within(panel).getByRole("textbox", { name: /^limit/ }), "5");
    await userEvent.selectOptions(within(panel).getByRole("combobox", { name: /^exact/ }), "true");
    await userEvent.selectOptions(within(panel).getByRole("combobox", { name: /^warehouse/ }), "IST");
    await userEvent.type(within(panel).getByRole("textbox", { name: /^note/ }), "hello");
    await userEvent.click(within(panel).getByRole("textbox", { name: /^filter/ }));
    await userEvent.paste('{"active":true}');
    await userEvent.click(within(panel).getByRole("button", { name: "Call the tool" }));

    const result = await within(panel).findByRole("region", { name: "Result of trying get_stock" }, { timeout: 5000 });
    expect(tries()[0]!.body).toEqual({
      server: "stock", environment: "dev", tool: "get_stock", confirmed: false,
      arguments: { sku: "AB-1234", limit: 5, exact: true, warehouse: "IST", note: "hello", filter: { active: true } },
    });
    expect(within(result).getByText("The tool answered")).toBeInTheDocument();
    expect(within(result).getByText("took 42 ms")).toBeInTheDocument();
    expect(within(result).getByLabelText("Answer")).toHaveTextContent('"quantity": 18');
    expect(within(result).getByLabelText("Sent values")).toHaveTextContent("AB-1234");
  });

  it("turns the call into a draft test whose expectations the person chose, with a key of its own", async () => {
    let first = true;
    const { sent } = show({
      extra: {
        [`POST ${base}/scenarios`]: () => {
          if (first) {
            first = false;
            return Response.json({ type: "urn:mcp-sentinel:problem:scenario-exists", status: 409, detail: "exists" }, { status: 409 });
          }
          return Response.json({ scenario: "stock.get-stock-ab-1234-2" }, { status: 201 });
        },
      },
    });
    const panel = await openPanel();
    await userEvent.type(within(panel).getByRole("textbox", { name: /^sku/ }), "AB-1234");
    await userEvent.click(within(panel).getByRole("button", { name: "Call the tool" }));
    await userEvent.click(await within(panel).findByRole("button", { name: "Turn into a test" }, { timeout: 5000 }));
    const form = within(panel).getByRole("form", { name: "Turn into a test" });
    expect(within(form).getByRole("checkbox", { name: "quantity is 18" })).not.toBeChecked();   // nothing about the answer is expected on its own
    expect(within(form).queryByRole("checkbox", { name: /owner/ })).toBeNull();   // a hidden value cannot be expected
    await userEvent.click(within(form).getByRole("checkbox", { name: "quantity is 18" }));
    await userEvent.click(within(form).getByRole("button", { name: "Save the draft" }));
    expect(await within(panel).findByRole("link", { name: "Open the test" })).toHaveAttribute("href", "/projects/pilot/scenarios/stock.get-stock-ab-1234-2");
    // Where it went is said in the words of the menu, with a link that opens the list on it.
    expect(panel).toHaveTextContent("Saved as a draft under Tests → Stock → Tool tests, named “get_stock: AB-1234”.");
    expect(within(panel).getByRole("link", { name: "Show it in the list" })).toHaveAttribute("href", "/projects/pilot/tests?server=stock&test=stock.get-stock-ab-1234-2");
    const saved = sent.filter((r) => r.path.endsWith("/scenarios")).map((r) => JSON.parse(r.body.content as string));
    expect(saved.map((d) => d.metadata.key)).toEqual(["stock.get-stock-ab-1234", "stock.get-stock-ab-1234-2"]);
    expect(saved[1].spec).toEqual({
      server: "stock",
      steps: [{ id: "call", call: "get_stock", arguments: { sku: "AB-1234" }, assertions: [
        { id: "answers", type: "execution-succeeded" }, { id: "value-quantity", type: "result-equals", path: "$.structuredContent.quantity", expected: 18 }] }],
    });
  });

  it("asks with the values before calling a tool that is not marked read-only", async () => {
    const { tries } = show({ policy: { classification: "mutating" } });
    const panel = await openPanel();
    await userEvent.type(within(panel).getByRole("textbox", { name: /^sku/ }), "AB-1234");
    await new Promise((resolve) => setTimeout(resolve, 400));   // let the focus library finish first, or it can leave the dialog aria-hidden in jsdom (see Executions.test.tsx)
    await userEvent.click(within(panel).getByRole("button", { name: "Call the tool" }));
    let dialog = await screen.findByRole("alertdialog", { name: "Call get_stock?" });
    expect(dialog).toHaveTextContent("changes data");
    expect(within(dialog).getByLabelText("Values to send")).toHaveTextContent('"sku": "AB-1234"');
    await userEvent.click(within(dialog).getByRole("button", { name: "Cancel" }));
    expect(tries()).toHaveLength(0);
    await waitFor(() => expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument());
    await new Promise((resolve) => setTimeout(resolve, 400));   // let the focus library finish first, or it can leave the dialog aria-hidden in jsdom (see Executions.test.tsx)
    await userEvent.click(within(panel).getByRole("button", { name: "Call the tool" }));
    dialog = await screen.findByRole("alertdialog", { name: "Call get_stock?" });
    await userEvent.click(within(dialog).getByRole("button", { name: "Yes, call it" }));
    await waitFor(() => expect(tries()).toHaveLength(1));
    expect(tries()[0]!.body.confirmed).toBe(true);
  });

  it("does not offer the call for a blocked or imitated tool, or without the permission for changes", async () => {
    show({ policy: { action: "block" } });
    let panel = await openPanel();
    expect(panel).toHaveTextContent("This tool is blocked");
    expect(within(panel).queryByRole("button", { name: "Call the tool" })).toBeNull();
    document.body.innerHTML = "";
    show({ policy: { classification: "destructive" }, permissions: everything.filter((p) => p !== "executions.run-live-mutating") });
    panel = await openPanel();
    expect(panel).toHaveTextContent("needs a separate permission");
    expect(within(panel).queryByRole("button", { name: "Call the tool" })).toBeNull();
  });

  it("has no button for someone who may not read a tool's answers", async () => {
    show({ permissions: everything.filter((p) => p !== "results.read-raw") });
    await screen.findByText("Reads stock");
    expect(screen.queryByRole("button", { name: "Try get_stock" })).toBeNull();
  });

  it("says why when the server was not reached, and offers no test from it", async () => {
    show({ outcome: null });
    const panel = await openPanel();
    await userEvent.type(within(panel).getByRole("textbox", { name: /^sku/ }), "AB-1234");
    await userEvent.click(within(panel).getByRole("button", { name: "Call the tool" }));
    expect(await within(panel).findByText("The tool could not be called", undefined, { timeout: 5000 })).toBeInTheDocument();
    expect(within(panel).getByText("Connection refused")).toBeInTheDocument();
    expect(within(panel).queryByRole("button", { name: "Turn into a test" })).toBeNull();
  });
});

describe("values and outcomes", () => {
  it("reads an optional value as its type, keeps a text as typed and sends no empty field", () => {
    const list = fields({ properties: { a: { type: ["string", "null"] }, b: { anyOf: [{ type: "integer" }, { type: "null" }] }, c: { type: ["string", "integer"] }, d: { $ref: "#/x" }, n: { enum: [1, 2] } }, required: ["d"] });
    expect(list.map((f) => f.type)).toEqual(["string", "integer", "json", "json", "json"]);
    expect(argumentsOf(list, { a: " x ", b: "3", c: '"t"', n: "2" })).toEqual({ args: { a: " x ", b: 3, c: "t", n: 2 }, missing: ["d"], invalid: [] });
  });

  it("tells an answer, a refusal, a timeout and a call that never happened apart", () => {
    expect(outcomeOf({ decision: "live", outcome: { isError: false } })).toBe("answered");
    expect(outcomeOf({ decision: "live", outcome: { protocolErrorCode: -32602 } })).toBe("refused");
    expect(outcomeOf({ decision: "live", outcome: { isError: true, timedOut: true } })).toBe("timed-out");
    expect(outcomeOf({ decision: "blocked", outcome: { isError: true } })).toBe("not-called");
    expect(outcomeOf(undefined)).toBe("not-called");
    expect(answerValues({ outcome: { structuredContent: { ok: true, "a-b": 1, mail: "[masked:email]", list: [] } } })).toEqual([["ok", true]]);
  });
});
