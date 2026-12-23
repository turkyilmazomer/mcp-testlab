import { describe, expect, it } from "vitest";
import { discoveryPage, outputPage, platformEnvironment, verdictOf, withSignInHint } from "../src/report";

describe("webview pages", () => {
  const hostile = '<img src=x onerror="alert(1)"><script>alert(2)</script>';

  it("render everything a server or the CLI says as text, under a CSP without scripts", () => {
    const html = outputPage(`Run ${hostile}`, 1, `failed ${hostile}`, hostile, "vscode-resource:");
    expect(html).not.toContain("<script>");
    expect(html).not.toContain("<img");
    expect(html).toContain("&lt;img src=x onerror=&quot;alert(1)&quot;&gt;");
    expect(html).toContain("default-src 'none'");
    expect(html).toContain("<strong>failed</strong>");
  });

  it("names the result as the CLI's own help does, for every exit code", () => {
    expect([0, 1, 2, 3, 4, 5, 130, 77].map(verdictOf)).toEqual(["passed", "failed", "could not be evaluated", "invalid input",
      "sign-in or permission problem", "the platform is unreachable", "cancelled", "exit code 77"]);
    expect(outputPage("Sync status", 4, "", "No token", "vscode-resource:")).toContain("<strong>sign-in or permission problem</strong>");
  });

  it("passes VS Code's token when there is one and otherwise leaves the sign-in to the CLI", () => {
    expect(platformEnvironment("sntp_x", "https://sentinel.example.internal")).toEqual({ SENTINEL_TOKEN: "sntp_x", SENTINEL_URL: "https://sentinel.example.internal" });
    // No token in VS Code: no SENTINEL_TOKEN at all (an empty one would hide the CLI's stored sign-in).
    expect(platformEnvironment(undefined, undefined)).toEqual({});
    expect(platformEnvironment("", "https://sentinel.example.internal")).toEqual({ SENTINEL_URL: "https://sentinel.example.internal" });
    // A sign-in problem without a token from VS Code: both ways to sign in are named; otherwise the CLI's words stand.
    expect(withSignInHint(4, false, "No token: set SENTINEL_TOKEN\n")).toBe('No token: set SENTINEL_TOKEN\nIn VS Code: run "MCP TestLab: Set Platform Token", or sign in once in a terminal with: sentinel login\n');
    expect(withSignInHint(4, true, "refused")).toBe("refused");
    expect(withSignInHint(1, false, "failed")).toBe("failed");
  });

  it("shows a discovery's tools, hints and findings", () => {
    const html = discoveryPage({
      server: "inventory", environment: "test", catalogHash: "sha256:ab", error: null,
      tools: [{ name: "get_stock", description: hostile, readOnly: true }],
      findings: [{ severity: "warning", code: "TOOL-LINT-003", message: "Description is short." }],
    }, "vscode-resource:");
    expect(html).toContain("<code>get_stock</code>");
    expect(html).toContain("read-only");
    expect(html).toContain("TOOL-LINT-003: Description is short.");
    expect(html).not.toContain("<script>");
  });
});
