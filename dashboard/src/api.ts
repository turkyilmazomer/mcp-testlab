import { createContext, useContext } from "react";
import { useQuery } from "@tanstack/react-query";
import { createSentinelClient, isProblem, type ProblemDetails, type Schemas } from "@mcp-sentinel/api-client";

export type Client = ReturnType<typeof createSentinelClient>;
export type { Schemas };

export const ClientContext = createContext<Client | null>(null);

export function useClient(): Client {
  const client = useContext(ClientContext);
  if (!client) throw new Error("useClient outside ClientContext");
  return client;
}

/** A failed API call: HTTP status and, when the Api sent one, its Problem Details. */
export class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly problem?: ProblemDetails,
  ) {
    super(problem?.detail ?? problem?.title ?? `HTTP ${status}`);
  }
}

/** Unwraps an openapi-fetch result: data on success, ApiError otherwise. */
export async function unwrap<T>(call: Promise<{ data?: T; error?: unknown; response: Response }>): Promise<T> {
  const { data, error, response } = await call;
  if (!response.ok) throw new ApiError(response.status, isProblem(error) ? error : undefined);
  return data as T;
}

export function hasGlobal(me: Schemas["MeResponse"] | undefined, permission: string): boolean {
  return me?.globalPermissions.includes(permission) ?? false;
}

/** The signed-in user (null when signed out). Shared by the shell and the pages: one request, cached. */
export function useMe() {
  const client = useClient();
  return useQuery({
    queryKey: ["me"],
    queryFn: async () => {
      try {
        return await unwrap(client.GET("/api/v1/me"));
      } catch (error) {
        if (error instanceof ApiError && error.status === 401) return null;
        throw error;
      }
    },
  });
}

/** Whether the user holds a permission in a project. Only for showing actions: the Api decides. */
export function hasProject(me: Schemas["MeResponse"] | null | undefined, projectKey: string, permission: string): boolean {
  return me?.projects.find((p) => p.projectKey === projectKey)?.permissions.includes(permission) ?? false;
}
