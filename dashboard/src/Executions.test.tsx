import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { describe, expect, it, vi } from "vitest";
import { createSentinelClient } from "@mcp-sentinel/api-client";
import { App } from "./App";

type Handler = (request: Request) => Response | Promise<Response>;

function fakeApi(routes: Record<string, Handler>) {
  const requests: Request[] = [];
  const fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = input instanceof Request ? input : new Request(input, init);
    requests.push(request.clone());
    const url = new URL(request.url);
    const handler = routes[`${request.method} ${decodeURIComponent(url.pathname)}`];
    if (!handler) return Response.json({ type: "urn:mcp-sentinel:problem:not-found", status: 404 }, { status: 404 });
    return handler(request);
  };
  return { client: createSentinelClient({ baseUrl: "https://sentinel.test", fetch }), requests };
}

const me = (permissions: string[]) => () =>
  Response.json({ userId: "u1", displayName: "Ayşe Yılmaz", email: null, authenticatedBy: "session", globalPermissions: [], projects: [{ projectKey: "stock", permissions }] });

const base = "/api/v1/projects/stock/executions";
const id = "0193f4c2-0000-7000-8000-000000000001";

function execution(status: string, counters: [number, number, number, number, number], extra: Record<string, unknown> = {}) {
  const [total, completed, passed, failed, errored] = counters;
  return {
    id, kind: "ad-hoc", status, trigger: "ci", server: "inventory", environment: "test", manifestHash: "sha256:ab12",
    counters: { total, completed, passed, failed, errored },
    targets: [{ ordinal: 0, modelConfiguration: null, modelConfigurationVersion: null, agentProfile: null, agentProfileVersion: null }],
    scenarios: [{ key: "inventory.stock", title: "Stock read", category: "functional", contentHash: "sha256:cd" }],
    requestedByUserId: "u2", createdUtc: "2026-12-18T09:00:00Z", startedUtc: null, completedUtc: null, cancelRequestedUtc: null,
    verdict: null, verdictReason: null, ...extra,
  };
}

const items = (outcome: string | null) => [
  { scenario: "inventory.stock", targetOrdinal: 0, modelConfiguration: null, trial: 1, status: outcome ? "completed" : "running", outcome,
    failureCategory: outcome === "failed" ? "wrong-output" : null, reason: outcome === "failed" ? "Assertion 'quantity' failed: expected 99, got 18." : null,
    durationMs: outcome ? 41 : null, completedUtc: null, attempts: 1 },
];

function renderApp(client: ReturnType<typeof fakeApi>["client"], path: string) {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App client={client} locale="en" pollIntervalMs={20} />
    </MemoryRouter>,
  );
}

