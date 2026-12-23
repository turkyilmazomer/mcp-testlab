import { describe, expect, it } from "vitest";
import { encode, FrameDecoder, type JsonRpcMessage } from "../src/protocol";

describe("framing", () => {
  it("decodes messages split across chunks and several in one chunk, with non-ASCII text", () => {
    const a: JsonRpcMessage = { jsonrpc: "2.0", id: 1, result: { text: "Türkçe karakterler: ığüşöç" } };
    const b: JsonRpcMessage = { jsonrpc: "2.0", method: "log", params: { line: "x".repeat(5000) } };
    const bytes = Buffer.concat([encode(a), encode(b)]);
    const decoder = new FrameDecoder();
    const out: JsonRpcMessage[] = [];
    for (let i = 0; i < bytes.length; i += 7) out.push(...decoder.push(bytes.subarray(i, i + 7)));   // header split too
    expect(out).toEqual([a, b]);
  });

  it("returns every complete message of one chunk at once (none waits for more input)", () => {
    const a: JsonRpcMessage = { jsonrpc: "2.0", id: 1, result: 1 };
    const b: JsonRpcMessage = { jsonrpc: "2.0", id: 2, result: 2 };
    expect(new FrameDecoder().push(Buffer.concat([encode(a), encode(b)]))).toEqual([a, b]);
  });

  it("counts bytes, not characters, in Content-Length", () => {
    const body = JSON.stringify({ jsonrpc: "2.0", id: 1, result: "ı" });   // "ı" is one character, two UTF-8 bytes
    expect(Buffer.byteLength(body)).toBe(body.length + 1);
    expect(encode({ jsonrpc: "2.0", id: 1, result: "ı" }).toString("utf8")).toMatch(new RegExp(`^Content-Length: ${Buffer.byteLength(body)}\r\n\r\n`));
  });

  it("refuses a malformed header instead of skipping it", () => {
    expect(() => new FrameDecoder().push(Buffer.from("Content-Lenght: 3\r\n\r\n{}"))).toThrow(/Malformed frame header/);
  });
});
