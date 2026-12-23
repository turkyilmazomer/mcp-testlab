import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { describe, expect, it } from "vitest";
import { createSentinelClient } from "@mcp-sentinel/api-client";
import { App } from "./App";

function fakeApi(routes: Record<string, (r: Request) => Response>) {
  const requests: Request[] = [];
  const fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = input instanceof Request ? input : new Request(input, init);
    requests.push(request.clone());
    const handler = routes[`${request.method} ${decodeURIComponent(new URL(request.url).pathname)}`];
    return handler ? handler(request) : Response.json({ type: "urn:mcp-sentinel:problem:not-found", status: 404 }, { status: 404 });
  };
  return { client: createSentinelClient({ baseUrl: "https://sentinel.test", fetch }), requests };
}

const p = "/api/v1/projects/stock";
const scenario = (key: string, label: string, extra: Record<string, unknown> = {}) =>
  ({ scenario: key, title: `Title ${key}`, label, currentVersion: 1, approvedVersion: label === "approved" ? 1 : null, criteria: 2, automated: 1, manual: 1, unconfirmedOnly: 0, ...extra });

describe("requirements and coverage", () => {
  it("shows requirements with their scenarios and criteria, and each tool by test type", async () => {
    const { client, requests } = fakeApi({
      "GET /api/v1/me": () => Response.json({ userId: "u1", displayName: "Ayşe", email: null, authenticatedBy: "session", globalPermissions: [], projects: [{ projectKey: "stock", permissions: ["scenarios.read", "servers.read"] }] }),
      [`GET ${p}/servers`]: () => Response.json([{ key: "inventory", name: "Inventory", status: "active", environments: [], etag: "\"e\"" }, { key: "billing", name: "Billing", status: "active", environments: [], etag: "\"e\"" }]),
      [`GET ${p}/coverage`]: (r) => new URL(r.url).searchParams.get("server") === "billing"
        ? Response.json({ server: "billing", catalogHash: null, catalogCapturedUtc: null, requirements: [], unlinked: [], tools: [], unknownTools: [] })
        : Response.json({
          server: "inventory", catalogHash: "sha256:abc", catalogCapturedUtc: "2026-12-18T09:00:00Z",
          requirements: [{ requirement: "REQ-142", scenarios: [scenario("inv.read", "approved"), scenario("inv.edge", "draft", { automated: 0, manual: 0, unconfirmedOnly: 1, criteria: 1 })] }],
          unlinked: [scenario("inv.sum", "draft")],
          tools: [{ tool: "get_stock", readOnly: true, covered: ["positive", "boundary"], approved: ["positive"], missing: ["negative", "error-handling", "multi-step"], scenarios: [], unexercisedProperties: ["warehouse"] }],
          unknownTools: ["inv.old: legacy_lookup"],
        }),
    });
    render(<MemoryRouter initialEntries={["/projects/stock/coverage"]}><App client={client} locale="en" /></MemoryRouter>);
    const requirements = await screen.findByRole("table", { name: "Requirements" });
    expect(within(requirements).getByText("REQ-142")).toBeInTheDocument();
    expect(within(requirements).getByRole("link", { name: "Title inv.read" })).toHaveAttribute("href", "/projects/stock/scenarios/inv.read");
    expect(within(requirements).getByText("1: 0 automated, 0 manual, 1 unconfirmed")).toBeInTheDocument();
    expect(within(screen.getByRole("list", { name: "Tests without a requirement" })).getByRole("link", { name: "Title inv.sum" })).toBeInTheDocument();

    const row = within(screen.getByRole("table", { name: "Tool coverage by test type" })).getByRole("row", { name: /get_stock/ });
    expect(within(row).getAllByRole("cell").map((c) => c.textContent)).toEqual(["get_stock", "approved", "missing", "draft only", "missing", "missing", "warehouse"]);
    expect(screen.getByText("inv.old: legacy_lookup")).toBeInTheDocument();

    await userEvent.selectOptions(screen.getByRole("combobox", { name: "MCP server" }), "billing");
    expect(await screen.findByText(/tool coverage needs a discovery/)).toBeInTheDocument();
    expect(requests.some((r) => new URL(r.url).searchParams.get("server") === "billing")).toBe(true);
  });
});
