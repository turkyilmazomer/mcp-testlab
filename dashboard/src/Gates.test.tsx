import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { describe, expect, it } from "vitest";
import { createSentinelClient } from "@mcp-sentinel/api-client";
import { App } from "./App";
import { emptyGateForm, gateDocument, gateFormOf, gateFormProblems, keyFromTitle } from "./pages/gatePolicy";
import { endedBadly, successRate } from "./pages/runNumbers";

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

const me = (permissions: string[], global: string[] = []) => () =>
  Response.json({ userId: "u1", displayName: "Ayşe", email: null, authenticatedBy: "session", globalPermissions: global, projects: [{ projectKey: "stock", permissions }] });
const p = "/api/v1/projects/stock";
const user = { userId: "u2", displayName: "Mehmet" };

function renderApp(client: ReturnType<typeof fakeApi>["client"], path: string, locale: "en" | "tr" = "en") {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App client={client} locale={locale} pollIntervalMs={20} />
    </MemoryRouter>,
  );
}

/** WCAG 2.5.3: a button that shows a text and has its own accessible name carries that text in the name. */
function expectNamesHoldVisibleText() {
  for (const button of screen.getAllByRole("button")) {
    const label = button.getAttribute("aria-label");
    const shown = button.textContent?.trim();
    if (label && shown) expect(label.toLocaleLowerCase("tr")).toContain(shown.toLocaleLowerCase("tr"));
  }
}

const bodies = async (requests: Request[], method: string, path: string) =>
  Promise.all(requests.filter((r) => r.method === method && decodeURIComponent(new URL(r.url).pathname) === path).map((r) => r.clone().json()));   // read a copy: the same request is looked at again while waiting

describe("the gate form's document", () => {
  it("writes the chosen rules as the platform reads them and reads its own document back", () => {
    const form = emptyGateForm();
    form.title = 'Sürüm "kapısı": 2';
    form.key = keyFromTitle("Sürüm Kapısı 2");
    form.rules.passRate = { on: true, value: 97.5 };
    form.rules.toolSelection = { on: true, value: 95 };
    form.rules.newFailures = { on: true, value: 0 };
    form.rules.latency = { on: true, value: 2500 };
    const document = gateDocument(form);
    expect(form.key).toBe("surum-kapisi-2");
    expect(document).toContain('metadata: { key: surum-kapisi-2, title: "Sürüm \\"kapısı\\": 2" }');
    expect(document).toContain('- { id: pass-rate, metric: scenarioPassRate, op: ">=", value: 0.975 }');
    expect(document).toContain('- { id: reliability, metric: erroredRate, op: "<=", value: 0 }');
    expect(document).toContain('- { id: selection, metric: toolSelectionAccuracy, op: ">=", value: 0.95, scope: each-target }');
    expect(document).toContain('- { id: no-new-failures, metric: newFailures, op: "==", value: 0 }');
    expect(document).toContain('- { id: latency, metric: toolLatencyP95Ms, op: "<=", value: 2500, severity: advisory }');
    expect(document).not.toContain("executionSuccessRate");
    expect(gateFormOf(document)).toEqual(form);
  });

  it("does not take a hand-written policy for one of its own, so saving cannot drop a rule", () => {
    const own = gateDocument({ ...emptyGateForm(), key: "release", title: "Release" });
    expect(gateFormOf(own)).not.toBeNull();
    expect(gateFormOf(own.replace("scenarioPassRate", "blockingScenarioPassRate"))).toBeNull();   // a metric the form does not offer
    expect(gateFormOf(own.replace('value: 1 }', 'value: 1, tag: critical }'))).toBeNull();        // an option the form does not offer
    expect(gateFormOf(own + "    - { metric: argumentAccuracy, op: \">=\", value: 0.9 }\n")).toBeNull();
    expect(gateFormOf("kind: QualityGatePolicy\n")).toBeNull();
  });

  it("says what is missing before anything is sent", () => {
    const form = emptyGateForm();
    expect(gateFormProblems(form)).toEqual(["gates.problem.title", "gates.problem.key"]);
    form.title = "Release";
    form.key = "Release 1";
    expect(gateFormProblems(form)).toEqual(["gates.problem.key"]);
    form.key = "release";
    form.rules.passRate = { on: true, value: 120 };
    expect(gateFormProblems(form)).toEqual(["gates.problem.percent"]);
    form.rules.passRate.on = false;
    form.rules.errored.on = false;
    form.rules.latency = { on: true, value: 3000 };
    expect(gateFormProblems(form)).toEqual(["gates.problem.noRule"]);   // a warning-only rule decides nothing
  });
});

