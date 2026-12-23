import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { describe, expect, it } from "vitest";
import { createSentinelClient } from "@mcp-sentinel/api-client";
import { App } from "./App";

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

const me = (permissions: string[]) => () =>
  Response.json({ userId: "u1", displayName: "Ayşe", email: null, authenticatedBy: "session", globalPermissions: [], projects: [{ projectKey: "stock", permissions }] });
const p = "/api/v1/projects/stock";
const gold = `${p}/datasets/gold`;
const manifest = "sha256:" + "c".repeat(64);

const dataset = (versions: { number: number; state: string; label?: string }[]) => () =>
  Response.json({ key: "gold", name: "Gold", description: null, server: "inventory",
    versions: versions.map((v) => ({ number: v.number, state: v.state, label: v.label ?? null, entries: 1, manifestHash: null, createdUtc: "2026-12-18T09:00:00Z", publishedUtc: null, retiredUtc: null })) });
const user = { id: "u2", displayName: "QA Lead" };
const version = (number: number, state: string, entries: object[]) => () =>
  Response.json({ dataset: "gold", number, state, label: null, basedOn: null, manifestHash: manifest, createdBy: user, createdUtc: "2026-12-18T09:00:00Z",
    publishedBy: null, publishedUtc: null, retiredBy: null, retiredUtc: null, retirementReason: null, entries });
const entry = (scenario: string, v: number, issues: string[] = [], latest: number | null = null) =>
  ({ scenario, version: v, title: `Title ${scenario}`, contentHash: "sha256:aa", latestApprovedVersion: latest, issues });
const summary = (key: string, approved: number | null) =>
  ({ key, title: `Title ${key}`, server: "inventory", category: "agentic", type: "tool-selection", priority: "high", status: "active", label: "approved",
    currentVersion: approved ?? 1, currentState: "approved", currentOrigin: "manual", approvedVersion: approved, tags: [] });

function renderApp(client: ReturnType<typeof fakeApi>["client"], path: string) {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App client={client} locale="en" pollIntervalMs={20} />
    </MemoryRouter>,
  );
}

