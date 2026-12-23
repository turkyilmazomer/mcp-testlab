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
const s = "/api/v1/projects/stock/servers/inventory";
const run1 = "0193f4c2-0000-7000-8000-000000000101";
const base = "0193f4c2-0000-7000-8000-000000000100";

const readiness = (recommendation: string, extra: Record<string, unknown> = {}) => ({
  server: "inventory", version: "1.0.1", recommendation, readinessHash: "sha256:" + "a".repeat(64), superseded: [], openTriage: [],
  coverage: { catalogHash: null, tools: 4, toolsWithApprovedTests: 3, requirements: 2, scenariosWithoutRequirement: 1 },
  blockingIssues: recommendation === "not-ready" ? [{ id: `gate:${run1}`, kind: "gate", description: "dataset gold v1 on test: quality gate release v1 failed — 2 blocking rule(s) failed." }] : [],
  runs: recommendation === "no-evidence" ? [] : [{
    execution: run1, source: "dataset gold v1 (q1)", environment: "test", verdict: "failed", gateVerdict: recommendation === "ready" ? "passed" : "failed", gate: "release v1",
    allApproved: true, completedUtc: "2026-12-18T09:00:00Z", targets: [{ target: "no model", scenarios: 2, passed: 1, failed: 1, errored: 0 }],
    gateProblems: recommendation === "ready" ? [] : [{ id: "no-new-failures", metric: "newFailures", condition: "newFailures == 0", scope: "overall", blocking: true, status: "failed", actual: 1, detail: "" }],
    regression: { baselineExecution: base, statement: "Only the server differs.", confounded: false, newFailures: 1, significantNewFailures: 1, resolved: 0,
      breakingCatalogChanges: 0, newFailureScenarios: ["inventory.read"], breakingChanges: [] },
  }],
  ...extra,
});

const servers = () => Response.json([{ key: "inventory", name: "Inventory", status: "active", environments: [], etag: "\"e\"" }]);

function renderApp(client: ReturnType<typeof fakeApi>["client"], path: string) {
  return render(<MemoryRouter initialEntries={[path]}><App client={client} locale="en" /></MemoryRouter>);
}

