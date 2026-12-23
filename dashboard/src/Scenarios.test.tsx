import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { describe, expect, it } from "vitest";
import { createSentinelClient } from "@mcp-sentinel/api-client";
import { App } from "./App";
import { describe as describeAssertion, diffLines } from "./scenarios/content";
import { en } from "./messages";

type Handler = (request: Request) => Response | Promise<Response>;

function fakeApi(routes: Record<string, Handler>) {
  const requests: Request[] = [];
  const fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = input instanceof Request ? input : new Request(input, init);
    requests.push(request.clone());
    const url = new URL(request.url);
    const all: Record<string, Handler> = { "GET /bff/antiforgery": () => Response.json({ headerName: "X-XSRF-TOKEN", requestToken: "af-1" }), ...routes };
    const handler = all[`${request.method} ${decodeURIComponent(url.pathname)}`];
    if (!handler) return Response.json({ type: "urn:mcp-sentinel:problem:not-found", status: 404 }, { status: 404 });
    return handler(request);
  };
  return { client: createSentinelClient({ baseUrl: "https://sentinel.test", fetch }), requests };
}

const ME = "00000000-0000-0000-0000-00000000000a";
const OTHER = "00000000-0000-0000-0000-00000000000b";
const me = (permissions: string[]) => () =>
  Response.json({ userId: ME, displayName: "Ayşe Yılmaz", email: null, authenticatedBy: "session", globalPermissions: [], projects: [{ projectKey: "stock", permissions }] });
const user = (id: string, name: string) => ({ id, displayName: name });
const base = "/api/v1/projects/stock/scenarios";
const hashA = "sha256:" + "a".repeat(64);
const hashB = "sha256:" + "b".repeat(64);

function summary(key: string, label: string, state: string, author: string, extra: Record<string, unknown> = {}) {
  return {
    key, title: `Title of ${key}`, server: "inventory", category: "agentic", type: "tool-selection", priority: "high", status: "active", label,
    currentVersion: 1, currentState: state, currentOrigin: "manual", approvedVersion: null, tags: ["inventory"],
    author: user(author, author === ME ? "Ayşe Yılmaz" : "Mehmet Kaya"), lastEditedBy: user(author, "x"), changesRequested: false,
    currentCreatedUtc: "2026-12-18T09:00:00Z", ...extra,
  };
}

const content = (quantity: number, confirmed?: boolean) => ({
  apiVersion: "sentinel/v1", kind: "Scenario",
  metadata: { key: "inventory.lookup", title: "Look up stock", description: "A clerk asks for stock.", category: "agentic", type: "tool-selection", requirements: ["REQ-142"], tags: [], priority: "high" },
  spec: {
    server: "inventory",
    input: { prompt: "How many units of AB-1234 are in IST?" },
    acceptanceCriteria: [{ id: "ac-sku", text: "Uses the exact SKU.", verifiedBy: ["sku"] }, { id: "ac-tone", text: "Polite.", verification: "manual" }],
    assertions: [
      { id: "sku", type: "argument-equals", tool: "get_stock", path: "$.sku", expected: "AB-1234", severity: "blocking", ...(confirmed === undefined ? {} : { confirmed }) },
      { id: "answer", type: "final-response-contains", expected: String(quantity), severity: "advisory" },
    ],
  },
});

function version(number: number, state: string, body: object, hash: string, extra: Record<string, unknown> = {}) {
  return {
    scenario: "inventory.lookup", number, state, origin: "manual", category: "agentic", type: "tool-selection", priority: "high", title: "Look up stock",
    contentHash: hash, content: body, basedOn: null, createdBy: user(OTHER, "Mehmet Kaya"), lastEditedBy: user(OTHER, "Mehmet Kaya"), editedByHuman: true,
    createdUtc: "2026-12-18T09:00:00Z", submittedUtc: null, decidedUtc: null, tags: [], toolRefs: [], reviews: [], decision: null, etag: `"etag-${number}"`, ...extra,
  };
}

