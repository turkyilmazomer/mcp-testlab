import { assertionId, parse, type Field } from "./build";

/** One recorded call as the trace has it (values that must not be shown are already masked). */
export interface RecordedCall {
  arguments?: unknown;
  decision?: string;
  outcome?: { isError?: boolean; text?: string[]; structuredContent?: unknown; protocolErrorCode?: number; protocolErrorMessage?: string; timedOut?: boolean; latency?: string };
}

/** The values typed into the form as the call's arguments; an empty field is left out. `missing` and `invalid` name fields to correct. */
export function argumentsOf(fields: Field[], typed: Record<string, string>): { args: Record<string, unknown>; missing: string[]; invalid: string[] } {
  const args: Record<string, unknown> = {};
  const missing: string[] = [];
  const invalid: string[] = [];
  for (const field of fields) {
    // A text is sent exactly as typed, also with spaces around it; everything else is read as its type.
    const raw = typed[field.name] ?? "";
    const text = field.type === "string" ? raw : raw.trim();
    if (text === "") {
      if (field.required) missing.push(field.name);
      continue;
    }
    // A choice that is not a text (1, true) travels through the list as JSON.
    const choice = field.enum?.find((c) => (typeof c === "string" ? c : JSON.stringify(c)) === text);
    const value = choice !== undefined ? choice : parse(text, field.type);
    if (value === undefined) invalid.push(field.name);
    else args[field.name] = value;
  }
  return { args, missing, invalid };
}

export type CallOutcome = "answered" | "refused" | "timed-out" | "not-called";

/** What happened to the call: the tool answered, said no, did not answer in time, or was never reached. */
export function outcomeOf(call: RecordedCall | undefined): CallOutcome {
  if (!call?.outcome || (call.decision ?? "live") !== "live") return "not-called";
  if (call.outcome.timedOut) return "timed-out";
  return call.outcome.isError || call.outcome.protocolErrorCode != null ? "refused" : "answered";
}

const masked = (value: unknown) => JSON.stringify(value ?? null).includes("[masked:");

/** The recorded values are not what was typed because some were hidden: a test would keep them in the open. */
export const hidesValues = (call: RecordedCall | undefined) => masked(call?.arguments);

/** The single values of the answer a test can expect: top level, simple, and not hidden by masking. */
export function answerValues(call: RecordedCall | undefined): [string, string | number | boolean][] {
  const data = call?.outcome?.structuredContent;
  if (!data || typeof data !== "object" || Array.isArray(data)) return [];
  return Object.entries(data)
    .filter((e): e is [string, string | number | boolean] => /^[A-Za-z_]\w*$/.test(e[0]) && ["string", "number", "boolean"].includes(typeof e[1]) && !masked(e[1]) && String(e[1]).length <= 200)
    .slice(0, 12);
}

/** A test that makes the same call again and expects what the person chose. */
export function testOf(input: {
  server: string; key: string; title: string; tool: string; args: Record<string, unknown>; outcome: CallOutcome; sameOutcome: boolean; values: [string, unknown][]; text: string;
}): Record<string, unknown> {
  const refused = input.outcome === "refused";
  const assertions: Record<string, unknown>[] = [];
  if (input.sameOutcome) assertions.push(refused ? { id: "refused", type: "execution-failed" } : { id: "answers", type: "execution-succeeded" });
  for (const [name, expected] of input.values) assertions.push({ id: assertionId("value", name), type: "result-equals", path: `$.structuredContent.${name}`, expected });
  if (input.text.trim()) assertions.push({ id: "text", type: "result-contains", path: "$.text", expected: input.text.trim() });
  return {
    apiVersion: "sentinel/v1",
    kind: "Scenario",
    metadata: { key: input.key, title: input.title, category: "functional", type: refused ? "error-handling" : "functional" },
    spec: { server: input.server, steps: [{ id: "call", call: input.tool, arguments: input.args, assertions }] },
  };
}