describe("executions", () => {
  it("shows one MCP server's runs, and the numbers above follow the choice", async () => {
    const run = (n: number, server: string, verdict: string) =>
      ({ ...execution("completed", verdict === "passed" ? [1, 1, 1, 0, 0] : [1, 1, 0, 1, 0], { verdict }), id: `0193f4c2-0000-7000-8000-00000000000${n}`, server, createdUtc: `2026-12-1${n}T09:00:00Z` });
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read"]),
      [`GET ${base}`]: () => Response.json({ items: [run(3, "payments", "passed"), run(2, "disputes", "failed"), run(1, "payments", "passed")], nextBefore: null }),
    });
    renderApp(client, "/projects/stock/executions");
    const table = await screen.findByRole("table", { name: "Test results" });
    expect(within(table).getAllByRole("link")).toHaveLength(3);
    const servers = screen.getByRole("combobox", { name: "MCP server" });
    expect([...servers.querySelectorAll("option")].map((o) => o.textContent)).toEqual(["All MCP servers", "disputes", "payments"]);
    await userEvent.selectOptions(servers, "payments");
    await waitFor(() => expect(within(table).getAllByRole("link")).toHaveLength(2));
    expect(within(table).queryByText(/disputes/)).not.toBeInTheDocument();
    expect(screen.getByText("100%")).toBeInTheDocument();   // the pass rate of the chosen server's runs only
  });

  it("lists executions newest first and pages back with the cursor", async () => {
    const summary = (n: number) => ({ ...execution("completed", [1, 1, 1, 0, 0], { verdict: "passed" }), id: `0193f4c2-0000-7000-8000-00000000000${n}`, createdUtc: `2026-12-1${n}T09:00:00Z` });
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["results.read"]),
      [`GET ${base}`]: (r) =>
        new URL(r.url).searchParams.get("before")
          ? Response.json({ items: [summary(1)], nextBefore: null })
          : Response.json({ items: [summary(3), summary(2)], nextBefore: "2026-12-12T09:00:00Z" }),
    });
    renderApp(client, "/projects/stock/executions");
    const table = await screen.findByRole("table", { name: "Test results" });
    expect(within(table).getAllByRole("link")).toHaveLength(2);
    expect(within(table).getAllByRole("link")[0]).toHaveAttribute("href", "/projects/stock/executions/0193f4c2-0000-7000-8000-000000000003");
    await userEvent.click(screen.getByRole("button", { name: "Show older" }));
    await waitFor(() => expect(within(table).getAllByRole("link")).toHaveLength(3));
    expect(requests.some((r) => new URL(r.url).searchParams.get("before") === "2026-12-12T09:00:00Z")).toBe(true);
    expect(screen.queryByRole("button", { name: "Show older" })).not.toBeInTheDocument();
  });

  it("finds runs by search and by result, and counts what is loaded", async () => {
    const run = (n: number, extra: Record<string, unknown>) => ({ ...execution("completed", [2, 2, 2, 0, 0], { verdict: "passed" }), id: `0193f4c2-0000-7000-8000-00000000010${n}`,
      createdUtc: `2026-12-1${n}T09:00:00Z`, ...extra });
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read"]),
      [`GET ${base}`]: () => Response.json({ nextBefore: null, items: [
        run(1, { environment: "prod" }),
        run(2, { verdict: "failed", counters: { total: 2, completed: 2, passed: 1, failed: 1, errored: 0 } }),
        run(3, { status: "running", verdict: null, counters: { total: 2, completed: 0, passed: 0, failed: 0, errored: 0 } }),
      ] }),
    });
    renderApp(client, "/projects/stock/executions");
    const table = await screen.findByRole("table", { name: "Test results" });
    expect(within(table).getAllByRole("row")).toHaveLength(4);
    const numbers = screen.getByRole("group", { name: "Runs in numbers" });
    expect(within(numbers).getByText("75%")).toBeInTheDocument();   // 3 of 4 results of the completed runs passed
    expect(within(numbers).getByText("3 of 4 results passed")).toBeInTheDocument();

    await userEvent.type(screen.getByRole("searchbox", { name: "Search runs" }), "prod");
    await waitFor(() => expect(within(table).getAllByRole("row")).toHaveLength(2));
    expect(screen.getByText("1 of 3 rows")).toBeInTheDocument();
    await userEvent.clear(screen.getByRole("searchbox", { name: "Search runs" }));

    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Show" }), "failed");
    await waitFor(() => expect(within(table).getAllByRole("row")).toHaveLength(2));
    expect(within(table).getByRole("link")).toHaveAttribute("href", "/projects/stock/executions/0193f4c2-0000-7000-8000-000000000102");
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Show" }), "active");
    await waitFor(() => expect(within(table).getByRole("link")).toHaveAttribute("href", "/projects/stock/executions/0193f4c2-0000-7000-8000-000000000103"));
    expect(within(table).getByText("running")).toBeInTheDocument();
  });

  it("downloads a run's results as CSV for Excel and as JSON", async () => {
    const files: { name: string; text: string }[] = [];
    let blob: Blob | undefined;
    const create = vi.spyOn(URL, "createObjectURL").mockImplementation((b) => { blob = b as Blob; return "blob:run"; });
    const revoke = vi.spyOn(URL, "revokeObjectURL").mockImplementation(() => undefined);
    const click = vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(function (this: HTMLAnchorElement) {
      files.push({ name: this.download, text: "" });
    });
    try {
      const { client } = fakeApi({
        "GET /api/v1/me": me(["results.read"]),
        [`GET ${base}/${id}`]: () => Response.json(execution("failed", [1, 1, 0, 1, 0])),
        [`GET ${base}/${id}/items`]: () => Response.json(items("failed")),
        [`GET ${base}/${id}/criteria`]: () => Response.json({ executionId: id, scenarios: [] }),
      });
      renderApp(client, `/projects/stock/executions/${id}`);
      await userEvent.click(await screen.findByRole("button", { name: "Download CSV (Excel)" }));
      expect([...new Uint8Array(await blob!.arrayBuffer()).slice(0, 3)]).toEqual([0xef, 0xbb, 0xbf]);   // the byte order mark Excel needs for UTF-8
      files[0]!.text = await blob!.text();
      await userEvent.click(screen.getByRole("button", { name: "Download JSON" }));
      files[1]!.text = await blob!.text();
      expect(files.map((f) => f.name)).toEqual(["sentinel-inventory-test-2026-12-18-0193f4c2.csv", "sentinel-inventory-test-2026-12-18-0193f4c2.json"]);
      expect(files[0]!.text.split("\r\n")[0]).toBe("Scenario,Model,Trial,Status,Result,Category,Reason,Duration (ms),Attempts,Completed (UTC)");
      expect(files[0]!.text).toContain("inventory.stock,,1,completed,failed,wrong-output,");
      expect(JSON.parse(files[1]!.text)).toMatchObject({ execution: { id }, items: [{ scenario: "inventory.stock", outcome: "failed" }] });
    } finally {
      create.mockRestore();
      revoke.mockRestore();
      click.mockRestore();
    }
  });

  it("offers no download while the run is still going", async () => {
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read"]),
      [`GET ${base}/${id}`]: () => Response.json(execution("running", [2, 1, 1, 0, 0], { startedUtc: "2026-12-18T09:00:01Z" })),
      [`GET ${base}/${id}/items`]: () => Response.json(items("passed")),
    });
    renderApp(client, `/projects/stock/executions/${id}`);
    expect(await screen.findByRole("table", { name: "Tests of this run" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Download CSV (Excel)" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Download JSON" })).not.toBeInTheDocument();
  });

  it("filters a run's items to the ones that did not pass", async () => {
    const two = [
      ...items("failed"),
      { ...items("passed")[0]!, scenario: "inventory.lookup", reason: null },
    ];
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read"]),
      [`GET ${base}/${id}`]: () => Response.json(execution("failed", [2, 2, 1, 1, 0])),
      [`GET ${base}/${id}/items`]: () => Response.json(two),
      [`GET ${base}/${id}/criteria`]: () => Response.json({ executionId: id, scenarios: [] }),
    });
    renderApp(client, `/projects/stock/executions/${id}`);
    const table = await screen.findByRole("table", { name: "Tests of this run" });
    await waitFor(() => expect(within(table).getAllByRole("link")).toHaveLength(2));
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Which tests to show" }), "problems");
    await waitFor(() => expect(within(table).getAllByRole("link")).toHaveLength(1));
    expect(within(table).getByRole("link", { name: "inventory.stock" })).toBeInTheDocument();
    expect(within(table).getByText("wrong answer")).toBeInTheDocument();   // the failure category in words
  });

  it("explains a run without a model and counts tests without criteria instead of listing each one", async () => {
    const none = (scenario: string) => ({ scenario, title: `Title of ${scenario}`, targetOrdinal: 0, modelConfiguration: null, criteria: [] });
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read"]),
      [`GET ${base}/${id}`]: () => Response.json(execution("completed", [2, 2, 2, 0, 0])),
      [`GET ${base}/${id}/items`]: () => Response.json(items("passed")),
      [`GET ${base}/${id}/criteria`]: () => Response.json({ executionId: id, scenarios: [none("gen.a.boundary"), none("gen.a.error-handling")] }),
    });
    renderApp(client, `/projects/stock/executions/${id}`);
    expect(await screen.findByText(/No model was used in this run: these are tool tests/)).toBeInTheDocument();
    // No "Model" column where no test used a model: it used to read "Model: no model was used (tool test)".
    const table = await screen.findByRole("table", { name: "Tests of this run" });
    expect(within(table).getAllByRole("columnheader").map((h) => h.textContent)).not.toContain("Model");
    expect(within(table).queryByText(/no model/)).not.toBeInTheDocument();
    expect(await screen.findByText(/The tests in this run state no acceptance criteria/)).toBeInTheDocument();
    expect(screen.queryByText(/Title of gen\.a\.boundary —/)).not.toBeInTheDocument();
  });

  it("says when tests were run but not evaluated, and when the tool policy stopped a call", async () => {
    const base0 = items("passed")[0]!;
    const rows = [
      { ...base0, scenario: "gen.a.tool-selection-1", outcome: "skipped", reason: "Not evaluated: none of the 4 expectation(s) is confirmed (3 held, 1 did not)." },
      { ...base0, scenario: "gen.a.error-handling", outcome: "errored", failureCategory: "policy-blocked", reason: "1 blocking assertion(s) could not be evaluated: rejected (Inconclusive)." },
      { ...base0, scenario: "inventory.lookup", reason: "All 1 blocking assertion(s) passed." },
    ];
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read"]),
      [`GET ${base}/${id}`]: () => Response.json(execution("completed", [3, 3, 1, 0, 1])),
      [`GET ${base}/${id}/items`]: () => Response.json(rows),
      [`GET ${base}/${id}/criteria`]: () => Response.json({ executionId: id, scenarios: [] }),
    });
    renderApp(client, `/projects/stock/executions/${id}`);
    expect(await screen.findByText(/1 test\(s\) were run but not evaluated: the expectations the AI wrote are not confirmed yet/)).toBeInTheDocument();
    expect(screen.getByText(/In 1 test\(s\) the call never reached the server: the tool is blocked for tests/)).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Servers page" })).toHaveAttribute("href", "/projects/stock/servers");
    // The pass rate is over the items that got a verdict: the one that could not be evaluated is not among them.
    expect(screen.getByText("3/3 done · 1 passed · 0 failed · 1 errored")).toBeInTheDocument();
    expect(within(screen.getByLabelText("Execution in numbers")).getByText("100%")).toBeInTheDocument();
    const table = screen.getByRole("table", { name: "Tests of this run" });
    expect(within(table).getByText("not evaluated")).toBeInTheDocument();
    expect(within(table).getByText(/none of the 4 expectation\(s\) is confirmed yet \(3 held, 1 did not\)/)).toBeInTheDocument();
  });

  it("follows a running execution with its ETag until it is finished, then stops polling", async () => {
    let finished = false;
    let notModified = 0;
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["results.read"]),
      [`GET ${base}/${id}`]: (r) => {
        if (!finished && r.headers.get("If-None-Match") === '"1"') {
          notModified++;
          return new Response(null, { status: 304, headers: { ETag: '"1"' } });
        }
        if (!finished) return Response.json(execution("running", [1, 0, 0, 0, 0], { eTag: '"1"' }), { headers: { ETag: '"1"' } });
        return Response.json(execution("completed", [1, 1, 0, 1, 0], { eTag: '"2"', verdict: "failed", verdictReason: "1 of 1 scenario run(s) failed." }));
      },
      [`GET ${base}/${id}/items`]: () => Response.json(items(finished ? "failed" : null)),
      [`GET ${base}/${id}/results`]: () =>
        Response.json({
          executionId: id, evaluationRevision: 1, verdict: "failed", verdictReason: "1 of 1 scenario run(s) failed.",
          scenarios: [{ scenario: "inventory.stock", title: "Stock read", targetOrdinal: 0, modelConfiguration: null, verdict: "failed", trials: 1, passed: 0,
            failed: 1, errored: 0, skipped: 0, passRate: 0, wilsonLow: 0, wilsonHigh: 0.79, flaky: false, policy: "majority" }],
          metrics: [],
        }),
    });
    renderApp(client, `/projects/stock/executions/${id}`);

    // While nothing changes the Api answers 304 and the page keeps showing what it has — no error, no blank.
    expect(await screen.findByText("0/1 done · 0 passed · 0 failed · 0 errored")).toBeInTheDocument();
    await waitFor(() => expect(notModified).toBeGreaterThanOrEqual(3));
    expect(screen.getByText("0/1 done · 0 passed · 0 failed · 0 errored")).toBeInTheDocument();
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
    expect(screen.queryByText(/Something went wrong/)).not.toBeInTheDocument();

    finished = true;
    expect(await screen.findByText("1 of 1 scenario run(s) failed.", { selector: "p" })).toBeInTheDocument();
    expect(screen.getByText("1/1 done · 0 passed · 1 failed · 0 errored")).toBeInTheDocument();
    const results = await screen.findByRole("table", { name: "Test results" });
    expect(within(results).getByText("0% (0%–79%)")).toBeInTheDocument();
    const itemTable = screen.getByRole("table", { name: "Tests of this run" });
    await within(itemTable).findByText("Assertion 'quantity' failed: expected 99, got 18.");
    // The test by its title, as on every other page; its key under it.
    expect(within(itemTable).getByRole("link", { name: "Stock read" })).toHaveAttribute("href", `/projects/stock/executions/${id}/items/inventory.stock/0/1`);
    expect(within(itemTable).getByText("inventory.stock")).toBeInTheDocument();
    // First what a person reads — the verdict and each test with its reason; the rest is in a part that is closed.
    const more = screen.getByText("Details and measurements").closest("details")!;
    expect(more).not.toHaveAttribute("open");
    expect(more.contains(results)).toBe(true);
    expect(more.contains(itemTable)).toBe(false);
    expect(itemTable.compareDocumentPosition(more) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    await userEvent.click(screen.getByText("Details and measurements"));
    expect(more).toHaveAttribute("open");
    const numbers = within(screen.getByLabelText("Execution in numbers"));
    expect(numbers.getByText("0%")).toBeInTheDocument();
    expect(numbers.queryByText("Progress")).not.toBeInTheDocument();   // of use while it runs, not once it is over
    expect(numbers.queryByText("Failed items")).not.toBeInTheDocument();   // two numbers, not six: the counts are under the pass rate
    expect(numbers.queryByText("Model tokens")).not.toBeInTheDocument();

    // Polls after the first carried the ETag. Once completed, polling stopped.
    const executionGets = () => requests.filter((r) => new URL(r.url).pathname === `${base}/${id}`);
    expect(executionGets().slice(1).every((r) => r.headers.get("If-None-Match") === '"1"')).toBe(true);
    const settled = executionGets().length;
    await new Promise((resolve) => setTimeout(resolve, 120));
    expect(executionGets().length).toBe(settled);
  });

  it("cancels a running execution after confirming, and shows the Api's refusal when not allowed", { timeout: 40000 }, async () => {
    let allowed = false;
    let cancelled = false;
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["results.read", "executions.cancel"]),
      "GET /bff/antiforgery": () => Response.json({ headerName: "X-XSRF-TOKEN", requestToken: "t" }),
      [`GET ${base}/${id}`]: () => Response.json(execution("running", [2, 0, 0, 0, 0], cancelled ? { cancelRequestedUtc: "2026-12-18T09:01:00Z" } : {})),
      [`GET ${base}/${id}/items`]: () => Response.json(items(null)),
      [`POST ${base}/${id}/cancel`]: () => {
        if (!allowed) {
          return Response.json({ type: "urn:mcp-sentinel:problem:permission-required", title: "permission-required", status: 403,
            detail: "This needs the 'executions.cancel' permission in this project, or the execution must be your own." }, { status: 403 });
        }
        cancelled = true;
        return Response.json(execution("running", [2, 0, 0, 0, 0], { cancelRequestedUtc: "2026-12-18T09:01:00Z" }));
      },
    });
    renderApp(client, `/projects/stock/executions/${id}`);
    // In this test environment (jsdom) Fluent's focus library (Tabster) can leave a dialog aria-hidden when it is
    // opened within 250 ms of the previous one closing: its delayed pass over the page runs with stale state, and
    // getByRole then cannot see the dialog (traced on a loaded machine: the dialog present, the focus inside it,
    // aria-hidden set). In a real browser this does not happen — tried in Chrome on the Account page, 54 times with
    // mouse and keyboard at 0 to 400 ms — so it is the test that waits, not the product that is changed: after every
    // close the delayed pass is allowed to run. A timer set now fires after every timer set before it, however slow
    // the machine is, so this is an ordering, not a guess.
    const trigger = () => screen.getByRole("button", { name: "Cancel execution" });
    const closed = async () => {
      await waitFor(() => expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument(), { timeout: 8000 });
      await new Promise((resolve) => setTimeout(resolve, 400));
    };
    const open = async () => {
      await userEvent.click(trigger());
      return screen.findByRole("alertdialog", { name: "Cancel this execution?" }, { timeout: 15000 });
    };
    // Cancelling cannot be undone: the page asks first, and backing out sends nothing. (Generous waits: the page polls a
    // running execution, and on a loaded machine the dialog took longer than the 1 s default to appear.)
    await screen.findByRole("button", { name: "Cancel execution" });
    await userEvent.click(within(await open()).getByRole("button", { name: "Cancel" }));
    await closed();
    expect(requests.some((r) => r.method === "POST")).toBe(false);
    // Backing out puts the person back where they were: on the button, not at the top of the page.
    expect(trigger()).toHaveFocus();

    await userEvent.click(within(await open()).getByRole("button", { name: "Stop the run" }));
    expect(await screen.findByText(/or the execution must be your own/, {}, { timeout: 8000 })).toBeInTheDocument();
    await closed();
    expect(trigger()).toHaveFocus();

    allowed = true;
    await userEvent.click(within(await open()).getByRole("button", { name: "Stop the run" }));
    expect(await screen.findByRole("button", { name: "Cancellation requested" })).toBeDisabled();
    // The button that opened the dialog can no longer be used: the focus goes to the page's content, never to nowhere.
    await closed();
    await waitFor(() => expect(screen.getByRole("main")).toHaveFocus());
  });

  it("places a finished run on legal hold with a reason and releases it; viewers do not get the control", async () => {
    let held: { legalHold: boolean; legalHoldReason: string | null } = { legalHold: false, legalHoldReason: null };
    const bodies: unknown[] = [];
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read", "project.manage"]),
      "GET /bff/antiforgery": () => Response.json({ headerName: "X-XSRF-TOKEN", requestToken: "t" }),
      [`GET ${base}/${id}`]: () => Response.json(execution("completed", [1, 1, 1, 0, 0], held)),
      [`GET ${base}/${id}/items`]: () => Response.json(items("passed")),
      [`PUT ${base}/${id}/legal-hold`]: async (request) => {
        const body = (await request.json()) as { hold: boolean; reason: string | null };
        bodies.push(body);
        held = { legalHold: body.hold, legalHoldReason: body.reason };
        return Response.json(execution("completed", [1, 1, 1, 0, 0], held));
      },
    });
    renderApp(client, `/projects/stock/executions/${id}`);
    const place = await screen.findByRole("button", { name: "Place on legal hold" });
    expect(screen.getByText("None. Raw evidence is purged after the retention period.")).toBeInTheDocument();
    expect(place).toBeDisabled();
    await userEvent.type(screen.getByRole("textbox", { name: "Reason for the hold" }), "Audit 2026-17");
    await userEvent.click(place);
    expect(await screen.findByText("Held: Audit 2026-17. Retention keeps its evidence.")).toBeInTheDocument();
    // Releasing makes the evidence purgeable again: it is confirmed first.
    await userEvent.click(screen.getByRole("button", { name: "Release legal hold" }));
    const ask = await screen.findByRole("alertdialog", { name: "Release the legal hold?" });
    expect(bodies).toHaveLength(1);
    await userEvent.click(within(ask).getByRole("button", { name: "Release the hold" }));
    expect(await screen.findByRole("button", { name: "Place on legal hold" })).toBeInTheDocument();
    expect(bodies).toEqual([{ hold: true, reason: "Audit 2026-17" }, { hold: false, reason: null }]);
  });

  it("does not offer the legal hold to someone without project.manage", async () => {
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read"]),
      [`GET ${base}/${id}`]: () => Response.json(execution("completed", [1, 1, 1, 0, 0], { legalHold: true, legalHoldReason: "Audit" })),
      [`GET ${base}/${id}/items`]: () => Response.json(items("passed")),
    });
    renderApp(client, `/projects/stock/executions/${id}`);
    expect(await screen.findByText("Held: Audit. Retention keeps its evidence.")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Release legal hold" })).not.toBeInTheDocument();
  });

  it("hides cancelling from someone who may neither cancel nor run", async () => {
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read"]),
      [`GET ${base}/${id}`]: () => Response.json(execution("running", [2, 0, 0, 0, 0])),
      [`GET ${base}/${id}/items`]: () => Response.json(items(null)),
    });
    renderApp(client, `/projects/stock/executions/${id}`);
    await screen.findByText("0/2 done · 0 passed · 0 failed · 0 errored");
    expect(screen.queryByRole("button", { name: "Cancel execution" })).not.toBeInTheDocument();
  });
});