describe("run numbers", () => {
  it("counts a result that ended in an error beside the success rate, never inside it", () => {
    const runs = [{ counters: { passed: 19, failed: 3, errored: 3 } }];
    expect(successRate(runs)).toEqual({ passed: 19, judged: 22, errored: 3, rate: 19 / 22 });
    expect(successRate([]).rate).toBeNull();
    expect(["passed", "failed", "errored", null].map((verdict) => endedBadly({ verdict }))).toEqual([false, true, true, false]);
  });
});

describe("quality gates", () => {
  const summary = (extra: Record<string, unknown> = {}) => ({ key: "release", title: "Release gate", latestVersion: 1, projectDefault: false, ...extra });
  const detail = (content: string, extra: Record<string, unknown> = {}) => ({
    key: "release", title: "Release gate", projectDefault: false, datasets: ["gold"], versions: [1],
    latest: { policy: "release", number: 1, title: "Release gate", content, contentHash: "ab", createdBy: user, createdUtc: "2026-12-18T09:00:00Z" }, ...extra,
  });

  it("creates a gate from the form, makes it the project default and edits it as a new version", async () => {
    let policies: unknown[] = [];
    let stored = "";
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["results.read", "gates.manage"]),
      [`GET ${p}/gate-policies`]: () => Response.json(policies),
      [`POST ${p}/gate-policies`]: async (r) => {
        stored = ((await r.json()) as { content: string }).content;
        policies = [summary()];
        return Response.json(detail(stored), { status: 201 });
      },
      [`GET ${p}/gate-policies/release`]: () => Response.json(detail(stored)),
      [`PUT ${p}/gate-policies/release/project-default`]: () => {
        policies = [summary({ projectDefault: true })];
        return Response.json(detail(stored, { projectDefault: true }));
      },
      [`POST ${p}/gate-policies/release/versions`]: async (r) => {
        stored = ((await r.json()) as { content: string }).content;
        policies = [summary({ projectDefault: true, latestVersion: 2 })];
        return Response.json(detail(stored, { latest: { ...detail(stored).latest, number: 2 } }), { status: 201 });
      },
    });
    renderApp(client, "/projects/stock/gates");
    expect(await screen.findByText("No quality gate yet")).toBeInTheDocument();

    // Nothing is sent while the form is incomplete.
    await userEvent.click(screen.getByRole("button", { name: "New gate" }));   // the form only on request
    const form = screen.getByRole("form", { name: "New quality gate" });
    await userEvent.click(within(form).getByRole("button", { name: "Create gate" }));
    expect(await within(form).findByText(/Give the gate a name/)).toBeInTheDocument();
    expect(requests.filter((r) => r.method === "POST")).toHaveLength(0);

    await userEvent.type(within(form).getByRole("textbox", { name: "Name" }), "Release gate");
    expect(within(form).getByRole("textbox", { name: "Key" })).toHaveValue("release-gate");   // proposed from the name
    await userEvent.clear(within(form).getByRole("textbox", { name: "Key" }));
    await userEvent.type(within(form).getByRole("textbox", { name: "Key" }), "release");
    const passRate = within(form).getByRole("spinbutton", { name: /Limit for: Share of tests that pass/ });
    await userEvent.clear(passRate);
    await userEvent.type(passRate, "90");
    await userEvent.click(within(form).getByRole("checkbox", { name: "No test fails that passed in the reference run" }));
    expect(within(form).getByText(/Needs a reference run/)).toBeInTheDocument();
    await userEvent.click(within(form).getByRole("button", { name: "Create gate" }));

    await waitFor(async () => expect(await bodies(requests, "POST", `${p}/gate-policies`)).toHaveLength(1));
    expect(stored).toContain("metadata: { key: release, title: \"Release gate\" }");
    expect(stored).toContain('metric: scenarioPassRate, op: ">=", value: 0.9 }');
    expect(stored).toContain("metric: newFailures");
    expect(stored).toContain("metric: erroredRate");

    // Listed, with a warning that no gate is the default yet; then made the default.
    const row = (await screen.findByRole("cell", { name: "Release gate" })).closest("tr")!;
    expect(screen.getByText(/No gate is the project's default/)).toBeInTheDocument();
    await userEvent.click(within(row).getByRole("button", { name: "Make default: Release gate" }));
    await waitFor(async () => expect(await bodies(requests, "PUT", `${p}/gate-policies/release/project-default`)).toEqual([{ default: true }]));
    expect(await screen.findByText("Project default")).toBeInTheDocument();
    expectNamesHoldVisibleText();
    expect(screen.queryByText(/No gate is the project's default/)).not.toBeInTheDocument();

    // Editing loads the stored rules into the form; saving adds a version and never sends the key field.
    await userEvent.click(screen.getByRole("button", { name: "Edit: Release gate" }));
    const edit = await screen.findByRole("form", { name: "Edit Release gate" });
    await waitFor(() => expect(within(edit).getByRole("spinbutton", { name: /Limit for: Share of tests that pass/ })).toHaveValue(90));
    expect(within(edit).getByRole("checkbox", { name: "No test fails that passed in the reference run" })).toBeChecked();
    expect(within(edit).queryByRole("textbox", { name: "Key" })).not.toBeInTheDocument();
    expect(screen.getByText("Chosen for these test sets: gold")).toBeInTheDocument();
    await userEvent.click(within(edit).getByRole("checkbox", { name: "No test fails that passed in the reference run" }));
    await userEvent.click(within(edit).getByRole("button", { name: "Save as new version" }));
    await waitFor(async () => expect(await bodies(requests, "POST", `${p}/gate-policies/release/versions`)).toHaveLength(1));
    expect(stored).not.toContain("newFailures");
    expect(stored).toContain("key: release,");
    await waitFor(() => expect(screen.queryByRole("form")).not.toBeInTheDocument());   // saved: back to the list
  });

  it("shows a hand-written gate without offering to save over it, and nothing to change without the right", async () => {
    const handwritten = "apiVersion: sentinel/v1\nkind: QualityGatePolicy\nmetadata: { key: release, title: Release gate }\nspec:\n  rules:\n    - { metric: argumentAccuracy, op: \">=\", value: 0.9 }\n";
    const routes = {
      [`GET ${p}/gate-policies`]: () => Response.json([summary({ projectDefault: true })]),
      [`GET ${p}/gate-policies/release`]: () => Response.json(detail(handwritten)),
    };
    const manager = fakeApi({ "GET /api/v1/me": me(["results.read", "gates.manage"]), ...routes });
    const first = renderApp(manager.client, "/projects/stock/gates");
    await userEvent.click(await screen.findByRole("button", { name: "Edit: Release gate" }));
    expect(await screen.findByText(/holds rules the form does not offer/)).toBeInTheDocument();
    expect(screen.getByText(/argumentAccuracy/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Save as new version" })).not.toBeInTheDocument();
    first.unmount();

    const reader = fakeApi({ "GET /api/v1/me": me(["results.read"]), ...routes });
    renderApp(reader.client, "/projects/stock/gates");
    expect(await screen.findByRole("cell", { name: /Release gate/ })).toBeInTheDocument();
    expect(screen.getByText(/You can see the gates but not change them/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Edit: Release gate" })).not.toBeInTheDocument();
    expect(screen.queryByRole("form", { name: "New quality gate" })).not.toBeInTheDocument();
  });
});

describe("a run's server version", () => {
  it("is sent with a run started in the dashboard, so the release page can find the run", async () => {
    const posted: unknown[] = [];
    const { client } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read", "executions.run", "results.read"]),
      [`GET ${p}`]: () => Response.json({ key: "stock", name: "Stock", description: null, teamKey: "inv", dataClassification: "internal", status: "active", environments: [{ key: "test", name: "Test", productionLike: false }] }),
      [`GET ${p}/datasets`]: () => Response.json([{ key: "gold", name: "Gold", server: "inventory", publishedVersion: 1, publishedLabel: null, draftVersion: null }]),
      [`GET ${p}/model-configurations`]: () => Response.json([]),
      [`POST ${p}/executions/estimate`]: () => Response.json({ items: 1, agenticItems: 0, inputTokens: 0, outputTokens: 0, cost: null, currency: "USD", notes: [] }),
      [`POST ${p}/executions`]: async (r) => {
        posted.push(await r.json());
        return Response.json({ id: "0193f4c2-0000-7000-8000-000000000042" }, { status: 201 });
      },
    });
    renderApp(client, "/projects/stock/run");
    await screen.findByRole("option", { name: /^Gold, server / });   // which server its tests run on
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Test set" }), "gold");
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Environment" }), "test");
    await userEvent.type(screen.getByRole("textbox", { name: /Server version/ }), " 2.4.0 ");
    await userEvent.click(screen.getByRole("button", { name: "Start run" }));
    await waitFor(() => expect(posted).toHaveLength(1));
    expect(posted[0]).toMatchObject({ dataset: "gold", ciContext: { serverVersion: "2.4.0" } });
  });
});

describe("a run of a test set whose tools are blocked", () => {
  it("is asked about before it starts, in the person's language, and starts when told to", async () => {
    const posted: unknown[] = [];
    const entry = (scenario: string, title: string, version: number) => ({ scenario, title, version, contentHash: "h", state: "approved", findings: [], latestApprovedVersion: version });
    const { client } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read", "servers.read", "executions.run", "results.read"]),
      [`GET ${p}`]: () => Response.json({ key: "stock", name: "Stock", description: null, teamKey: "inv", dataClassification: "internal", status: "active", environments: [{ key: "test", name: "Test", productionLike: false }] }),
      [`GET ${p}/datasets`]: () => Response.json([{ key: "gold", name: "Gold", server: "inventory", publishedVersion: 1, publishedLabel: null, draftVersion: null }]),
      [`GET ${p}/datasets/gold/versions/1`]: () => Response.json({ dataset: "gold", number: 1, state: "published", entries: [entry("stock.read", "Reads the stock", 3), entry("stock.adjust", "Adjusts the stock", 2)] }),
      [`GET ${p}/scenarios/stock.read/versions/3`]: () => Response.json({ scenario: "stock.read", title: "Reads the stock", toolRefs: [{ tool: "get_stock", kind: "step" }],
        content: { spec: { steps: [{ id: "s", call: "get_stock", assertions: [{ id: "ok", type: "execution-succeeded" }] }] } } }),
      [`GET ${p}/scenarios/stock.adjust/versions/2`]: () => Response.json({ scenario: "stock.adjust", title: "Adjusts the stock", toolRefs: [{ tool: "adjust_stock", kind: "step" }],
        content: { spec: { steps: [{ id: "s", call: "adjust_stock", assertions: [{ id: "ok", type: "execution-succeeded" }] }] } } }),
      [`GET ${p}/servers`]: () => Response.json([{ key: "inventory", name: "Inventory", status: "active", environments: [{ environment: "test", defaultToolAction: "block" }] }]),
      [`GET ${p}/servers/inventory/environments/test/tool-policies`]: () => Response.json([
        { toolName: "get_stock", classification: "read-only", action: "allow", blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null },
        { toolName: "adjust_stock", classification: "mutating", action: "block", blockInvalidArguments: true, confirmedByUserId: null, confirmedUtc: null }]),
      [`GET ${p}/model-configurations`]: () => Response.json([]),
      [`POST ${p}/executions/estimate`]: () => Response.json({ items: 2, agenticItems: 0, inputTokens: 0, outputTokens: 0, cost: null, currency: "USD", notes: [] }),
      [`POST ${p}/executions`]: async (r) => {
        posted.push(await r.json());
        return Response.json({ id: "0193f4c2-0000-7000-8000-000000000043" }, { status: 201 });
      },
    });
    renderApp(client, "/projects/stock/run?dataset=gold", "tr");
    await screen.findByRole("option", { name: "Gold, sunucu: inventory" });
    expect(await screen.findByRole("combobox", { name: "Ortam" })).toHaveValue("test");   // the only one is chosen already
    await userEvent.click(screen.getByRole("button", { name: "Çalıştırmayı başlat" }));

    const dialog = await screen.findByRole("alertdialog", { name: "2 testin 1 tanesi sonuç vermeyecek" });
    expect(within(dialog).getByText(/1 test, test ortamında testlerde gerçekten çağrılmayan bir aracı çağırıyor \(adjust_stock\)/)).toBeInTheDocument();
    expect(within(dialog).getByRole("link", { name: "Adjusts the stock" })).toHaveAttribute("href", "/projects/stock/scenarios/stock.adjust");
    expect(within(dialog).queryByText(/sayılan bir beklentisi yok/)).not.toBeInTheDocument();   // approved tests: their expectations count
    expect(posted).toHaveLength(0);
    expectNamesHoldVisibleText();

    await userEvent.click(within(dialog).getByRole("button", { name: "Yine de çalıştır" }));
    await waitFor(() => expect(posted).toHaveLength(1));
    expect(posted[0]).toMatchObject({ dataset: "gold", environment: "test" });
  });
});

describe("saved selections", () => {
  it("keeps the ticked tests under a name, ticks them again, runs them as that selection, and deletes it after asking", async () => {
    let suites: { key: string; name: string; server: string; entries: number; updatedUtc: string }[] = [];
    let entries: string[] = [];
    const posted: Record<string, unknown>[] = [];
    const scenario = (key: string, title: string) => ({
      key, title, server: "inventory", category: "functional", type: "positive", priority: "medium", status: "active", label: "approved", currentVersion: 1, currentState: "approved",
      currentOrigin: "manual", approvedVersion: 1, tags: [],
    });
    const version = (key: string) => () => Response.json({ scenario: key, title: key, toolRefs: [], content: { metadata: { key }, spec: { steps: [{ id: "s", call: "get_stock", assertions: [{ id: "ok", type: "execution-succeeded" }] }] } } });
    const suite = () => Response.json({ key: "smoke", name: "Smoke", description: null, server: "inventory", allApproved: true, updatedUtc: "2026-12-18T09:00:00Z",
      entries: entries.map((e) => ({ scenario: e, title: e, pinnedVersion: null, resolvedVersion: 1, resolvedState: "approved", resolvedContentHash: "h", label: "" })) });
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read", "scenarios.edit", "executions.run", "results.read", "servers.read"]),
      [`GET ${p}`]: () => Response.json({ key: "stock", name: "Stock", description: null, teamKey: "inv", dataClassification: "internal", status: "active", environments: [{ key: "test", name: "Test", productionLike: false }] }),
      [`GET ${p}/servers`]: () => Response.json([{ key: "inventory", name: "Inventory", description: null, status: "active", environments: [{ environment: "test", defaultToolAction: "allow" }] }]),
      [`GET ${p}/scenarios`]: () => Response.json([scenario("stock.read", "Reads the stock"), scenario("stock.list", "Lists the warehouses"), scenario("stock.none", "Unknown article")]),
      ...Object.fromEntries(["stock.read", "stock.list", "stock.none"].map((k) => [`GET ${p}/scenarios/${k}/versions/1`, version(k)])),
      [`GET ${p}/suites`]: () => Response.json(suites),
      [`POST ${p}/suites`]: async (r) => {
        const body = (await r.json()) as { key: string; name: string; server: string };
        suites = [{ ...body, entries: 0, updatedUtc: "2026-12-18T09:00:00Z" }];
        return suite();
      },
      [`PUT ${p}/suites/smoke/entries/stock.read`]: () => { entries = [...entries, "stock.read"]; suites[0]!.entries = entries.length; return suite(); },
      [`PUT ${p}/suites/smoke/entries/stock.list`]: () => { entries = [...entries, "stock.list"]; suites[0]!.entries = entries.length; return suite(); },
      [`GET ${p}/suites/smoke`]: suite,
      [`DELETE ${p}/suites/smoke`]: () => { suites = []; return new Response(null, { status: 204 }); },
      [`POST ${p}/executions`]: async (r) => {
        posted.push(await r.json() as Record<string, unknown>);
        return Response.json({ id: "0193f4c2-0000-7000-8000-000000000044" }, { status: 201 });
      },
    });
    const first = renderApp(client, "/projects/stock/tests");
    const table = await screen.findByRole("table", { name: "Tool tests" });
    expect(screen.queryByRole("button", { name: "Saved selections" })).not.toBeInTheDocument();   // nothing saved, nothing to choose
    expect(screen.queryByRole("button", { name: "Save this selection" })).not.toBeInTheDocument();   // nothing ticked to save
    await userEvent.click(within(table).getByRole("checkbox", { name: /Reads the stock/ }));
    await userEvent.click(within(table).getByRole("checkbox", { name: /Lists the warehouses/ }));
    await userEvent.click(screen.getByRole("button", { name: "Save this selection" }));
    const form = screen.getByRole("form", { name: "Save this selection" });
    await userEvent.type(within(form).getByRole("textbox", { name: "Name of the selection" }), "Smoke");
    await userEvent.click(within(form).getByRole("button", { name: "Save" }));
    await waitFor(async () => expect(await bodies(requests, "POST", `${p}/suites`)).toEqual([{ key: "smoke", name: "Smoke", server: "inventory", description: null }]));
    await waitFor(() => expect(entries).toEqual(["stock.read", "stock.list"]));

    await userEvent.click(screen.getByRole("button", { name: "Clear" }));
    expect(screen.getByRole("button", { name: "Run (0)" })).toBeDisabled();
    await userEvent.click(await screen.findByRole("button", { name: "Saved selections" }));
    await userEvent.click(await screen.findByRole("menuitem", { name: /^Smoke/ }));
    await userEvent.click(await screen.findByRole("button", { name: "Run (2)" }));
    await waitFor(() => expect(posted).toHaveLength(1));
    expect(posted[0]).toMatchObject({ suite: "smoke", environment: "test", server: null, scenarios: null });   // run as the selection: its result keeps naming it
    first.unmount();

    // One test more is a different choice: it runs as what it is, not under the selection's name.
    const second = renderApp(client, "/projects/stock/tests?suite=smoke");   // the address of the earlier suite page leads here, too
    const again = await screen.findByRole("table", { name: "Tool tests" });
    await screen.findByRole("button", { name: "Run (2)" });
    await userEvent.click(within(again).getByRole("checkbox", { name: /Unknown article/ }));
    await userEvent.click(screen.getByRole("button", { name: "Run (3)" }));
    await waitFor(() => expect(posted).toHaveLength(2));
    expect(posted[1]!.suite ?? null).toBeNull();
    expect(posted[1]!.scenarios).toHaveLength(3);
    second.unmount();

    renderApp(client, "/projects/stock/tests");
    await userEvent.click(await screen.findByRole("button", { name: "Saved selections" }));
    await userEvent.click(await screen.findByRole("menuitem", { name: "Delete “Smoke”" }));
    const dialog = await screen.findByRole("alertdialog", { name: "Delete Smoke?" });
    expect(requests.some((r) => r.method === "DELETE")).toBe(false);   // asks first
    expect(within(dialog).getByText(/the tests themselves and the results of earlier runs stay/)).toBeInTheDocument();
    await userEvent.click(within(dialog).getAllByRole("button").at(-1)!);
    await waitFor(() => expect(screen.queryByRole("button", { name: "Saved selections" })).not.toBeInTheDocument());
  });
});