describe("golden datasets", () => {
  it("assembles a draft from approved scenarios and publishes it bound to the manifest hash", async () => {
    const calls: { method: string; path: string; body: unknown }[] = [];
    const record = (status = 200, body: () => Response = version(1, "draft", [])) => async (r: Request) => {
      calls.push({ method: r.method, path: new URL(r.url).pathname, body: r.method === "GET" || r.headers.get("content-length") === "0" ? null : await r.text().then((x) => (x ? JSON.parse(x) : null)) });
      return status === 200 ? body() : new Response(null, { status });
    };
    const { client } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read", "scenarios.edit", "datasets.manage", "datasets.publish"]),
      [`GET ${gold}`]: dataset([{ number: 1, state: "draft" }]),
      [`GET ${gold}/versions/1`]: version(1, "draft", [entry("inv.a", 1, ["update-available"], 2), entry("inv.old", 1, ["deprecated"])]),
      [`GET ${p}/scenarios`]: () => Response.json([summary("inv.a", 2), summary("inv.b", 3), summary("inv.c", 1), summary("inv.draft-only", null)]),
      [`PUT ${gold}/draft/entries/inv.b`]: record(),
      [`PUT ${gold}/draft/entries/inv.c`]: record(),
      [`DELETE ${gold}/draft/entries/inv.old`]: record(),
      [`POST ${gold}/draft/update-to-latest`]: record(),
      [`POST ${gold}/draft/publish`]: record(),
    });
    renderApp(client, "/projects/stock/datasets/gold");
    const entries = await screen.findByRole("table", { name: "Entries" });
    expect(within(entries).getByText("newer approved v2 available")).toBeInTheDocument();
    expect(within(entries).getByText("deprecated: cannot be published")).toBeInTheDocument();

    // Only approved scenarios not yet in the draft are offered, at their approved version.
    // Several are ticked and added together, or a new one is written by hand for this set.
    const picker = await screen.findByRole("table", { name: "Approved tests" });
    expect(within(picker).getAllByRole("checkbox").map((c) => c.getAttribute("aria-label"))).toEqual([expect.stringContaining("Title inv.b"), expect.stringContaining("Title inv.c")]);
    for (const box of within(picker).getAllByRole("checkbox")) await userEvent.click(box);
    expect(screen.getByRole("link", { name: "Write a test yourself" })).toHaveAttribute("href", "/projects/stock/scenarios/new?server=inventory&dataset=gold");
    await userEvent.click(screen.getByRole("button", { name: "Add (2)" }));
    await waitFor(() => expect(calls).toHaveLength(2));
    await userEvent.click(screen.getByRole("button", { name: "Remove inv.old" }));
    await userEvent.click(screen.getByRole("button", { name: "Update all to the latest approved versions" }));
    await userEvent.type(screen.getByRole("textbox", { name: "Label (optional)" }), "2027-Q1");
    expect(screen.getByText(`Publishing freezes exactly these entries (fingerprint ${manifest}).`)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Publish v1" }));
    // Publishing freezes the version: it is confirmed in a dialog first.
    const dialog = await screen.findByRole("alertdialog", { name: "Publish v1?" }, { timeout: 5000 });
    expect(calls.some((c) => c.path.endsWith("/draft/publish"))).toBe(false);
    await userEvent.click(within(dialog).getByRole("button", { name: "Publish v1" }));
    await waitFor(() => expect(calls.some((c) => c.path.endsWith("/draft/publish"))).toBe(true));
    expect(calls.map((c) => `${c.method} ${c.path.replace(gold, "")}`)).toEqual([
      "PUT /draft/entries/inv.b", "PUT /draft/entries/inv.c", "DELETE /draft/entries/inv.old", "POST /draft/update-to-latest", "POST /draft/publish"]);
    expect(calls[0]!.body).toEqual({ version: 3 });
    expect(calls[1]!.body).toEqual({ version: 1 });
    expect(calls[4]!.body).toEqual({ manifestHash: manifest, label: "2027-Q1" });
  });

  it("runs, retires and compares published versions; a curator without publish rights cannot publish", async () => {
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read", "datasets.manage", "executions.run", "project.read"]),
      [`GET ${gold}`]: dataset([{ number: 2, state: "published", label: "q2" }, { number: 1, state: "retired" }]),
      [`GET ${gold}/versions/2`]: version(2, "published", [entry("inv.a", 2)]),
      [`GET ${p}/scenarios`]: () => Response.json([]),
      [`GET ${gold}/diff`]: () => Response.json({ from: 1, to: 2, added: [{ scenario: "inv.b", version: 1, contentHash: "sha256:b" }], removed: [],
        updated: [{ scenario: "inv.a", fromVersion: 1, toVersion: 2, fromContentHash: "sha256:1", toContentHash: "sha256:2" }], unchanged: 4 }),
      [`GET ${p}`]: () => Response.json({ key: "stock", name: "Stock", team: "t", dataClassification: "internal", status: "active", environments: [{ key: "test", isProductionLike: false }] }),
      [`GET ${p}/datasets`]: () => Response.json([{ key: "gold", name: "Gold", server: "inventory", publishedVersion: 2, publishedLabel: "q2", draftVersion: null }]),
      [`GET ${p}/model-configurations`]: () => Response.json([{ key: "qwen", status: "active", currentVersion: 1, versions: [] }]),
    });
    renderApp(client, "/projects/stock/datasets/gold");
    await screen.findByRole("button", { name: "Run v2" });
    expect(screen.queryByRole("button", { name: /Retire/ })).not.toBeInTheDocument();   // datasets.publish only
    expect(screen.queryByRole("button", { name: /Publish/ })).not.toBeInTheDocument();
    // The trends page is not in the menu: this link is the way to it.
    expect(screen.getByRole("link", { name: "How its results changed over time" })).toHaveAttribute("href", "/projects/stock/trends?dataset=gold");

    await userEvent.selectOptions(screen.getByRole("combobox", { name: "From" }), "1");
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "To" }), "2");
    const diff = await screen.findByRole("list", { name: "Compare versions" });
    expect(within(diff).getByText("Added: inv.b v1")).toBeInTheDocument();
    expect(within(diff).getByText("Moved to another version: inv.a v1 → v2")).toBeInTheDocument();
    expect(within(diff).getByText("4 unchanged.")).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "Run v2" }));
    expect(await screen.findByRole("heading", { name: "Run a test set" })).toBeInTheDocument();
    expect(screen.getByRole("combobox", { name: "Test set" })).toHaveValue("gold");
    expect(screen.getByRole("textbox", { name: /Test set version/ })).toHaveValue("2");
    expect(requests.some((r) => r.url.includes("/diff?from=1&to=2"))).toBe(true);
  });

  it("retires a published version only after confirming, with the reason given", async () => {
    const retired: unknown[] = [];
    const { client } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read", "scenarios.edit", "datasets.manage", "datasets.publish"]),
      [`GET ${gold}`]: dataset([{ number: 1, state: "published" }]),
      [`GET ${gold}/versions/1`]: version(1, "published", [entry("inv.a", 2)]),
      [`GET ${p}/scenarios`]: () => Response.json([]),
      [`POST ${gold}/versions/1/retire`]: async (r) => {
        retired.push(await r.json());
        return Response.json({ dataset: "gold", number: 1, state: "retired" });
      },
    });
    renderApp(client, "/projects/stock/datasets/gold");
    const retire = await screen.findByRole("button", { name: "Retire v1" }, { timeout: 5000 });
    expect(retire).toBeDisabled();   // a reason is required
    await userEvent.type(screen.getByRole("textbox", { name: "Reason for retiring" }), "Replaced by v2");
    await userEvent.click(retire);
    const dialog = await screen.findByRole("alertdialog", { name: "Retire v1?" }, { timeout: 5000 });
    expect(within(dialog).getByText(/Reason: Replaced by v2/)).toBeInTheDocument();
    expect(retired).toHaveLength(0);
    await userEvent.click(within(dialog).getByRole("button", { name: "Retire v1" }));
    await waitFor(() => expect(retired).toEqual([{ reason: "Replaced by v2" }]), { timeout: 5000 });
  });

  it("lists datasets and creates one from a dialog", async () => {
    const created: unknown[] = [];
    const { client } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read", "datasets.manage"]),
      [`GET ${p}/datasets`]: () => Response.json([{ key: "gold", name: "Gold", server: "inventory", publishedVersion: 2, publishedLabel: "q2", draftVersion: 3 }]),
      [`GET ${p}/servers`]: () => Response.json([{ key: "inventory", name: "Inventory", status: "active", environments: [], etag: "\"e\"" }]),
      [`POST ${p}/datasets`]: async (r) => {
        created.push(await r.json());
        return Response.json({ key: "silver", name: "Silver", description: null, server: "inventory", versions: [] }, { status: 201 });
      },
      [`GET ${p}/datasets/silver`]: () => Response.json({ key: "silver", name: "Silver", description: null, server: "inventory", versions: [] }),
      [`GET ${p}/scenarios`]: () => Response.json([]),
    });
    renderApp(client, "/projects/stock/datasets");
    const list = await screen.findByRole("table", { name: "Test sets" }, { timeout: 5000 });
    expect(within(list).getByRole("link", { name: "Gold" })).toHaveAttribute("href", "/projects/stock/datasets/gold");
    expect(within(list).getByText("q2")).toBeInTheDocument();

    // Backing out of the dialog gives the focus back to the button that opened it (not to the top of the page).
    const opener = screen.getByRole("button", { name: "Create test set" });
    await userEvent.click(opener);
    // The dialog's buttons become reachable a moment after the dialog itself (the focus library's pass): waited for,
    // not assumed — this failed once in CI.
    await userEvent.click(await within(await screen.findByRole("dialog", { name: "Create test set" }, { timeout: 5000 })).findByRole("button", { name: "Cancel" }, { timeout: 5000 }));
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument(), { timeout: 5000 });
    expect(opener).toHaveFocus();
    await new Promise((resolve) => setTimeout(resolve, 400));   // the focus library's delayed pass (see Executions.test.tsx)

    await userEvent.click(opener);
    const dialog = await screen.findByRole("dialog", { name: "Create test set" }, { timeout: 5000 });
    const submit = within(dialog).getByRole("button", { name: "Create test set" });
    expect(submit).toBeDisabled();
    await userEvent.type(within(dialog).getByRole("textbox", { name: /^Name/ }), "Silver");
    await userEvent.type(within(dialog).getByRole("textbox", { name: /^Key/ }), "silver");
    await userEvent.selectOptions(within(dialog).getByRole("combobox", { name: /^Server/ }), "inventory");
    await userEvent.click(submit);
    await waitFor(() => expect(created).toEqual([{ key: "silver", name: "Silver", server: "inventory", description: null }]), { timeout: 5000 });
    expect(await screen.findByRole("heading", { level: 1, name: "Silver" }, { timeout: 5000 })).toBeInTheDocument();
  });

  it("starts a run of a dataset version with the chosen environment, models and trials", async () => {
    const posted: { body: unknown; key: string | null }[] = [];
    const id = "0193f4c2-0000-7000-8000-000000000009";
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["project.read", "executions.run", "results.read"]),
      [`GET ${p}`]: () => Response.json({ key: "stock", name: "Stock", team: "t", dataClassification: "internal", status: "active", environments: [{ key: "test", isProductionLike: false }] }),
      [`GET ${p}/datasets`]: () => Response.json([{ key: "gold", name: "Gold", server: "inventory", publishedVersion: 2, publishedLabel: "q2", draftVersion: null },
        { key: "unpublished", name: "Draft only", server: "inventory", publishedVersion: null, publishedLabel: null, draftVersion: 1 }]),
      [`GET ${p}/model-configurations`]: () => Response.json([{ key: "qwen", status: "active", currentVersion: 1, versions: [] }, { key: "old", status: "archived", currentVersion: 1, versions: [] }]),
      [`POST ${p}/executions`]: async (r) => {
        posted.push({ body: await r.json(), key: r.headers.get("Idempotency-Key") });
        return Response.json({ id }, { status: 201 });
      },
    });
    renderApp(client, "/projects/stock/run");
    const datasetChoice = await screen.findByRole("combobox", { name: "Test set" });
    await screen.findByRole("option", { name: /^Gold, server / });   // which server its tests run on
    expect(within(datasetChoice).queryByRole("option", { name: /Draft only/ })).not.toBeInTheDocument();   // nothing published to run
    await userEvent.selectOptions(datasetChoice, "gold");
    await userEvent.type(screen.getByRole("textbox", { name: /Test set version/ }), "q2");
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Environment" }), "test");
    expect(screen.queryByRole("checkbox", { name: "old" })).not.toBeInTheDocument();
    await userEvent.click(await screen.findByRole("checkbox", { name: "qwen" }));
    await userEvent.type(screen.getByRole("spinbutton", { name: /Trials/ }), "3");
    await userEvent.click(screen.getByRole("button", { name: "Start run" }));
    await waitFor(() => expect(posted).toHaveLength(1));
    expect(posted[0]!.body).toEqual({ server: null, environment: "test", scenarios: null, models: ["qwen"], agentProfile: null, trials: 3, trigger: "ui",
      ciContext: null, dataset: "gold", datasetVersion: "q2" });
    expect(posted[0]!.key).toMatch(/^[0-9a-f-]{36}$/);
    await waitFor(() => expect(requests.some((r) => r.method === "GET" && r.url.endsWith(`/executions/${id}`))).toBe(true));   // opened the run
  });

  it("shows each acceptance criterion with its trials, expected and actual", async () => {
    const id = "0193f4c2-0000-7000-8000-000000000007";
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read"]),
      [`GET ${p}/executions/${id}`]: () => Response.json({
        id, kind: "dataset", status: "completed", trigger: "ui", server: "inventory", environment: "test", manifestHash: "sha256:ab", counters: { total: 2, completed: 2, passed: 1, failed: 1, errored: 0 },
        targets: [{ ordinal: 0, modelConfiguration: null, modelConfigurationVersion: null, agentProfile: null, agentProfileVersion: null }],
        scenarios: [{ key: "inventory.read", title: "Read stock", category: "functional", contentHash: "sha256:cd" }], requestedByUserId: "u2",
        createdUtc: "2026-12-18T09:00:00Z", startedUtc: null, completedUtc: null, cancelRequestedUtc: null, verdict: "failed", verdictReason: "1 failed" }),
      [`GET ${p}/executions/${id}/items`]: () => Response.json([]),
      [`GET ${p}/executions/${id}/results`]: () => Response.json({ executionId: id, evaluationRevision: 1, verdict: "failed", verdictReason: null, scenarios: [], metrics: [] }),
      [`GET ${p}/executions/${id}/criteria`]: () => Response.json({ executionId: id, scenarios: [{ scenario: "inventory.read", title: "Read stock", targetOrdinal: 0, modelConfiguration: null, criteria: [
        { id: "ac-quantity", text: "The quantity is 18.", manual: false, outcome: "partial", trialsMet: 1, trialsEvaluated: 2,
          checks: [{ assertion: "quantity", type: "result-contains", blocking: true, trials: [{ trial: 1, outcome: "passed", message: null }, { trial: 2, outcome: "failed", message: "expected \"18\", got \"17\"" }] }] },
        { id: "ac-tone", text: "Reads naturally.", manual: true, outcome: "manual", trialsMet: 0, trialsEvaluated: 0, checks: [] }] }] }),
    });
    renderApp(client, `/projects/stock/executions/${id}`);
    const section = await screen.findByRole("region", { name: /Read stock on/ });
    expect(within(section).getByText("met in some trials")).toBeInTheDocument();
    expect(within(section).getByText(/1\/2 trials/)).toBeInTheDocument();
    expect(within(section).getByText('Trial 2: failed — expected "18", got "17"')).toBeInTheDocument();
    expect(within(section).getByText("checked by a person")).toBeInTheDocument();
  });
});
