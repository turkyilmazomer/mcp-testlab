import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { describe, expect, it } from "vitest";
import { createSentinelClient } from "@mcp-sentinel/api-client";
import { App } from "./App";
import type { Locale } from "./messages";

type Handler = (request: Request) => Response | Promise<Response>;
type Sent = { method: string; path: string; body: unknown };

function fakeApi(routes: Record<string, Handler>) {
  const sent: Sent[] = [];
  const fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = input instanceof Request ? input : new Request(input, init);
    const path = decodeURIComponent(new URL(request.url).pathname);
    if (request.method !== "GET") {
      const text = await request.clone().text();
      sent.push({ method: request.method, path, body: text ? JSON.parse(text) : null });
    }
    const handler = routes[`${request.method} ${path}`];
    if (!handler) return Response.json({ type: "urn:mcp-sentinel:problem:not-found", status: 404 }, { status: 404 });
    return handler(request);
  };
  return { client: createSentinelClient({ baseUrl: "https://sentinel.test", fetch }), sent };
}

const problem = (status: number, code: string) => () => Response.json({ type: `urn:mcp-sentinel:problem:${code}`, title: code, status }, { status });
const ok = (body: unknown) => () => Response.json(body);
const antiforgery = ok({ headerName: "X-XSRF-TOKEN", requestToken: "af" });
const me = (extra: Record<string, unknown> = {}) =>
  ({ userId: "u1", displayName: "Ayşe", email: null, authenticatedBy: "session", globalPermissions: [], projects: [], localAccount: true, ...extra });

const show = (client: ReturnType<typeof fakeApi>["client"], path: string, locale: Locale = "en") =>
  render(
    <MemoryRouter initialEntries={[path]}>
      <App client={client} locale={locale} />
    </MemoryRouter>,
  );

describe("local sign-in", () => {
  it("signs in with a user name and password, asking for a new password when one was set by someone else", async () => {
    let signedIn = false;
    let attempts = 0;
    const { client, sent } = fakeApi({
      "GET /api/v1/me": () => (signedIn ? Response.json(me()) : Response.json({ status: 401 }, { status: 401 })),
      "GET /bff/sign-in-options": ok({ oidc: true, localAccounts: true }),
      "GET /bff/antiforgery": antiforgery,
      "POST /bff/local-login": async (request) => {
        attempts++;
        const body = (await request.json()) as { password: string; newPassword: string | null };
        if (body.password !== "Temporary-Pass-1") return problem(401, "sign-in-failed")();
        if (!body.newPassword) return problem(409, "password-change-required")();
        signedIn = true;
        return new Response(null, { status: 204 });
      },
    });
    show(client, "/");
    const form = await screen.findByRole("form", { name: "Sign in with user name and password" });
    expect(screen.getByRole("link", { name: "Sign in with company account" })).toBeInTheDocument();

    await userEvent.type(within(form).getByRole("textbox", { name: /User name/ }), "ayse");
    await userEvent.type(within(form).getByLabelText(/^Password/), "wrong");
    await userEvent.click(within(form).getByRole("button", { name: "Sign in" }));
    expect(await screen.findByText(/Wrong user name or password/)).toBeInTheDocument();
    // A company account typed into the user-name form (alice of the IdP) is pointed to the IdP button, for every failure.
    expect(screen.getByText(/Do you sign in with a company account\? .*use “Sign in with company account” below/)).toBeInTheDocument();

    await userEvent.clear(within(form).getByLabelText(/^Password/));
    await userEvent.type(within(form).getByLabelText(/^Password/), "Temporary-Pass-1");
    await userEvent.click(within(form).getByRole("button", { name: "Sign in" }));
    expect(await screen.findByRole("heading", { name: "Choose your own password" })).toBeInTheDocument();
    await userEvent.type(within(form).getByLabelText(/^New password/), "Quiet-Harbour-2026");
    await userEvent.type(within(form).getByLabelText(/^Repeat the new password/), "Quiet-Harbour-2025");
    expect(screen.getByText("The two passwords differ.")).toBeInTheDocument();
    expect(within(form).getByRole("button", { name: "Save and sign in" })).toBeDisabled();
    await userEvent.clear(within(form).getByLabelText(/^Repeat the new password/));
    await userEvent.type(within(form).getByLabelText(/^Repeat the new password/), "Quiet-Harbour-2026");
    await userEvent.click(within(form).getByRole("button", { name: "Save and sign in" }));

    expect(await screen.findByRole("link", { name: "Account of Ayşe" })).toBeInTheDocument();
    expect(attempts).toBe(3);
    expect(sent.at(-1)!.body).toEqual({ userName: "ayse", password: "Temporary-Pass-1", newPassword: "Quiet-Harbour-2026" });
  });

  it("offers only the company account when local accounts are off", async () => {
    const { client } = fakeApi({
      "GET /api/v1/me": () => Response.json({ status: 401 }, { status: 401 }),
      "GET /bff/sign-in-options": ok({ oidc: true, localAccounts: false }),
    });
    show(client, "/", "tr");
    expect(await screen.findByRole("link", { name: "Şirket hesabıyla giriş yap" })).toBeInTheDocument();
    expect(screen.queryByRole("form")).not.toBeInTheDocument();
  });
});

