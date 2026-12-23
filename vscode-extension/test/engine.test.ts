import * as fs from "node:fs";
import * as os from "node:os";
import * as path from "node:path";
import { afterAll, beforeAll, describe, expect, it } from "vitest";
import { SentinelClient } from "../src/client";
import type { DiscoverResult, ExecuteResult, ValidateResult } from "../src/protocol";

// The extension against the real engine (ADR-013): `dotnet sentinel.dll serve --stdio` as the extension starts it.
// Needs the CLI built (dotnet build); the CI builds the solution before the TypeScript tests run only when SENTINEL_CLI_DLL
// points at it, otherwise the Debug build next to the sources is used when present.
const bin = process.env["SENTINEL_CLI_BIN"];   // a self-contained binary, as bundled in a VSIX
const dll = process.env["SENTINEL_CLI_DLL"] ?? path.resolve(__dirname, "../../src/hosts/McpSentinel.Cli/bin/Debug/net10.0/sentinel.dll");
const available = bin ? fs.existsSync(bin) : fs.existsSync(dll);
// The CI step after the .NET build sets SENTINEL_REQUIRE_ENGINE=1: there a missing CLI is a failure, never a skip.
if (process.env["SENTINEL_REQUIRE_ENGINE"] === "1" && !available) throw new Error(`The CLI was not found (${bin ?? dll}).`);

const project = `apiVersion: sentinel/v1
kind: Project
metadata: { project: stock }
servers:
  - key: inventory
    environments:
      test: { transport: streamable-http, url: "http://127.0.0.1:9/mcp" }
defaults: { environment: test }
`;

const scenario = `apiVersion: sentinel/v1
kind: Scenario
metadata: { key: inventory.read, title: Read stock, category: functional, type: functional }
spec:
  server: inventory
  steps:
    - id: read
      call: get_stock
      arguments: { sku: AB-1234 }
      assertions: [{ id: ok, type: execution-succeeded }]
`;

describe.skipIf(!available)("the extension's engine client against sentinel serve --stdio", () => {
  let dir: string;
  let client: SentinelClient;

  beforeAll(async () => {
    dir = fs.mkdtempSync(path.join(os.tmpdir(), "sentinel-vscode-"));
    fs.writeFileSync(path.join(dir, "sentinel.yaml"), project);
    fs.mkdirSync(path.join(dir, "scenarios"));
    fs.writeFileSync(path.join(dir, "scenarios", "read.yaml"), scenario);
    client = bin
      ? SentinelClient.start(bin, [], dir, { ...process.env, DOTNET_CLI_TELEMETRY_OPTOUT: "1" })
      : SentinelClient.start("dotnet", [dll], dir, { ...process.env, DOTNET_CLI_TELEMETRY_OPTOUT: "1" });
  });

  afterAll(async () => {
    await client?.dispose();
    fs.rmSync(dir, { recursive: true, force: true });
  });

  it("negotiates the protocol version", async () => {
    const info = await client.initialize("vitest");
    expect(info.protocolVersion).toBe("1");
    expect(info.methods).toEqual(expect.arrayContaining(["document/validate", "project/describe", "server/discover", "cli/execute", "schemas/get", "shutdown"]));
  });

  it("validates a document with the engine's loader: positions for editors", async () => {
    expect(await client.request<ValidateResult>("document/validate", { text: scenario, path: "read.yaml" })).toEqual({ kind: "Scenario", issues: [] });
    const broken = await client.request<ValidateResult>("document/validate", { text: scenario.replace("type: execution-succeeded", "type: no-such-assertion"), path: "read.yaml" });
    expect(broken.kind).toBe("Scenario");
    expect(broken.issues.length).toBeGreaterThan(0);
    expect(broken.issues[0]).toMatchObject({ severity: "error", line: expect.any(Number) });
    expect(await client.request<ValidateResult>("document/validate", { text: "not: [yaml", path: "x.yaml" })).toMatchObject({ issues: [expect.objectContaining({ severity: "error" })] });
  });

  it("describes the project and serves the published schemas", async () => {
    expect(await client.request("project/describe", { projectFile: path.join(dir, "sentinel.yaml") }))
      .toEqual({ project: "stock", servers: [{ key: "inventory", environments: ["test"] }] });
    const schema = JSON.parse(await client.request<string>("schemas/get", { kind: "Scenario" }));
    expect(schema.$schema).toContain("2020-12");
  });

  it("runs CLI commands exactly as the CLI does, output captured — stdout stays the protocol's", async () => {
    const ok = await client.request<ExecuteResult>("cli/execute", { args: ["validate", path.join(dir, "scenarios")] });
    expect(ok.exitCode).toBe(0);
    const bad = await client.request<ExecuteResult>("cli/execute", { args: ["validate", path.join(dir, "missing")] });
    expect(bad.exitCode).toBe(3);
    // Environment for one command only (the token goes to platform commands, never into the engine's own environment).
    const remote = await client.request<ExecuteResult>("cli/execute", {
      args: ["run", path.join(dir, "scenarios"), "--project", path.join(dir, "sentinel.yaml"), "--remote"], env: { SENTINEL_URL: "http://sentinel.example.internal" },
    });
    expect(remote.exitCode).toBe(3);
    expect(remote.stderr).toContain("Refusing to send a token over http");
  });

  it("uses the sign-in of `sentinel login` when the editor passes no token", async () => {
    const platform = "https://127.0.0.1:9";
    const logins = path.join(dir, "platform-credentials.json");
    // Nobody signed in: said as a sign-in problem (4), with the way out, and nothing is asked of the editor.
    const none = await client.request<ExecuteResult>("cli/execute", { args: ["whoami", "--platform", platform], env: { SENTINEL_PLATFORM_CREDENTIALS: logins } });
    expect(none.exitCode).toBe(4);
    expect(none.stderr).toContain("Code: NOT_SIGNED_IN");
    expect(none.stderr).toContain("sentinel login");
    // Signed in from a terminal: the command run for the editor finds that sign-in and goes to the platform with it
    // (nothing listens on that port, so "unreachable" shows that it went).
    fs.writeFileSync(logins, JSON.stringify({ [platform]: { platform, token: "sntp_from-the-terminal", user: "Alice", savedUtc: "2026-12-20T00:00:00+00:00" } }), { mode: 0o600 });
    const stored = await client.request<ExecuteResult>("cli/execute", { args: ["whoami", "--platform", platform], env: { SENTINEL_PLATFORM_CREDENTIALS: logins } });
    expect(stored.exitCode).toBe(5);
    expect(stored.stdout + stored.stderr).not.toContain("sntp_from-the-terminal");
  });

  it("reports a discovery the server refused as a result with the reason, not a protocol error", async () => {
    const result = await client.request<DiscoverResult>("server/discover", { projectFile: path.join(dir, "sentinel.yaml"), server: "inventory", environment: "test" });
    expect(result.tools).toEqual([]);
    expect(result.error).toBeTruthy();
  });

  it("reports a discovery the CLI refused before connecting (unknown server) as a result with the CLI's reason", async () => {
    const result = await client.request<DiscoverResult>("server/discover", { projectFile: path.join(dir, "sentinel.yaml"), server: "nope", environment: "test" });
    expect(result.tools).toEqual([]);
    expect(result.error).toMatch(/nope/);
  });

  it("answers unknown methods with a JSON-RPC error and keeps serving", async () => {
    await expect(client.request("no/such")).rejects.toMatchObject({ code: -32601 });
    expect((await client.request<ValidateResult>("document/validate", { text: project, path: "sentinel.yaml" })).kind).toBe("Project");
  });
});
