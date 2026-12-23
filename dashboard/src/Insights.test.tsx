import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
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
const me = () => Response.json({ userId: "u1", displayName: "Ayşe", email: null, authenticatedBy: "session", globalPermissions: [], projects: [{ projectKey: "stock", permissions: ["results.read", "scenarios.read"] }] });
const point = (n: number, extra: Record<string, unknown>) => ({
  execution: `0193f4c2-0000-7000-8000-00000000030${n}`, completedUtc: `2026-12-1${n}T09:00:00Z`, datasetVersion: 1, environment: "test",
  serverVersion: `1.0.${n}`, verdict: "passed", gateVerdict: "passed", results: 4, resultsPassed: 4, metrics: { "output-correctness": 1, "tool-latency-p95-ms": 120 }, ...extra,
});

function renderApp(client: ReturnType<typeof fakeApi>["client"], path: string) {
  return render(<MemoryRouter initialEntries={[path]}><App client={client} locale="en" /></MemoryRouter>);
}

describe("quality trends", () => {
  it("plots one measure over the dataset's runs, lists every value, and filters by environment", async () => {
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me,
      [`GET ${p}/datasets`]: () => Response.json([{ key: "gold", name: "Gold", server: "inventory", publishedVersion: 1, publishedLabel: null, draftVersion: null }]),
      [`GET ${p}/datasets/gold/trends`]: () => Response.json({ dataset: "gold", points: [
        point(1, {}),
        point(2, { verdict: "failed", gateVerdict: "failed", resultsPassed: 1, metrics: { "output-correctness": 0.25, "tool-latency-p95-ms": 480 } }),
        point(3, { verdict: "errored", gateVerdict: "inconclusive", resultsPassed: 0, metrics: {} }),
      ] }),
    });
    renderApp(client, "/projects/stock/trends?dataset=gold");

    expect(await screen.findByRole("heading", { name: "Test results passed — gold" })).toBeInTheDocument();
    const table = screen.getByRole("table", { name: "Runs" });
    const rows = within(table).getAllByRole("row").slice(1).map((r) => within(r).getAllByRole("cell").slice(1).map((c) => c.textContent));
    expect(rows).toEqual([   // newest first
      ["1.0.3", "v1", "test", "error", "gate inconclusive", "0 %"],   // verdicts in words, as everywhere else
      ["1.0.2", "v1", "test", "failed", "gate failed", "25 %"],
      ["1.0.1", "v1", "test", "passed", "gate passed", "100 %"],
    ]);

    // Another measure: the run without it is a gap and a dash, never a zero.
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Measure" }), "output-correctness");
    expect(await screen.findByRole("heading", { name: "Output correctness — gold" })).toBeInTheDocument();
    expect(within(screen.getByRole("table", { name: "Runs" })).getAllByRole("row").slice(1).map((r) => within(r).getAllByRole("cell").at(-1)!.textContent))
      .toEqual(["—", "25 %", "100 %"]);
    const chart = screen.getByRole("img", { name: "Output correctness — gold" });
    expect(chart.querySelectorAll("path")).toHaveLength(1);
    expect(chart.querySelectorAll("circle")).toHaveLength(2);

    // Each run is reachable by keyboard: focus shows its value and what it is.
    const hits = chart.querySelectorAll("rect[tabindex='0']");
    expect(hits).toHaveLength(3);
    fireEvent.focus(hits[1]!);
    expect(screen.getByRole("tooltip")).toHaveTextContent(/^25 %.* · v1 · 1\.0\.2 · gate failed$/);
    fireEvent.blur(hits[1]!);
    expect(screen.queryByRole("tooltip")).toBeNull();

    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Environment" }), "test");
    await waitFor(() => expect(requests.some((r) => r.url.includes("/trends") && new URL(r.url).searchParams.get("environment") === "test")).toBe(true));
  });
});

describe("catalog impact", () => {
  it("shows each changed tool with the scenarios and datasets that use it, between chosen catalogs", async () => {
    const snapshot = (id: string, tools: number, version: string, when: string) =>
      ({ id, contentHash: "sha256:" + id.slice(-1).repeat(64), toolCount: tools, protocolEra: "modern", protocolVersion: null, serverName: "stock", serverVersion: version, capturedUtc: when });
    const s1 = snapshot("0193f4c2-0000-7000-8000-00000000041a", 2, "1.0.0", "2026-12-17T09:00:00Z");
    const s2 = snapshot("0193f4c2-0000-7000-8000-00000000041b", 2, "1.1.0", "2026-12-18T09:00:00Z");
    const discovery = (s: typeof s1) => ({ id: s.id, server: "inventory", environment: "test", status: "completed", createdUtc: s.capturedUtc, completedUtc: s.capturedUtc, error: null,
      snapshot: s, serverVersion: s.serverVersion, labelDrift: false, catalogChanged: true, findings: null });
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me,
      [`GET ${p}/servers`]: () => Response.json([{ key: "inventory", name: "Inventory", status: "active", environments: [], etag: "\"e\"" }]),
      [`GET ${p}/servers/inventory/discoveries`]: () => Response.json([discovery(s2), discovery(s2), discovery(s1)]),
      [`GET ${p}/servers/inventory/catalog-impact`]: () => Response.json({ server: "inventory", from: s1, to: s2, affectedScenarios: 2, affectedDatasets: 1, changes: [
        { kind: "breaking", tool: "get_stock", description: "Required parameter 'region' added.", scenarios: [
          { scenario: "inventory.read", title: "Read stock", currentVersion: 2, approvedVersion: 1, approvedUsesTool: true, datasets: ["gold"] }] },
        { kind: "breaking", tool: "add", description: "Tool removed.", scenarios: [
          { scenario: "inventory.sum", title: "Sum", currentVersion: 1, approvedVersion: null, approvedUsesTool: false, datasets: [] }] },
        { kind: "non-breaking", tool: "list_warehouses", description: "Tool added.", scenarios: [] },
      ] }),
    });
    renderApp(client, "/projects/stock/catalog-impact?server=inventory");

    expect(await screen.findByText("3 change(s); 2 test(s) and 1 test set(s) affected.")).toBeInTheDocument();
    const stock = screen.getByRole("region", { name: "get_stock" });
    expect(within(stock).getByText("breaking")).toBeInTheDocument();
    const row = within(within(stock).getByRole("table", { name: "Tests using get_stock" })).getByRole("row", { name: /Read stock/ });
    expect(within(row).getByRole("link", { name: "Read stock" })).toHaveAttribute("href", "/projects/stock/scenarios/inventory.read");
    expect(within(row).getAllByRole("cell").map((c) => c.textContent)).toEqual(["Read stock", "v2", "v1", "gold"]);
    expect(within(screen.getByRole("region", { name: "add" })).getByRole("row", { name: /Sum/ })).toHaveTextContent("Sumv1not approved—");
    expect(within(screen.getByRole("region", { name: "list_warehouses" })).getByText("No active test uses this tool.")).toBeInTheDocument();

    // Two distinct catalogs (the same one discovered twice is offered once); choosing them sends both.
    const fromPicker = screen.getByRole("combobox", { name: "From catalog" });
    expect(within(fromPicker).getAllByRole("option")).toHaveLength(3);
    await userEvent.selectOptions(fromPicker, s2.id);
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "To catalog" }), s1.id);
    await waitFor(() => expect(requests.some((r) => r.url.includes("/catalog-impact") && new URL(r.url).searchParams.get("from") === s2.id
      && new URL(r.url).searchParams.get("to") === s1.id)).toBe(true));
  });
});