describe("account", () => {
  it("changes one's own name, and says why a company account's name and password are not changed here", async () => {
    let name = "Ayşe";
    const { client, sent } = fakeApi({
      "GET /api/v1/me": () => Response.json(me({ displayName: name })),
      "GET /bff/antiforgery": antiforgery,
      "GET /api/v1/me/tokens": ok([]),
      "POST /bff/profile": async (request) => { name = ((await request.json()) as { displayName: string }).displayName; return new Response(null, { status: 204 }); },
    });
    const { unmount } = show(client, "/account");
    const form = await screen.findByRole("form", { name: "My details" });
    const field = within(form).getByRole("textbox", { name: /Name and surname/ });
    expect(field).toHaveValue("Ayşe");
    expect(within(form).getByRole("button", { name: "Save the name" })).toBeDisabled();   // nothing to save yet
    await userEvent.type(field, " Demir");
    await userEvent.click(within(form).getByRole("button", { name: "Save the name" }));
    expect(await screen.findByRole("link", { name: "Account of Ayşe Demir" })).toBeInTheDocument();   // the corner of every page follows
    expect(sent.find((s) => s.path === "/bff/profile")!.body).toEqual({ displayName: "Ayşe Demir" });
    unmount();

    const company = fakeApi({ "GET /api/v1/me": ok(me({ localAccount: false, email: "ayse@example.test" })), "GET /bff/antiforgery": antiforgery, "GET /api/v1/me/tokens": ok([]) });
    show(company.client, "/account");
    expect(await screen.findByText(/kept in your company's sign-in system and cannot be changed here/)).toBeInTheDocument();
    expect(within(screen.getByRole("region", { name: "My details" })).getByText("ayse@example.test")).toBeInTheDocument();
    expect(screen.queryByRole("form", { name: "My details" })).toBeNull();
    expect(screen.queryByRole("form", { name: "Password" })).toBeNull();
  });

  it("changes the password and creates a personal token limited to chosen permissions", async () => {
    const { client, sent } = fakeApi({
      "GET /api/v1/me": ok(me({ projects: [{ projectKey: "stock", permissions: ["project.read", "results.read", "executions.run", "scenarios.edit"] }] })),
      "GET /bff/antiforgery": antiforgery,
      "POST /bff/password": () => new Response(null, { status: 204 }),
      "GET /api/v1/me/tokens": ok([]),
      "POST /api/v1/me/tokens": () =>
        Response.json({ id: "t1", token: "sntp_abcdefghijkl_secret", prefix: "abcdefghijkl", expiresUtc: "2027-01-18T10:00:00Z", scopes: ["project.read"] }, { status: 201 }),
    });
    show(client, "/account");
    const password = await screen.findByRole("form", { name: "Password" });
    await userEvent.type(within(password).getByLabelText(/^Current password/), "Old-Password-123");
    await userEvent.type(within(password).getByLabelText(/^New password/), "New-Password-456");
    await userEvent.type(within(password).getByLabelText(/^Repeat the new password/), "New-Password-456");
    await userEvent.click(within(password).getByRole("button", { name: "Change password" }));
    expect(await screen.findByText(/Password changed/)).toBeInTheDocument();
    expect(sent.find((s) => s.path === "/bff/password")!.body).toEqual({ currentPassword: "Old-Password-123", newPassword: "New-Password-456" });

    await userEvent.click(screen.getByRole("button", { name: "New personal token" }));   // the form waits until it is wanted
    const token = screen.getByRole("form", { name: "New token" });
    // Each permission says in words what it allows, with its key (what the CLI and the API name) beside it.
    const run = within(token).getByRole("checkbox", { name: /^Start test runs on the platform.*executions\.run$/ });
    expect(run).toBeChecked();
    expect(within(token).getByRole("checkbox", { name: /^Write and change tests.*scenarios\.edit$/ })).not.toBeChecked();
    expect(within(token).getByText(/Tick only what the token needs/)).toBeInTheDocument();
    await userEvent.type(within(token).getByRole("textbox", { name: /^Name/ }), "laptop CLI");
    await userEvent.click(within(token).getByRole("button", { name: "Create token" }));
    expect(await screen.findByText("sntp_abcdefghijkl_secret")).toBeInTheDocument();
    // What to do with it is the CLI's own sign-in, which asks for the token: no command on the page contains the
    // token (a copied "export SENTINEL_TOKEN=…" line would end up in the shell history), so it is on the page once.
    expect(screen.getByText(`sentinel login --platform ${window.location.origin}`)).toBeInTheDocument();
    expect(screen.getByText("sentinel run scenarios/ --remote --wait")).toBeInTheDocument();
    expect(screen.getByText(/In a pipeline nobody signs in: .* SENTINEL_TOKEN /)).toBeInTheDocument();
    expect(document.body.innerHTML.split("sntp_abcdefghijkl_secret")).toHaveLength(2);
    expect(sent.find((s) => s.path === "/api/v1/me/tokens")!.body).toEqual({
      name: "laptop CLI", scopes: ["project.read", "results.read", "executions.run"], expiresInDays: 30,
    });
  });

  it("hides the password section for people from the identity provider", async () => {
    const { client } = fakeApi({ "GET /api/v1/me": ok(me({ localAccount: false })), "GET /api/v1/me/tokens": ok([]) });
    show(client, "/account");
    expect(await screen.findByRole("heading", { name: "Personal tokens" })).toBeInTheDocument();
    expect(screen.queryByRole("form", { name: "Password" })).not.toBeInTheDocument();
    expect(screen.getByText(/You have no permissions yet/)).toBeInTheDocument();   // nothing to put into a token
    expect(screen.queryByRole("button", { name: "New personal token" })).not.toBeInTheDocument();
  });
});

describe("administration of local accounts and worker keys", () => {
  const admin = ["users.manage", "workers.manage"];

  it("creates a local user and resets a password, showing each temporary password once", async () => {
    const users = [{ id: "u7", displayName: "Deniz", email: null, status: "active", lastLoginUtc: null, userName: "deniz" },
      { id: "u8", displayName: "From IdP", email: null, status: "active", lastLoginUtc: null, userName: null }];
    const { client, sent } = fakeApi({
      "GET /api/v1/me": ok(me({ globalPermissions: admin })),
      "GET /bff/antiforgery": antiforgery,
      "GET /bff/sign-in-options": ok({ oidc: false, localAccounts: true }),
      "GET /api/v1/users": ok(users),
      "GET /api/v1/role-assignments": ok([]),
      "GET /api/v1/roles": ok([]),
      "POST /api/v1/users/local": () => Response.json({ userId: "u9", userName: "ece", password: "TempPass-Ece-123456" }, { status: 201 }),
      "POST /api/v1/users/u7/password-reset": ok({ userId: "u7", userName: "deniz", password: "TempPass-Deniz-9876" }),
    });
    show(client, "/admin/users");
    await userEvent.click(await screen.findByRole("button", { name: "New user" }));
    const form = screen.getByRole("form", { name: "New user" });
    await userEvent.type(within(form).getByRole("textbox", { name: /User name/ }), "ece");
    await userEvent.type(within(form).getByRole("textbox", { name: /^Name/ }), "Ece");
    await userEvent.click(within(form).getByRole("button", { name: "Create user" }));
    expect(await screen.findByText("TempPass-Ece-123456")).toBeInTheDocument();
    expect(sent.find((s) => s.path === "/api/v1/users/local")!.body).toEqual({ userName: "ece", displayName: "Ece", email: null });

    expect(screen.getByRole("cell", { name: "User name deniz" })).toBeInTheDocument();
    expect(screen.getByRole("cell", { name: "Company account" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Reset password of From IdP" })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Reset password of Deniz" }));
    expect(await screen.findByText("TempPass-Deniz-9876")).toBeInTheDocument();
  });

  it("creates a worker key for a pool and shows how to set it on the worker", async () => {
    const keys: unknown[] = [];
    const { client, sent } = fakeApi({
      "GET /api/v1/me": ok(me({ globalPermissions: admin })),
      "GET /bff/antiforgery": antiforgery,
      "GET /api/v1/worker-pools": ok([{ key: "edge", name: "Edge", networkZone: "dmz", enabled: true }]),
      "GET /api/v1/workers": ok([]),
      "GET /api/v1/worker-keys": () => Response.json(keys),
      "POST /api/v1/worker-keys": () => {
        const key = { id: "k1", name: "edge-workers", prefix: "abcdefghijkl", pools: ["edge"], createdUtc: "2026-12-19T10:00:00Z", lastUsedUtc: null, revokedUtc: null };
        keys.push(key);
        return Response.json({ key, secret: "sntw_abcdefghijkl_secret" }, { status: 201 });
      },
      "DELETE /api/v1/worker-keys/k1": () => {
        keys.length = 0;   // the revoked key is no longer listed: its row, and the button in it, go away
        return new Response(null, { status: 204 });
      },
    });
    show(client, "/admin/workers");
    await userEvent.click(await screen.findByRole("button", { name: "New worker key" }));
    const form = screen.getByRole("form", { name: "Create worker key" });
    await userEvent.type(within(form).getByRole("textbox", { name: /Key name/ }), "edge-workers");
    await waitFor(() => expect(within(form).getByRole("option", { name: "edge" })).toBeInTheDocument());
    await userEvent.selectOptions(within(form).getByRole("combobox", { name: "Pool it may serve" }), "edge");
    await userEvent.click(within(form).getByRole("button", { name: "Create worker key" }));
    expect(await screen.findByText("Sentinel__Worker__WorkerKey=sntw_abcdefghijkl_secret")).toBeInTheDocument();
    expect(sent.find((s) => s.path === "/api/v1/worker-keys")!.body).toEqual({ name: "edge-workers", pools: ["edge"] });
    // Revoking stops every worker using the key, so it asks first; cancelling sends nothing.
    await userEvent.click(await screen.findByRole("button", { name: "Revoke edge-workers" }));
    await userEvent.click(within(await screen.findByRole("alertdialog", { name: "Revoke edge-workers?" })).getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument());
    expect(sent.some((s) => s.method === "DELETE")).toBe(false);
    expect(screen.getByRole("button", { name: "Revoke edge-workers" })).toHaveFocus();   // backing out: back on the button
    await new Promise((resolve) => setTimeout(resolve, 400));   // the focus library's delayed pass (see Executions.test.tsx)
    await userEvent.click(screen.getByRole("button", { name: "Revoke edge-workers" }));
    await userEvent.click(within(await screen.findByRole("alertdialog", { name: "Revoke edge-workers?" })).getByRole("button", { name: "Revoke" }));
    await waitFor(() => expect(sent.some((s) => s.method === "DELETE" && s.path === "/api/v1/worker-keys/k1")).toBe(true));
    // The button that asked is gone with its row. The focus does not fall to the top of the page: it is on the
    // page's content, where the person was working.
    await waitFor(() => expect(screen.queryByRole("button", { name: "Revoke edge-workers" })).not.toBeInTheDocument(), { timeout: 5000 });
    await waitFor(() => expect(screen.getByRole("main")).toHaveFocus());
  });
});
