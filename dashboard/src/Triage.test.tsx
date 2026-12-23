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
const id = "0193f4c2-0000-7000-8000-000000000042";
const earlier = "0193f4c2-0000-7000-8000-000000000041";

const triage = (extra: Record<string, unknown> = {}) => ({
  id: "t1", scenario: "inventory.read", target: null, label: "known-issue", defectRef: "https://issues.example/INV-7", note: "Fixed in 2.5.",
  item: { execution: earlier, scenario: "inventory.read", target: 0, trial: 2 }, triagedBy: { userId: "u2", displayName: "Mehmet" },
  triagedUtc: "2026-12-17T09:00:00Z", active: true, resolvedBy: null, resolvedUtc: null, resolution: null, warnings: [], ...extra,
});

/** A completed run with two failing scenarios: one covered by a label from an earlier run, one not triaged. */
function executionRoutes(failures: () => unknown[]): Record<string, Handler> {
  return {
    [`GET ${p}/executions/${id}`]: () => Response.json({
      id, kind: "dataset", status: "completed", trigger: "ui", server: "inventory", environment: "test", manifestHash: "sha256:ab",
      counters: { total: 4, completed: 4, passed: 0, failed: 4, errored: 0 },
      targets: [{ ordinal: 0, modelConfiguration: null, modelConfigurationVersion: null, agentProfile: null, agentProfileVersion: null },
        { ordinal: 1, modelConfiguration: "qwen", modelConfigurationVersion: 1, agentProfile: null, agentProfileVersion: null }],
      scenarios: [], requestedByUserId: "u2", createdUtc: "2026-12-18T09:00:00Z", startedUtc: null, completedUtc: null, cancelRequestedUtc: null,
      verdict: "failed", verdictReason: "2 of 2 scenario run(s) failed." }),
    [`GET ${p}/executions/${id}/items`]: () => Response.json([]),
    [`GET ${p}/executions/${id}/results`]: () => Response.json({ executionId: id, evaluationRevision: 1, verdict: "failed", verdictReason: null, scenarios: [], metrics: [] }),
    [`GET ${p}/executions/${id}/criteria`]: () => Response.json({ executionId: id, scenarios: [] }),
    [`GET ${p}/executions/${id}/failures`]: () => Response.json(failures()),
  };
}

const failure = (scenario: string, ordinal: number, extra: Record<string, unknown>) => ({
  scenario, targetOrdinal: ordinal, modelConfiguration: ordinal === 0 ? null : "qwen", verdict: "failed", trials: 2, passed: 0, failed: 2, errored: 0,
  flaky: false, firstFailingTrial: 2, triage: null, ...extra,
});

function renderApp(client: ReturnType<typeof fakeApi>["client"], path: string) {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App client={client} locale="en" pollIntervalMs={20} />
    </MemoryRouter>,
  );
}

describe("triage", () => {
  it("shows the label an earlier run's triage left, and triages a failure from its first failing trial", async () => {
    let triaged = false;
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["results.read", "results.triage"]),
      ...executionRoutes(() => [
        failure("inventory.read", 0, { triage: triage() }),
        failure("inventory.lookup", 1, triaged ? { triage: triage({ id: "t2", scenario: "inventory.lookup", target: "qwen", label: "flaky", defectRef: "INV-9", note: null }) } : {}),
      ]),
      [`POST ${p}/executions/${id}/items/inventory.lookup/1/2/triage`]: () => {
        triaged = true;
        return Response.json(triage({ id: "t2", label: "flaky", warnings: ["The run's trials did not vary (0/2 passed): its statistics do not show flakiness."] }));
      },
    });
    renderApp(client, `/projects/stock/executions/${id}`);

    const known = await screen.findByRole("region", { name: "inventory.read on tool test" });
    expect(within(known).getByText("Known issue")).toBeInTheDocument();
    // A link only for http(s), opened safely; the scope says it covers every target.
    expect(within(known).getByRole("link", { name: "https://issues.example/INV-7" })).toHaveAttribute("rel", "noopener noreferrer");
    expect(within(known).getByText(/by Mehmet, .* · all targets/)).toBeInTheDocument();
    expect(within(known).getByRole("button", { name: "Relabel" })).toBeInTheDocument();

    const open = screen.getByRole("region", { name: "inventory.lookup on qwen" });
    expect(within(open).getByText("Not triaged yet.")).toBeInTheDocument();
    await userEvent.click(within(open).getByRole("button", { name: "Triage" }));
    const save = within(open).getByRole("button", { name: "Save triage" });
    expect(save).toBeDisabled();   // a root cause is required
    await userEvent.selectOptions(within(open).getByRole("combobox", { name: /Root cause/ }), "flaky");
    await userEvent.type(within(open).getByRole("textbox", { name: /Defect reference/ }), "INV-9");
    await userEvent.click(save);

    expect(await within(open).findByRole("status")).toHaveTextContent("statistics do not show flakiness");
    const post = requests.find((r) => r.method === "POST")!;
    expect(post.headers.get("X-XSRF-TOKEN")).toBe("af-1");
    expect(await post.json()).toEqual({ label: "flaky", defectRef: "INV-9", note: null, allTargets: false });
    await waitFor(() => expect(within(screen.getByRole("region", { name: "inventory.lookup on qwen" })).getByText("Flaky")).toBeInTheDocument());
  });

  it("offers no triage controls without results.triage", async () => {
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read"]),
      ...executionRoutes(() => [failure("inventory.lookup", 1, {})]),
    });
    renderApp(client, `/projects/stock/executions/${id}`);
    const open = await screen.findByRole("region", { name: "inventory.lookup on qwen" });
    expect(within(open).getByText("Not triaged yet.")).toBeInTheDocument();
    expect(within(open).queryByRole("button")).toBeNull();
  });

  it("lists the project's triage, resolves one with a note, and shows the resolved history on request", async () => {
    let resolved = false;
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["results.read", "results.triage"]),
      [`GET ${p}/triage`]: (r) => {
        const history = new URL(r.url).searchParams.get("resolved") === "true";
        const done = triage({ active: false, resolvedBy: { userId: "u1", displayName: "Ayşe" }, resolvedUtc: "2026-12-18T10:00:00Z", resolution: "Fixed in 2.5." });
        return Response.json(resolved ? (history ? [done] : []) : [triage()]);
      },
      [`POST ${p}/triage/t1/resolve`]: () => {
        resolved = true;
        return Response.json(triage({ active: false }));
      },
    });
    renderApp(client, "/projects/stock/triage");
    const table = await screen.findByRole("table", { name: "Known failures" });
    const row = within(table).getByRole("row", { name: /inventory.read/ });
    expect(within(row).getByRole("link", { name: "inventory.read" })).toHaveAttribute("href", `/projects/stock/executions/${earlier}/items/inventory.read/0/2`);
    expect(within(row).getByText("all targets")).toBeInTheDocument();
    await userEvent.type(within(row).getByRole("textbox", { name: "Resolution" }), "Fixed in 2.5.");
    await userEvent.click(within(row).getByRole("button", { name: "Resolve" }));
    expect(await screen.findByText("Nothing is triaged.")).toBeInTheDocument();
    expect(await requests.find((r) => r.method === "POST")!.json()).toEqual({ note: "Fixed in 2.5." });

    await userEvent.click(screen.getByRole("checkbox", { name: "Show resolved" }));
    expect(await screen.findByText(/Resolved by Ayşe, .* — Fixed in 2.5./)).toBeInTheDocument();
  });
});
