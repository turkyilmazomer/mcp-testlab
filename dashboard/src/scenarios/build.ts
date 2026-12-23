import type { MessageKey } from "../messages";

/** The scenario types a tester chooses from (the scenario format's `metadata.type`). */
export const scenarioTypes = ["tool-selection", "negative", "boundary", "multi-step", "error-handling", "argument-validation"] as const;

export interface ExpectedValue {
  value: string;
  ignoreCase: boolean;
}

export interface CriterionDraft {
  text: string;
  manual: boolean;
  verifiedBy: string[];
}

/** Everything the Scenario Wizard asks (USER-WORKFLOWS §3.2). */
export interface WizardState {
  server: string;
  key: string;
  title: string;
  description: string;
  requirements: string;
  type: (typeof scenarioTypes)[number];
  priority: "low" | "medium" | "high" | "critical";
  prompt: string;
  expected: string[];
  forbidden: string[];
  noTool: boolean;
  schemaCheck: boolean;
  values: Record<string, Record<string, ExpectedValue>>;
  answer: string;
  answerBlocking: boolean;
  criteria: CriterionDraft[];
}

export const emptyWizard: WizardState = {
  server: "", key: "", title: "", description: "", requirements: "", type: "tool-selection", priority: "medium", prompt: "",
  expected: [], forbidden: [], noTool: false, schemaCheck: true, values: {}, answer: "", answerBlocking: false, criteria: [],
};

/** The kind of test the answers describe: no tool at all, several tools in a row, or choosing the right one. */
export function autoType(state: Pick<WizardState, "noTool" | "expected">): WizardState["type"] {
  return state.noTool ? "negative" : state.expected.length > 1 ? "multi-step" : "tool-selection";
}

/** A tool's input schema property, as the form needs it. */
export interface Field {
  name: string;
  type: string;
  description?: string | undefined;
  enum?: unknown[] | undefined;
  required: boolean;
}

/** A property's one type; an optional value ("string or null", as a type list or as anyOf) is a value of that type. */
function typeOf(p: Record<string, unknown> | undefined): string {
  const named = (x: unknown): string[] => (typeof x === "string" ? [x] : Array.isArray(x) ? x.filter((y): y is string => typeof y === "string") : []);
  const parts = p?.["anyOf"] ?? p?.["oneOf"];
  const found = p?.["type"] !== undefined ? named(p["type"]) : Array.isArray(parts) ? parts.flatMap((x) => named((x as Record<string, unknown> | null)?.["type"] ?? "json")) : [];
  const real = [...new Set(found.filter((x) => x !== "null"))];
  return real.length === 1 ? real[0]! : "json";
}

/** The top-level properties of a tool's input schema; nested objects and arrays are entered as JSON. */
export function fields(inputSchema: unknown): Field[] {
  const schema = (inputSchema && typeof inputSchema === "object" ? inputSchema : {}) as Record<string, unknown>;
  const properties = (schema["properties"] && typeof schema["properties"] === "object" ? schema["properties"] : {}) as Record<string, Record<string, unknown>>;
  const required = Array.isArray(schema["required"]) ? (schema["required"] as string[]) : [];
  return Object.entries(properties).map(([name, p]) => ({
    name,
    type: typeOf(p),
    description: typeof p?.["description"] === "string" ? (p["description"] as string) : undefined,
    enum: Array.isArray(p?.["enum"]) ? (p["enum"] as unknown[]) : undefined,
    required: required.includes(name),
  }));
}

/** An id the format accepts: letters, digits, '.', '_' and '-', at most 64 characters. */
export function assertionId(...parts: string[]): string {
  const id = parts.join("-").replace(/[^A-Za-z0-9._-]+/g, "-").replace(/^[^A-Za-z0-9]+/, "").slice(0, 64);
  return id || "a";
}

/** A key from the server and title: lower case, safe characters, 3–128 long. */
export function suggestKey(server: string, title: string): string {
  const slug = title.toLowerCase().normalize("NFKD").replace(/[\u0300-\u036f]/g, "").replace(/ı/g, "i").replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "");
  return `${server}.${slug}`.slice(0, 128);
}

export interface Problem {
  key: MessageKey;
  values?: Record<string, string>;
}