describe("team members", () => {
  it("adds a person to a team and takes them out; a team mapped to a group is not changed here", async () => {
    let members: unknown[] = [];
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me([], ["teams.manage", "users.manage"]),
      "GET /api/v1/teams": () => Response.json([{ key: "inv", name: "Inventory", externalGroupId: null, memberCount: members.length }, { key: "ops", name: "Operations", externalGroupId: "grp-ops", memberCount: 3 }]),
      "GET /api/v1/teams/inv/members": () => Response.json(members),
      "GET /api/v1/teams/ops/members": () => Response.json([{ userId: "u9", displayName: "Zeynep", email: null, role: "member" }]),
      "GET /api/v1/users": () => Response.json([
        { id: "u2", displayName: "Mehmet", email: "mehmet@example.test", status: "active", lastLoginUtc: null },
        { id: "u3", displayName: "Gone", email: null, status: "disabled", lastLoginUtc: null },
      ]),
      "PUT /api/v1/teams/inv/members/u2": () => {
        members = [{ userId: "u2", displayName: "Mehmet", email: "mehmet@example.test", role: "maintainer" }];
        return new Response(null, { status: 204 });
      },
      "DELETE /api/v1/teams/inv/members/u2": () => {
        members = [];
        return new Response(null, { status: 204 });
      },
    });
    renderApp(client, "/admin/teams");
    await userEvent.click(await screen.findByRole("button", { name: "Members: Inventory" }));
    expect(await screen.findByText("Nobody in this team yet")).toBeInTheDocument();
    const form = screen.getByRole("form", { name: "Add to team" });
    await screen.findByRole("option", { name: "Mehmet (mehmet@example.test)" });
    expect(within(form).queryByRole("option", { name: /Gone/ })).not.toBeInTheDocument();   // only active people
    await userEvent.selectOptions(within(form).getByRole("combobox", { name: "Person" }), "u2");
    await userEvent.selectOptions(within(form).getByRole("combobox", { name: "Role in the team" }), "maintainer");
    await userEvent.click(within(form).getByRole("button", { name: "Add to team" }));
    await waitFor(async () => expect(await bodies(requests, "PUT", "/api/v1/teams/inv/members/u2")).toEqual([{ role: "maintainer" }]));
    const row = (await screen.findByRole("cell", { name: "Mehmet" })).closest("tr")!;
    expect(within(row).getByText("Team maintainer")).toBeInTheDocument();
    expectNamesHoldVisibleText();

    await userEvent.click(within(row).getByRole("button", { name: "Take out: Mehmet" }));
    expect(await screen.findByText("Nobody in this team yet")).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "Members: Operations" }));
    expect(await screen.findByRole("cell", { name: "Zeynep" })).toBeInTheDocument();
    expect(screen.getAllByText(/members come from that group/).length).toBeGreaterThan(0);
    expect(screen.queryByRole("form", { name: "Add to team" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Take out: Zeynep" })).not.toBeInTheDocument();
  });
});

