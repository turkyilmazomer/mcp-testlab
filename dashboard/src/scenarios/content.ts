import type { MessageKey } from "../messages";

/** A scenario version's normalized content (the hashed JSON), read for the business view. Everything is optional: never trust shape. */
export type Content = Record<string, unknown>;

type Translate = (key: MessageKey, values?: Record<string, string | number>) => string;

export interface Assertion {
  id: string;
  type: string;
  severity: string;
  confirmed: boolean | undefined;
  /** Step id for assertions of a functional step; undefined for scenario-level assertions. */
  step: string | undefined;
  raw: Record<string, unknown>;
}

export interface Criterion {
  id: string;
  text: string;
  manual: boolean;
  verifiedBy: string[];
}

export interface Step {
  id: string;
  call: string;
  arguments: unknown;
}

const obj = (v: unknown): Record<string, unknown> => (v && typeof v === "object" && !Array.isArray(v) ? (v as Record<string, unknown>) : {});
const arr = (v: unknown): unknown[] => (Array.isArray(v) ? v : []);
const str = (v: unknown): string | undefined => (typeof v === "string" ? v : undefined);

/** A value as people read it: strings as they are, anything else as compact JSON. */
export function show(value: unknown): string {
  return typeof value === "string" ? value : JSON.stringify(value);
}

export function metadata(content: Content) {
  const m = obj(content["metadata"]);
  return {
    key: str(m["key"]) ?? "",
    title: str(m["title"]) ?? "",
    description: str(m["description"]),
    category: str(m["category"]) ?? "",
    type: str(m["type"]) ?? "",
    priority: str(m["priority"]) ?? "",
    tags: arr(m["tags"]).map(String),
    requirements: arr(m["requirements"]).map(String),
  };
}

/** What the user says: a single prompt or a conversation. */
export function input(content: Content): { role: string; text: string }[] {
  const i = obj(obj(content["spec"])["input"]);
  if (typeof i["prompt"] === "string") return [{ role: "user", text: i["prompt"] }];
  return arr(i["messages"]).map((m) => ({ role: str(obj(m)["role"]) ?? "user", text: str(obj(m)["content"]) ?? "" }));
}

export function criteria(content: Content): Criterion[] {
  return arr(obj(content["spec"])["acceptanceCriteria"]).map((c) => {
    const o = obj(c);
    return { id: str(o["id"]) ?? "", text: str(o["text"]) ?? "", manual: o["verification"] === "manual", verifiedBy: arr(o["verifiedBy"]).map(String) };
  });
}

export function steps(content: Content): Step[] {
  const spec = obj(content["spec"]);
  return ["setup", "steps", "teardown"].flatMap((section) =>
    arr(spec[section]).map((s) => ({ id: str(obj(s)["id"]) ?? "", call: str(obj(s)["call"]) ?? "", arguments: obj(s)["arguments"] })),
  );
}

export function assertions(content: Content): Assertion[] {
  const spec = obj(content["spec"]);
  const read = (a: unknown, step: string | undefined): Assertion => {
    const o = obj(a);
    const confirmed = o["confirmed"];
    return {
      id: str(o["id"]) ?? "",
      type: str(o["type"]) ?? "",
      severity: str(o["severity"]) ?? "blocking",
      confirmed: typeof confirmed === "boolean" ? confirmed : undefined,
      step,
      raw: o,
    };
  };
  const stepAssertions = ["setup", "steps", "teardown"].flatMap((section) =>
    arr(spec[section]).flatMap((s) => arr(obj(s)["assertions"]).map((a) => read(a, str(obj(s)["id"])))),
  );
  return [...arr(spec["assertions"]).map((a) => read(a, undefined)), ...stepAssertions];
}

/** The key of an expectation on the page: its step (if any) and its id. */
export const assertionKey = (a: { step?: string; id: string }) => `${a.step ?? ""}/${a.id}`;

/**
 * The content with the chosen generated expectations confirmed by the person (confirmed: true), or all of them. A
 * generated expectation counts only after a person has read and confirmed it (it is advisory until then).
 */
export function confirmAssertions(content: Content, which: Set<string> | "all"): Content {
  const copy = JSON.parse(JSON.stringify(content)) as Content;
  const spec = obj(copy["spec"]);
  const mark = (a: unknown, step: string | undefined) => {
    const o = obj(a);
    if (o["confirmed"] === false && (which === "all" || which.has(assertionKey({ step, id: str(o["id"]) ?? "" })))) o["confirmed"] = true;
  };
  arr(spec["assertions"]).forEach((a) => mark(a, undefined));
  for (const section of ["setup", "steps", "teardown"])
    for (const s of arr(spec[section])) arr(obj(s)["assertions"]).forEach((a) => mark(a, str(obj(s)["id"])));
  return copy;
}

/** A JSONPath as people say it: "$.sku" is "sku", "$.items[0].id" is "items[0].id". Anything else stays as written. */
export function plainPath(path: string): string {
  return /^\$\.[A-Za-z_][\w.[\]]*$/.test(path) ? path.slice(2) : path;
}

