// The local protocol between the extension and `sentinel serve --stdio` (ADR-013, docs/SERVE-PROTOCOL.md): JSON-RPC 2.0
// messages framed like the Language Server Protocol — a `Content-Length` header, an empty line, then UTF-8 JSON.

export const PROTOCOL_VERSION = "1";

export interface JsonRpcRequest { jsonrpc: "2.0"; id: number; method: string; params?: unknown }
export interface JsonRpcNotification { jsonrpc: "2.0"; method: string; params?: unknown }
export interface JsonRpcResponse { jsonrpc: "2.0"; id: number; result?: unknown; error?: { code: number; message: string; data?: unknown } }
export type JsonRpcMessage = JsonRpcRequest | JsonRpcNotification | JsonRpcResponse;

/** One framed message as bytes. */
export function encode(message: JsonRpcMessage): Buffer {
  const body = Buffer.from(JSON.stringify(message), "utf8");
  return Buffer.concat([Buffer.from(`Content-Length: ${body.length}\r\n\r\n`, "ascii"), body]);
}

/**
 * Splits a byte stream into messages: bytes arrive in arbitrary chunks (a header split across chunks, several messages
 * in one chunk). A malformed header is a protocol error the caller reports — never silently skipped.
 */
export class FrameDecoder {
  private buffer = Buffer.alloc(0);

  push(chunk: Buffer): JsonRpcMessage[] {
    this.buffer = Buffer.concat([this.buffer, chunk]);
    const messages: JsonRpcMessage[] = [];
    for (;;) {
      const end = this.buffer.indexOf("\r\n\r\n");
      if (end < 0) return messages;
      const header = this.buffer.subarray(0, end).toString("ascii");
      const match = /^Content-Length: (\d+)$/im.exec(header);
      if (!match) throw new Error(`Malformed frame header: ${JSON.stringify(header.slice(0, 80))}`);
      const length = Number(match[1]);
      if (this.buffer.length < end + 4 + length) return messages;
      const body = this.buffer.subarray(end + 4, end + 4 + length).toString("utf8");
      this.buffer = this.buffer.subarray(end + 4 + length);
      messages.push(JSON.parse(body) as JsonRpcMessage);
    }
  }
}

/** What the engine reports about a document (positions 1-based, as the CLI prints them). */
export interface Issue { severity: "error" | "warning"; code: string; message: string; path?: string; line?: number; column?: number }
export interface ValidateResult { kind: string | null; issues: Issue[] }
export interface InitializeResult { protocolVersion: string; engineVersion: string; methods: string[] }
export interface ExecuteResult { exitCode: number; stdout: string; stderr: string }
export interface ToolSummary { name: string; title?: string; description?: string; readOnly?: boolean; destructive?: boolean }
export interface DiscoverResult { server: string; environment: string; catalogHash: string | null; tools: ToolSummary[]; findings: Issue[]; error: string | null }
