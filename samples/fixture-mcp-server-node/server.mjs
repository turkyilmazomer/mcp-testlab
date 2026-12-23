// Second fixture MCP server, on the official TypeScript SDK v2 (@modelcontextprotocol/server, MCP 2026-07-28 with
// 2025-era fallback). Same synthetic tools and results as the .NET fixtures, so the same scenarios run against both
// implementations — conformance rules are calibrated against two independent reference implementations.
//
//   node server.mjs --stdio
//   node server.mjs --http --port N        (Streamable HTTP on http://127.0.0.1:N/mcp)
import http from 'node:http';
import { McpServer, createMcpHandler } from '@modelcontextprotocol/server';
import { serveStdio } from '@modelcontextprotocol/server/stdio';
import * as z from 'zod';

const warehouses = [
  { code: 'IST', city: 'Istanbul' },
  { code: 'ESB', city: 'Ankara' },
  { code: 'ADB', city: 'Izmir' },
];
const sum = (s) => [...s].reduce((n, c) => n + c.charCodeAt(0), 0);
const text = (t) => ({ content: [{ type: 'text', text: t }] });

function createServer() {
  const server = new McpServer({ name: 'sentinel-fixture-node', version: '1.0.0' });

  server.registerTool('get_stock', {
    description: 'Returns the stock level of an item (SKU) in a warehouse.',
    inputSchema: z.object({
      sku: z.string().describe('Item SKU, format AA-0000, e.g. AB-1234'),
      warehouse: z.string().describe('Warehouse code: IST (Istanbul), ESB (Ankara) or ADB (Izmir)'),
    }),
    outputSchema: z.object({ sku: z.string(), warehouse: z.string(), quantity: z.number().int() }),
    annotations: { readOnlyHint: true },
  }, async ({ sku, warehouse }) => {
    if (sku.startsWith('ZZ-')) return { ...text(`Unknown SKU '${sku}'.`), isError: true };
    if (!warehouses.some((w) => w.code === warehouse)) return { ...text(`Unknown warehouse '${warehouse}'.`), isError: true };
    // Same deterministic formula as the .NET fixture: AB-1234 at IST = 18.
    const result = { sku, warehouse, quantity: (sum(sku) + sum(warehouse)) % 100 };
    return { ...text(JSON.stringify(result)), structuredContent: result };
  });

  server.registerTool('list_warehouses', {
    description: 'Lists all warehouse codes and their cities.',
    outputSchema: z.object({ result: z.array(z.object({ code: z.string(), city: z.string() })) }),
    annotations: { readOnlyHint: true },
  }, async () => ({ ...text(JSON.stringify(warehouses)), structuredContent: { result: warehouses } }));

  server.registerTool('adjust_stock', {
    description: 'Adjusts the stock level of an item by a signed delta. Mutating.',
    inputSchema: z.object({ sku: z.string(), warehouse: z.string(), delta: z.number().int() }),
    annotations: { destructiveHint: false, idempotentHint: false },
  }, async ({ sku, warehouse, delta }) => text(`Adjusted ${sku} at ${warehouse} by ${delta}.`));

  server.registerTool('add', {
    description: 'Adds two integers.',
    inputSchema: z.object({ a: z.number().int(), b: z.number().int() }),
    annotations: { readOnlyHint: true },
  }, async ({ a, b }) => text(String(a + b)));

  server.registerTool('slow', {
    description: 'Waits the given number of milliseconds, honouring cancellation.',
    inputSchema: z.object({ ms: z.number().int() }),
    annotations: { readOnlyHint: true },
  }, async ({ ms }, ctx) => {
    const started = Date.now();
    const signal = ctx?.mcpReq?.signal;
    await new Promise((resolve, reject) => {
      const timer = setTimeout(resolve, ms);
      signal?.addEventListener('abort', () => {
        clearTimeout(timer);
        console.error(`FIXTURE slow: cancelled after ${Date.now() - started} ms`);
        reject(new Error('cancelled'));
      });
    });
    console.error(`FIXTURE slow: completed after ${Date.now() - started} ms`);
    return text(`waited ${ms} ms`);
  });

  return server;
}

const args = process.argv.slice(2);
if (args.includes('--stdio')) {
  // serveStdio owns the era decision (modern opening → 2026-07-28, initialize → 2025 fallback). A plain
  // StdioServerTransport would serve the 2025 era only (observed: server/discover → -32601).
  serveStdio(() => createServer());
} else if (args.includes('--http')) {
  const port = Number(args[args.indexOf('--port') + 1]);
  const handler = createMcpHandler(() => createServer());
  // node:http ⇄ web-standard Request/Response (the SDK's handler is fetch-shaped).
  http.createServer(async (req, res) => {
    if (!req.url?.startsWith('/mcp')) { res.writeHead(404).end(); return; }
    const chunks = [];
    for await (const c of req) chunks.push(c);
    const body = Buffer.concat(chunks);
    const request = new Request(`http://127.0.0.1:${port}${req.url}`, {
      method: req.method,
      headers: Object.entries(req.headers).flatMap(([k, v]) => (Array.isArray(v) ? v.map((x) => [k, x]) : [[k, v ?? '']])),
      body: ['GET', 'HEAD'].includes(req.method) ? undefined : body,
    });
    const response = await handler.fetch(request);
    res.writeHead(response.status, Object.fromEntries(response.headers));
    if (response.body) for await (const chunk of response.body) res.write(chunk);
    res.end();
  }).listen(port, '127.0.0.1', () => console.error(`node fixture listening on http://127.0.0.1:${port}/mcp`));
} else {
  console.error('usage: node server.mjs --stdio | --http --port N');
  process.exit(2);
}
