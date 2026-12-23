// A quality gate policy as the form shows it, and as the document the platform stores (SCENARIO-FORMAT §12.1). The form
// offers the rules below; a policy written by hand with other rules is shown as it is and is not edited here.

export type RuleKind = "passRate" | "toolSelection" | "execution" | "errored" | "protocol" | "newFailures" | "catalog" | "latency";

type RuleDefinition = {
  kind: RuleKind;
  id: string;
  metric: string;
  op: ">=" | "<=" | "==";
  /** percent: typed as 0–100, stored as a share 0–1; zero: "must be none", no number to type; ms: milliseconds. */
  unit: "percent" | "zero" | "ms";
  scope?: "each-target";
  severity?: "advisory";
  initial: number;
  on: boolean;
  /** The rule compares with a reference run: without one the gate cannot decide. */
  needsBaseline?: boolean;
};

export const ruleCatalog: RuleDefinition[] = [
  { kind: "passRate", id: "pass-rate", metric: "scenarioPassRate", op: ">=", unit: "percent", initial: 100, on: true },
  { kind: "errored", id: "reliability", metric: "erroredRate", op: "<=", unit: "percent", initial: 0, on: true },
  { kind: "toolSelection", id: "selection", metric: "toolSelectionAccuracy", op: ">=", unit: "percent", scope: "each-target", initial: 95, on: false },
  { kind: "execution", id: "execution", metric: "executionSuccessRate", op: ">=", unit: "percent", initial: 99, on: false },
  { kind: "protocol", id: "conformance", metric: "protocolErrors", op: "==", unit: "zero", initial: 0, on: false },
  { kind: "newFailures", id: "no-new-failures", metric: "newFailures", op: "==", unit: "zero", initial: 0, on: false, needsBaseline: true },
  { kind: "catalog", id: "catalog", metric: "breakingCatalogChanges", op: "==", unit: "zero", initial: 0, on: false, needsBaseline: true },
  { kind: "latency", id: "latency", metric: "toolLatencyP95Ms", op: "<=", unit: "ms", severity: "advisory", initial: 3000, on: false },
];

export type GateForm = { key: string; title: string; rules: Record<RuleKind, { on: boolean; value: number }> };

export const emptyGateForm = (): GateForm => ({
  key: "",
  title: "",
  rules: Object.fromEntries(ruleCatalog.map((r) => [r.kind, { on: r.on, value: r.initial }])) as GateForm["rules"],
});

/** "Sürüm Kapısı 2" → "surum-kapisi-2": a key the platform accepts, proposed from the name. */
export function keyFromTitle(title: string): string {
  const map: Record<string, string> = { ı: "i", ğ: "g", ü: "u", ş: "s", ö: "o", ç: "c", İ: "i", Ğ: "g", Ü: "u", Ş: "s", Ö: "o", Ç: "c" };
  return title
    .replace(/[ığüşöçİĞÜŞÖÇ]/g, (c) => map[c] ?? c)
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, "-")
    .replace(/^-+|-+$/g, "")
    .slice(0, 60);
}

const stored = (rule: RuleDefinition, value: number) => (rule.unit === "percent" ? Number((value / 100).toFixed(4)) : rule.unit === "zero" ? 0 : Math.round(value));

/** What is wrong with the form, as message keys; empty when it can be saved. */
export function gateFormProblems(form: GateForm): ("gates.problem.title" | "gates.problem.key" | "gates.problem.noRule" | "gates.problem.percent" | "gates.problem.ms")[] {
  const problems: ReturnType<typeof gateFormProblems> = [];
  if (!form.title.trim()) problems.push("gates.problem.title");
  if (!/^[a-z0-9][a-z0-9-]*$/.test(form.key)) problems.push("gates.problem.key");
  const chosen = ruleCatalog.filter((r) => form.rules[r.kind].on);
  if (!chosen.some((r) => r.severity !== "advisory")) problems.push("gates.problem.noRule");
  if (chosen.some((r) => r.unit === "percent" && !(form.rules[r.kind].value >= 0 && form.rules[r.kind].value <= 100))) problems.push("gates.problem.percent");
  if (chosen.some((r) => r.unit === "ms" && !(form.rules[r.kind].value > 0))) problems.push("gates.problem.ms");
  return problems;
}