function scenario(label: string, approvedVersion: number | null, versions: { number: number; state: string }[]) {
  return {
    key: "inventory.lookup", server: "inventory", status: "active", label, deprecationReason: null, approvedVersion,
    versions: versions.map((v) => ({ number: v.number, state: v.state, origin: "manual", title: "Look up stock", contentHash: hashA, basedOn: null, createdBy: user(OTHER, "Mehmet Kaya"), createdUtc: "2026-12-18T09:00:00Z", submittedUtc: null, decidedUtc: null })),
  };
}

function renderApp(client: ReturnType<typeof fakeApi>["client"], path: string, locale: "en" | "tr" = "en") {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App client={client} locale={locale} />
    </MemoryRouter>,
  );
}

describe("tester workspace", () => {
  it("sorts my work: reviews of others only, changes requested, AI drafts and drafts", async () => {
    const { client } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read", "scenarios.edit", "scenarios.approve"]),
      [`GET ${base}`]: () =>
        Response.json([
          summary("s.review-other", "in-review", "in-review", OTHER),
          summary("s.review-mine", "in-review", "in-review", ME),
          summary("s.changes", "draft", "draft", ME, { changesRequested: true, currentVersion: 2 }),
          summary("s.generated", "ai-generated-draft", "draft", ME, { currentOrigin: "generated" }),
          summary("s.draft", "draft", "draft", ME),
          summary("s.others-draft", "draft", "draft", OTHER),
          summary("s.approved", "approved", "approved", ME),
        ]),
    });
    renderApp(client, "/projects/stock/work");
    const keys = async (name: string) => within(await screen.findByRole("table", { name })).getAllByRole("link").map((a) => a.textContent);
    expect(await keys("Waiting for my review")).toEqual(["Title of s.review-other"]);   // not the one I wrote (four-eyes)
    expect(await keys("Changes requested")).toEqual(["Title of s.changes"]);
    expect(await keys("AI-generated drafts to check")).toEqual(["Title of s.generated"]);
    expect(await keys("My drafts")).toEqual(["Title of s.draft"]);
    expect(screen.getAllByText("AI-generated draft").length).toBeGreaterThan(0);
  });

  it("offers the tests waiting for approval on the Tests page only where a second person approves", async () => {
    const answer = (fourEyes: boolean) => fakeApi({
      "GET /api/v1/me": me(["project.read", "servers.read", "scenarios.read", "scenarios.edit"]), [`GET ${base}`]: () => Response.json([]), "GET /bff/installation": () => Response.json({ fourEyes }),
      "GET /api/v1/projects/stock": () => Response.json({ key: "stock", name: "Stock", teamKey: "t", dataClassification: "internal", status: "active", environments: [{ key: "dev", isProductionLike: false }], etag: '"p"' }),
      "GET /api/v1/projects/stock/servers": () => Response.json([{ key: "inventory", name: "Inventory", status: "active", environments: [{ environment: "dev" }], etag: '"s"' }]),
    }).client;
    const alone = renderApp(answer(false), "/projects/stock/tests");
    expect(await screen.findByRole("link", { name: "Which tools have no test?" })).toHaveAttribute("href", "/projects/stock/coverage?server=inventory");
    expect(screen.queryByRole("link", { name: "Waiting for approval" })).not.toBeInTheDocument();
    alone.unmount();
    renderApp(answer(true), "/projects/stock/tests");
    expect(await screen.findByRole("link", { name: "Waiting for approval" })).toHaveAttribute("href", "/projects/stock/work");
  });

  it("hides the review queue from people who cannot approve", async () => {
    const { client } = fakeApi({ "GET /api/v1/me": me(["scenarios.read", "scenarios.edit"]), [`GET ${base}`]: () => Response.json([summary("s.draft", "draft", "draft", OTHER)]) });
    renderApp(client, "/projects/stock/work");
    // Another person's draft is not waiting for me; nothing waiting is said once, not in four empty boxes.
    expect(await screen.findByText("Nothing is waiting for you")).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "Waiting for my review" })).not.toBeInTheDocument();
  });

  it("says first what a test does and what decides its result", async () => {
    const assistant = content(18, false);
    (assistant.spec.assertions as Record<string, unknown>[]).push({ id: "never", type: "tool-not-called", tool: "adjust_stock", confirmed: false });
    const { client } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read"]),
      [`GET ${base}/inventory.lookup`]: () => Response.json(scenario("ai-generated-draft", null, [{ number: 1, state: "draft" }])),
      [`GET ${base}/inventory.lookup/versions/1`]: () => Response.json(version(1, "draft", assistant, hashA, { origin: "generated" })),
    });
    const first = renderApp(client, "/projects/stock/scenarios/inventory.lookup");
    const about = within(await screen.findByRole("region", { name: "What this test does" }));
    expect(about.getByText(/An assistant test: it checks whether an AI model uses the server's tools the right way/)).toBeInTheDocument();
    expect(about.getAllByRole("listitem").map((li) => li.textContent)).toEqual([
      "The model is given the request below, as a user would write it.",
      "The model is expected to choose: get_stock.",          // a tool it must not call is not among the expected ones
      "The model must not call: adjust_stock.",
      "Then each of the 3 expectation(s) below is checked.",
    ]);
    // Nothing decides yet: the only blocking expectation is unconfirmed, the other one only informs.
    expect(about.getByText(/No expectation decides the result yet/)).toBeInTheDocument();
    expect(about.getByText(/2 were written by the AI and count only after a person confirms them\./)).toBeInTheDocument();
    expect(about.getByText(/1 only inform and do not change the result\./)).toBeInTheDocument();
    // A criterion says how many expectations check it; which ones is one hover away.
    expect(screen.getByText(/checked by 1 expectation\(s\) below/)).toHaveAttribute("title", "sku");
    expect(screen.getByText("advisory").closest("[title]")).toHaveAttribute("title", expect.stringMatching(/does not change whether the test passes/));
    first.unmount();

    // A tool test: no model; the tool it calls is named, and its confirmed expectations decide.
    const direct = {
      metadata: { key: "inventory.lookup", title: "Reads the stock", category: "functional", type: "positive" },
      spec: { steps: [{ id: "read", call: "get_stock", arguments: { sku: "AB-1234" }, assertions: [{ id: "ok", type: "execution-succeeded" }, { id: "qty", type: "result-contains", path: "$.items[0].quantity", expected: 18 }] }],
        assertions: [{ id: "never", type: "tool-not-called", tool: "adjust_stock" }] },
    };
    const tool = fakeApi({
      "GET /api/v1/me": me(["scenarios.read"]),
      [`GET ${base}/inventory.lookup`]: () => Response.json(scenario("approved", 1, [{ number: 1, state: "approved" }])),
      [`GET ${base}/inventory.lookup/versions/1`]: () => Response.json(version(1, "approved", direct, hashA)),
    });
    renderApp(tool.client, "/projects/stock/scenarios/inventory.lookup");
    const aboutTool = within(await screen.findByRole("region", { name: "What this test does" }));
    expect(aboutTool.getByText(/A tool test: no AI model is involved/)).toBeInTheDocument();
    expect(aboutTool.getByText("Called directly, with the values below: get_stock.")).toBeInTheDocument();
    expect(aboutTool.queryByText(/The model is/)).not.toBeInTheDocument();
    expect(aboutTool.getByText(/3 expectation\(s\) decide the result: the test passes when all of them hold and fails when one does not\./)).toBeInTheDocument();
    expect(aboutTool.queryByText(/count only after a person confirms/)).not.toBeInTheDocument();
    expect(screen.getByText(/items\[0\]\.quantity/)).toBeInTheDocument();
    expect(screen.queryByText(/\$\.items/)).not.toBeInTheDocument();
  });

  it("shows a version in plain words, flags unconfirmed expectations and submits the draft with its ETag", async () => {
    let confirmed = false;
    const { client, requests } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read", "scenarios.edit", "scenarios.submit"]),
      [`GET ${base}/inventory.lookup`]: () => Response.json(scenario("ai-generated-draft", null, [{ number: 1, state: "draft" }])),
      [`GET ${base}/inventory.lookup/versions/1`]: () => Response.json(version(1, "draft", content(18, confirmed), hashA, { origin: "generated" })),
      [`POST ${base}/inventory.lookup/draft/submit`]: () =>
        Response.json({ type: "urn:mcp-sentinel:problem:not-submittable", title: "not-submittable", status: 400, detail: "The scenario's server is archived." }, { status: 400 }),
    });
    const first = renderApp(client, "/projects/stock/scenarios/inventory.lookup");
    const expectations = await screen.findByRole("list", { name: "Expected behaviour" });
    expect(within(expectations).getByText(/get_stock is called with sku = AB-1234\./)).toBeInTheDocument();
    expect(within(expectations).getByText(/The answer mentions 18\./)).toBeInTheDocument();
    expect(within(expectations).getByText("Not confirmed yet")).toBeInTheDocument();
    expect(screen.getByText("How many units of AB-1234 are in IST?")).toBeInTheDocument();
    expect(screen.getByText(/checked by a person \(manual\)/)).toBeInTheDocument();

    // The page says what "Submit for review" means, and why it is not possible yet: nothing is sent to be refused.
    expect(screen.getByText(/sends it to a second person, who checks and approves it/)).toBeInTheDocument();
    expect(screen.getByText(/It cannot be sent yet: 1 expectation\(s\) written by the AI are not confirmed/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Submit for review" })).toBeDisabled();
    expect(screen.getByText("Showing v1 (draft)")).toBeInTheDocument();
    expect(requests.filter((r) => r.method === "POST")).toHaveLength(0);
    first.unmount();

    // Confirmed: the draft is sent with its ETag; what the platform still refuses is said in words.
    confirmed = true;
    renderApp(client, "/projects/stock/scenarios/inventory.lookup");
    await screen.findByRole("list", { name: "Expected behaviour" });
    expect(screen.queryByText(/It cannot be sent yet/)).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Submit for review" }));
    expect(await screen.findByText(/This test cannot be sent for review yet/)).toBeInTheDocument();
    expect(screen.getByText(/The scenario's server is archived/)).toBeInTheDocument();
    const submit = requests.find((r) => r.method === "POST")!;
    expect(submit.headers.get("If-Match")).toBe('"etag-1"');
    expect(submit.headers.get("X-XSRF-TOKEN")).toBe("af-1");
  });

  it("lets the author confirm generated expectations one by one or all at once by saving the draft", async () => {
    const two = content(18, false);
    (two.spec.assertions[1] as Record<string, unknown>).confirmed = false;
    const saved: { ifMatch: string | null; body: { content: string } }[] = [];
    const { client } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read", "scenarios.edit", "scenarios.submit", "scenarios.approve"]),   // may approve, and still not their own test here
      [`GET ${base}/inventory.lookup`]: () => Response.json(scenario("ai-generated-draft", null, [{ number: 1, state: "draft" }])),
      [`GET ${base}/inventory.lookup/versions/1`]: () => Response.json(version(1, "draft", two, hashA, { origin: "generated" })),
      [`PUT ${base}/inventory.lookup/draft`]: async (r) => {
        saved.push({ ifMatch: r.headers.get("If-Match"), body: await r.json() });
        return Response.json(version(1, "draft", two, hashA, { origin: "generated" }));
      },
    });
    renderApp(client, "/projects/stock/scenarios/inventory.lookup");
    expect(await screen.findByText(/2 expectation\(s\) written by the AI are not confirmed yet/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Approve" })).not.toBeInTheDocument();   // a second person is required here: no approving in one step

    await userEvent.click(screen.getByRole("button", { name: "Confirm sku" }));
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]!.ifMatch).toBe('"etag-1"');
    const one = JSON.parse(saved[0]!.body.content).spec.assertions;
    expect(one.map((a: { confirmed?: boolean }) => a.confirmed)).toEqual([true, false]);

    await userEvent.click(await screen.findByRole("button", { name: "Confirm all" }));
    await waitFor(() => expect(saved).toHaveLength(2));
    const all = JSON.parse(saved[1]!.body.content).spec.assertions;
    expect(all.map((a: { confirmed?: boolean }) => a.confirmed)).toEqual([true, true]);
    expect(JSON.parse(saved[1]!.body.content).metadata).toEqual(two.metadata);
  });

  it("does not offer confirming to someone who cannot edit the scenario", async () => {
    const { client } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read"]),
      [`GET ${base}/inventory.lookup`]: () => Response.json(scenario("ai-generated-draft", null, [{ number: 1, state: "draft" }])),
      [`GET ${base}/inventory.lookup/versions/1`]: () => Response.json(version(1, "draft", content(18, false), hashA, { origin: "generated" })),
    });
    renderApp(client, "/projects/stock/scenarios/inventory.lookup");
    expect(await screen.findByText("Not confirmed yet")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Confirm all" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /^Confirm / })).not.toBeInTheDocument();
  });

  it("tells the author before they try that someone else decides, and says the two-person rule in plain words when the Api refuses", async () => {
    const mine = version(2, "in-review", content(20, true), hashB, { createdBy: user(ME, "Ayşe Yılmaz") });
    const { client } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read", "scenarios.approve"]),
      [`GET ${base}/inventory.lookup`]: () => Response.json(scenario("approved-newer-draft", 1, [{ number: 2, state: "in-review" }, { number: 1, state: "approved" }])),
      [`GET ${base}/inventory.lookup/versions/1`]: () => Response.json(version(1, "approved", content(18, true), hashA)),
      [`GET ${base}/inventory.lookup/versions/2`]: () => Response.json(mine),
      [`POST ${base}/inventory.lookup/versions/2/approve`]: () => Response.json({ type: "urn:mcp-sentinel:problem:four-eyes", title: "four-eyes", status: 409,
        detail: "Four-eyes rule: the author or last editor of a version cannot approve or reject it." }, { status: 409 }),
    });
    renderApp(client, "/projects/stock/scenarios/inventory.lookup/versions/2/review");
    expect(await screen.findByText(/You wrote this version or edited it last \(confirming its expectations counts as editing\)/)).toBeInTheDocument();
    for (const box of screen.getAllByRole("checkbox")) await userEvent.click(box);
    await userEvent.click(screen.getByRole("button", { name: "Approve" }));
    expect(await screen.findByText(/Two people are needed: whoever wrote this version or edited it last/)).toBeInTheDocument();
    expect(screen.queryByText(/Four-eyes rule: the author/)).not.toBeInTheDocument();   // the Api's English sentence only repeated the explanation
  });

  it("approves in one step where one person writes and approves: confirms what is unconfirmed, submits, approves", async () => {
    // "The AI writes the test cases; I look once and approve". The one-machine installation
    // switches the second person off; the page then has one "Approve" beside the expectations instead of three stops.
    const draft = content(18, false);
    const calls: string[] = [];
    let approval: { contentHash: string; justification: string } | null = null;
    let saved: { spec: { assertions: { confirmed?: boolean }[] } } | null = null;
    let current = version(1, "draft", draft, hashA, { origin: "generated", createdBy: user(ME, "Ayşe Yılmaz"), lastEditedBy: user(ME, "Ayşe Yılmaz") });
    const { client } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read", "scenarios.edit", "scenarios.submit", "scenarios.approve"]),
      "GET /bff/installation": () => Response.json({ exampleServerUrl: null, fourEyes: false }),
      [`GET ${base}/inventory.lookup`]: () => Response.json(scenario("ai-generated-draft", null, [{ number: 1, state: current.state }])),
      [`GET ${base}/inventory.lookup/versions/1`]: () => Response.json(current),
      [`PUT ${base}/inventory.lookup/draft`]: async (r) => {
        calls.push(`save ${r.headers.get("If-Match")}`);
        saved = JSON.parse(((await r.json()) as { content: string }).content);
        current = { ...current, content: saved as never, contentHash: hashB, etag: '"etag-saved"' };
        return Response.json(current);
      },
      [`POST ${base}/inventory.lookup/draft/submit`]: (r) => {
        calls.push(`submit ${r.headers.get("If-Match")}`);
        current = { ...current, state: "in-review", etag: '"etag-submitted"' };
        return Response.json(current);
      },
      [`POST ${base}/inventory.lookup/versions/1/approve`]: async (r) => {
        calls.push("approve");
        approval = (await r.json()) as { contentHash: string; justification: string };
        current = { ...current, state: "approved" };
        return Response.json(current);
      },
    });
    renderApp(client, "/projects/stock/scenarios/inventory.lookup");
    expect(await screen.findByText(/Read the 1 expectation\(s\) of this draft\. If they are right, press “Approve”/)).toBeInTheDocument();
    expect(screen.getByText(/This test is a draft\. Read it; if it is right, press “Approve”\. You can also send it to a colleague/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Confirm all" })).not.toBeInTheDocument();          // one button, not two with nearly the same name
    expect(screen.getByRole("button", { name: "Confirm sku" })).toBeInTheDocument();                // one by one stays possible
    expect(screen.getByRole("button", { name: "Submit for review" })).toBeInTheDocument();          // a second reader stays possible, for whoever wants one

    await userEvent.click(screen.getAllByRole("button", { name: "Approve" })[0]!);
    await waitFor(() => expect(calls).toEqual(['save "etag-1"', 'submit "etag-saved"', "approve"]));   // each step with what the step before returned
    expect(saved!.spec.assertions.map((a) => a.confirmed)).toEqual([true, undefined]);
    expect(approval!.contentHash).toBe(hashB);                                                      // what was approved is what was saved
    expect(approval!.justification).toMatch(/in one step by the person who wrote or last edited it/);   // the audit log says how
  });

  it("lets the author approve without the checklist where no second person is required", async () => {
    const mine = version(2, "in-review", content(20, true), hashB, { createdBy: user(ME, "Ayşe Yılmaz"), lastEditedBy: user(ME, "Ayşe Yılmaz") });
    const decisions: { contentHash: string; justification: string }[] = [];
    const { client } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read", "scenarios.approve"]),
      "GET /bff/installation": () => Response.json({ exampleServerUrl: null, fourEyes: false }),
      [`GET ${base}/inventory.lookup`]: () => Response.json(scenario("approved-newer-draft", 1, [{ number: 2, state: "in-review" }, { number: 1, state: "approved" }])),
      [`GET ${base}/inventory.lookup/versions/1`]: () => Response.json(version(1, "approved", content(18, true), hashA)),
      [`GET ${base}/inventory.lookup/versions/2`]: () => Response.json(mine),
      [`POST ${base}/inventory.lookup/versions/2/approve`]: async (r) => {
        decisions.push((await r.json()) as { contentHash: string; justification: string });
        return Response.json({ ...mine, state: "approved" });
      },
    });
    renderApp(client, "/projects/stock/scenarios/inventory.lookup/versions/2/review");
    expect(await screen.findByRole("heading", { name: "Review checklist (optional here)" })).toBeInTheDocument();
    expect(screen.queryByText(/You wrote this version or edited it last/)).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Approve" }));
    await waitFor(() => expect(decisions).toHaveLength(1));
    expect(decisions[0]).toEqual({ contentHash: hashB, justification: "Approved without the checklist (no second person is required on this installation)." });
  });

  it("reviews against the approved version: the checklist gates approval, which binds to the content hash", async () => {
    const decisions: unknown[] = [];
    const { client } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read", "scenarios.approve"]),
      [`GET ${base}/inventory.lookup`]: () => Response.json(scenario("approved-newer-draft", 1, [{ number: 2, state: "in-review" }, { number: 1, state: "approved" }])),
      [`GET ${base}/inventory.lookup/versions/1`]: () => Response.json(version(1, "approved", content(18, true), hashA)),
      [`GET ${base}/inventory.lookup/versions/2`]: () => Response.json(version(2, "in-review", content(20, true), hashB)),
      [`POST ${base}/inventory.lookup/versions/2/approve`]: async (r) => {
        decisions.push(await r.json());
        return Response.json(version(2, "approved", content(20, true), hashB));
      },
      [`POST ${base}/inventory.lookup/versions/2/reviews`]: async (r) => {
        decisions.push(await r.json());
        return Response.json(version(3, "draft", content(20, true), hashB));
      },
    });
    renderApp(client, "/projects/stock/scenarios/inventory.lookup/versions/2/review");
    const diff = await screen.findByLabelText("Changes against approved v1");
    expect(within(diff).getByText(/^- .*"expected": "18"/)).toBeInTheDocument();
    expect(within(diff).getByText(/^\+ .*"expected": "20"/)).toBeInTheDocument();
    expect(screen.getByText(`Your decision binds to content hash ${hashB}.`)).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "Request changes" }));
    expect(screen.getByText("A comment is required to reject or request changes.")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Approve" }));
    expect(screen.getByText("Confirm every checklist item to approve.")).toBeInTheDocument();
    expect(decisions).toHaveLength(0);

    for (const box of screen.getAllByRole("checkbox")) await userEvent.click(box);
    await userEvent.type(screen.getByRole("textbox", { name: "Comment" }), "Matches REQ-142.");
    await userEvent.click(screen.getByRole("button", { name: "Approve" }));
    await screen.findByText(/Decision recorded\./);
    expect(decisions[0]).toEqual({ contentHash: hashB, justification: "Matches REQ-142.\nChecklist confirmed: behaviour, criteria, personalData, sideEffects, values." });
  });

  it("asks before rejecting, and rejects bound to the content hash with the comment as the reason", async () => {
    const decisions: unknown[] = [];
    const { client } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read", "scenarios.approve"]),
      [`GET ${base}/inventory.lookup`]: () => Response.json(scenario("in-review", null, [{ number: 1, state: "in-review" }])),
      [`GET ${base}/inventory.lookup/versions/1`]: () => Response.json(version(1, "in-review", content(18, true), hashA)),
      [`POST ${base}/inventory.lookup/versions/1/reject`]: async (r) => {
        decisions.push(await r.json());
        return Response.json(version(1, "rejected", content(18, true), hashA));
      },
    });
    renderApp(client, "/projects/stock/scenarios/inventory.lookup/versions/1/review");
    await userEvent.click(await screen.findByRole("button", { name: "Reject" }, { timeout: 5000 }));
    expect(screen.getByText("A comment is required to reject or request changes.")).toBeInTheDocument();
    expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument();

    await userEvent.type(screen.getByRole("textbox", { name: "Comment" }), "Wrong SKU.");
    await userEvent.click(screen.getByRole("button", { name: "Reject" }));
    const dialog = await screen.findByRole("alertdialog", { name: "Reject v1?" }, { timeout: 5000 });
    await userEvent.click(within(dialog).getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument(), { timeout: 5000 });
    expect(decisions).toHaveLength(0);

    await userEvent.click(screen.getByRole("button", { name: "Reject" }));
    await userEvent.click(within(await screen.findByRole("alertdialog", {}, { timeout: 5000 })).getByRole("button", { name: "Reject" }));
    await screen.findByText(/Decision recorded\./, {}, { timeout: 5000 });
    expect(decisions).toEqual([{ contentHash: hashA, justification: "Wrong SKU." }]);
  });

  it("speaks Turkish", async () => {
    const { client } = fakeApi({
      "GET /api/v1/me": me(["scenarios.read"]),
      [`GET ${base}/inventory.lookup`]: () => Response.json(scenario("approved", 1, [{ number: 1, state: "approved" }])),
      [`GET ${base}/inventory.lookup/versions/1`]: () => Response.json(version(1, "approved", content(18, true), hashA)),
    });
    renderApp(client, "/projects/stock/scenarios/inventory.lookup", "tr");
    expect(await screen.findByText(/get_stock çağrısında sku = AB-1234 olur\./)).toBeInTheDocument();
    expect(screen.getAllByText("Onaylı").length).toBeGreaterThan(0);
    await waitFor(() => expect(screen.getByRole("heading", { name: "Kabul kriterleri" })).toBeInTheDocument());
  });
});

describe("scenario content helpers", () => {
  const t = (key: keyof typeof en, values?: Record<string, string | number>) => en[key].replace(/\{(\w+)\}/g, (_, n: string) => String(values?.[n]));

  it("diffs lines and describes unknown assertion types by their fields", () => {
    expect(diffLines("a\nb\nc", "a\nx\nc")).toEqual([{ op: " ", text: "a" }, { op: "-", text: "b" }, { op: "+", text: "x" }, { op: " ", text: "c" }]);
    expect(describeAssertion({ id: "s", type: "sequence", severity: "blocking", confirmed: undefined, step: undefined, raw: { id: "s", type: "sequence", mode: "ordered", calls: ["a", "b"] } }, t))
      .toBe('sequence {"mode":"ordered","calls":["a","b"]}');
  });
});
