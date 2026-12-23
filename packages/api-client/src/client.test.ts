import { describe, expect, it } from "vitest";
import { createSentinelClient, isProblem } from "./index";

function recordingFetch() {
  const requests: Request[] = [];
  const fetch = async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const request = input instanceof Request ? input : new Request(input, init);
    requests.push(request);
    if (request.url.endsWith("/bff/antiforgery"))
      return Response.json({ headerName: "X-XSRF-TOKEN", requestToken: "token-1" });
    return Response.json({ ok: true }, { status: request.method === "POST" ? 201 : 200 });
  };
  return { fetch, requests };
}

describe("createSentinelClient", () => {
  it("sends the anti-forgery header on state changes only, fetching the token once", async () => {
    const { fetch, requests } = recordingFetch();
    const client = createSentinelClient({ baseUrl: "https://sentinel.test", fetch });

    await client.GET("/api/v1/me");
    await client.POST("/api/v1/teams", { body: { key: "inventory", name: "Inventory", externalGroupId: null } });
    await client.POST("/api/v1/teams", { body: { key: "billing", name: "Billing", externalGroupId: null } });

    const api = requests.filter((r) => r.url.includes("/api/v1/"));
    expect(api.map((r) => [r.method, r.headers.get("X-XSRF-TOKEN")])).toEqual([
      ["GET", null],
      ["POST", "token-1"],
      ["POST", "token-1"],
    ]);
    expect(requests.filter((r) => r.url.endsWith("/bff/antiforgery"))).toHaveLength(1);
    expect(api.every((r) => r.credentials === "same-origin")).toBe(true);
  });

  it("fetches a new token after a reset (new session)", async () => {
    const { fetch, requests } = recordingFetch();
    const client = createSentinelClient({ baseUrl: "https://sentinel.test", fetch });
    await client.POST("/bff/logout");
    client.resetAntiforgery();
    await client.POST("/bff/logout");
    expect(requests.filter((r) => r.url.endsWith("/bff/antiforgery"))).toHaveLength(2);
  });
});

describe("isProblem", () => {
  it("recognises Sentinel problem codes", () => {
    const problem = { type: "urn:mcp-sentinel:problem:last-owner", status: 409 };
    expect(isProblem(problem)).toBe(true);
    expect(isProblem(problem, "last-owner")).toBe(true);
    expect(isProblem(problem, "owner")).toBe(false);
    expect(isProblem({ type: "about:blank" })).toBe(false);
    expect(isProblem("text")).toBe(false);
  });
});
