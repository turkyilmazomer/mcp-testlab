import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { afterEach, describe, expect, it } from "vitest";
import { createSentinelClient } from "@mcp-sentinel/api-client";
import { App } from "./App";
import type { Locale } from "./messages";

type Handler = (request: Request) => Response | Promise<Response>;

/** A fake same-origin Api: routes "METHOD /path" to handlers and records every request. */
function fakeApi(routes: Record<string, Handler>) {
  const requests: Request[] = [];
  const fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = input instanceof Request ? input : new Request(input, init);
    requests.push(request.clone());
    const url = new URL(request.url);
    const handler = routes[`${request.method} ${url.pathname}`];
    if (!handler) return Response.json({ type: "urn:mcp-sentinel:problem:not-found", status: 404 }, { status: 404 });
    return handler(request);
  };
  return { client: createSentinelClient({ baseUrl: "https://sentinel.test", fetch }), requests };
}

const me = (globalPermissions: string[] = []) => () =>
  Response.json({ userId: "u1", displayName: "Ayşe Yılmaz", email: null, authenticatedBy: "session", globalPermissions, projects: [] });

const project = { key: "stock", name: "Stock service", teamKey: "stock-team", dataClassification: "internal", status: "active", environments: [], etag: '"01"' };

function renderApp(client: ReturnType<typeof fakeApi>["client"], path = "/", locale: Locale = "en") {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App client={client} locale={locale} />
    </MemoryRouter>,
  );
}

afterEach(() => localStorage.clear());

const oidcOnly = () => Response.json({ oidc: true, localAccounts: false });

describe("session", () => {
  it("shows the sign-in page with a local return path when the Api answers 401", async () => {
    const { client } = fakeApi({ "GET /api/v1/me": () => Response.json({ status: 401 }, { status: 401 }), "GET /bff/sign-in-options": oidcOnly });
    renderApp(client, "/projects/stock?tab=servers");
    const signIn = await screen.findByRole("link", { name: "Sign in with company account" });
    expect(signIn).toHaveAttribute("href", "/bff/login?returnUrl=%2Fprojects%2Fstock%3Ftab%3Dservers");
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });

  it("explains a failed sign-in and does not loop the failure marker into the return path", async () => {
    const { client } = fakeApi({ "GET /api/v1/me": () => Response.json({ status: 401 }, { status: 401 }), "GET /bff/sign-in-options": oidcOnly });
    renderApp(client, "/?login=failed");
    expect(await screen.findByText(/Sign-in did not complete/)).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Sign in with company account" })).toHaveAttribute("href", "/bff/login?returnUrl=%2F");
  });

  it("tells a person without an account whom to ask, and names company accounts only where they work", async () => {
    const signedOut = (oidc: boolean) => fakeApi({
      "GET /api/v1/me": () => Response.json({ status: 401 }, { status: 401 }),
      "GET /bff/sign-in-options": () => Response.json({ oidc, localAccounts: true }),
    }).client;
    const both = renderApp(signedOut(true));
    expect(await screen.findByText(/No account\? Ask your administrator/)).toHaveTextContent("you do not need to register");
    both.unmount();
    renderApp(signedOut(false));
    expect(await screen.findByText(/No account\? Ask your administrator/)).not.toHaveTextContent("company account");
  });
});

describe("shell", () => {
  it("lists the caller's projects and shows administration only with global permissions", async () => {
    const { client } = fakeApi({ "GET /api/v1/me": me(), "GET /api/v1/projects": () => Response.json([project]) });
    renderApp(client);
    expect(await screen.findByRole("link", { name: "Stock service" })).toHaveAttribute("href", "/projects/stock");   // the readable name, not the key
    expect(screen.getByText("Ayşe Yılmaz")).toBeInTheDocument();
    const nav = screen.getByRole("navigation", { name: "Main" });
    expect(within(nav).queryByText("Administration")).not.toBeInTheDocument();
  });

  it("shows exactly the admin pages the permissions allow", async () => {
    const { client } = fakeApi({ "GET /api/v1/me": me(["teams.manage", "audit.read"]), "GET /api/v1/projects": () => Response.json([]) });
    renderApp(client);
    const nav = await screen.findByRole("navigation", { name: "Main" });
    // Without users.manage "People" is the teams alone: it leads there, and there are no tabs to a page they may not see.
    expect(within(nav).getByRole("link", { name: "People" })).toHaveAttribute("href", "/admin/teams");
    expect(within(nav).getByRole("link", { name: "Audit log" })).toBeInTheDocument();
    expect(within(nav).queryByRole("link", { name: "Infrastructure" })).not.toBeInTheDocument();
    expect(within(nav).queryByRole("link", { name: "AI models" })).not.toBeInTheDocument();
    await userEvent.click(within(nav).getByRole("link", { name: "People" }));
    expect(await screen.findByRole("heading", { name: "Teams", level: 1 })).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Users" })).not.toBeInTheDocument();
  });

  it("has a skip link to the main landmark", async () => {
    const { client } = fakeApi({ "GET /api/v1/me": me(), "GET /api/v1/projects": () => Response.json([]) });
    renderApp(client);
    const skip = await screen.findByRole("link", { name: "Skip to content" });
    expect(skip).toHaveAttribute("href", "#content");
    expect(screen.getByRole("main")).toHaveAttribute("id", "content");
  });

  it("switches to Turkish, remembers it and marks the document language", async () => {
    const { client } = fakeApi({ "GET /api/v1/me": me(), "GET /api/v1/projects": () => Response.json([]) });
    renderApp(client);
    await userEvent.selectOptions(await screen.findByRole("combobox", { name: "Language" }), "tr");
    expect(await screen.findByRole("heading", { name: "MCP sunucunuzu test edin", level: 1 })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "İçeriğe geç" })).toBeInTheDocument();
    expect(document.documentElement.lang).toBe("tr");
    expect(localStorage.getItem("sentinel.locale")).toBe("tr");
  });

  it("signs out with the anti-forgery header", async () => {
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(),
      "GET /api/v1/projects": () => Response.json([]),
      "GET /bff/antiforgery": () => Response.json({ headerName: "X-XSRF-TOKEN", requestToken: "af-1" }),
      "POST /bff/logout": () => new Response(null, { status: 204 }),
    });
    const assign = window.location.assign;
    Object.defineProperty(window, "location", { value: { ...window.location, assign: () => {} }, writable: true });
    try {
      renderApp(client);
      await userEvent.click(await screen.findByRole("button", { name: "Sign out" }));
      await waitFor(() => expect(requests.some((r) => r.url.endsWith("/bff/logout"))).toBe(true));
      expect(requests.find((r) => r.url.endsWith("/bff/logout"))!.headers.get("X-XSRF-TOKEN")).toBe("af-1");
    } finally {
      window.location.assign = assign;
    }
  });
});

