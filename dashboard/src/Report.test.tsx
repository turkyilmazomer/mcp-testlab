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
    const handler = routes[`${request.method} ${decodeURIComponent(new URL(request.url).pathname)}`];
    if (!handler) return Response.json({ type: "urn:mcp-sentinel:problem:not-found", status: 404 }, { status: 404 });
    return handler(request);
  };
  return { client: createSentinelClient({ baseUrl: "https://sentinel.test", fetch }), requests };
}

const p = "/api/v1/projects/stock";
const id = "0193f4c2-0000-7000-8000-000000000200";
const base = "0193f4c2-0000-7000-8000-000000000199";
const other = "0193f4c2-0000-7000-8000-000000000198";
const me = () => Response.json({ userId: "u1", displayName: "Ayşe", email: null, authenticatedBy: "session", globalPermissions: [], projects: [{ projectKey: "stock", permissions: ["results.read"] }] });

const result = (scenario: string, title: string, ordinal: number, verdict: string, passed: number, trials: number) => ({
  scenario, title, targetOrdinal: ordinal, modelConfiguration: ordinal === 0 ? null : ordinal === 1 ? "qwen" : "gpt", verdict, trials, passed,
  failed: trials - passed, errored: 0, skipped: 0, passRate: passed / trials, wilsonLow: 0, wilsonHigh: 1, flaky: false, policy: "all",
});

const comparison = (extra: Record<string, unknown> = {}) => ({
  id: "c1", execution: id, baselineExecution: base, evaluationRevision: 1, baseline: "b1", createdUtc: "2026-12-18T10:00:00Z",
  comparability: { differences: [{ dimension: "server", primary: true, baseline: "1.0.0", current: "1.0.1" }, { dimension: "engine", primary: false, baseline: "1.0", current: "1.1" }],
    intendedDimension: "server", confounded: false, statement: "Only the server differs: changes can be attributed to it." },
  counts: { matched: 2, newFailures: 1, significantNewFailures: 1, resolved: 0, persistentFailures: 0, stable: 1, added: 0, removed: 0, inconclusive: 0, testChanged: 0, breakingCatalogChanges: 1 },
  scenarios: [
    { scenario: "inventory.read", target: null, classification: "new-failure", confidence: "significant", baselineVerdict: "passed", currentVerdict: "failed",
      baselinePassRate: 1, currentPassRate: 0, baselineTrials: 5, currentTrials: 5, pValue: 0.0079, failureCategoriesChanged: null, note: "Passed 5/5 → 0/5." },
    { scenario: "inventory.lookup", target: "qwen", classification: "stable", confidence: "not-applicable", baselineVerdict: "passed", currentVerdict: "passed",
      baselinePassRate: 1, currentPassRate: 1, baselineTrials: 5, currentTrials: 5, pValue: null, failureCategoriesChanged: null, note: "" },
  ],
  findings: [{ kind: "metric", subject: "outputCorrectness [(no model)]", description: "Dropped 100.0 % (5/5) → 0.0 % (0/5).", degradation: true }],
  catalog: [{ server: "inventory", changes: [{ kind: "breaking", tool: "get_stock", description: "Required parameter 'region' added." }], affectedScenarios: ["inventory.read"] }],
  ...extra,
});