describe("trace viewer", () => {
  const itemBase = `${base}/${id}/items/inventory.stock/0/1`;
  const detail = {
    item: items("failed")[0],
    attempts: [{ number: 1, status: "completed", worker: "worker-a", startedUtc: "2026-12-18T09:00:01Z", endedUtc: "2026-12-18T09:00:02Z", catalogHash: null }],
    assertions: [{ assertion: "quantity", type: "result-contains", blocking: true, outcome: "failed", message: "expected 99, got 18" }],
    hasTrace: true,
    title: "Stock read", userInput: "How many AB-1234 are in <b>London</b>?",
  };

  it("renders tool calls, results and model text as text, never as markup", async () => {
    const hostile = '<img src=x onerror="alert(1)"><script>alert(2)</script>';
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read", "results.read-raw"]),
      [`GET ${itemBase}`]: () => Response.json(detail),
      [`GET ${itemBase}/trace`]: () =>
        Response.json({
          outcome: "failed",
          trace: {
            server: { era: "modern", protocolVersion: "2025-11-25", name: "fixture", version: "1.0.0", transport: "streamable-http" },
            toolCalls: [{ sequence: 2, toolName: "get_stock", origin: "step", stepId: "read-known", arguments: { sku: "AB-1234" }, decision: "live",
              outcome: { isError: false, text: [hostile], structuredContent: { quantity: 18, note: hostile }, latency: "00:00:00.012" } }],
            modelCalls: [{ sequence: 1, providerModelId: "qwen3:8b", stopReason: "tool_use", text: `Calling ${hostile}`, toolCallsRequested: 1 }],
            messages: [{ sequence: 1, direction: "out", layer: "jsonrpc", text: '{"method":"tools/call"}' }],
            termination: "completed",
          },
        }),
    });
    const { container } = renderApp(client, `/projects/stock/executions/${id}/items/inventory.stock/0/1`);

    expect(await screen.findByRole("heading", { name: /#2 tool call get_stock/ })).toBeInTheDocument();
    const headings = screen.getAllByRole("heading", { level: 3 }).map((h) => h.textContent ?? "");
    const asked = headings.findIndex((h) => h.includes("#1 The model asked for 1 tool call(s)"));
    expect(asked).toBeGreaterThanOrEqual(0);
    expect(asked).toBeLessThan(headings.findIndex((h) => h.includes("#2 tool call")));   // in sequence, each step in words
    expect(screen.getByText(`Calling ${hostile}`, { selector: "pre" })).toBeInTheDocument();
    expect(container.querySelector("img, script")).toBeNull();
    expect(screen.getByText(/"sku": "AB-1234"/)).toBeInTheDocument();
    // The server sent its answer as text and as data: shown once (the data), not twice.
    expect(screen.getByText(/"quantity": 18/)).toBeInTheDocument();
    expect(Array.from(container.querySelectorAll("pre")).filter((pre) => pre.textContent === hostile)).toHaveLength(0);
    expect(screen.getByText("12 ms")).toBeInTheDocument();                         // not "00:00:00.012"
    expect(screen.queryByText("live")).not.toBeInTheDocument();                    // said only when a call did not really go out
    expect(screen.queryByText(/Trial in numbers/)).not.toBeInTheDocument();
    // What the model was asked comes first, as text (it is the test's own sentence; markup in it is not markup here).
    expect(screen.getByRole("heading", { name: /Stock read/, level: 1 })).toBeInTheDocument();
    const said = within(screen.getByRole("region", { name: "What the user says" })).getByText("How many AB-1234 are in <b>London</b>?");
    expect(said.compareDocumentPosition(screen.getByRole("table", { name: "Expectations" })) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(container.querySelector("blockquote b")).toBeNull();
    expect(within(screen.getByRole("table", { name: "Expectations" })).getByText("expected 99, got 18")).toBeInTheDocument();
    expect(within(screen.getByRole("table", { name: "Expectations" })).queryByText("result-contains")).not.toBeInTheDocument();   // the type's code is not a column
    // Who ran it and the raw protocol are in a part that is closed until opened.
    const technical = screen.getByText("Technical details").closest("details")!;
    expect(technical).not.toHaveAttribute("open");
    expect(technical.contains(screen.getByText("worker-a"))).toBe(true);
    expect(technical.contains(screen.getByText(/Raw protocol messages/))).toBe(true);
    await userEvent.click(screen.getByText("Technical details"));
    expect(technical).toHaveAttribute("open");
    expect(screen.getByText("worker-a")).toBeInTheDocument();
  });

  it("says of a call that did not go out whether it was imitated or blocked, in the words the engine stores", async () => {
    const call = (sequence: number, decision: string) =>
      ({ sequence, toolName: `tool_${decision}`, origin: "model", arguments: {}, decision, outcome: { isError: false, text: ["x"], latency: "00:00:00" } });
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read", "results.read-raw"]),
      [`GET ${itemBase}`]: () => Response.json(detail),
      [`GET ${itemBase}/trace`]: () => Response.json({
        outcome: "passed",
        trace: { server: {}, toolCalls: [call(1, "stubbed"), call(2, "replayed"), call(3, "blocked")], modelCalls: [], messages: [], termination: "completed" },
      }),
    });
    renderApp(client, `/projects/stock/executions/${id}/items/inventory.stock/0/1`);
    expect(await screen.findByRole("heading", { name: /tool_stubbed.*imitated: not sent/ })).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: /tool_replayed.*imitated: not sent/ })).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: /tool_blocked.*blocked: not sent/ })).toBeInTheDocument();
  });

  it("says what the server sent on its own: a question the test client declined, and a changed list", async () => {
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read", "results.read-raw"]),
      [`GET ${itemBase}`]: () => Response.json(detail),
      [`GET ${itemBase}/trace`]: () => Response.json({
        outcome: "passed",
        trace: { toolCalls: [], modelCalls: [], messages: [], termination: "completed", serverInitiated: [
          { method: "elicitation/create", message: "Which e-mail address should the receipt be sent to?" },
          { method: "notifications/tools/list_changed", message: null },
        ] },
      }),
    });
    renderApp(client, `/projects/stock/executions/${id}/items/inventory.stock/0/1`);
    expect(await screen.findByText("The server sent these on its own during this test:")).toBeInTheDocument();
    expect(screen.getByText(/It asked the user a question: “Which e-mail address should the receipt be sent to\?”\. The test client declined it/)).toBeInTheDocument();
    expect(screen.getByText(/It said its tools list changed/)).toBeInTheDocument();
  });

  it("says why raw protocol messages are missing when the capture policy left them out", async () => {
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read", "results.read-raw"]),
      [`GET ${itemBase}`]: () => Response.json(detail),
      [`GET ${itemBase}/trace`]: () => Response.json({
        outcome: "passed", capture: { rawMessages: false, droppedMessages: 3, reason: "Passed item of a non-dataset run: raw protocol messages are kept for 10 % of these (project setting)." },
        trace: { toolCalls: [], modelCalls: [], messages: [], termination: "completed" },
      }),
    });
    renderApp(client, `/projects/stock/executions/${id}/items/inventory.stock/0/1`);
    expect(await screen.findByText(/^3 raw protocol message\(s\) were not kept: Passed item of a non-dataset run/)).toBeInTheDocument();
  });

  it("without results.read-raw shows the assertions and explains why the trace is not shown", async () => {
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read"]),
      [`GET ${itemBase}`]: () => Response.json(detail),
      [`GET ${itemBase}/trace`]: () => Response.json({ type: "urn:mcp-sentinel:problem:permission-required", status: 403 }, { status: 403 }),
    });
    renderApp(client, `/projects/stock/executions/${id}/items/inventory.stock/0/1`);
    expect(await screen.findByText(/needs the results.read-raw permission/)).toBeInTheDocument();
    expect(within(screen.getByRole("table", { name: "Expectations" })).getByText("quantity")).toBeInTheDocument();
  });
});
