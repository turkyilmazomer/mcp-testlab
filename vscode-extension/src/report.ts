import type { DiscoverResult } from "./protocol";

/** Text into HTML: everything a server, a model or a report says is text, never markup (SECURITY T11). */
export function escapeHtml(text: string): string {
  return text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;").replace(/'/g, "&#39;");
}

/** The webview's page: no scripts at all (CSP default-src 'none'), only inline styles from the extension. */
export function page(title: string, bodyHtml: string, cspSource: string): string {
  return `<!doctype html><html lang="en"><head><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src ${cspSource} 'unsafe-inline'; img-src ${cspSource};">
<title>${escapeHtml(title)}</title>
<style>body{font-family:var(--vscode-font-family);color:var(--vscode-foreground);padding:0 1rem}
pre{white-space:pre-wrap;overflow-wrap:anywhere;background:var(--vscode-textCodeBlock-background);padding:.5rem}
table{border-collapse:collapse}td,th{border:1px solid var(--vscode-panel-border);padding:.2rem .4rem;text-align:left}</style>
</head><body>${bodyHtml}</body></html>`;
}

/** The CLI's own output of a run or command, as text. */
/** What the CLI's exit code means, in the words of `sentinel --help` (the same meaning for local and central runs). */
export function verdictOf(exitCode: number): string {
  switch (exitCode) {
    case 0: return "passed";
    case 1: return "failed";
    case 2: return "could not be evaluated";
    case 3: return "invalid input";
    case 4: return "sign-in or permission problem";
    case 5: return "the platform is unreachable";
    case 130: return "cancelled";
    default: return `exit code ${exitCode}`;
  }
}

/**
 * The environment of a platform command. The token kept by VS Code is passed when there is one; without it nothing is
 * passed, and the CLI uses the sign-in that `sentinel login` stored on this machine — one sign-in for terminal and editor.
 */
export function platformEnvironment(token: string | undefined, url: string | undefined): Record<string, string> {
  const env: Record<string, string> = {};
  if (token) env["SENTINEL_TOKEN"] = token;
  if (url) env["SENTINEL_URL"] = url;
  return env;
}

/** After a sign-in problem with no token from VS Code: the two ways to sign in, added to what the CLI said. */
export function withSignInHint(exitCode: number, hadToken: boolean, stderr: string): string {
  if (exitCode !== 4 || hadToken) return stderr;
  return `${stderr.trimEnd()}\nIn VS Code: run "MCP TestLab: Set Platform Token", or sign in once in a terminal with: sentinel login\n`;
}

export function outputPage(title: string, exitCode: number, stdout: string, stderr: string, cspSource: string): string {
  const verdict = verdictOf(exitCode);
  return page(title, `<h1>${escapeHtml(title)}</h1><p>Result: <strong>${escapeHtml(verdict)}</strong></p>
<pre>${escapeHtml(stdout)}</pre>${stderr ? `<h2>Errors</h2><pre>${escapeHtml(stderr)}</pre>` : ""}`, cspSource);
}

export function discoveryPage(result: DiscoverResult, cspSource: string): string {
  const rows = result.tools.map((t) =>
    `<tr><td><code>${escapeHtml(t.name)}</code></td><td>${escapeHtml(t.description ?? "")}</td><td>${t.readOnly ? "read-only" : t.destructive ? "destructive" : ""}</td></tr>`).join("");
  const findings = result.findings.map((f) => `<li>${escapeHtml(f.severity)} ${escapeHtml(f.code)}: ${escapeHtml(f.message)}</li>`).join("");
  return page(`${result.server}/${result.environment}`, `<h1>${escapeHtml(result.server)} / ${escapeHtml(result.environment)}</h1>
${result.error ? `<p><strong>${escapeHtml(result.error)}</strong></p>` : ""}
<p>Catalog ${escapeHtml(result.catalogHash ?? "—")} · ${result.tools.length} tool(s)</p>
<table><tr><th>Tool</th><th>Description</th><th>Hints</th></tr>${rows}</table>
${findings ? `<h2>Conformance and lint</h2><ul>${findings}</ul>` : ""}`, cspSource);
}
