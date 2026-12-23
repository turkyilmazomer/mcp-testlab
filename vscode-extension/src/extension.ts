import * as fs from "node:fs";
import * as path from "node:path";
import * as vscode from "vscode";
import { SentinelClient } from "./client";
import type { DiscoverResult, ExecuteResult, Issue, ToolSummary, ValidateResult } from "./protocol";
import { discoveryPage, outputPage, platformEnvironment, withSignInHint } from "./report";

// UI only (ADR-013): every check, run and sync is the CLI's, through `sentinel serve --stdio`; this file decides nothing.

const TOKEN_KEY = "mcp-sentinel.platformToken";
let client: SentinelClient | undefined;
let starting: Promise<SentinelClient> | undefined;

export function activate(context: vscode.ExtensionContext): void {
  const diagnostics = vscode.languages.createDiagnosticCollection("mcp-sentinel");
  const output = vscode.window.createOutputChannel("MCP TestLab");
  const tools = new ToolsTree();
  context.subscriptions.push(diagnostics, output, vscode.window.registerTreeDataProvider("mcpSentinel.tools", tools));

  const engine = () => (client ? Promise.resolve(client) : (starting ??= startEngine(context, output).finally(() => (starting = undefined))));

  // The bundled CLI on PATH in VS Code's terminals, so `sentinel …` works there without installing anything else.
  const bin = path.join(context.extensionPath, "bin");
  const bundledCli = path.join(bin, process.platform === "win32" ? "sentinel.exe" : "sentinel");
  if (fs.existsSync(bundledCli)) {
    context.environmentVariableCollection.description = "Adds the MCP TestLab CLI (sentinel) to PATH.";
    context.environmentVariableCollection.prepend("PATH", bin + path.delimiter);
  }

  const validate = async (document: vscode.TextDocument) => {
    if (document.languageId !== "yaml" || !/^kind:\s*\w+/m.test(document.getText())) return;
    try {
      const result = await (await engine()).request<ValidateResult>("document/validate", { text: document.getText(), path: document.uri.fsPath });
      diagnostics.set(document.uri, result.issues.map(toDiagnostic));
    } catch (e) {
      output.appendLine(`Validation failed: ${message(e)}`);
    }
  };
  context.subscriptions.push(
    vscode.workspace.onDidSaveTextDocument(validate),
    vscode.workspace.onDidOpenTextDocument(validate),
    vscode.workspace.onDidCloseTextDocument((d) => diagnostics.delete(d.uri)),
    vscode.languages.registerCodeLensProvider({ language: "yaml" }, new ScenarioLenses()),
  );
  vscode.workspace.textDocuments.forEach((d) => void validate(d));

  const command = (id: string, run: (...args: any[]) => Promise<void>) =>
    context.subscriptions.push(vscode.commands.registerCommand(id, async (...args: any[]) => {
      try { await run(...args); } catch (e) { void vscode.window.showErrorMessage(`MCP TestLab: ${message(e)}`); }
    }));

  command("mcpSentinel.validateFile", async () => {
    const document = vscode.window.activeTextEditor?.document;
    if (document) await validate(document);
  });

  command("mcpSentinel.runScenario", async (uri?: vscode.Uri) => {
    const file = uri ?? vscode.window.activeTextEditor?.document.uri;
    if (!file) return;
    await execute(context, engine, `Run ${path.basename(file.fsPath)}`, ["run", file.fsPath, "--project", projectFile()], false);
  });

  command("mcpSentinel.runRemote", async (uri?: vscode.Uri) => {
    const file = uri ?? vscode.window.activeTextEditor?.document.uri;
    if (!file) return;
    await execute(context, engine, `Central run ${path.basename(file.fsPath)}`, ["run", file.fsPath, "--project", projectFile(), "--remote", "--wait"], true);
  });

  command("mcpSentinel.discover", async () => {
    const project = await (await engine()).request<{ servers: { key: string; environments: string[] }[] }>("project/describe", { projectFile: projectFile() });
    const server = await vscode.window.showQuickPick(project.servers.map((s) => s.key), { placeHolder: "MCP server" });
    if (!server) return;
    const environment = await vscode.window.showQuickPick(project.servers.find((s) => s.key === server)!.environments, { placeHolder: "Environment" });
    if (!environment) return;
    const result = await vscode.window.withProgress({ location: vscode.ProgressLocation.Notification, title: `Discovering ${server}/${environment}…` },
      async () => (await engine()).request<DiscoverResult>("server/discover", { projectFile: projectFile(), server, environment }));
    tools.show(result.tools);
    show(`Discovery ${server}/${environment}`, (csp) => discoveryPage(result, csp));
  });

  command("mcpSentinel.syncStatus", () => execute(context, engine, "Sync status", ["sync", "status", "--project", projectFile()], true));
  command("mcpSentinel.syncPull", () => execute(context, engine, "Sync pull", ["sync", "pull", "--project", projectFile()], true));
  command("mcpSentinel.syncPush", () => execute(context, engine, "Sync push", ["sync", "push", "--project", projectFile()], true));
  command("mcpSentinel.datasetPull", async () => {
    const dataset = await vscode.window.showInputBox({ prompt: "Golden dataset to pull (key, key@version or key@label)" });
    if (dataset) await execute(context, engine, `Pull ${dataset}`, ["sync", "pull", "--dataset", dataset, "--project", projectFile()], true);
  });
  command("mcpSentinel.setToken", async () => {
    const token = await vscode.window.showInputBox({ prompt: "Personal access token of the MCP TestLab platform", password: true, ignoreFocusOut: true });
    if (token) { await context.secrets.store(TOKEN_KEY, token.trim()); void vscode.window.showInformationMessage("MCP TestLab: token stored in the OS keychain."); }
  });
  command("mcpSentinel.clearToken", async () => { await context.secrets.delete(TOKEN_KEY); });

  // Delegated OAuth sign-in to an MCP server (ADR-022) in a terminal: the CLI opens the browser and waits for it there.
  command("mcpSentinel.oauthLogin", async () => {
    const url = await vscode.window.showInputBox({
      prompt: "Address of the MCP server to sign in to (its page in the dashboard shows it)", placeHolder: "https://mcp.example.com/mcp", ignoreFocusOut: true,
      validateInput: (v) => (/^https:\/\/\S+$|^http:\/\/(127\.0\.0\.1|localhost)(:\d+)?\/\S*$/.test(v.trim()) ? undefined : "An https:// address"),
    });
    if (!url) return;
    const scopes = await vscode.window.showInputBox({ prompt: "Scopes to request, separated by spaces (empty: the server's default)", ignoreFocusOut: true });
    if (scopes === undefined) return;
    const cli = fs.existsSync(bundledCli) ? `"${bundledCli}"` : "sentinel";
    const scopeArgs = scopes.split(/[\s,]+/).filter(Boolean).map((s) => ` --scope ${s}`).join("");
    const terminal = vscode.window.createTerminal("MCP TestLab sign-in");
    terminal.show();
    terminal.sendText(`${cli} auth login --url ${url.trim()}${scopeArgs} && ${cli} auth export --url ${url.trim()}`);
  });
}

