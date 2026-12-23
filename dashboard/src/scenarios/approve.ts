import { unwrap, type Client, type Schemas } from "../api";
import { assertions, confirmAssertions, type Content } from "./content";

type Version = Schemas["ScenarioVersionDto"];

/**
 * "Approve" in one step, for an installation where one person writes, reads and approves (Sentinel:Scenarios:FourEyes
 * off): the expectations nobody has confirmed yet are confirmed, the draft is sent for review and that version is
 * approved — the three things the pages otherwise ask for one after the other, each recorded as it always is (the audit
 * log shows the same person did all of them). Where a second person is required the Api refuses the last step.
 */
export async function approveNow(client: Client, projectKey: string, scenarioKey: string, version: Version): Promise<Version> {
  const path = { projectKey, scenarioKey };
  let v = version;
  if (v.state === "draft") {
    const content = v.content as Content;
    if (assertions(content).some((a) => a.confirmed === false))
      v = await unwrap(client.PUT("/api/v1/projects/{projectKey}/scenarios/{scenarioKey}/draft", {
        params: { path }, headers: { "If-Match": v.etag }, body: { content: JSON.stringify(confirmAssertions(content, "all")) },
      }));
    v = await unwrap(client.POST("/api/v1/projects/{projectKey}/scenarios/{scenarioKey}/draft/submit", { params: { path }, headers: { "If-Match": v.etag } }));
  }
  if (v.state === "in-review")
    v = await unwrap(client.POST("/api/v1/projects/{projectKey}/scenarios/{scenarioKey}/versions/{number}/approve", {
      params: { path: { ...path, number: v.number } },
      body: { contentHash: v.contentHash, justification: "Read and approved in one step by the person who wrote or last edited it (no second person is required on this installation)." },
    }));
  return v;
}
