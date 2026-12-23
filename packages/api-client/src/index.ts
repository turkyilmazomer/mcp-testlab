import createClient, { type Client, type Middleware } from "openapi-fetch";
import type { components, paths } from "./schema";

export type { paths } from "./schema";
export type Schemas = components["schemas"];
export type ProblemDetails = components["schemas"]["ProblemDetails"];
export type SentinelClient = Client<paths>;

const unsafeMethods = new Set(["POST", "PUT", "PATCH", "DELETE"]);

export interface SentinelClientOptions {
  /** Same origin by default: the dashboard is served by the Api (BFF). */
  baseUrl?: string;
  fetch?: typeof globalThis.fetch;
}

/**
 * Typed client for the Sentinel API (paths and schemas generated from the Api's OpenAPI document).
 * Browser use: the session cookie travels with every same-origin request; state-changing requests carry the
 * anti-forgery header, whose token is fetched once from /bff/antiforgery and refreshed after a sign-in change.
 */
export function createSentinelClient(options: SentinelClientOptions = {}): SentinelClient & { resetAntiforgery(): void } {
  const fetchImpl = options.fetch ?? globalThis.fetch.bind(globalThis);
  const baseUrl = options.baseUrl ?? "";
  let antiforgery: Promise<Schemas["AntiforgeryToken"]> | undefined;

  const loadAntiforgery = async (): Promise<Schemas["AntiforgeryToken"]> => {
    const response = await fetchImpl(new Request(`${baseUrl}/bff/antiforgery`, { credentials: "same-origin" }));
    if (!response.ok) throw new Error(`Anti-forgery token unavailable (HTTP ${response.status}).`);
    return (await response.json()) as Schemas["AntiforgeryToken"];
  };

  const antiforgeryMiddleware: Middleware = {
    async onRequest({ request }) {
      if (!unsafeMethods.has(request.method)) return undefined;
      antiforgery ??= loadAntiforgery().catch((error: unknown) => {
        antiforgery = undefined;
        throw error;
      });
      const token = await antiforgery;
      request.headers.set(token.headerName, token.requestToken);
      return request;
    },
  };

  const client = createClient<paths>({ baseUrl, credentials: "same-origin", fetch: fetchImpl });
  client.use(antiforgeryMiddleware);
  return Object.assign(client, { resetAntiforgery: () => { antiforgery = undefined; } });
}

/** True for an RFC 9457 problem with the given Sentinel code (type urn:mcp-sentinel:problem:<code>). */
export function isProblem(error: unknown, code?: string): error is ProblemDetails {
  if (typeof error !== "object" || error === null || !("type" in error)) return false;
  const type = (error as { type?: unknown }).type;
  return typeof type === "string" && type.startsWith("urn:mcp-sentinel:problem:") && (code === undefined || type.endsWith(`:${code}`));
}
