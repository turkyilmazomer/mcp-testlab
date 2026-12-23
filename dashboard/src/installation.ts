import { useQuery } from "@tanstack/react-query";
import { unwrap, useClient } from "./api";

/** What the installation says about itself: its example MCP server, and whether a second person must approve. */
export function useInstallation(enabled = true) {
  const client = useClient();
  return useQuery({ queryKey: ["installation"], queryFn: () => unwrap(client.GET("/bff/installation")), enabled, retry: false, staleTime: 5 * 60_000 });
}

/**
 * Whether the person who wrote or last edited a test needs someone else to approve it. Yes unless the installation says
 * otherwise: while it has not answered, or could not, the stricter reading holds.
 */
export function useSecondPersonNeeded(): boolean {
  return useInstallation().data?.fourEyes ?? true;
}
