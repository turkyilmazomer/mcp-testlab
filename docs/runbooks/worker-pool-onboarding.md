# Worker pool onboarding

A pool is a trust zone: its workers reach only the MCP servers and model endpoints of that zone (SECURITY §8). Example:
`orders-zone` for the MCP servers of the orders systems.

1. **IdP.** Create a confidential client for the zone (client credentials only, audience `sentinel-api`, the worker
   role `sentinel-worker` on its service account). A separate client per zone keeps a leaked secret from serving other
   pools.
2. **Api.** Allow the client for the pool: `Sentinel:Workers:Clients:<n>:ClientId` and `…:Pools:0 = orders-zone` (Helm:
   `api.workerClients`). Roll the Api.
3. **Pool.** Dashboard → Administration → Workers → *Create pool* (or `POST API/worker-pools`, `workers.manage`) with
   key `orders-zone`.
4. **Network rules.** `POST API/network-rules` (`network.manage`) for the hosts or CIDRs the pool may reach (rules are
   per pool or global). Without a rule the worker refuses the connection and the item is errored with the reason.
5. **Deploy workers.** Helm: add the pool under `workers.pools` with `clientId`, its own `existingSecret`,
   `platformNetworks` (the cluster and data-zone CIDRs — never targets), `egressTargets` (the zone's CIDRs and ports),
   and node selectors/tolerations for the zone's nodes. Other hosts: `Sentinel:Worker:Pool`, `ClientId`,
   `ClientSecret`, `PlatformNetworks`.
6. **Point server environments at the pool:** the environment's worker pool (server environment settings).
7. **Verify.** The workers appear in Administration → Workers as active and live; a discovery of a server in the zone
   completes; a discovery of a server outside the zone is refused by the egress policy.
