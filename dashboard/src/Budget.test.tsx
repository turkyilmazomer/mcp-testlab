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

const p = "/api/v1/projects/stock";
const me = (permissions: string[]) => () =>
  Response.json({ userId: "u1", displayName: "Ayşe", email: null, authenticatedBy: "session", globalPermissions: [], projects: [{ projectKey: "stock", permissions }] });
const project = () => Response.json({ key: "stock", name: "Stock", teamKey: "team", dataClassification: "internal", status: "active",
  environments: [{ key: "test", isProductionLike: false }], etag: "\"p\"" });

function renderApp(client: ReturnType<typeof fakeApi>["client"], path: string) {
  return render(<MemoryRouter initialEntries={[path]}><App client={client} locale="en" pollIntervalMs={20} /></MemoryRouter>);
}

describe("cost estimate and budgets", () => {
  it("estimates exactly the run being prepared, with what it assumed", async () => {
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["executions.run", "scenarios.read"]),
      [`GET ${p}`]: project,
      [`GET ${p}/datasets`]: () => Response.json([{ key: "gold", name: "Gold", server: "inventory", publishedVersion: 1, publishedLabel: null, draftVersion: null }]),
      [`GET ${p}/suites`]: () => Response.json([]),
      [`GET ${p}/model-configurations`]: () => Response.json([{ key: "qwen", status: "active" }]),
      [`POST ${p}/executions/estimate`]: async (r) => {
        const body = await r.json() as { models: string[] | null };
        return Response.json({ items: 4, agenticItems: body.models ? 2 : 0, inputTokens: body.models ? 6000 : 0, outputTokens: body.models ? 800 : 0,
          cost: body.models ? 0.0076 : 0, currency: "USD", targets: [], notes: body.models ? ["No earlier run of 'qwen' reported tokens: 3000 input and 400 output tokens per item are assumed."] : [] });
      },
    });
    renderApp(client, "/projects/stock/run?dataset=gold");
    await screen.findByRole("option", { name: "test" });
    await userEvent.selectOptions(screen.getByRole("combobox", { name: "Environment" }), "test");
    expect(await screen.findByText(/Estimate: 4 item\(s\), 0 of them with a model/)).toBeInTheDocument();

    await userEvent.click(await screen.findByRole("checkbox", { name: "qwen" }));
    const estimate = await screen.findByRole("region", { name: "Estimate" });
    await waitFor(() => expect(estimate).toHaveTextContent("about 6000 input and 800 output model tokens. Estimated cost 0.0076 USD."));
    expect(within(estimate).getByText(/3000 input and 400 output tokens per item are assumed/)).toBeInTheDocument();
    const last = requests.filter((r) => r.url.endsWith("/executions/estimate")).at(-1)!;
    expect(await last.json()).toMatchObject({ dataset: "gold", environment: "test", models: ["qwen"], trigger: "ui" });
    expect(requests.some((r) => r.method === "POST" && r.url.endsWith("/executions"))).toBe(false);   // estimating creates nothing
  });

  it("lets a project manager set the execution policies and shows them to everyone else", async () => {
    let permissions = ["project.read", "project.manage"];
    const { client, requests } = fakeApi({
      "GET /api/v1/me": () => me(permissions)(),
      [`GET ${p}`]: project,
      [`GET ${p}/servers`]: () => Response.json([]),
      [`GET ${p}/members`]: () => Response.json([]),
      [`GET ${p}/settings`]: () => Response.json({ rawCapturePercent: 10, tokenBudgetPerExecution: null, costBudgetPerExecution: null, currency: "USD" }),
      [`PUT ${p}/settings`]: async (r) => Response.json(await r.json()),
    });
    const first = renderApp(client, "/projects/stock/settings");
    const section = await screen.findByRole("region", { name: "Execution policies" });
    await userEvent.clear(within(section).getByRole("spinbutton", { name: /Model token budget/ }));
    await userEvent.type(within(section).getByRole("spinbutton", { name: /Model token budget/ }), "50000");
    await userEvent.clear(within(section).getByRole("spinbutton", { name: /Raw messages kept/ }));
    await userEvent.type(within(section).getByRole("spinbutton", { name: /Raw messages kept/ }), "25");
    // The currency is chosen from a list with its name, not typed as a code.
    const currency = within(section).getByRole("combobox", { name: "Currency" });
    expect(currency).toHaveValue("USD");
    expect(within(currency).getByRole("option", { name: "Turkish Lira (TRY)" })).toBeInTheDocument();
    await userEvent.selectOptions(currency, "TRY");
    // The model is told the server's instructions by default; it can be turned off.
    const instructions = within(section).getByRole("checkbox", { name: /Server instructions|Tell the model the server's instructions/ });
    expect(instructions).toBeChecked();
    await userEvent.click(instructions);
    await userEvent.click(within(section).getByRole("button", { name: "Save policies" }));
    await waitFor(() => expect(requests.some((r) => r.method === "PUT")).toBe(true));
    expect(await requests.find((r) => r.method === "PUT")!.json()).toEqual({ rawCapturePercent: 25, tokenBudgetPerExecution: 50000, costBudgetPerExecution: null, currency: "TRY", serverInstructions: "ignore" });
    first.unmount();

    permissions = ["project.read"];
    renderApp(client, "/projects/stock/settings");
    const readOnly = await screen.findByRole("region", { name: "Execution policies" });
    expect(within(readOnly).queryByRole("button")).toBeNull();
    expect(within(readOnly).getByText("No model token budget per execution.")).toBeInTheDocument();
  });

  it("shows the tokens a run used against its estimate, and why the platform stopped it", async () => {
    const id = "0193f4c2-0000-7000-8000-000000000500";
    const { client } = fakeApi({
      "GET /api/v1/me": me(["results.read"]),
      [`GET ${p}/executions/${id}`]: () => Response.json({
        id, kind: "ad-hoc", status: "cancelled", trigger: "ui", server: "inventory", environment: "test", manifestHash: "sha256:ab",
        counters: { total: 2, completed: 1, passed: 1, failed: 0, errored: 0 }, targets: [], scenarios: [], requestedByUserId: "u1",
        createdUtc: "2026-12-18T09:00:00Z", startedUtc: null, completedUtc: null, cancelRequestedUtc: "2026-12-18T09:01:00Z", verdict: null, verdictReason: null,
        inputTokens: 5000, outputTokens: 3000, cancelReason: "budget-exceeded",
        estimate: { items: 2, agenticItems: 2, inputTokens: 6000, outputTokens: 800, cost: null, currency: "USD", targets: [], notes: [] },
      }),
      [`GET ${p}/executions/${id}/items`]: () => Response.json([]),
    });
    renderApp(client, `/projects/stock/executions/${id}`);
    expect(await screen.findByText(/used more model tokens than the project's budget per execution/)).toBeInTheDocument();
    expect(screen.getByText("5000 input, 3000 output used · estimated 6000 input, 800 output")).toBeInTheDocument();
  });
});