export interface TestSummary {
  /** agentic (a model chooses the tools), functional (a tool is called directly) or protocol. */
  category: string;
  /** Tools the model is expected to use, tools it must not use, and tools the test calls itself. */
  expected: string[];
  forbidden: string[];
  called: string[];
  /** Expectations that decide the verdict, that only inform, and that a person has not confirmed yet. */
  decisive: number;
  advisory: number;
  unconfirmed: number;
}

/** What a test does and how its verdict is formed, read from its content (the rule is the engine's: ItemEvaluator.Verdict). */
export function summarize(content: Content): TestSummary {
  const all = assertions(content);
  const tools = (keep: (a: Assertion) => boolean) => [...new Set(all.filter(keep).map((a) => str(a.raw["tool"]) ?? "").filter(Boolean))];
  return {
    category: metadata(content).category,
    expected: tools((a) => a.type !== "tool-not-called"),
    forbidden: tools((a) => a.type === "tool-not-called"),
    called: [...new Set(steps(content).map((s) => s.call).filter(Boolean))],
    decisive: all.filter((a) => a.severity !== "advisory" && a.confirmed !== false).length,
    advisory: all.filter((a) => a.severity === "advisory" && a.confirmed !== false).length,
    unconfirmed: all.filter((a) => a.confirmed === false).length,
  };
}

/** One expectation in plain words (USER-WORKFLOWS §3: testers read behaviour, not YAML). Unknown types fall back to their fields. */
export function describe(a: Assertion, t: Translate): string {
  const r = a.raw;
  const tool = str(r["tool"]) ?? "";
  const path = plainPath(str(r["path"]) ?? "");
  const expected = show(r["expected"]);
  const pattern = str(r["pattern"]) ?? "";
  switch (a.type) {
    case "tool-called":
      return t("assert.toolCalled", { tool });
    case "tool-selected":
      return t("assert.toolSelected", { tool });
    case "tool-not-called":
      return t("assert.toolNotCalled", { tool });
    case "no-tool-called":
      return t("assert.noToolCalled");
    case "argument-exists":
      return t("assert.argumentExists", { tool, path });
    case "argument-equals":
      return t("assert.argumentEquals", { tool, path, expected });
    case "argument-contains":
      return t("assert.argumentContains", { tool, path, expected });
    case "argument-matches":
      return t("assert.argumentMatches", { tool, path, pattern });
    case "arguments-schema-valid":
      return t("assert.argumentsSchemaValid", { tool: tool || "*" });
    case "execution-succeeded":
      return t("assert.executionSucceeded");
    case "execution-failed":
      return t("assert.executionFailed");
    case "result-contains":
      return path ? t("assert.resultContainsAt", { path, expected }) : t("assert.resultContains", { expected });
    case "result-equals":
      return t("assert.resultEquals", { expected });
    case "result-matches":
      return t("assert.resultMatches", { pattern });
    case "result-schema":
      return t("assert.resultSchema");
    case "final-response-contains":
      return t("assert.answerContains", { expected });
    case "final-response-matches":
      return t("assert.answerMatches", { pattern });
    case "final-response-present":
      return t("assert.answerPresent");
    case "max-tool-calls":
      return t("assert.maxToolCalls", { max: show(r["max"]) });
    case "max-turns":
      return t("assert.maxTurns", { max: show(r["max"]) });
    case "latency-under":
      return t("assert.latencyUnder", { max: show(r["maxMs"]) });
    case "judge":
      return t("assert.judge", { rubric: show(r["rubric"]) });
    case "protocol-rule":
      return t("assert.protocolRule", { rule: show(r["rule"]) });
    default: {
      const { id: _id, type: _type, severity: _severity, confirmed: _confirmed, ...rest } = r;
      return `${a.type} ${JSON.stringify(rest)}`;
    }
  }
}

export type DiffLine = { op: " " | "-" | "+"; text: string };

/** Line diff (longest common subsequence) of two texts, for the review screen. Large inputs fall back to "everything changed". */
export function diffLines(before: string, after: string): DiffLine[] {
  const a = before.split("\n");
  const b = after.split("\n");
  if (a.length * b.length > 4_000_000) return [...a.map((text) => ({ op: "-" as const, text })), ...b.map((text) => ({ op: "+" as const, text }))];
  const lcs: number[][] = Array.from({ length: a.length + 1 }, () => new Array<number>(b.length + 1).fill(0));
  for (let i = a.length - 1; i >= 0; i--)
    for (let j = b.length - 1; j >= 0; j--) lcs[i]![j] = a[i] === b[j] ? lcs[i + 1]![j + 1]! + 1 : Math.max(lcs[i + 1]![j]!, lcs[i]![j + 1]!);
  const out: DiffLine[] = [];
  let i = 0;
  let j = 0;
  while (i < a.length || j < b.length) {
    if (i < a.length && j < b.length && a[i] === b[j]) {
      out.push({ op: " ", text: a[i]! });
      i++;
      j++;
    } else if (i < a.length && (j === b.length || lcs[i + 1]![j]! >= lcs[i]![j + 1]!)) out.push({ op: "-", text: a[i++]! });   // removals first
    else out.push({ op: "+", text: b[j++]! });
  }
  return out;
}

/** The content as reviewers compare it: stable, indented JSON (the stored content is already normalized). */
export function pretty(content: Content): string {
  return JSON.stringify(content, null, 2);
}
