// One definition for the numbers several pages show about runs, so the same label never means two things.

type Counters = { passed: number; failed: number; errored: number };

/**
 * The success rate of results: passed out of those that were judged (passed or failed). A result that ended in an
 * error was not judged — it says nothing about the server — and is counted beside the rate, never inside it.
 */
export function successRate(runs: { counters: Counters }[]) {
  const passed = runs.reduce((s, r) => s + r.counters.passed, 0);
  const judged = runs.reduce((s, r) => s + r.counters.passed + r.counters.failed, 0);
  const errored = runs.reduce((s, r) => s + r.counters.errored, 0);
  return { passed, judged, errored, rate: judged > 0 ? passed / judged : null };
}

/** A run that did not end well: a test failed, or the run ended in an error. */
export const endedBadly = (run: { verdict?: string | null }) => run.verdict === "failed" || run.verdict === "errored";