/** The policy document of the form. The name is written as a quoted text, so any character in it is safe. */
export function gateDocument(form: GateForm): string {
  const rules = ruleCatalog
    .filter((r) => form.rules[r.kind].on)
    .map((r) => {
      const parts = [`id: ${r.id}`, `metric: ${r.metric}`, `op: "${r.op}"`, `value: ${stored(r, form.rules[r.kind].value)}`];
      if (r.scope) parts.push(`scope: ${r.scope}`);
      if (r.severity) parts.push(`severity: ${r.severity}`);
      return `    - { ${parts.join(", ")} }`;
    });
  return [
    "apiVersion: sentinel/v1",
    "kind: QualityGatePolicy",
    `metadata: { key: ${form.key}, title: ${JSON.stringify(form.title.trim())} }`,
    "spec:",
    "  rules:",
    ...rules,
    "",
  ].join("\n");
}

const ruleLine = /^-\s*\{\s*id:\s*([\w-]+),\s*metric:\s*(\w+),\s*op:\s*"([^"]+)",\s*value:\s*([\d.]+)(?:,\s*scope:\s*([\w-]+))?(?:,\s*severity:\s*(\w+))?\s*\}$/;

/**
 * The form of a stored policy, or null when the document holds something the form does not offer (a rule, a scope, an
 * option written by hand): such a policy is shown, not edited, so nothing in it is lost by saving the form.
 */
export function gateFormOf(content: string): GateForm | null {
  const form = emptyGateForm();
  for (const r of ruleCatalog) form.rules[r.kind].on = false;
  const lines = content.split(/\r?\n/).map((l) => l.trim());
  const meta = lines.find((l) => l.startsWith("metadata:"));
  const key = meta && /key:\s*([a-z0-9][a-z0-9-]*)/.exec(meta)?.[1];
  if (!meta || !key) return null;
  form.key = key;
  const title = /title:\s*("(?:[^"\\]|\\.)*"|[^,}]+)/.exec(meta)?.[1]?.trim();
  try {
    form.title = title ? (title.startsWith('"') ? (JSON.parse(title) as string) : title) : key;
  } catch {
    return null;
  }
  const start = lines.indexOf("rules:");
  if (start < 0) return null;
  const ruleLines = lines.slice(start + 1).filter((l) => l !== "");
  if (ruleLines.length === 0) return null;
  for (const line of ruleLines) {
    const m = ruleLine.exec(line);
    if (!m) return null;
    const [, , metric, op, value, scope, severity] = m;
    const rule = ruleCatalog.find((r) => r.metric === metric && r.op === op && (r.scope ?? undefined) === scope && (r.severity ?? undefined) === severity);
    const number = Number(value);
    if (!rule || form.rules[rule.kind].on || !Number.isFinite(number)) return null;
    if (rule.unit === "zero" && number !== 0) return null;
    form.rules[rule.kind] = { on: true, value: rule.unit === "percent" ? Number((number * 100).toFixed(2)) : number };
  }
  return form;
}

/**
 * A rule's condition as the platform reports it ("scenarioPassRate >= 0.95") for the rules the form offers: which rule
 * it is, its limit as the form shows it, and whether the measured value is a share. Null for any other condition.
 */
export function describeCondition(condition: string): { kind: RuleKind; unit: RuleDefinition["unit"]; limit: number } | null {
  const m = /^(\w+) (>=|<=|==) ([\d.]+)$/.exec(condition);
  const rule = m && ruleCatalog.find((r) => r.metric === m[1] && r.op === m[2]);
  if (!m || !rule) return null;
  const value = Number(m[3]);
  return { kind: rule.kind, unit: rule.unit, limit: rule.unit === "percent" ? Number((value * 100).toFixed(2)) : value };
}