describe("a test set's gate and reference run", () => {
  const gold = `${p}/datasets/gold`;
  const run = "0193f4c2-0000-7000-8000-000000000042";
  const datasetRoutes = (gate: () => string | null): Record<string, Handler> => ({
    [`GET ${gold}`]: () => Response.json({ key: "gold", name: "Gold", description: null, server: "inventory", gate: gate(),
      versions: [{ number: 1, state: "published", label: null, entries: 1, manifestHash: null, createdUtc: "2026-12-18T09:00:00Z", publishedUtc: null, retiredUtc: null }] }),
    [`GET ${gold}/versions/1`]: () => Response.json({ dataset: "gold", number: 1, state: "published", label: null, basedOn: null, manifestHash: "sha256:ab", createdBy: user,
      createdUtc: "2026-12-18T09:00:00Z", publishedBy: null, publishedUtc: null, retiredBy: null, retiredUtc: null, retirementReason: null, entries: [] }),
    [`GET ${p}/scenarios`]: () => Response.json([]),
  });
  const baseline = (extra: Record<string, unknown> = {}) => ({ id: "b1", dataset: "gold", tag: "default", execution: run, datasetVersion: 1, verdict: "passed", promotedBy: user,
    promotedUtc: "2026-12-18T10:00:00Z", active: true, replacedUtc: null, ...extra });

  it("chooses the gate of a test set, and says when no gate would apply", async () => {
    let gate: string | null = null;
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read", "results.read", "gates.manage"]),
      ...datasetRoutes(() => gate),
      [`GET ${p}/gate-policies`]: () => Response.json([{ key: "release", title: "Release gate", latestVersion: 1, projectDefault: false }]),
      [`GET ${gold}/baselines`]: () => Response.json([baseline(), baseline({ id: "b0", execution: "0193f4c2-0000-7000-8000-000000000001", active: false, replacedUtc: "2026-12-18T10:00:00Z" })]),
      [`PUT ${gold}/gate`]: async (r) => {
        gate = ((await r.json()) as { policy: string | null }).policy;
        return Response.json({});
      },
    });
    renderApp(client, "/projects/stock/datasets/gold");
    const choice = await screen.findByRole("combobox", { name: "Gate for this test set" });
    expect(within(choice).getByRole("option", { name: "Project default (none chosen)" })).toBeInTheDocument();
    expect(screen.getByText(/The project has no default gate/)).toBeInTheDocument();
    await userEvent.selectOptions(choice, "release");
    await waitFor(async () => expect(await bodies(requests, "PUT", `${gold}/gate`)).toEqual([{ policy: "release" }]));
    await waitFor(() => expect(screen.getByRole("combobox", { name: "Gate for this test set" })).toHaveValue("release"));
    expect(screen.queryByText(/The project has no default gate/)).not.toBeInTheDocument();
    // Back to the project's default: the set's own gate is removed, not replaced by an empty name.
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Gate for this test set" }), "");
    await waitFor(async () => expect(await bodies(requests, "PUT", `${gold}/gate`)).toEqual([{ policy: "release" }, { policy: null }]));

    // The reference runs of the test set: the current one and the one it replaced.
    const table = screen.getByRole("table", { name: "Reference run" });
    expect(within(table).getByText("current reference")).toBeInTheDocument();
    expect(within(table).getByText("replaced")).toBeInTheDocument();
    expect(within(table).getAllByRole("link")[0]).toHaveAttribute("href", `/projects/stock/executions/${run}`);
  });

  const execution = (extra: Record<string, unknown> = {}) => ({
    id: run, kind: "dataset", status: "completed", trigger: "ui", server: "inventory", environment: "test", manifestHash: "sha256:ab",
    counters: { total: 1, completed: 1, passed: 1, failed: 0, errored: 0 },
    targets: [{ ordinal: 0, modelConfiguration: null, modelConfigurationVersion: null, agentProfile: null, agentProfileVersion: null },
      { ordinal: 1, modelConfiguration: "qwen", modelConfigurationVersion: 1, agentProfile: null, agentProfileVersion: null }],
    scenarios: [], requestedByUserId: "u2", createdUtc: "2026-12-18T09:00:00Z",
    startedUtc: null, completedUtc: "2026-12-18T09:01:00Z", cancelRequestedUtc: null, verdict: "passed", verdictReason: "All 1 evaluated scenario run(s) passed.",
    source: { kind: "dataset", key: "gold", version: 1, label: null, manifestHash: null, allApproved: true }, ...extra,
  });
  const executionRoutes = (x: () => unknown): Record<string, Handler> => ({
    [`GET ${p}/executions/${run}`]: () => Response.json(x()),
    [`GET ${p}/executions/${run}/items`]: () => Response.json([]),
    [`GET ${p}/executions/${run}/results`]: () => Response.json({ executionId: run, evaluationRevision: 1, verdict: "passed", verdictReason: null, scenarios: [], metrics: [] }),
    [`GET ${p}/executions/${run}/criteria`]: () => Response.json({ executionId: run, scenarios: [] }),
    [`GET ${p}/executions/${run}/failures`]: () => Response.json([]),
  });

  it("makes a finished run of a test set the reference, after a confirmation", async () => {
    let baselines: unknown[] = [];
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["results.read", "baselines.promote"]),
      ...executionRoutes(() => execution()),
      [`GET ${gold}/baselines`]: () => Response.json(baselines),
      [`POST ${gold}/baselines`]: () => {
        baselines = [baseline()];
        return Response.json(baseline(), { status: 201 });
      },
    });
    renderApp(client, `/projects/stock/executions/${run}`);
    await userEvent.click(await screen.findByRole("button", { name: "Make reference" }));
    // What the tests ran with and how the run was started are said in words, not as "no model, qwen v1" and "ui".
    expect(screen.getByText("tests without a model (the tool is called directly), model qwen (settings version 1)")).toBeInTheDocument();
    expect(screen.getByText("started in the dashboard")).toBeInTheDocument();
    const dialog = await screen.findByRole("alertdialog");
    expect(within(dialog).getByText(/Later runs of "gold" are compared with this run/)).toBeInTheDocument();
    expect(requests.filter((r) => r.method === "POST")).toHaveLength(0);   // nothing before the confirmation
    await userEvent.click(within(dialog).getByRole("button", { name: "Make reference" }));
    await waitFor(async () => expect(await bodies(requests, "POST", `${gold}/baselines`)).toEqual([{ execution: run, tag: null }]));
    expect(await screen.findByText(/This run is the current reference of its test set/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Make reference" })).not.toBeInTheDocument();
  });

  it("offers no reference for a run that cannot be one, and no button without the right", async () => {
    const adHoc = fakeApi({ "GET /api/v1/me": me(["results.read", "baselines.promote"]), ...executionRoutes(() => execution({ kind: "ad-hoc", source: null })) });
    const first = renderApp(adHoc.client, `/projects/stock/executions/${run}`);
    await screen.findByRole("heading", { level: 1 });
    await screen.findByText("sha256:ab");
    expect(screen.queryByRole("heading", { name: "Reference run" })).not.toBeInTheDocument();
    expect(adHoc.requests.some((r) => r.url.includes("/baselines"))).toBe(false);
    first.unmount();

    const errored = fakeApi({
      "GET /api/v1/me": me(["results.read", "baselines.promote"]),
      ...executionRoutes(() => execution({ verdict: "errored" })),
      [`GET ${gold}/baselines`]: () => Response.json([]),
    });
    const second = renderApp(errored.client, `/projects/stock/executions/${run}`);
    await screen.findByText("sha256:ab");
    await new Promise((resolve) => setTimeout(resolve, 150));   // time for a (wrong) request for the reference runs to come back
    expect(screen.queryByRole("heading", { name: "Reference run" })).not.toBeInTheDocument();   // an errored run measures nothing
    expect(errored.requests.some((r) => r.url.includes("/baselines"))).toBe(false);
    second.unmount();

    const reader = fakeApi({ "GET /api/v1/me": me(["results.read"]), ...executionRoutes(() => execution()), [`GET ${gold}/baselines`]: () => Response.json([]) });
    renderApp(reader.client, `/projects/stock/executions/${run}`);
    expect(await screen.findByText(/Choosing the reference run needs the right/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Make reference" })).not.toBeInTheDocument();
  });
});
