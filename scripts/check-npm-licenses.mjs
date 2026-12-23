// Licence gate for npm packages (ADR-018), the counterpart of check-licenses.cs for NuGet.
// Reads package-lock.json (lockfile v3 records each package's licence) and eng/license-policy.json.
// A package passes if its SPDX expression is satisfied by "allowedExpressions" (OR: any branch; AND: every branch), or if
// name + version + licence are listed in "npmApprovedExceptions" after a human review. Run: node scripts/check-npm-licenses.mjs
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { dirname, join } from "node:path";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const policy = JSON.parse(readFileSync(join(root, "eng", "license-policy.json"), "utf8"));
const lock = JSON.parse(readFileSync(join(root, "package-lock.json"), "utf8"));
const allowed = new Set(policy.allowedExpressions);
const exceptions = new Set((policy.npmApprovedExceptions ?? []).map((e) => `${e.name}@${e.version}:${e.license}`));

/** Minimal SPDX evaluator: identifiers, AND, OR, parentheses (WITH exceptions are not accepted). */
function satisfied(expression) {
  const tokens = expression.replace(/\(/g, " ( ").replace(/\)/g, " ) ").trim().split(/\s+/);
  let i = 0;
  const primary = () => {
    const t = tokens[i++];
    if (t === "(") { const v = or(); i++; return v; }
    return allowed.has(t);
  };
  const and = () => { let v = primary(); while (tokens[i] === "AND") { i++; v = primary() && v; } return v; };
  const or = () => { let v = and(); while (tokens[i] === "OR") { i++; v = and() || v; } return v; };
  const result = or();
  return i === tokens.length && result;
}

let failures = 0;
let count = 0;
for (const [path, meta] of Object.entries(lock.packages)) {
  if (!path.includes("node_modules/") || meta.link) continue;   // workspace packages are ours
  count++;
  const name = path.slice(path.lastIndexOf("node_modules/") + "node_modules/".length);
  const license = typeof meta.license === "string" ? meta.license : "none";
  const scope = meta.dev ? "dev" : "runtime";
  let verdict;
  if (exceptions.has(`${name}@${meta.version}:${license}`)) verdict = "OK (approved exception)";
  else if (license !== "none" && satisfied(license)) verdict = "OK";
  else { verdict = "FAIL"; failures++; }
  if (verdict !== "OK") console.log(`${verdict.padEnd(24)}${name} ${meta.version} [${license}] (${scope})`);
}
console.log(failures === 0 ? `\nnpm licence gate passed: ${count} packages.` : `\nnpm licence gate FAILED: ${failures} package(s) need review (eng/license-policy.json npmApprovedExceptions).`);
process.exit(failures === 0 ? 0 : 1);