describe("release readiness", () => {
  it("shows the evidence and records an approval with a waiver per blocking issue, bound to the readiness hash", async () => {
    const decisions: unknown[] = [];
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["results.read", "release.assess"]),
      "GET /api/v1/projects/stock/servers": servers,
      [`GET ${s}/release-versions`]: () => Response.json([{ version: "1.0.1", runs: 1, latestRunUtc: "2026-12-18T09:00:00Z", latestDecision: null, latestDecisionUtc: null }]),
      [`GET ${s}/release-readiness`]: () => Response.json(readiness("not-ready", {
        openTriage: [{ id: "t1", scenario: "inventory.read", target: null, label: "server-defect", defectRef: "INV-77", note: null, item: null,
          triagedBy: { userId: "u2", displayName: "Mehmet" }, triagedUtc: "2026-12-18T09:30:00Z", active: true, resolvedBy: null, resolvedUtc: null, resolution: null }],
      })),
      [`GET ${s}/release-assessments`]: () => Response.json(decisions),
      [`POST ${s}/release-assessments`]: async (r) => {
        const body = await r.json() as { decision: string; justification: string; waivers: { issue: string; reason: string }[] };
        decisions.push({ id: "a1", server: "inventory", version: "1.0.1", decision: body.decision, justification: body.justification, waivers: body.waivers,
          evidenceHash: "sha256:" + "a".repeat(64), decidedBy: { userId: "u1", displayName: "Ayşe" }, decidedUtc: "2026-12-18T10:00:00Z" });
        return Response.json(decisions[0], { status: 201 });
      },
    });
    renderApp(client, "/projects/stock/releases?server=inventory&version=1.0.1");

    expect(await screen.findByText("Not ready")).toBeInTheDocument();
    expect(within(screen.getByRole("region", { name: "Blocking issues" })).getByText("Test set gold v1, environment test: gate failed (release v1). 2 blocking rule(s) failed.")).toBeInTheDocument();
    const row = within(screen.getByRole("table", { name: "Evidence runs" })).getByRole("row", { name: /Test set gold v1/ });
    expect(within(row).getByRole("link", { name: "Test set gold v1 (q1)" })).toHaveAttribute("href", `/projects/stock/executions/${run1}`);
    expect(within(row).getByText("gate failed (release v1)")).toBeInTheDocument();
    expect(within(row).getByText("no-new-failures: newFailures == 0 failed")).toBeInTheDocument();
    expect(within(row).getByText("tests without a model: 1/2")).toBeInTheDocument();
    expect(within(row).getByText("1 new failure(s), 1 significant")).toBeInTheDocument();
    expect(within(row).getByRole("link", { name: "Baseline run" })).toHaveAttribute("href", `/projects/stock/executions/${base}`);
    expect(screen.getByText("inventory.read — Server defect (INV-77)")).toBeInTheDocument();
    expect(screen.getByText("3 of 4 tools have approved tests · 2 requirement(s) · 1 test(s) without a requirement")).toBeInTheDocument();

    // Blocked: a plain approval is not offered; the waiver needs a reason for the issue and a justification.
    const section = screen.getByRole("region", { name: "Decision" });
    const decision = within(section).getByRole("combobox", { name: /Decision/ });
    expect(within(decision).getAllByRole("option").map((o) => o.textContent)).toEqual(["Choose…", "Approved with waiver", "Rejected"]);
    await userEvent.selectOptions(decision, "approved-with-waiver");
    const record = within(section).getByRole("button", { name: "Record decision" });
    await userEvent.type(within(section).getByRole("textbox", { name: /Justification/ }), "Hotfix for the outage.");
    expect(record).toBeDisabled();
    await userEvent.type(within(section).getByRole("textbox", { name: /Why this is waived/ }), "Known defect INV-77, fixed in 1.0.2.");
    await userEvent.click(record);

    expect(await screen.findByText(/Waived gate:.*: Known defect INV-77, fixed in 1.0.2./)).toBeInTheDocument();
    const post = requests.find((r) => r.method === "POST")!;
    expect(post.headers.get("X-XSRF-TOKEN")).toBe("af-1");
    expect(await post.json()).toEqual({
      version: "1.0.1", decision: "approved-with-waiver", justification: "Hotfix for the outage.", readinessHash: "sha256:" + "a".repeat(64),
      waivers: [{ issue: `gate:${run1}`, reason: "Known defect INV-77, fixed in 1.0.2." }],
    });
    expect(within(screen.getByRole("list", { name: "Decisions" })).getByText("Approved with waiver")).toBeInTheDocument();
  });

  it("offers a plain approval only when ready, only rejection without evidence, and no decision without release.assess", async () => {
    let state = "ready";
    let permissions = ["results.read", "release.assess"];
    const { client } = fakeApi({
      "GET /api/v1/me": () => me(permissions)(),
      "GET /api/v1/projects/stock/servers": servers,
      [`GET ${s}/release-versions`]: () => Response.json([]),
      [`GET ${s}/release-readiness`]: () => Response.json(readiness(state)),
      [`GET ${s}/release-assessments`]: () => Response.json([]),
    });
    const first = renderApp(client, "/projects/stock/releases?server=inventory&version=1.0.1");
    expect(await screen.findByText("Ready")).toBeInTheDocument();
    expect(within(screen.getByRole("combobox", { name: /Decision/ })).getAllByRole("option").map((o) => o.textContent)).toEqual(["Choose…", "Approved", "Rejected"]);
    first.unmount();

    state = "no-evidence";
    const second = renderApp(client, "/projects/stock/releases?server=inventory&version=1.0.1");
    expect(await screen.findByText("No completed run carries this version.")).toBeInTheDocument();
    expect(within(screen.getByRole("combobox", { name: /Decision/ })).getAllByRole("option").map((o) => o.textContent)).toEqual(["Choose…", "Rejected"]);
    second.unmount();

    state = "ready";
    permissions = ["results.read"];
    renderApp(client, "/projects/stock/releases?server=inventory&version=1.0.1");
    expect(await screen.findByText("Ready")).toBeInTheDocument();
    expect(screen.queryByRole("region", { name: "Decision" })).toBeNull();
  });

  it("lists the server's versions with their latest decision and opens the one chosen", async () => {
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["results.read"]),
      "GET /api/v1/projects/stock/servers": servers,
      [`GET ${s}/release-versions`]: () => Response.json([
        { version: "1.0.2", runs: 2, latestRunUtc: "2026-12-18T11:00:00Z", latestDecision: "approved", latestDecisionUtc: "2026-12-18T12:00:00Z" },
        { version: "1.0.1", runs: 1, latestRunUtc: "2026-12-18T09:00:00Z", latestDecision: null, latestDecisionUtc: null },
      ]),
      [`GET ${s}/release-readiness`]: () => Response.json(readiness("ready")),
      [`GET ${s}/release-assessments`]: () => Response.json([]),
    });
    renderApp(client, "/projects/stock/releases");
    await screen.findByRole("option", { name: "Inventory" });
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "MCP server" }), "inventory");
    const versions = await screen.findByRole("combobox", { name: "Server version" });
    await waitFor(() => expect(within(versions).getAllByRole("option").map((o) => o.textContent)).toEqual(["Choose…", "1.0.2 (2 run(s)) — Approved", "1.0.1 (1 run(s))"]));
    await userEvent.selectOptions(versions, "1.0.1");
    expect(await screen.findByText("Ready")).toBeInTheDocument();
    expect(requests.some((r) => r.url.includes("/release-readiness") && new URL(r.url).searchParams.get("version") === "1.0.1")).toBe(true);
  });
});