function routes(extra: Record<string, Handler> = {}): Record<string, Handler> {
  return {
    "GET /api/v1/me": me,
    [`GET ${p}/executions/${id}`]: () => Response.json({
      id, kind: "dataset", status: "completed", trigger: "ci", server: "inventory", environment: "test", manifestHash: "sha256:ab",
      counters: { total: 4, completed: 4, passed: 3, failed: 1, errored: 0 },
      targets: [{ ordinal: 1, modelConfiguration: "qwen", modelConfigurationVersion: 1, agentProfile: null, agentProfileVersion: null },
        { ordinal: 2, modelConfiguration: "gpt", modelConfigurationVersion: 3, agentProfile: null, agentProfileVersion: null }],
      scenarios: [], requestedByUserId: "u2", createdUtc: "2026-12-18T09:00:00Z", startedUtc: null, completedUtc: null, cancelRequestedUtc: null,
      verdict: "failed", verdictReason: "1 of 4 failed.", gateVerdict: "failed", baseline: { execution: base, tag: "default" },
      gate: { policy: "release", version: 2, source: "dataset", maxErrorRate: null } }),
    [`GET ${p}/executions/${id}/items`]: () => Response.json([]),
    [`GET ${p}/executions/${id}/criteria`]: () => Response.json({ executionId: id, scenarios: [] }),
    [`GET ${p}/executions/${id}/failures`]: () => Response.json([]),
    [`GET ${p}/executions/${id}/results`]: () => Response.json({ executionId: id, evaluationRevision: 1, verdict: "failed", verdictReason: null, metrics: [], scenarios: [
      result("inventory.read", "Read stock", 0, "failed", 0, 5),
      result("inventory.lookup", "Lookup by name", 1, "passed", 5, 5),
      result("inventory.lookup", "Lookup by name", 2, "failed", 2, 5),
    ] }),
    [`GET ${p}/executions/${id}/gate`]: () => Response.json([{ evaluationRevision: 1, policy: "release", policyVersion: 2, verdict: "failed", reason: "1 blocking rule(s) failed: no-new-failures.",
      baselineExecution: base, createdUtc: "2026-12-18T10:00:00Z", rules: [
        { id: "no-new-failures", metric: "newFailures", condition: "newFailures == 0", scope: "overall", blocking: true, status: "failed", actual: 1, detail: "" },
        { id: "latency", metric: "toolLatencyP95Ms", condition: "toolLatencyP95Ms <= 3000", scope: "overall", blocking: false, status: "unavailable", actual: null, detail: "Needs 20 samples." },
      ] }]),
    [`GET ${p}/executions/${id}/regression`]: () => Response.json([comparison()]),
    [`GET ${p}/executions`]: () => Response.json({ nextBefore: null, items: [
      { id, kind: "dataset", status: "completed", server: "inventory", environment: "test", counters: { total: 4, completed: 4, passed: 3, failed: 1, errored: 0 }, createdUtc: "2026-12-18T09:00:00Z", verdict: "failed", gateVerdict: "failed" },
      { id: other, kind: "ad-hoc", status: "completed", server: "inventory", environment: "prod", counters: { total: 4, completed: 4, passed: 4, failed: 0, errored: 0 }, createdUtc: "2026-12-17T09:00:00Z", verdict: "passed", gateVerdict: "inconclusive" },
    ] }),
    ...extra,
  };
}

function renderApp(client: ReturnType<typeof fakeApi>["client"], path: string) {
  return render(<MemoryRouter initialEntries={[path]}><App client={client} locale="en" /></MemoryRouter>);
}