export async function deactivate(): Promise<void> {
  await client?.dispose();
  client = undefined;
}

/** The CLI: the binary bundled in this platform-specific package, else `mcpSentinel.cliPath` (a binary or sentinel.dll). */
async function startEngine(context: vscode.ExtensionContext, output: vscode.OutputChannel): Promise<SentinelClient> {
  const configured = vscode.workspace.getConfiguration("mcpSentinel").get<string>("cliPath")?.trim();
  const bundled = path.join(context.extensionPath, "bin", process.platform === "win32" ? "sentinel.exe" : "sentinel");
  const cli = configured || (fs.existsSync(bundled) ? bundled : "sentinel");
  const [command, args] = cli.endsWith(".dll") ? ["dotnet", [cli]] : [cli, []];
  const folder = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath ?? process.cwd();
  output.appendLine(`Starting ${command} ${args.join(" ")} serve --stdio in ${folder}`);
  const started = SentinelClient.start(command, args, folder, { ...process.env });
  const info = await started.initialize("vscode");
  output.appendLine(`Engine ${info.engineVersion}, protocol ${info.protocolVersion}.`);
  client = started;
  return started;
}

/** Runs a CLI command through the engine; platform commands get the token from the keychain and the URL from settings. */
async function execute(context: vscode.ExtensionContext, engine: () => Promise<SentinelClient>, title: string, args: string[], platform: boolean) {
  // Without a token in VS Code's keychain the command still runs: the CLI then uses the sign-in of `sentinel login`.
  const token = platform ? await context.secrets.get(TOKEN_KEY) : undefined;
  const env = platform ? platformEnvironment(token, vscode.workspace.getConfiguration("mcpSentinel").get<string>("platformUrl")?.trim()) : {};

  const result = await vscode.window.withProgress({ location: vscode.ProgressLocation.Notification, title: `${title}…`, cancellable: false },
    async () => (await engine()).request<ExecuteResult>("cli/execute", { args, env }));
  const stderr = platform ? withSignInHint(result.exitCode, !!token, result.stderr) : result.stderr;
  show(title, (csp) => outputPage(title, result.exitCode, result.stdout, stderr, csp));
}

