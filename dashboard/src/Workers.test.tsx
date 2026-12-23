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
    const handler = routes[`${request.method} ${new URL(request.url).pathname}`];
    if (!handler) return Response.json({ type: "urn:mcp-sentinel:problem:not-found", status: 404 }, { status: 404 });
    return handler(request);
  };
  return { client: createSentinelClient({ baseUrl: "https://sentinel.test", fetch }), requests };
}

const me = (globalPermissions: string[]) => () =>
  Response.json({ userId: "u1", displayName: "Ayşe Yılmaz", email: null, authenticatedBy: "session", globalPermissions, projects: [] });

const worker = (id: string, instance: string, status: string, live = true) => ({
  id, pool: "general", clientId: "sentinel-worker", instanceName: instance, version: "0.1.0", status, registeredUtc: "2026-12-18T09:00:00Z",
  lastHeartbeatUtc: "2026-12-18T09:10:00Z", currentLoad: 0, runningJobs: status === "active" && live ? 1 : 0, live,
});

const render_ = (client: ReturnType<typeof fakeApi>["client"]) =>
  render(
    <MemoryRouter initialEntries={["/admin/workers"]}>
      <App client={client} locale="en" />
    </MemoryRouter>,
  );

describe("worker administration", () => {
  it("drains a worker and reactivates it; the buttons follow its status", async () => {
    let status = "active";
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["workers.manage"]),
      "GET /bff/antiforgery": () => Response.json({ headerName: "X-XSRF-TOKEN", requestToken: "af-1" }),
      "GET /api/v1/worker-pools": () => Response.json([{ key: "general", name: "General", networkZone: "dmz", enabled: true }]),
      "GET /api/v1/workers": () => Response.json([worker("w1", "worker-a", status), worker("w2", "worker-old", "active", false)]),
      "POST /api/v1/workers/w1/drain": () => { status = "draining"; return Response.json(worker("w1", "worker-a", status)); },
      "POST /api/v1/workers/w1/activate": () => { status = "active"; return Response.json(worker("w1", "worker-a", status)); },
    });
    render_(client);

    const table = await screen.findByRole("table", { name: "Workers" });
    expect(within(screen.getByRole("table", { name: "Pools" })).getByRole("cell", { name: "1" })).toBeInTheDocument();   // one live worker
    expect(within(table).getByText("No heartbeat")).toBeInTheDocument();
    expect(within(table).queryByRole("button", { name: "Drain worker-old" })).not.toBeInTheDocument();   // a gone worker cannot be drained…
    expect(within(table).getByRole("button", { name: "Remove worker-old from the list" })).toBeInTheDocument();   // …only removed
    expect(within(table).queryByRole("button", { name: "Remove worker-a from the list" })).not.toBeInTheDocument();
    await userEvent.click(within(table).getByRole("button", { name: "Drain worker-a" }));
    // Asked first, and told plainly that it is the pool's last worker taking jobs.
    const dialog = await screen.findByRole("alertdialog", { name: "Drain worker-a?" });
    expect(within(dialog).getByText(/This is the last worker taking jobs in the pool general\. After this, tests, test writing/)).toBeInTheDocument();
    expect(requests.some((r) => r.method === "POST")).toBe(false);
    await userEvent.click(within(dialog).getByRole("button", { name: "Drain" }));
    expect(await within(table).findByText("Draining")).toBeInTheDocument();
    expect(within(table).queryByRole("button", { name: "Drain worker-a" })).not.toBeInTheDocument();
    await userEvent.click(within(table).getByRole("button", { name: "Activate worker-a" }));
    expect(await within(table).findByRole("button", { name: "Drain worker-a" })).toBeInTheDocument();
    expect(requests.filter((r) => r.method === "POST").map((r) => new URL(r.url).pathname)).toEqual(["/api/v1/workers/w1/drain", "/api/v1/workers/w1/activate"]);
  });

  it("asks before removing a gone worker from the list", async () => {
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["workers.manage"]),
      "GET /bff/antiforgery": () => Response.json({ headerName: "X-XSRF-TOKEN", requestToken: "af-1" }),
      "GET /api/v1/worker-pools": () => Response.json([{ key: "general", name: "General", networkZone: "dmz", enabled: true }]),
      "GET /api/v1/workers": () => Response.json([worker("w2", "worker-old", "active", false)]),
      "DELETE /api/v1/workers/w2": () => new Response(null, { status: 204 }),
    });
    render_(client);
    const table = await screen.findByRole("table", { name: "Workers" });
    await userEvent.click(within(table).getByRole("button", { name: "Remove worker-old from the list" }));
    const dialog = await screen.findByRole("alertdialog", { name: "Remove worker-old from the list?" });
    expect(requests.some((r) => r.method === "DELETE")).toBe(false);
    await userEvent.click(within(dialog).getByRole("button", { name: "Remove from the list" }));
    await waitFor(() => expect(requests.some((r) => r.method === "DELETE" && new URL(r.url).pathname === "/api/v1/workers/w2")).toBe(true));
  });

  it("tells a live worker from one that is gone", async () => {
    const { client } = fakeApi({
      "GET /api/v1/me": me(["workers.manage"]),
      "GET /api/v1/worker-pools": () => Response.json([{ key: "general", name: "General", networkZone: "dmz", enabled: true }]),
      "GET /api/v1/workers": () => Response.json([worker("w1", "worker-a", "active"), worker("w2", "worker-old", "active", false)]),
      "GET /api/v1/worker-keys": () => Response.json([]),
    });
    render_(client);
    // Which one is gone is said in the list itself, so a number card above it would only repeat it.
    const table = await screen.findByRole("table", { name: "Workers" });
    expect(within(within(table).getByRole("row", { name: /worker-old/ })).getByRole("button", { name: "Remove worker-old from the list" })).toBeInTheDocument();
    expect(within(within(table).getByRole("row", { name: /worker-a/ })).queryByRole("button", { name: /from the list/ })).not.toBeInTheDocument();
    expect(screen.getByText("No worker key yet")).toBeInTheDocument();
  });

  it("creates a pool", async () => {
    const pools: { key: string; name: string; networkZone: string; enabled: boolean }[] = [];
    const { client } = fakeApi({
      "GET /api/v1/me": me(["workers.manage"]),
      "GET /bff/antiforgery": () => Response.json({ headerName: "X-XSRF-TOKEN", requestToken: "af-1" }),
      "GET /api/v1/worker-pools": () => Response.json(pools),
      "GET /api/v1/workers": () => Response.json([]),
      "POST /api/v1/worker-pools": async (request) => {
        const body = (await request.json()) as { key: string; name: string; networkZone: string };
        const pool = { ...body, enabled: true };
        pools.push(pool);
        return Response.json(pool, { status: 201 });
      },
    });
    render_(client);
    await userEvent.click(await screen.findByRole("button", { name: "New pool" }));
    const form = screen.getByRole("form", { name: "Create pool" });
    await userEvent.type(within(form).getByRole("textbox", { name: /Key/ }), "orders-zone");
    await userEvent.type(within(form).getByRole("textbox", { name: /^Name/ }), "Orders");
    await userEvent.type(within(form).getByRole("textbox", { name: /Network zone/ }), "orders");
    await userEvent.click(within(form).getByRole("button", { name: "Create pool" }));
    expect(await screen.findByRole("cell", { name: "orders-zone" })).toBeInTheDocument();
    expect(screen.getByText("No worker has registered in the last 24 hours.")).toBeInTheDocument();
  });

  it("makes a key of what is typed, and says in words why a key was refused", async () => {
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["workers.manage"]),
      "GET /bff/antiforgery": () => Response.json({ headerName: "X-XSRF-TOKEN", requestToken: "af-1" }),
      "GET /api/v1/worker-pools": () => Response.json([]),
      "GET /api/v1/workers": () => Response.json([]),
      "POST /api/v1/worker-pools": () =>
        Response.json({ type: "urn:mcp-sentinel:problem:invalid-key", title: "invalid-key", status: 400, detail: "Pool key must be 3–128 characters of a-z, 0-9, '.', '_' or '-', starting with a letter or digit." }, { status: 400 }),
    });
    render_(client);
    await userEvent.click(await screen.findByRole("button", { name: "New pool" }));
    const form = screen.getByRole("form", { name: "Create pool" });
    const key = within(form).getByRole("textbox", { name: /Key/ });
    await userEvent.type(key, "Test Pool");
    expect(key).toHaveValue("test-pool");                      // capitals and spaces never reach the platform
    await userEvent.clear(key);
    await userEvent.type(key, "test:test1");                   // a colon is not a key character: the platform refuses it…
    await userEvent.type(within(form).getByRole("textbox", { name: /^Name/ }), "test");
    await userEvent.type(within(form).getByRole("textbox", { name: /Network zone/ }), "test");
    await userEvent.click(within(form).getByRole("button", { name: "Create pool" }));
    // …and the page says what a key may contain, in the reader's language, with the platform's sentence as the detail.
    expect(await screen.findByText(/A key has lower-case letters, digits, '\.', '_' and '-' only/)).toBeInTheDocument();
    expect(JSON.parse(await requests.find((r) => r.method === "POST")!.text())).toMatchObject({ key: "test:test1" });
  });

  it("is not offered without workers.manage", async () => {
    const { client } = fakeApi({ "GET /api/v1/me": me(["teams.manage"]) });
    render_(client);
    expect(await screen.findByRole("link", { name: "People" })).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Infrastructure" })).not.toBeInTheDocument();
    expect(screen.queryByRole("table", { name: "Workers" })).not.toBeInTheDocument();
  });
});
