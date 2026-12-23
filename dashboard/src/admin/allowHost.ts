import { unwrap, type Client } from "../api";

/**
 * The rule for a server's own address, written while its connection is saved. Nothing for an address that cannot be read.
 */
export async function allowMcpUrl(client: Client, pool: string | null, address: string) {
  if (!URL.canParse(address)) return null;
  const url = new URL(address);
  if (!url.hostname || !/^https?:$/.test(url.protocol)) return null;
  // Link-local addresses hold a cloud machine's own credentials: opened only on purpose, on the network rules page.
  if (/^169\.254\./.test(url.hostname)) return null;
  const http = url.protocol === "http:";
  return allowMcpHost(client, pool, url.hostname, url.port || (http ? "80" : "443"), http);
}

/**
 * Lets a pool's workers reach one MCP server address and nothing more: the rule an administrator would write on the
 * network rules page, with the exact host and port. The Api asks for network.manage and records it in the audit log.
 */
export async function allowMcpHost(client: Client, pool: string | null, host: string, port: string, allowHttp: boolean): Promise<"added" | "exists"> {
  // A server given by number is allowed as a range: a rule that names a host never covers loopback (SECURITY §8.2).
  const range = /^\d{1,3}(\.\d{1,3}){3}$/.test(host) ? `${host}/32` : null;
  const rules = await unwrap(client.GET("/api/v1/network-rules"));
  const covers = (ports: string) => ports === "*" || ports.split(",").map((x) => x.trim()).includes(port);
  if (rules.some((r) => (r.workerPool == null || r.workerPool === pool) && r.purpose === "mcp" && (range ? r.cidr === range : r.hostPattern === host) && covers(r.ports) && (r.allowHttp || !allowHttp))) return "exists";
  await unwrap(client.POST("/api/v1/network-rules", { body: { purpose: "mcp", workerPool: pool, hostPattern: range ? null : host, cidr: range, ports: port, allowHttp } }));
  return "added";
}
