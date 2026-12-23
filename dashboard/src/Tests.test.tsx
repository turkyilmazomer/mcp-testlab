import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { afterEach, describe, expect, it } from "vitest";
import { createSentinelClient } from "@mcp-sentinel/api-client";
import { App } from "./App";
import { checkRun } from "./pages/runCheck";

type Handler = (request: Request) => Response | Promise<Response>;

function fakeApi(routes: Record<string, Handler>) {
  const sent: { method: string; path: string; body: unknown }[] = [];
  const fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = input instanceof Request ? input : new Request(input, init);
    const path = decodeURIComponent(new URL(request.url).pathname);
    if (request.method !== "GET") {
      const text = await request.clone().text();
      sent.push({ method: request.method, path, body: text ? JSON.parse(text) : null });
    }
    const handler = routes[`${request.method} ${path}`];
    if (!handler) return Response.json({ type: "urn:mcp-sentinel:problem:not-found", status: 404 }, { status: 404 });
    return handler(request);
  };
  return { client: createSentinelClient({ baseUrl: "https://sentinel.test", fetch }), sent };
}

const base = "/api/v1/projects/pilot";
const permissions = ["project.read", "servers.read", "scenarios.read", "scenarios.generate", "executions.run", "results.read"];
const scenario = (key: string, title: string, category: string, approvedVersion: number | null = null) => ({
  key, title, server: "pay", category, type: "tool-selection", priority: "medium", status: "active", label: "", currentVersion: 1, currentState: "draft",
  currentOrigin: "generated", approvedVersion, tags: [],
});

function routes(extra: Record<string, Handler> = {}): Record<string, Handler> {
  return {
    "GET /api/v1/me": () => Response.json({ userId: "u1", displayName: "Ayşe", email: null, authenticatedBy: "session", globalPermissions: [], projects: [{ projectKey: "pilot", permissions }] }),
    "GET /bff/antiforgery": () => Response.json({ headerName: "X-XSRF-TOKEN", requestToken: "af" }),
    [`GET ${base}`]: () => Response.json({ key: "pilot", name: "Pilot", teamKey: "t", dataClassification: "internal", status: "active", environments: [{ key: "dev", isProductionLike: false }], etag: '"p"' }),
    [`GET ${base}/servers`]: () => Response.json([{ key: "pay", name: "Payments MCP", status: "active", environments: [{ environment: "dev", isProductionLike: false, transport: "streamable-http", connection: { url: "https://payments.example/mcp" },
      dataClassification: "internal", effectiveClassification: "internal", defaultToolAction: "block", maxParallelItems: 4, endpointHost: "payments.example", etag: '"e"', workerPool: "dev" }], etag: '"s"' }]),
    [`GET ${base}/model-configurations`]: () => Response.json([{ key: "claude", status: "active", currentVersion: 1, versions: [] }]),
    [`GET ${base}/executions`]: () => Response.json({ items: [{ id: "r1", kind: "regular", status: "completed", server: "pay", environment: "dev",
      counters: { total: 3, completed: 3, passed: 2, failed: 1, errored: 0 }, createdUtc: "2026-12-19T10:00:00Z", verdict: "failed" }], nextBefore: null }),
    ...extra,
  };
}

const show = (client: ReturnType<typeof fakeApi>["client"], path = "/projects/pilot/tests") =>
  render(<MemoryRouter initialEntries={[path]}><App client={client} locale="en" /></MemoryRouter>);

// The page remembers a test writing per server across reloads: one test's must not leak into the next.
afterEach(() => globalThis.localStorage.clear());