function show(title: string, html: (cspSource: string) => string): void {
  const panel = vscode.window.createWebviewPanel("mcpSentinel.report", title, vscode.ViewColumn.Beside, { enableScripts: false, localResourceRoots: [] });
  panel.webview.html = html(panel.webview.cspSource);
}

function projectFile(): string {
  const folder = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath;
  if (!folder) throw new Error("Open the folder that contains sentinel.yaml.");
  return path.join(folder, "sentinel.yaml");
}

function toDiagnostic(issue: Issue): vscode.Diagnostic {
  const line = Math.max(0, (issue.line ?? 1) - 1);
  const column = Math.max(0, (issue.column ?? 1) - 1);
  const diagnostic = new vscode.Diagnostic(new vscode.Range(line, column, line, column + 1),
    issue.path ? `${issue.message} (at ${issue.path})` : issue.message,
    issue.severity === "error" ? vscode.DiagnosticSeverity.Error : vscode.DiagnosticSeverity.Warning);
  diagnostic.code = issue.code;
  diagnostic.source = "mcp-sentinel";
  return diagnostic;
}

class ScenarioLenses implements vscode.CodeLensProvider {
  provideCodeLenses(document: vscode.TextDocument): vscode.CodeLens[] {
    const match = /^kind:\s*Scenario\b/m.exec(document.getText());
    if (!match) return [];
    const at = new vscode.Range(document.positionAt(match.index), document.positionAt(match.index));
    return [
      new vscode.CodeLens(at, { title: "▶ Run", command: "mcpSentinel.runScenario", arguments: [document.uri] }),
      new vscode.CodeLens(at, { title: "☁ Run on the platform", command: "mcpSentinel.runRemote", arguments: [document.uri] }),
      new vscode.CodeLens(at, { title: "✓ Validate", command: "mcpSentinel.validateFile" }),
    ];
  }
}

class ToolsTree implements vscode.TreeDataProvider<ToolSummary> {
  private tools: ToolSummary[] = [];
  private readonly changed = new vscode.EventEmitter<void>();
  readonly onDidChangeTreeData = this.changed.event;

  show(tools: ToolSummary[]): void { this.tools = tools; this.changed.fire(); }
  getChildren(): ToolSummary[] { return this.tools; }
  getTreeItem(tool: ToolSummary): vscode.TreeItem {
    const item = new vscode.TreeItem(tool.name);
    item.description = tool.readOnly ? "read-only" : tool.destructive ? "destructive" : "";
    item.tooltip = tool.description ?? "";
    return item;
  }
}

function message(e: unknown): string {
  return e instanceof Error ? e.message : String(e);
}
