# Trust kernel

The small part of the engine that decides whether a report tells the truth. Start a human review here: a mistake in these
files makes a report say something untrue; a mistake anywhere else is a crash, a wrong text or a missing feature.

A run is decided in five steps, each of which can only make the result worse, never better:

```text
tool call → assertion → item (one trial) → scenario (its trials) → run → exit code
 gateway     checks      Verdict            TrialSummary            RunVerdicts   ExitCode
```

## The files, in reading order

| # | Where | Decides |
|---|---|---|
| 1 | [`ToolGateway.ExecuteAsync`, `IsBlocked`](../src/engine/McpSentinel.Orchestration/ToolGateway.cs) | Whether a call goes to the server, gets a stub or a recorded answer, or is stopped |
| 1b | [`LiveTools.Refusal`](../src/engine/McpSentinel.Orchestration/LiveTools.cs) | Without platform policies: whether a call that is about to leave may go to the real server |
| 2 | [`ScenarioRunner.RunAsync`](../src/engine/McpSentinel.Orchestration/ScenarioRunner.cs) | What the trace says about how the run ended: harness error, no connection, timeout, final answer |
| 3 | [`AssertionRegistry.Evaluate`](../src/engine/McpSentinel.Evaluation/Assertions/AssertionModel.cs) | What happens to an assertion that throws, is unknown or is not confirmed |
| 4 | [`CallCheck.Over`, `OverResult`](../src/engine/McpSentinel.Evaluation/Assertions/Builtin.cs) | Which calls an assertion looks at, and that a stopped call proves nothing |
| 5 | [`Builtin`](../src/engine/McpSentinel.Evaluation/Assertions/Builtin.cs), [`BuiltinExtended`](../src/engine/McpSentinel.Evaluation/Assertions/BuiltinExtended.cs), [`JsonComparer`](../src/engine/McpSentinel.Evaluation/Json/JsonComparer.cs) | Each single check |
| 6 | [`ItemEvaluator.Verdict`](../src/engine/McpSentinel.Evaluation/ItemEvaluator.cs) | The verdict of one item |
| 7 | [`TrialSummary.From`, `RunVerdicts.Decide`](../src/engine/McpSentinel.Evaluation/Metrics/Metrics.cs) | The verdict of a scenario over its trials, and of the run |
| 8 | [`QualityGateEvaluator.Evaluate`](../src/engine/McpSentinel.Evaluation/Gates/QualityGateEvaluator.cs) | The gate, which replaces the run verdict when one is used |
| 9 | [`SentinelCli.ExitCode`](../src/hosts/McpSentinel.Cli/SentinelCli.cs) | What the pipeline sees |

## Invariants

**Tool gateway**

1. Every tool call goes through `ToolGateway.ExecuteAsync`: the model's, setup, steps and teardown. The one exception
   is a protocol scenario's probe, which applies the same rule in `ScenarioRunner.CustomProbesAsync`.
2. A call that is stopped never reaches the server and is recorded as `Blocked`. That includes a call for which stub or
   replay mode has no answer. `Stubbed` and `Replayed` always mean that a real, prepared answer was given.
3. A scenario can restrict what the environment allows, never extend it. Without platform policies a tool is only called
   when the server annotates it read-only or `allowLiveTools` of an environment that is not production-like names it.

**Assertions**

4. An assertion that throws or is unknown is `Errored`, never `Passed` or `Failed`.
5. An assertion with `confirmed: false` is always advisory.
6. An assertion about a server's answer (`execution-*`, `result-*`, `latency-under`) is `Inconclusive` for a stopped call.
7. An assertion about a call that was never made is `Failed`, not skipped.

**Credentials**

8. When the server refuses the credentials (HTTP 401 or 403, or a code in `credentialErrorCodes`), the item ends at once
   and is `Errored` with the category `credentials`, also when a failure was expected. Only a protocol scenario's probe may
   ask for the refusal itself.

**Item**

9. `Passed` ⇔ nothing went wrong in the harness, there is at least one blocking assertion, every blocking assertion is
   `Passed`, and the gateway stopped no call.
10. The order in `Verdict` is: cancelled, skipped, harness error, no connection, a failed blocking assertion, a blocking
   assertion that could not be evaluated, nothing blocking, a stopped call, passed. A harness error therefore hides failures;
   a failure hides a stopped call.
11. `Failed` is about the server or the model. `Errored` is about the test setup: nobody learned anything about the server.
12. No blocking assertion means `Skipped`, whatever the advisory results are.

**Scenario, run and exit code**

13. Trials that are `Errored` do not count as failed or passed, but more of them than `maxErroredRate` (default 0.2) make
    the scenario `Errored`. Up to that rate a scenario can still be `Passed`: with five trials, one may be `Errored`.
14. A run in which nothing was evaluated is `Errored`. Errors above `--max-error-rate` (default 0) come before failures.
15. Exit code 0 means the run, or the gate when there is one, is `Passed`. `Errored` and `Inconclusive` are 2. A run that was
    stopped before its end (`stoppedReason`) is always 2, whatever the gate says about the part that ran.

## What holds them in place

- `VerdictSelfTests` (Orchestration tests): one row per way an item can end, run end to end against
  `samples/fixture-mcp-server-library` with a scripted model. No row may change data on the server.
- `VerdictAndMetricsTests`, `AssertionTests`, `ExtendedAssertionTests`: the pure functions on hand-made traces.
- `VerdictRuleTests`, `AssertionOutcomeTests`, `RunDecisionTests` (Evaluation tests) and `ToolGatewayTests` (Orchestration
  tests): tables of small cases on the edges, with answers worked out by hand.
- Mutation testing (`dotnet run scripts/mutation.cs`): shows which changes to these files no test would notice. Read its
  numbers for static tables (conformance rules, the built-in gate policy) with care: the runner Stryker uses here keeps the
  test process, so a changed static initializer may never run and counts as "survived".

## Known limits

- **A wrong expectation is not caught.** If a scenario expects the wrong tool, the report is wrong and looks right.
- **A broken connection counts as an expected failure.** `execution-failed` without `expect` also holds when a call ends in a
  transport error (for example HTTP 500 without a JSON-RPC body). Say what is expected: `isError`, `errorCode` or
  `messageMatches`.
- **A gate replaces the run's verdict.** A policy that only limits latency passes a run with failed scenarios. Errors
  cannot slip through this way: the CLI adds an error-rate rule when the policy has none.
- **`execution-succeeded` with a `tool` needs one successful call**, not all of them, unless it says `occurrence: all`.
- **Regression classification and the judge are outside this list.** Judge assertions are advisory.
- **Conformance rules** decide protocol scenarios only and are proven one by one against the raw fixture's faults.