describe("administration", () => {
  it("creates a team and shows the Api's problem detail when the key exists", async () => {
    const teams: { key: string; name: string; externalGroupId: null; memberCount: number }[] = [];
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["teams.manage"]),
      "GET /bff/antiforgery": () => Response.json({ headerName: "X-XSRF-TOKEN", requestToken: "af-1" }),
      "GET /api/v1/teams": () => Response.json(teams),
      "POST /api/v1/teams": async (request) => {
        const body = (await request.json()) as { key: string; name: string };
        if (teams.some((t) => t.key === body.key))
          return Response.json({ type: "urn:mcp-sentinel:problem:team-exists", status: 409, detail: `Team '${body.key}' already exists.` }, { status: 409 });
        const team = { key: body.key, name: body.name, externalGroupId: null, memberCount: 0 };
        teams.push(team);
        return Response.json(team, { status: 201 });
      },
    });
    renderApp(client, "/admin/teams");

    await userEvent.click(await screen.findByRole("button", { name: "New team" }));
    const form = screen.getByRole("form", { name: "Create team" });
    await userEvent.type(within(form).getByRole("textbox", { name: /Key/ }), "inventory");
    await userEvent.type(within(form).getByRole("textbox", { name: /Name/ }), "Inventory");
    await userEvent.click(within(form).getByRole("button", { name: "Create team" }));
    expect(await screen.findByText("Team inventory created.")).toBeInTheDocument();
    expect(await screen.findByRole("cell", { name: "Inventory" })).toBeInTheDocument();
    const post = requests.find((r) => r.method === "POST" && r.url.endsWith("/api/v1/teams"))!;
    expect(await post.json()).toEqual({ key: "inventory", name: "Inventory", externalGroupId: null });
    expect(post.headers.get("X-XSRF-TOKEN")).toBe("af-1");

    await userEvent.type(within(form).getByRole("textbox", { name: /Key/ }), "inventory");
    await userEvent.type(within(form).getByRole("textbox", { name: /Name/ }), "Again");
    await userEvent.click(within(form).getByRole("button", { name: "Create team" }));
    expect(await screen.findByText(/Team 'inventory' already exists\./)).toBeInTheDocument();
  });

  it("verifies the audit chain and reports a break", async () => {
    let valid = true;
    const { client } = fakeApi({
      "GET /api/v1/me": me(["audit.read"]),
      "GET /bff/antiforgery": () => Response.json({ headerName: "X-XSRF-TOKEN", requestToken: "af-1" }),
      "GET /api/v1/audit-events": () => Response.json({ items: [], nextBefore: null }),
      "POST /api/v1/audit-events/verify": () =>
        Response.json(valid
          ? { valid: true, eventsChecked: 12, firstSequence: 1, lastSequence: 12, headHash: "ab".repeat(32), brokenAtSequence: null, problem: null }
          : { valid: false, eventsChecked: 4, firstSequence: 1, lastSequence: 4, headHash: null, brokenAtSequence: 4, problem: "Events 3–3 are missing." }),
    });
    renderApp(client, "/admin/audit");
    await userEvent.click(await screen.findByRole("button", { name: "Verify hash chain" }));
    expect(await screen.findByText("Chain verified: 12 events, head abababababababab.")).toBeInTheDocument();
    valid = false;
    await userEvent.click(screen.getByRole("button", { name: "Verify hash chain" }));
    expect(await screen.findByText("Chain broken at event 4: Events 3–3 are missing.")).toBeInTheDocument();
  });

  it("does not render an admin page without its permission", async () => {
    const { client, requests } = fakeApi({ "GET /api/v1/me": me(), "GET /api/v1/projects": () => Response.json([]) });
    renderApp(client, "/admin/users");
    expect(await screen.findByText("Page not found.")).toBeInTheDocument();
    expect(requests.some((r) => r.url.includes("/api/v1/users"))).toBe(false);
  });
});
