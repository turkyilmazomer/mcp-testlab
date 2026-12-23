import { spawn, type ChildProcessWithoutNullStreams } from "node:child_process";
import type { Readable, Writable } from "node:stream";
import { encode, FrameDecoder, PROTOCOL_VERSION, type InitializeResult, type JsonRpcMessage } from "./protocol";

export interface Transport { stdin: Writable; stdout: Readable; kill(): void }

/** A JSON-RPC client of `sentinel serve --stdio`: requests by id, notifications to handlers, a dead engine rejects everything pending. */
export class SentinelClient {
  private nextId = 1;
  private readonly pending = new Map<number, { resolve(v: unknown): void; reject(e: Error): void }>();
  private readonly handlers = new Map<string, (params: unknown) => void>();
  private closed: Error | null = null;

  constructor(private readonly transport: Transport) {
    const decoder = new FrameDecoder();
    transport.stdout.on("data", (chunk: Buffer) => {
      let messages: JsonRpcMessage[];
      try {
        messages = decoder.push(chunk);
      } catch (e) {
        this.fail(e instanceof Error ? e : new Error(String(e)));
        return;
      }
      for (const m of messages) this.dispatch(m);
    });
    transport.stdout.on("close", () => this.fail(new Error("The engine (sentinel serve) stopped.")));
  }

  /** Starts `sentinel serve --stdio` (a self-contained binary, or `dotnet sentinel.dll`) in the workspace folder. */
  static start(command: string, args: string[], cwd: string, env: NodeJS.ProcessEnv): SentinelClient {
    const child: ChildProcessWithoutNullStreams = spawn(command, [...args, "serve", "--stdio"], { cwd, env, stdio: "pipe" });
    return new SentinelClient({ stdin: child.stdin, stdout: child.stdout, kill: () => child.kill() });
  }

  async initialize(clientName: string): Promise<InitializeResult> {
    const result = await this.request<InitializeResult>("initialize", { clientName, protocolVersion: PROTOCOL_VERSION });
    if (result.protocolVersion !== PROTOCOL_VERSION)
      throw new Error(`The engine speaks protocol ${result.protocolVersion}; this extension needs ${PROTOCOL_VERSION}. Update the extension or the CLI.`);
    return result;
  }

  request<T>(method: string, params?: unknown): Promise<T> {
    if (this.closed) return Promise.reject(this.closed);
    const id = this.nextId++;
    return new Promise<T>((resolve, reject) => {
      this.pending.set(id, { resolve: resolve as (v: unknown) => void, reject });
      this.transport.stdin.write(encode({ jsonrpc: "2.0", id, method, params }));
    });
  }

  onNotification(method: string, handler: (params: unknown) => void): void {
    this.handlers.set(method, handler);
  }

  async dispose(): Promise<void> {
    if (!this.closed) {
      try { await Promise.race([this.request("shutdown"), new Promise((r) => setTimeout(r, 2000))]); } catch { /* already gone */ }
    }
    this.transport.kill();
  }

  private dispatch(m: JsonRpcMessage): void {
    if ("id" in m && ("result" in m || "error" in m)) {
      const waiter = this.pending.get(m.id);
      if (!waiter) return;
      this.pending.delete(m.id);
      if (m.error) waiter.reject(Object.assign(new Error(m.error.message), { code: m.error.code, data: m.error.data }));
      else waiter.resolve(m.result);
    } else if ("method" in m) {
      this.handlers.get(m.method)?.(m.params);
    }
  }

  private fail(error: Error): void {
    if (this.closed) return;
    this.closed = error;
    for (const waiter of this.pending.values()) waiter.reject(error);
    this.pending.clear();
  }
}