describe("execution report", () => {
  it("shows the gate with every rule, the model compatibility matrix with its scope statement, and the stored regression", async () => {
    const { client } = fakeApi(routes());
    renderApp(client, `/projects/stock/executions/${id}`);

    const gate = await screen.findByRole("region", { name: /Quality gate release v2/ });
    expect(within(screen.getByRole("heading", { level: 1 })).getByText("gate failed")).toBeInTheDocument();
    expect(within(gate).getByText("1 blocking rule(s) failed: no-new-failures.")).toBeInTheDocument();
    const rules = within(gate).getByRole("table", { name: "Gate rules" });
    expect(within(rules).getByRole("row", { name: /no-new-failures/ })).toHaveTextContent("No test fails that passed in the reference runwhole runblockingnot met1");   // the rule in words, not as a formula
    expect(within(rules).getByRole("row", { name: /latency/ })).toHaveTextContent("advisoryno dataNeeds 20 samples.—");

    const matrix = await screen.findByRole("table", { name: "Model compatibility" });
    expect(within(matrix).getAllByRole("columnheader").map((h) => h.textContent)).toEqual(["Test", "tool test", "qwen", "gpt"]);
    expect(within(matrix).getByRole("row", { name: /Lookup by name/ })).toHaveTextContent("Lookup by namenot applicablepassed 100 % (5/5)failed 40 % (2/5)");
    expect(within(matrix).getByRole("row", { name: /Read stock/ })).toHaveTextContent("Read stockfailed 0 % (0/5)not applicablenot applicable");
    expect(screen.getByText(/They do not imply compatibility with other models, versions or MCP hosts./)).toBeInTheDocument();

    const regression = screen.getByRole("region", { name: "Regression" });
    expect(await within(regression).findByRole("link", { name: base })).toHaveAttribute("href", `/projects/stock/executions/${base}`);
    expect(within(regression).getByText("Only the server differs: changes can be attributed to it.")).toBeInTheDocument();
    expect(within(regression).queryByRole("alert")).toBeNull();
    expect(within(within(regression).getByRole("list", { name: "What differs" })).getAllByRole("listitem").map((x) => x.textContent))
      .toEqual(["server: 1.0.0 → 1.0.1", "engine: 1.0 → 1.1 (secondary)"]);
    const row = within(within(regression).getByRole("table", { name: "Tests compared" })).getByRole("row", { name: /inventory.read/ });
    expect(row).toHaveTextContent("new failuresignificant (p = 0.008)100 % (n=5) → 0 % (n=5)Passed 5/5 → 0/5.");
    expect(within(regression).getByText(/Dropped 100.0 %/)).toBeInTheDocument();
    expect(within(within(regression).getByRole("list", { name: "Catalog changes of inventory" })).getByText(/Required parameter 'region' added./)).toBeInTheDocument();
    expect(within(regression).getByText("Tests that use the changed tools: inventory.read")).toBeInTheDocument();
  });

  it("compares with another completed run on request and flags a confounded comparison first", async () => {
    const { client, requests } = fakeApi(routes({
      [`GET ${p}/executions/${id}/compare`]: (r) => Response.json(comparison({
        id: null, createdUtc: null, baseline: null, baselineExecution: new URL(r.url).searchParams.get("baseline"),
        comparability: { differences: [{ dimension: "server", primary: true, baseline: "1.0.0", current: "1.0.1" }, { dimension: "environment", primary: true, baseline: "prod", current: "test" }],
          intendedDimension: new URL(r.url).searchParams.get("intended"), confounded: true, statement: "Confounded: server, environment differ — causes cannot be attributed to a single change." },
      })),
    }));
    renderApp(client, `/projects/stock/executions/${id}`);
    const regression = await screen.findByRole("region", { name: "Regression" });
    const picker = await within(regression).findByRole("combobox", { name: "Compare with" });
    await waitFor(() => expect(within(picker).getAllByRole("option")).toHaveLength(2));   // the run itself is not offered
    await userEvent.selectOptions(picker, other);

    const warning = await within(regression).findByText(/^Confounded comparison: Confounded: server, environment differ/);
    expect(warning).toBeInTheDocument();
    expect(within(regression).getByText(/computed now, not stored/)).toBeInTheDocument();
    await userEvent.selectOptions(within(regression).getByRole("combobox", { name: "Intended change" }), "model");
    await waitFor(() => expect(requests.some((r) => r.url.includes("/compare") && new URL(r.url).searchParams.get("intended") === "model"
      && new URL(r.url).searchParams.get("baseline") === other)).toBe(true));
  });

  it("shows each run's gate verdict in the execution list", async () => {
    const { client } = fakeApi(routes());
    renderApp(client, "/projects/stock/executions");
    const table = await screen.findByRole("table", { name: /Test results/ });
    expect(within(table).getAllByRole("columnheader").map((h) => h.textContent)).toContain("Gate");
    expect(within(table).getByText("gate failed")).toBeInTheDocument();
    expect(within(table).getByText("gate inconclusive")).toBeInTheDocument();
  });
});