describe("tests page", () => {
  it("opens on a test just saved elsewhere: its server, its tab, first in the list; and next time on that server", async () => {
    const server = (key: string, name: string) => ({ key, name, status: "active", etag: '"s"', environments: [{ environment: "dev", isProductionLike: false, transport: "streamable-http", connection: { url: "https://x.example/mcp" },
      dataClassification: "internal", effectiveClassification: "internal", defaultToolAction: "allow", maxParallelItems: 4, endpointHost: "x.example", etag: '"e"', workerPool: "dev" }] });
    const { client } = fakeApi(routes({
      [`GET ${base}/servers`]: () => Response.json([server("gh", "GitHub"), server("pay", "Payments MCP")]),
      [`GET ${base}/scenarios`]: () => Response.json([{ ...scenario("gh.pr", "List pull requests", "agentic"), server: "gh" }, scenario("pay.search", "Search payments", "agentic"),
        scenario("pay.other", "Another tool test", "functional"), { ...scenario("pay.status", "payment-status: pay_1881", "functional"), type: "functional" }]),
    }));
    const { unmount } = show(client, "/projects/pilot/tests?server=pay&test=pay.status");
    const table = await screen.findByRole("table", { name: "Tool tests" });   // not the assistant tests, which are shown otherwise
    expect(within(table).getAllByRole("link").map((l) => l.textContent)).toEqual(["payment-status: pay_1881", "Another tool test"]);
    expect(within(table).getAllByRole("row")[1]).toHaveTextContent("just saved");
    expect(within(table).getAllByRole("row")[1]).toHaveTextContent("The tool's answer");   // the type a kept try has, in words
    expect(screen.getByRole("combobox", { name: "Server" })).toHaveValue("pay");
    unmount();
    // From the menu, without an address that names a server: the one last looked at, not the first by name.
    show(client);
    await waitFor(() => expect(screen.getByRole("combobox", { name: "Server" })).toHaveValue("pay"));
    expect(screen.queryByText("just saved")).toBeNull();
  });

  it("writes tests with the AI model from plain words, lists them and runs the chosen ones", async () => {
    let generated = false;
    let polls = 0;
    const generation = (status: string) => Response.json({ id: "g1", server: "pay", environment: "dev", status, scenarios: status === "completed" ? [{ scenario: "pay.search", currentVersion: 1, state: "draft", category: "agentic" }] : [],
      result: status === "completed" ? { draftsCreated: 1, draftsDiscarded: 1, generator: null, modelCalls: 1, repairRounds: 0, notes: [], discarded: ["duplicate", "gen.pay.x-2: duplicate of gen.pay.x"] } : null, error: null });
    const { client, sent } = fakeApi(routes({
      [`GET ${base}/scenarios`]: () => Response.json(generated ? [scenario("pay.search", "Search payments June–July", "agentic"), scenario("pay.disputes", "Dispute list", "functional", 1)] : []),
      [`POST ${base}/generation-requests`]: () => generation("pending"),
      [`GET ${base}/generation-requests/g1`]: () => { if (++polls >= 2) { generated = true; return generation("completed"); } return generation("running"); },
      [`GET ${base}/scenarios/pay.search/versions/1`]: () => Response.json({ scenario: "pay.search", title: "Search payments June–July", content: { apiVersion: "sentinel/v1", kind: "Scenario", metadata: { key: "pay.search" }, spec: { assertions: [{ id: "picks", type: "tool-selected" }] } } }),
      [`GET ${base}/scenarios/pay.disputes/versions/1`]: () => Response.json({ scenario: "pay.disputes", title: "Dispute list", content: { apiVersion: "sentinel/v1", kind: "Scenario", metadata: { key: "pay.disputes" }, spec: { assertions: [{ id: "ok", type: "execution-succeeded" }] } } }),
      [`POST ${base}/executions`]: () => Response.json({ id: "r2" }, { status: 201 }),
    }));
    show(client);
    expect(await screen.findByText(/This server has no test yet/)).toBeInTheDocument();

    const form = screen.getByRole("form", { name: "Write tests with AI" });
    await userEvent.type(within(form).getByRole("textbox", { name: /What should be tested/ }), "Searching payments from June to July returns payments.");
    // Which kind is written is chosen and named, assistant tests first where there is a model.
    expect(within(form).getByRole("radio", { name: /^Assistant tests/ })).toBeChecked();
    await userEvent.click(within(form).getByRole("button", { name: "Write assistant tests" }));
    expect(await screen.findByText("Writing assistant tests…")).toBeInTheDocument();
    expect(await screen.findByText(/1 assistant test\(s\) written by the AI model/, {}, { timeout: 5000 })).toBeInTheDocument();
    expect(screen.getByText(/1 draft\(s\) were dropped/)).toBeInTheDocument();   // the test that already existed is not a failure
    expect(screen.getByText(/1 test\(s\) already existed and were not added again/)).toBeInTheDocument();
    expect(sent.find((s) => s.path.endsWith("/generation-requests"))!.body).toEqual({
      server: "pay", environment: "dev", tools: null, types: null, count: 5, model: "claude",
      requirements: "Searching payments from June to July returns payments.", deterministicOnly: false, assistantOnly: true,
      language: "en",   // the language the person works in: the drafts are written in it
    });

    // One tab per kind of test, with how many there are: the ones written from the person's sentences first, then the
    // ones the dashboard makes from the tools' parameters. Only one kind is shown at a time, and it says what it is.
    const assistant = await screen.findByRole("table", { name: "Assistant tests" });
    const tabs = screen.getByRole("tablist", { name: "Kinds of tests" });
    expect(within(tabs).getAllByRole("tab")).toHaveLength(2);
    expect(within(tabs).getByRole("tab", { name: "Assistant tests (1)" })).toHaveAttribute("aria-selected", "true");
    expect(within(tabs).getByRole("tab", { name: "Tool tests (1)" })).toHaveAttribute("aria-selected", "false");
    expect(within(assistant).getByRole("link", { name: "Search payments June–July" })).toBeInTheDocument();
    expect(screen.getByText(/A sentence a user would write is given to the AI model/)).toBeInTheDocument();
    expect(screen.queryByRole("table", { name: "Tool tests" })).not.toBeInTheDocument();
    expect(screen.getByText(/0 of 1 approved/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Tick all: Assistant tests" }));
    await userEvent.click(within(tabs).getByRole("tab", { name: "Tool tests (1)" }));
    const tool = screen.getByRole("table", { name: "Tool tests" });
    expect(within(tool).getByText("Approved")).toBeInTheDocument();
    expect(screen.queryByRole("table", { name: "Assistant tests" })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Tick all: Tool tests" }));
    await userEvent.click(screen.getByRole("button", { name: "Run (2)" }));
    await waitFor(() => expect(sent.some((s) => s.path.endsWith("/executions"))).toBe(true));
    expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument();   // every test has an expectation that counts: nothing to ask
    const run = sent.find((s) => s.path.endsWith("/executions"))!.body as { scenarios: string[]; models: string[]; server: string; environment: string; trials: number | null };
    expect(run.trials).toBeNull();   // each test runs as often as it says itself, not forced to once
    expect((run.server, run.environment)).toBe("dev");
    expect(run.models).toEqual(["claude"]);   // an assistant test is among them: it needs the model
    expect(run.scenarios.map((c) => JSON.parse(c).metadata.key)).toEqual(["pay.search", "pay.disputes"]);
  });

  it("shows a test where it is listed and approves it there in one step, on an installation one person uses", async () => {
    // "The AI writes the test cases; I look once and approve" — without opening a page for each test.
    const body = { apiVersion: "sentinel/v1", kind: "Scenario", metadata: { key: "pay.search", title: "Search payments June–July", category: "agentic", type: "tool-selection" },
      spec: { server: "pay", input: { prompt: "Find me a payment from June to July." }, assertions: [{ id: "picks", type: "tool-selected", tool: "search_payments", confirmed: false }] } };
    const person = { id: "u1", displayName: "Ayşe" };
    let current = { scenario: "pay.search", number: 1, state: "draft", origin: "generated", category: "agentic", type: "tool-selection", priority: "medium", title: "Search payments June–July",
      contentHash: "sha256:" + "a".repeat(64), content: body as object, basedOn: null, createdBy: person, lastEditedBy: person, editedByHuman: false, createdUtc: "2026-12-21T09:00:00Z",
      submittedUtc: null, decidedUtc: null, tags: [], toolRefs: [], reviews: [], decision: null, etag: '"v1"' };
    const calls: string[] = [];
    const { client } = fakeApi(routes({
      "GET /api/v1/me": () => Response.json({ userId: "u1", displayName: "Ayşe", email: null, authenticatedBy: "session", globalPermissions: [],
        projects: [{ projectKey: "pilot", permissions: [...permissions, "scenarios.edit", "scenarios.submit", "scenarios.approve"] }] }),
      "GET /bff/installation": () => Response.json({ exampleServerUrl: null, fourEyes: false }),
      [`GET ${base}/scenarios`]: () => Response.json([{ ...scenario("pay.search", "Search payments June–July", "agentic"), currentState: current.state, approvedVersion: current.state === "approved" ? 1 : null }]),
      [`GET ${base}/scenarios/pay.search/versions/1`]: () => Response.json(current),
      [`PUT ${base}/scenarios/pay.search/draft`]: async (r) => {
        calls.push("save");
        current = { ...current, content: JSON.parse(((await r.json()) as { content: string }).content), etag: '"v1-saved"' };
        return Response.json(current);
      },
      [`POST ${base}/scenarios/pay.search/draft/submit`]: () => { calls.push("submit"); current = { ...current, state: "in-review" }; return Response.json(current); },
      [`POST ${base}/scenarios/pay.search/versions/1/approve`]: () => { calls.push("approve"); current = { ...current, state: "approved" }; return Response.json(current); },
    }));
    show(client);
    await screen.findByRole("table", { name: "Assistant tests" });
    const table = screen.getByRole("table", { name: "Assistant tests" });
    expect(within(table).getByText("Draft")).toBeInTheDocument();
    expect(screen.queryByText("Find me a payment from June to July.")).not.toBeInTheDocument();   // closed until asked for
    // "Details" opens beside the list, not at the bottom of the page.
    await new Promise((resolve) => setTimeout(resolve, 400));   // let the focus library finish first, or it can leave the dialog aria-hidden (see Executions.test.tsx)
    await userEvent.click(within(table).getByRole("button", { name: "Details of Search payments June–July" }));
    const list = await screen.findByRole("dialog", { name: "Search payments June–July" });
    expect(await within(list).findByText("Find me a payment from June to July.")).toBeInTheDocument();
    expect(within(list).getByText(/Read the 1 expectation\(s\) of this draft/)).toBeInTheDocument();
    expect(within(list).getByRole("link", { name: "Open the test's page" })).toHaveAttribute("href", "/projects/pilot/scenarios/pay.search");

    await userEvent.click(within(list).getByRole("button", { name: "Approve" }));
    await waitFor(() => expect(calls).toEqual(["save", "submit", "approve"]));
    expect(await within(table).findByText("Approved")).toBeInTheDocument();                             // the list follows
    expect(await screen.findByText(/1 of 1 approved/)).toBeInTheDocument();
    // Approving took the button that had the focus with it; Escape still closes the details.
    (document.activeElement as HTMLElement | null)?.blur();
    await userEvent.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByText("Find me a payment from June to July.")).not.toBeInTheDocument());
  });

  it("where a second person is required, a listed test can be read and its expectations confirmed, not approved", async () => {
    const body = { apiVersion: "sentinel/v1", kind: "Scenario", metadata: { key: "pay.search", title: "Search payments June–July", category: "agentic", type: "tool-selection" },
      spec: { server: "pay", input: { prompt: "Find me a payment." }, assertions: [{ id: "picks", type: "tool-selected", tool: "search_payments", confirmed: false }] } };
    const person = { id: "u1", displayName: "Ayşe" };
    const { client } = fakeApi(routes({
      "GET /api/v1/me": () => Response.json({ userId: "u1", displayName: "Ayşe", email: null, authenticatedBy: "session", globalPermissions: [],
        projects: [{ projectKey: "pilot", permissions: [...permissions, "scenarios.edit", "scenarios.submit", "scenarios.approve"] }] }),
      [`GET ${base}/scenarios`]: () => Response.json([scenario("pay.search", "Search payments June–July", "agentic")]),
      [`GET ${base}/scenarios/pay.search/versions/1`]: () => Response.json({ scenario: "pay.search", number: 1, state: "draft", origin: "generated", title: "Search payments June–July", contentHash: "sha256:" + "a".repeat(64),
        content: body, basedOn: null, createdBy: person, lastEditedBy: person, reviews: [], decision: null, etag: '"v1"' }),
    }));
    show(client);
    await screen.findByRole("table", { name: "Assistant tests" });
    await userEvent.click(screen.getByRole("button", { name: "Details of Search payments June–July" }));
    const list = await screen.findByRole("dialog", { name: "Search payments June–July" });
    expect(await within(list).findByRole("button", { name: "Confirm all" })).toBeInTheDocument();
    expect(within(list).queryByRole("button", { name: "Approve" })).not.toBeInTheDocument();
  });

  it("is one page: the ways to a new test are on it, and a test's own page leads back to its server's tests", async () => {
    const { client } = fakeApi(routes({
      "GET /api/v1/me": () => Response.json({ userId: "u1", displayName: "Ayşe", email: null, authenticatedBy: "session", globalPermissions: [], projects: [{ projectKey: "pilot", permissions: [...permissions, "scenarios.edit"] }] }),
      [`GET ${base}/scenarios`]: () => Response.json([scenario("pay.search", "Search payments June–July", "agentic")]),
      [`GET ${base}/scenarios/pay.search`]: () => Response.json({ key: "pay.search", server: "pay", status: "active", label: "draft", deprecationReason: null, approvedVersion: null, versions: [] }),
    }));
    const view = show(client);
    expect(await screen.findByRole("link", { name: "Write by hand" })).toHaveAttribute("href", "/projects/pilot/scenarios/new?server=pay");
    // With tests on the page the writing form waits until it is asked for: the tests are what a person comes for.
    expect(screen.queryByRole("form", { name: "Write tests with AI" })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Write tests with AI" }));
    expect(screen.getByRole("form", { name: "Write tests with AI" })).toBeInTheDocument();
    expect(screen.queryByRole("navigation", { name: /^Pages of/ })).not.toBeInTheDocument();
    view.unmount();
    show(client, "/projects/pilot/scenarios/pay.search");
    expect(await within(await screen.findByRole("main")).findByRole("link", { name: "Tests" })).toHaveAttribute("href", "/projects/pilot/tests?server=pay");
    expect(within(screen.getByRole("navigation", { name: "Project sections" })).getByRole("link", { name: "Tests" })).toHaveAttribute("aria-current", "page");
  });

  it("says plainly when the model's drafts were dropped for tool names the server does not have", async () => {
    const done = Response.json({ id: "g2", server: "pay", environment: "dev", status: "completed", error: null,
      scenarios: [{ scenario: "gen.pay.search.boundary", currentVersion: 1, state: "draft", category: "functional" }, { scenario: "gen.pay.search.error-handling", currentVersion: 1, state: "draft", category: "functional" }],
      result: { draftsCreated: 2, draftsDiscarded: 1, generator: "ollama qwen3:8b", modelCalls: 3, repairRounds: 2, notes: [],
        discarded: ["model draft discarded after 2 repair round(s): unknown tool 'ödeme_arama'; unknown tool 'itiraz_aracı'; tool-selection needs exactly one expected tool",
          "gen.pay.list.boundary-2: duplicate of gen.pay.list.boundary"] } });
    const { client } = fakeApi(routes({
      [`GET ${base}/scenarios`]: () => Response.json([]),
      [`POST ${base}/generation-requests`]: () => Response.json({ id: "g2", server: "pay", environment: "dev", status: "pending", scenarios: [], result: null, error: null }),
      [`GET ${base}/generation-requests/g2`]: () => done.clone(),
    }));
    show(client);
    const form = await screen.findByRole("form", { name: "Write tests with AI" });
    await userEvent.click(within(form).getByRole("radio", { name: /^Both/ }));
    await userEvent.click(within(form).getByRole("button", { name: "Write both kinds" }));
    expect(await screen.findByText(/2 tool test\(s\) written from the tools' parameters/, {}, { timeout: 5000 })).toBeInTheDocument();
    expect(screen.getByText(/wrote no usable assistant test/)).toBeInTheDocument();
    expect(screen.getByText(/tool names this server does not have \(ödeme_arama, itiraz_aracı\)/)).toBeInTheDocument();
    expect(screen.getByText(/1 test\(s\) already existed and were not added again/)).toBeInTheDocument();
  });

  it("warns before a run that tools are blocked for tests in the chosen environment", async () => {
    const policy = (toolName: string, action: string) => ({ toolName, classification: "read-only", action, blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null, suggestedClassification: null });
    const { client } = fakeApi(routes({
      [`GET ${base}/scenarios`]: () => Response.json([]),
      [`GET ${base}/servers/pay/environments/dev/tool-policies`]: () => Response.json([policy("search_payments", "block"), policy("payment_status", "allow"), policy("disputes", "block")]),
    }));
    show(client);
    expect(await screen.findByText(/Tests may not call 2 of this server's tools here \(search_payments, disputes\)/)).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Allow tools" })).toHaveAttribute("href", "/projects/pilot/servers?server=pay");
  });

  it("lets you choose no model, and says when an approved test has a newer draft that is what runs", async () => {
    const { client, sent } = fakeApi(routes({
      [`GET ${base}/scenarios`]: () => Response.json([{ ...scenario("pay.disputes", "Dispute list", "functional", 1), currentVersion: 2, currentState: "draft" }]),
      [`POST ${base}/generation-requests`]: () => Response.json({ id: "g3", server: "pay", environment: "dev", status: "pending", scenarios: [], result: null, error: null }),
      [`GET ${base}/generation-requests/g3`]: () => Response.json({ id: "g3", server: "pay", environment: "dev", status: "completed", scenarios: [], error: null,
        result: { draftsCreated: 0, draftsDiscarded: 0, generator: null, modelCalls: 0, repairRounds: 0, notes: [], discarded: [] } }),
    }));
    show(client);
    const list = await screen.findByRole("table", { name: "Tool tests" });
    expect(within(list).getByText("Approved, with a newer draft (the draft runs)")).toBeInTheDocument();

    const model = screen.getByRole("combobox", { name: /AI model/ });
    await userEvent.selectOptions(model, "");
    expect(model).toHaveValue("");   // it used to jump back to the first model
    await userEvent.click(screen.getByRole("button", { name: "Write tests with AI" }));
    await userEvent.click(within(screen.getByRole("form", { name: "Write tests with AI" })).getByRole("button", { name: "Write tool tests" }));
    await waitFor(() => expect(sent.some((s) => s.path.endsWith("/generation-requests"))).toBe(true));
    expect(sent.find((s) => s.path.endsWith("/generation-requests"))!.body).toMatchObject({ model: null, deterministicOnly: true, assistantOnly: false });
  });

  it("writes tool tests without the model when those are chosen, and then shows their tab", async () => {
    let written = false;
    let polls = 0;
    const generation = (status: string) => Response.json({ id: "g4", server: "pay", environment: "dev", status, error: null, createdUtc: new Date().toISOString(),
      parameters: { tools: null, types: [], count: 5, deterministicOnly: true, assistantOnly: false },
      scenarios: status === "completed" ? [{ scenario: "pay.edge", currentVersion: 1, state: "draft", category: "functional" }] : [],
      result: status === "completed" ? { draftsCreated: 1, draftsDiscarded: 0, generator: null, modelCalls: 0, repairRounds: 0, notes: [], discarded: [] } : null });
    const { client, sent } = fakeApi(routes({
      [`GET ${base}/scenarios`]: () => Response.json([scenario("pay.search", "Search payments", "agentic"), ...(written ? [scenario("pay.edge", "Empty code", "functional")] : [])]),
      [`POST ${base}/generation-requests`]: () => generation("pending"),
      [`GET ${base}/generation-requests/g4`]: () => { written = ++polls >= 2; return generation(written ? "completed" : "running"); },
    }));
    show(client);
    await userEvent.click(await screen.findByRole("button", { name: "Write tests with AI" }));
    const form = screen.getByRole("form", { name: "Write tests with AI" });
    await userEvent.click(within(form).getByRole("radio", { name: /^Tool tests/ }));
    expect(within(form).queryByRole("textbox")).not.toBeInTheDocument();   // no model reads a sentence for these
    await userEvent.click(within(form).getByRole("button", { name: "Write tool tests" }));
    expect(await screen.findByText("Writing tool tests…")).toBeInTheDocument();
    expect(await screen.findByRole("table", { name: "Tool tests" }, { timeout: 5000 })).toBeInTheDocument();
    expect(sent.find((s) => s.path.endsWith("/generation-requests"))!.body).toMatchObject({ model: null, requirements: null, deterministicOnly: true, assistantOnly: false });
  });

  it("says that a server does not answer and lets none of its tests run", async () => {
    const { client } = fakeApi(routes({
      [`GET ${base}/servers`]: () => Response.json([{ key: "pay", name: "Payments MCP", status: "active", etag: '"s"', environments: [{ environment: "dev", isProductionLike: false, transport: "streamable-http",
        connection: { url: "https://payments.example/mcp" }, dataClassification: "internal", effectiveClassification: "internal", defaultToolAction: "allow", maxParallelItems: 4, endpointHost: "payments.example",
        etag: '"e"', workerPool: "dev", health: { status: "down", checkedUtc: new Date().toISOString(), sinceUtc: new Date(Date.now() - 180_000).toISOString(), error: "Connection refused" } }] }]),
      [`GET ${base}/scenarios`]: () => Response.json([scenario("pay.disputes", "Dispute list", "functional", 1)]),
    }));
    show(client);
    expect(await screen.findByText(/Payments MCP does not answer \(since 3 min/)).toBeInTheDocument();
    await userEvent.click(await screen.findByRole("checkbox", { name: /Dispute list/ }));
    expect(screen.getByRole("button", { name: "Run (1)" })).toBeDisabled();
  });

  it("lists the ticked tests by kind, and opens on the kind last looked at", async () => {
    const { client } = fakeApi(routes({
      [`GET ${base}/scenarios`]: () => Response.json([scenario("pay.a", "Asks for a payment", "agentic"), scenario("pay.b", "Asks for a fare", "agentic"), scenario("pay.c", "Empty code", "functional")]),
    }));
    const first = show(client);
    await userEvent.click(await screen.findByRole("button", { name: "Tick all: Assistant tests" }));
    await userEvent.click(screen.getByRole("tab", { name: "Tool tests (1)" }));
    await userEvent.click(screen.getByRole("button", { name: "Tick all: Tool tests" }));
    const picked = screen.getByRole("group", { name: "Ticked tests" });
    expect(within(picked).getByText("Assistant tests (2)")).toBeInTheDocument();
    expect(within(picked).getByText("Tool tests (1)")).toBeInTheDocument();
    await userEvent.click(within(picked).getByRole("button", { name: "Untick Asks for a fare" }));
    expect(within(picked).getByText("Assistant tests (1)")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Run (2)" })).toBeEnabled();
    first.unmount();
    // After a tool test was opened and approved, going back must not land on the assistant tests.
    show(client);
    expect(await screen.findByRole("table", { name: "Tool tests" })).toBeInTheDocument();
  });

  it("runs a test from its own page, and going back opens its kind", async () => {
    const person = { id: "u1", displayName: "Ayşe" };
    const content = { apiVersion: "sentinel/v1", kind: "Scenario", metadata: { key: "pay.edge", title: "Empty code", category: "functional", type: "boundary" }, spec: { server: "pay", assertions: [{ id: "ok", type: "execution-succeeded" }] } };
    const version = { scenario: "pay.edge", number: 1, state: "approved", origin: "generated", category: "functional", type: "boundary", priority: "medium", title: "Empty code",
      contentHash: "sha256:" + "a".repeat(64), content, basedOn: null, createdBy: person, lastEditedBy: person, editedByHuman: false, createdUtc: "2026-12-21T09:00:00Z",
      submittedUtc: null, decidedUtc: null, tags: [], toolRefs: [], reviews: [], decision: null, etag: '"v1"' };
    const { client, sent } = fakeApi(routes({
      [`GET ${base}/scenarios`]: () => Response.json([scenario("pay.search", "Search payments", "agentic"), scenario("pay.edge", "Empty code", "functional", 1)]),
      [`GET ${base}/scenarios/pay.edge`]: () => Response.json({ key: "pay.edge", server: "pay", status: "active", label: "approved", approvedVersion: 1, deprecationReason: null, versions: [version] }),
      [`GET ${base}/scenarios/pay.edge/versions/1`]: () => Response.json(version),
      [`POST ${base}/executions`]: () => Response.json({ id: "r9" }, { status: 201 }),
    }));
    show(client, "/projects/pilot/scenarios/pay.edge");
    const run = await screen.findByRole("button", { name: "Run" });
    await waitFor(() => expect(run).toBeEnabled());
    await userEvent.click(within(screen.getByRole("main")).getByRole("link", { name: "Tests" }));
    expect(await screen.findByRole("table", { name: "Tool tests" })).toBeInTheDocument();
    await userEvent.click(screen.getByRole("link", { name: "Empty code" }));
    const again = await screen.findByRole("button", { name: "Run" });
    await waitFor(() => expect(again).toBeEnabled());
    await userEvent.click(again);
    await waitFor(() => expect(sent.some((s) => s.path.endsWith("/executions"))).toBe(true));
    expect(sent.find((s) => s.path.endsWith("/executions"))!.body).toMatchObject({ server: "pay", environment: "dev", models: null });
  });

  it("says what is missing when the project has no AI model", async () => {
    const { client } = fakeApi(routes({ [`GET ${base}/model-configurations`]: () => Response.json([]), [`GET ${base}/scenarios`]: () => Response.json([]) }));
    show(client);
    expect(await screen.findByText(/No AI model is chosen for this project/)).toBeInTheDocument();
    // …and where to choose one: this used to need a call to the Api.
    expect(screen.getByRole("link", { name: "Project settings → AI models" })).toHaveAttribute("href", "/projects/pilot/settings#models");
    expect(screen.queryByRole("combobox", { name: /AI model/ })).not.toBeInTheDocument();   // nothing to choose from
  });

  it("does not speak of a missing model over tests that need none", async () => {
    const { client } = fakeApi(routes({ [`GET ${base}/model-configurations`]: () => Response.json([]), [`GET ${base}/scenarios`]: () => Response.json([scenario("pay.disputes", "Dispute list", "functional", 1)]) }));
    show(client);
    expect(await screen.findByRole("table", { name: "Tool tests" })).toBeInTheDocument();
    expect(screen.queryByText(/No AI model is chosen/)).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Write tests with AI" }));   // here it matters
    expect(await screen.findByText(/No AI model is chosen for this project/)).toBeInTheDocument();
  });

  it("says which stage the test writing is at, keeps waiting when the connection drops, and picks it up again after a reload", async () => {
    let polls = 0;
    const generation = (status: string) => Response.json({ id: "g1", server: "pay", environment: "dev", template: "scenario-gen@1", status, createdUtc: new Date().toISOString(),
      completedUtc: null, scenarios: [], result: status === "completed" ? { draftsCreated: 0, draftsDiscarded: 0, generator: null, modelCalls: 1, repairRounds: 0, notes: [], discarded: [] } : null, error: null });
    const { client } = fakeApi(routes({
      [`GET ${base}/scenarios`]: () => Response.json([]),
      // A request of this server is still being written when the page opens (the page was reloaded).
      [`GET ${base}/generation-requests`]: () => Response.json([{ id: "g1", server: "pay", environment: "dev", template: "scenario-gen@1", status: "running", createdUtc: new Date().toISOString() }]),
      [`GET ${base}/generation-requests/g1`]: () => {
        polls++;
        if (polls === 2) throw new TypeError("Failed to fetch");   // the platform restarts for a moment
        return generation(polls >= 4 ? "completed" : "running");
      },
    }));
    show(client);
    // The steps, the one it is at and a clock, in a box of its own.
    expect(await screen.findByText("The AI model reads the server's tools and writes the tests")).toBeInTheDocument();
    expect(await screen.findByText(/^0:0\d$/)).toBeInTheDocument();
    // The first two steps are done once the model writes.
    expect(screen.getByText("A worker takes the job").closest("li")!.querySelector("svg")).not.toBeNull();
    expect(await screen.findByText(/The connection to the dashboard dropped for a moment; the work goes on/, {}, { timeout: 4000 })).toBeInTheDocument();
    expect(screen.queryByText(/Failed to fetch/)).not.toBeInTheDocument();
    await waitFor(() => expect(screen.queryByText("The AI model reads the server's tools and writes the tests")).not.toBeInTheDocument(), { timeout: 10000 });
    // The outcome stays until it is closed, also after a reload.
    expect(globalThis.localStorage.getItem("sentinel.generation.pilot.pay")).toBe("g1");
    await userEvent.click(screen.getByRole("button", { name: "Close" }));
    expect(globalThis.localStorage.getItem("sentinel.generation.pilot.pay")).toBeNull();
    expect(screen.queryByText(/Failed to fetch/)).not.toBeInTheDocument();
  }, 20000);

  it("filters the tests by state", async () => {
    const { client } = fakeApi(routes({
      [`GET ${base}/scenarios`]: () => Response.json([scenario("pay.a", "Approved one", "functional", 1), scenario("pay.b", "Draft one", "functional")]),
    }));
    show(client);
    const table = await screen.findByRole("table", { name: "Tool tests" });
    expect(within(table).getAllByRole("link")).toHaveLength(2);
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "State" }), "draft");
    await waitFor(() => expect(within(table).getAllByRole("link").map((l) => l.textContent)).toEqual(["Draft one"]));
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "State" }), "approved");
    await waitFor(() => expect(within(table).getAllByRole("link").map((l) => l.textContent)).toEqual(["Approved one"]));
  });

  it("lists tests in a headed table with pages, and says what the chosen ones may use before they run", async () => {
    const many = Array.from({ length: 25 }, (_, i) => scenario(`pay.t${String(i + 1).padStart(2, "0")}`, `Test ${String(i + 1).padStart(2, "0")}`, "functional"));
    const { client, sent } = fakeApi(routes({
      [`GET ${base}/scenarios`]: () => Response.json(many),
      ...Object.fromEntries(many.map((s) => [`GET ${base}/scenarios/${s.key}/versions/1`, () => Response.json({ scenario: s.key, title: s.title, toolRefs: [], content: { metadata: { key: s.key } } })])),
      [`POST ${base}/executions/estimate`]: () => Response.json({ items: 2, agenticItems: 0, inputTokens: 0, outputTokens: 0, cost: null, currency: "USD", targets: [], notes: [] }),
    }));
    show(client);
    const table = await screen.findByRole("table", { name: "Tool tests" });
    expect(within(table).getAllByRole("columnheader").map((h) => h.textContent?.trim())).toEqual(["Choose", "Test", "What it checks", "State", "Details"]);
    expect(within(table).getAllByText("Choosing the right tool").length).toBeGreaterThan(0);   // what each test checks, in words
    expect(within(table).getAllByRole("row")).toHaveLength(21);   // the header and a page of 20
    expect(screen.getByText("1–20 of 25")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Next page" }));
    expect(within(table).getByRole("link", { name: "Test 25" })).toBeInTheDocument();

    await userEvent.click(within(table).getByRole("checkbox", { name: /Test 25/ }));
    await userEvent.click(screen.getByRole("button", { name: "Previous page" }));
    await userEvent.click(within(table).getByRole("checkbox", { name: /Test 01/ }));
    expect(await screen.findByText(/Estimated use of the chosen tests: 2 test run\(s\), about 0 model tokens/)).toBeInTheDocument();
    expect(screen.getByText(/No AI model is used: they cost nothing/)).toBeInTheDocument();
    expect(sent.filter((s) => s.path.endsWith("/executions"))).toHaveLength(0);   // estimating runs nothing
  });

  it("lists the newest test first, whatever its name, until a heading is pressed", async () => {
    const at = (key: string, title: string, currentCreatedUtc: string) => ({ ...scenario(key, title, "functional"), currentCreatedUtc });
    const { client } = fakeApi(routes({ [`GET ${base}/scenarios`]: () => Response.json([
      at("pay.a", "A test", "2026-12-19T10:00:00Z"), at("pay.b", "B test", "2026-12-22T19:05:52Z"), at("pay.c", "C test", "2026-12-20T08:00:00Z")]) }));
    show(client);
    const table = await screen.findByRole("table", { name: "Tool tests" });
    const titles = () => within(table).getAllByRole("link").map((l) => l.textContent);
    expect(titles()).toEqual(["B test", "C test", "A test"]);
    await userEvent.click(within(table).getByRole("button", { name: "Test" }));
    expect(titles()).toEqual(["A test", "B test", "C test"]);
  });

  it("deletes a test after a question, says why when it may not, and shows no button to someone who may not", async () => {
    let list = [scenario("pay.old", "Old test", "functional"), scenario("pay.gold", "Test in a set", "functional")];
    const { client, sent } = fakeApi(routes({
      "GET /api/v1/me": () => Response.json({ userId: "u1", displayName: "Ayşe", email: null, authenticatedBy: "session", globalPermissions: [], projects: [{ projectKey: "pilot", permissions: [...permissions, "scenarios.deprecate"] }] }),
      [`GET ${base}/scenarios`]: () => Response.json(list),
      [`DELETE ${base}/scenarios/pay.old`]: () => { list = list.filter((s) => s.key !== "pay.old"); return new Response(null, { status: 204 }); },
      [`DELETE ${base}/scenarios/pay.gold`]: () => Response.json({ type: "urn:mcp-sentinel:problem:scenario-in-dataset", title: "scenario-in-dataset", status: 409, detail: "In 'gold'." }, { status: 409 }),
    }));
    const { unmount } = show(client);
    const table = await screen.findByRole("table", { name: "Tool tests" });
    // The page has just moved the focus; in jsdom a dialog opened in that moment stays aria-hidden (see Executions.test.tsx).
    await new Promise((r) => setTimeout(r, 400));
    await userEvent.click(within(table).getByRole("button", { name: "Delete the test Old test" }));
    let dialog = await screen.findByRole("alertdialog", { name: /Old test/ });
    expect(dialog).toHaveTextContent("Results of runs already made stay");
    await userEvent.click(within(dialog).getByRole("button", { name: "Cancel" }));
    expect(sent.filter((s) => s.method === "DELETE")).toHaveLength(0);   // asking deletes nothing
    await new Promise((r) => setTimeout(r, 400));
    await userEvent.click(within(table).getByRole("button", { name: "Delete the test Old test" }));
    dialog = await screen.findByRole("alertdialog", { name: /Old test/ });
    await userEvent.click(within(dialog).getByRole("button", { name: "Delete for good" }));
    await waitFor(() => expect(screen.queryByRole("link", { name: "Old test" })).toBeNull());

    await new Promise((r) => setTimeout(r, 400));
    await userEvent.click(screen.getByRole("button", { name: "Delete the test Test in a set" }));
    dialog = await screen.findByRole("alertdialog", { name: /Test in a set/ });
    await userEvent.click(within(dialog).getByRole("button", { name: "Delete for good" }));
    expect(await within(dialog).findByText(/published test set/)).toBeInTheDocument();
    unmount();

    const other = fakeApi(routes({ [`GET ${base}/scenarios`]: () => Response.json(list) }));
    show(other.client);
    await screen.findByRole("table", { name: "Tool tests" });
    expect(screen.queryByRole("button", { name: /Delete the test/ })).toBeNull();
  });

  it("asks before a run of which no test would give a result, says why and what to do, and runs only when told to", async () => {
    const policy = (toolName: string, action: string) => ({ toolName, classification: "read-only", action, blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null, suggestedClassification: null });
    const draft = { id: "a", type: "tool-selected", confirmed: false };
    const { client, sent } = fakeApi(routes({
      [`GET ${base}/scenarios`]: () => Response.json([scenario("gen.search", "Search payments June–July", "agentic"), scenario("gen.status.wrong-type", "Payment status: wrong date type", "functional")]),
      // "payment_status" has no decision of its own: what the environment does with unlisted tools applies (block).
      [`GET ${base}/servers/pay/environments/dev/tool-policies`]: () => Response.json([policy("search_payments", "block")]),
      [`GET ${base}/scenarios/gen.search/versions/1`]: () => Response.json({ scenario: "gen.search", title: "Search payments June–July", toolRefs: [{ tool: "search_payments", kind: "expected" }],
        content: { metadata: { key: "gen.search" }, spec: { assertions: [draft] } } }),
      [`GET ${base}/scenarios/gen.status.wrong-type/versions/1`]: () => Response.json({ scenario: "gen.status.wrong-type", title: "Payment status: wrong date type", toolRefs: [{ tool: "payment_status", kind: "step" }],
        content: { metadata: { key: "gen.status.wrong-type" }, spec: { steps: [{ id: "s1", call: "payment_status", assertions: [{ id: "fails", type: "execution-failed", confirmed: false }] }] } } }),
      [`POST ${base}/executions`]: () => Response.json({ id: "r9" }, { status: 201 }),
    }));
    show(client);
    await screen.findByRole("table", { name: "Assistant tests" });
    await userEvent.click(screen.getByRole("button", { name: "Tick all: Assistant tests" }));
    await userEvent.click(screen.getByRole("tab", { name: "Tool tests (1)" }));
    await userEvent.click(screen.getByRole("button", { name: "Tick all: Tool tests" }));
    await new Promise((resolve) => setTimeout(resolve, 400));   // let the focus library finish first, or it can leave the dialog aria-hidden in jsdom (see Executions.test.tsx)
    await userEvent.click(screen.getByRole("button", { name: "Run (2)" }));

    const dialog = await screen.findByRole("alertdialog", { name: "This run would give no result" });
    expect(within(dialog).getByText(/2 test\(s\) have no expectation that counts yet/)).toBeInTheDocument();
    expect(within(dialog).getByText(/press “Confirm all”/)).toBeInTheDocument();
    expect(within(dialog).getByText(/In the environment dev, 1 test\(s\) call a tool that is not really called in tests there \(payment_status\)/)).toBeInTheDocument();
    expect(within(dialog).getByText(/1 assistant test\(s\) expect a tool that is not really called in tests here/)).toBeInTheDocument();
    // Each test is one click away, and so is the page where a tool is allowed.
    const named = within(dialog).getAllByRole("link", { name: "Payment status: wrong date type" });
    expect(named).toHaveLength(2);   // under both reasons: nothing confirmed, and its tool is blocked
    expect(named[0]).toHaveAttribute("href", "/projects/pilot/scenarios/gen.status.wrong-type");
    expect(within(dialog).getAllByRole("link", { name: "Search payments June–July" })).toHaveLength(1);   // its tool is only expected, not called by a step
    expect(within(dialog).getByRole("link", { name: "Servers" })).toHaveAttribute("href", "/projects/pilot/servers");
    expect(sent.some((s) => s.path.endsWith("/executions"))).toBe(false);   // nothing has started

    await userEvent.click(within(dialog).getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument());
    expect(sent.some((s) => s.path.endsWith("/executions"))).toBe(false);
    await new Promise((resolve) => setTimeout(resolve, 400));   // let the focus library finish with the closed dialog before the next one opens (see Executions.test.tsx)

    await userEvent.click(screen.getByRole("button", { name: "Run (2)" }));
    await userEvent.click(within(await screen.findByRole("alertdialog")).getByRole("button", { name: "Run anyway" }));
    await waitFor(() => expect(sent.some((s) => s.path.endsWith("/executions"))).toBe(true));
    const run = sent.find((s) => s.path.endsWith("/executions"))!.body as { scenarios: string[] };
    expect(run.scenarios.map((c) => JSON.parse(c).metadata.key)).toEqual(["gen.search", "gen.status.wrong-type"]);   // exactly what was read for the question
  });
});

describe("what a run could not tell, before it starts", () => {
  const version = (scenario: string, spec: object, toolRefs: { tool: string; kind: string }[] = []) => ({ scenario, title: scenario, content: { spec }, toolRefs });
  const actions: Record<string, string> = { read: "allow", write: "block", pay: "stub" };
  const action = (tool: string) => actions[tool] ?? "block";

  it("counts a test without a confirmed expectation, and leaves alone what the engine can judge", () => {
    const check = checkRun([
      version("confirmed", { assertions: [{ id: "a", type: "tool-selected", confirmed: true }] }),
      version("written-by-hand", { steps: [{ id: "s", call: "read", assertions: [{ id: "a", type: "execution-succeeded" }] }] }, [{ tool: "read", kind: "step" }]),
      version("all-unconfirmed", { assertions: [{ id: "a", type: "tool-selected", confirmed: false }, { id: "b", type: "tool-called", confirmed: false }] }),
      version("one-confirmed", { assertions: [{ id: "a", type: "tool-selected", confirmed: false }, { id: "b", type: "tool-called", confirmed: true }] }),
      version("advisory-only", { assertions: [{ id: "a", type: "judge", severity: "advisory" }] }),
      version("nothing", {}),
      version("protocol", { probes: [{ id: "p", send: "ping" }] }),   // judged by the engine's own rules
    ], action);
    expect(check.unjudged.map((u) => u.key)).toEqual(["all-unconfirmed", "advisory-only", "nothing"]);
    expect(check).toMatchObject({ total: 7, silent: 3, blocked: [], selectionOnly: [] });
  });

  it("counts a step whose tool is not really called, and tells an assistant test apart whose choice is still judged", () => {
    const ok = { assertions: [{ id: "a", type: "tool-selected" }] };
    const check = checkRun([
      version("calls-blocked", ok, [{ tool: "write", kind: "step" }, { tool: "read", kind: "step" }]),
      version("stub-without-answer", ok, [{ tool: "pay", kind: "step" }]),
      version("stub-with-answer", ok, [{ tool: "pay", kind: "step" }, { tool: "pay", kind: "stubbed" }]),
      version("unlisted-tool", ok, [{ tool: "new_tool", kind: "step" }]),
      version("expects-blocked", ok, [{ tool: "write", kind: "expected" }]),
      version("forbids-blocked", ok, [{ tool: "write", kind: "forbidden" }, { tool: "write", kind: "exposed" }]),
    ], action);
    expect(check.blocked).toEqual([
      { key: "calls-blocked", title: "calls-blocked", tools: ["write"] },
      { key: "stub-without-answer", title: "stub-without-answer", tools: ["pay"] },
      { key: "unlisted-tool", title: "unlisted-tool", tools: ["new_tool"] },
    ]);
    expect(check.selectionOnly.map((s) => s.key)).toEqual(["expects-blocked"]);
    expect(check).toMatchObject({ total: 6, silent: 3, unjudged: [] });   // a choice that is still judged is not "no result"
  });

  it("counts a test once that has both reasons", () => {
    const check = checkRun([version("both", { steps: [{ id: "s", call: "write", assertions: [{ id: "a", type: "execution-failed", confirmed: false }] }] }, [{ tool: "write", kind: "step" }])], action);
    expect(check).toMatchObject({ total: 1, silent: 1 });
    expect(check.unjudged).toHaveLength(1);
    expect(check.blocked).toHaveLength(1);
  });
});
