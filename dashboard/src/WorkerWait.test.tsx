import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { createSentinelClient } from "@mcp-sentinel/api-client";
import { ClientContext } from "./api";
import { I18nProvider } from "./i18n";
import { WorkerWait, waitReason } from "./WorkerWait";

type Handler = () => Response;
const worker = (pool: string, live: boolean, runningJobs = 0) => ({ id: pool + live, pool, clientId: "c", instanceName: "w", version: "1.0.0", status: "active", registeredUtc: "2026-12-21T08:00:00Z", lastHeartbeatUtc: "2026-12-21T08:00:00Z", currentLoad: 0, runningJobs, live });

function show(routes: Record<string, Handler>, locale: "en" | "tr", props: Partial<Parameters<typeof WorkerWait>[0]> = {}) {
  const fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = input instanceof Request ? input : new Request(input, init);
    const handler = routes[`${request.method} ${decodeURIComponent(new URL(request.url).pathname)}`];
    return handler ? handler() : Response.json({ type: "urn:mcp-sentinel:problem:forbidden", status: 403 }, { status: 403 });
  };
  return render(
    <ClientContext.Provider value={createSentinelClient({ baseUrl: "https://sentinel.test", fetch })}>
      <QueryClientProvider client={new QueryClient()}>
        <I18nProvider locale={locale}>
          <WorkerWait waiting afterMs={20} {...props} />
        </I18nProvider>
      </QueryClientProvider>
    </ClientContext.Provider>,
  );
}

describe("waiting for a worker", () => {
  it("says after a while that no worker has taken the job, and lets the person stop waiting", async () => {
    // Someone who may not list the workers (a project member): the general words, as before.
    const giveUp = vi.fn();
    show({}, "tr", { onGiveUp: giveUp });
    expect(screen.queryByText(/hiçbir worker almadı/)).not.toBeInTheDocument();   // not at once: most jobs start within seconds
    expect(await screen.findByText(/Bu iş hâlâ sırada bekliyor: henüz hiçbir worker almadı/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Beklemeyi bırak" }));
    expect(giveUp).toHaveBeenCalledOnce();
  });

  it("stays silent while nothing waits", async () => {
    show({ "GET /api/v1/workers": () => Response.json([]) }, "en", { waiting: false, afterMs: 1 });
    await new Promise((r) => setTimeout(r, 30));
    expect(screen.queryByRole("button", { name: "Stop waiting" })).not.toBeInTheDocument();
  });

  it("says that a worker started but cannot work, which is what a wrong RabbitMQ address looks like", async () => {
    // Found in real use, twice: the worker registers, cannot sign in to the broker, and every job waits. The notice sent
    // the person to "ask the platform administrator" — who was the person reading it.
    show({ "GET /api/v1/workers": () => Response.json([worker("local", false)]) }, "tr");
    expect(await screen.findByText(/bir worker başlamış ama çalışamıyor.*iş kuyruğuna \(RabbitMQ\) girememesidir.*“!” ile başlayan bir satırda.*setup --rabbitmq/)).toBeInTheDocument();
  });

  it("names the pool a job waits in when the workers are in another one", async () => {
    show({
      "GET /api/v1/workers": () => Response.json([worker("local", true), worker("dev", false)]),
      "GET /api/v1/projects/ornek/servers/stok": () => Response.json({ key: "stok", name: "Stok", status: "active", etag: '"s"', environments: [{ environment: "dev", workerPool: "dev" }] }),
    }, "en", { environment: { projectKey: "ornek", serverKey: "stok", environmentKey: "dev" } });
    expect(await screen.findByText(/waits in the pool dev, and no worker is running in that pool\. Workers are running in: local\./)).toBeInTheDocument();
  });

  it("tells one reason from another", () => {
    expect(waitReason(undefined, "local").key).toBe("wait.noWorker");                                       // may not see the workers
    expect(waitReason([], null).key).toBe("wait.noneStarted");
    expect(waitReason([worker("local", false)], "local").key).toBe("wait.registeredNotWorking");
    expect(waitReason([worker("local", true), worker("zone-b", true)], "zone-a")).toEqual({ key: "wait.otherPool", values: { pool: "zone-a", pools: "local, zone-b" } });
    expect(waitReason([worker("local", true, 2)], "local")).toEqual({ key: "wait.busy", values: { count: "2" } });
    expect(waitReason([worker("local", true, 2), worker("local", true, 0)], "local").key).toBe("wait.notDelivered");   // one of them is free
    expect(waitReason([worker("local", true)], null)).toEqual({ key: "wait.notDelivered", values: { pool: "local" } });   // no pool named: any live worker counts
  });
});
