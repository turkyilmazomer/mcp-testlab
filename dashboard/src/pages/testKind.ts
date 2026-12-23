/** The three kinds of test, as the pages name them: one a model answers, one that calls a tool directly, one of the protocol. */
export const kinds = ["assistant", "tool", "protocol"] as const;
export type Kind = (typeof kinds)[number];
export const kindOfCategory = (category: string): Kind => (category === "agentic" ? "assistant" : category === "protocol" ? "protocol" : "tool");
export const kindOf = (s: { category: string }) => kindOfCategory(s.category);

const slot = (projectKey: string) => `sentinel.tests.kind.${projectKey}`;

/**
 * The tab last looked at on the tests page. Opening a test sets it too: who approves a tool test and goes back expects the
 * tool tests, not the first tab.
 */
export const rememberKind = (projectKey: string, kind: Kind) => globalThis.localStorage?.setItem(slot(projectKey), kind);
export const rememberedKind = (projectKey: string) => (globalThis.localStorage?.getItem(slot(projectKey)) ?? null) as Kind | null;