/** The expectations the answers produce, in order: [id, assertion]. */
export function expectations(state: WizardState, schemas: Record<string, Field[]>): { assertions: Record<string, unknown>[]; problems: Problem[] } {
  const problems: Problem[] = [];
  const assertions: Record<string, unknown>[] = [];
  if (state.noTool) assertions.push({ id: "no-tool", type: "no-tool-called" });
  for (const tool of state.expected) {
    assertions.push({ id: assertionId("calls", tool), type: "tool-called", tool });
    if (state.schemaCheck) assertions.push({ id: assertionId("schema", tool), type: "arguments-schema-valid", tool });
    for (const field of schemas[tool] ?? []) {
      const entry = state.values[tool]?.[field.name];
      if (!entry || entry.value.trim() === "") continue;
      const parsed = parse(entry.value.trim(), field.type);
      if (parsed === undefined) {
        problems.push({ key: "wizard.problem.value", values: { tool, field: field.name, type: field.type } });
        continue;
      }
      const assertion: Record<string, unknown> = { id: assertionId("arg", tool, field.name), type: "argument-equals", tool, path: `$.${field.name}`, expected: parsed };
      if (entry.ignoreCase && typeof parsed === "string") assertion["options"] = { ignoreCase: true };
      assertions.push(assertion);
    }
  }
  for (const tool of state.forbidden) assertions.push({ id: assertionId("not", tool), type: "tool-not-called", tool });
  if (state.answer.trim())
    assertions.push({ id: "answer", type: "final-response-contains", expected: state.answer.trim(), severity: state.answerBlocking ? "blocking" : "advisory" });
  return { assertions, problems };
}

/** What a person typed as a value of the type; undefined when it is not one. */
export function parse(text: string, type: string): unknown {
  switch (type) {
    case "string":
      return text;
    case "integer":
      return /^-?\d+$/.test(text) ? Number(text) : undefined;
    case "number":
      return text !== "" && Number.isFinite(Number(text)) ? Number(text) : undefined;
    case "boolean":
      return text === "true" ? true : text === "false" ? false : undefined;
    default:
      try {
        return JSON.parse(text) as unknown;
      } catch {
        return undefined;
      }
  }
}

/**
 * The scenario document (`kind: Scenario`, agentic) and what is still missing or contradictory. The platform validates it
 * again with the engine's loader when it is saved; these checks only spare the tester a round trip.
 */
export function build(state: WizardState, schemas: Record<string, Field[]>): { document: Record<string, unknown>; problems: Problem[] } {
  const { assertions, problems } = expectations(state, schemas);
  if (!state.server) problems.push({ key: "wizard.problem.server" });
  if (!/^[a-z0-9][a-z0-9._-]{2,127}$/.test(state.key)) problems.push({ key: "wizard.problem.key" });
  if (!state.title.trim()) problems.push({ key: "wizard.problem.title" });
  if (!state.prompt.trim()) problems.push({ key: "wizard.problem.prompt" });
  if (assertions.length === 0) problems.push({ key: "wizard.problem.noExpectation" });
  if (state.noTool && state.expected.length > 0) problems.push({ key: "wizard.problem.noToolConflict" });
  for (const tool of state.expected.filter((t) => state.forbidden.includes(t))) problems.push({ key: "wizard.problem.bothWays", values: { tool } });
  const ids = new Set(assertions.map((a) => a["id"] as string));
  state.criteria.forEach((c, i) => {
    const n = String(i + 1);
    if (!c.text.trim()) problems.push({ key: "wizard.problem.criterionText", values: { n } });
    else if (!c.manual && !c.verifiedBy.some((id) => ids.has(id))) problems.push({ key: "wizard.problem.criterionLink", values: { n } });
  });

  const metadata: Record<string, unknown> = { key: state.key, title: state.title.trim(), category: "agentic", type: state.type, priority: state.priority };
  if (state.description.trim()) metadata["description"] = state.description.trim();
  const requirements = state.requirements.split(",").map((r) => r.trim()).filter(Boolean);
  if (requirements.length > 0) metadata["requirements"] = requirements;
  const spec: Record<string, unknown> = { server: state.server, input: { prompt: state.prompt.trim() } };
  const criteria = state.criteria
    .filter((c) => c.text.trim())
    .map((c, i) => {
      const linked = c.verifiedBy.filter((id) => ids.has(id));
      return c.manual || linked.length === 0
        ? { id: `ac-${i + 1}`, text: c.text.trim(), verification: "manual" }
        : { id: `ac-${i + 1}`, text: c.text.trim(), verifiedBy: linked };
    });
  if (criteria.length > 0) spec["acceptanceCriteria"] = criteria;
  spec["assertions"] = assertions;
  return { document: { apiVersion: "sentinel/v1", kind: "Scenario", metadata, spec }, problems };
}
