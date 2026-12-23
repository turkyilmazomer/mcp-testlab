# MCP TestLab — Evaluation Specification

> Status: **Accepted 2026-12-17** (architecture review).
> This is the normative description of *what* Sentinel measures and *how* verdicts are computed.
> Component placement: [ARCHITECTURE.md §9](ARCHITECTURE.md#9-evaluation-engine). Scenario syntax: [SCENARIO-FORMAT.md](SCENARIO-FORMAT.md).

## 1. Principles

1. **Capture, then evaluate.** Running a scenario produces an immutable **trace**. Assertions, metrics, gates and
   regression findings are pure functions of traces, scenario versions and policies.
2. **Deterministic assertions are the source of truth.** Judge-based evaluation is optional, labelled and advisory
   by default.
3. **Attribute failures correctly.** A failure of the system under test (server + model + agent profile) is never
   mixed with a failure of the harness or infrastructure.
4. **Measure distributions, not anecdotes.** Agentic behaviour is stochastic; verdicts on agentic scenarios are
   statistical when trials > 1, and reports show uncertainty.
5. **Scope every claim.** Every number is reported per model configuration and agent profile. No aggregate implies
   compatibility with a model or MCP host that was not evaluated.
6. **Keep metrics visible.** No single overall score. Summary views show each metric separately.

## 2. Evaluation Categories

| Category | LLM involved | What it can establish | What it cannot establish |
|---|---|---|---|
| **Protocol** | No | The server speaks MCP correctly for the revision it claims, over the given transport; tool catalog is well-formed | Anything about usefulness to models |
| **Functional** | No | Tools behave correctly when called with given arguments: outputs, validation, errors, business rules | Whether a model will call them correctly |
| **Agentic** | Yes (model under test) | How a specific model configuration with a specific agent profile discovers, selects, invokes and interprets the tools | Behaviour of other models, other prompts, or third-party MCP hosts |

Scenario *types* map onto categories:

| Type | Protocol | Functional | Agentic |
|---|---|---|---|
| tool-selection | | | ✓ |
| argument-validation | | ✓ (server-side validation) | ✓ (model argument generation) |
| functional | | ✓ | ✓ |
| negative | ✓ | ✓ | ✓ (e.g. must not call a tool, must refuse) |
| boundary | | ✓ | ✓ |
| multi-step | | ✓ (scripted chains) | ✓ |
| error-handling | ✓ | ✓ | ✓ (model recovery) |

## 3. Determinism and Reproducibility

### 3.1 Three layers

```mermaid
flowchart LR
    subgraph S[Stochastic: capture]
        llm[Model responses]
        srv[Live server responses / latency]
    end
    subgraph D[Deterministic: evaluate]
        asr[Deterministic assertions]
        met[Metrics]
        reg[Regression + gates]
    end
    subgraph J[Judged: optional]
        judge[LLM-as-judge assertions]
    end
    S -->|immutable trace| D
    S -->|masked trace excerpt| J
    J -->|labelled, advisory by default| reg
```

- Given the same trace and scenario version, deterministic evaluation **always** produces the same result (verified
  by Sentinel's own golden-trace tests).
- The stochastic layer is controlled, not eliminated.

### 3.2 What "reproducible" means in Sentinel

| Property | Mechanism |
|---|---|
| **Reproducible inputs** | Immutable execution **manifest**: scenario version hashes, dataset version manifest hash, server version + expected tool-catalog hash, model configuration versions, agent profile versions, judge configuration + rubric version, gate policy version, tool policy snapshot, masking rule set version, engine version, trials, limits. Manifest hash identifies the experiment. |
| **Re-evaluable outputs** | Full traces stored (masked) including raw provider and JSON-RPC payloads as compressed artifacts. Assertions can be **re-scored** on stored traces after an assertion fix without re-running models. |
| **Stable verdicts** | Repeated trials with explicit pass policies and confidence intervals; regression findings require statistical significance where trials allow. |
| **Controlled variance** | Temperature 0 / seed where the model supports them (recorded when unsupported); **stubbed** or **replayed** tool results to remove server-data variance when the scenario evaluates model behaviour; pinned model snapshot IDs where the provider offers them. |
| **Drift detection** | Provider-reported model ID/fingerprint per call; tool-catalog hash per item vs manifest; server version label drift; differences are reported as confounders, never silently ignored. |

**What Sentinel does not promise:** byte-identical model outputs across runs, or stability of a provider's model
behind an alias. These are reported, not hidden.

### 3.3 Re-scoring

- Triggered when an assertion implementation is fixed (engine version change) or for what-if analysis.
- Produces a **new evaluation revision** of an execution (results are versioned; the original revision is kept).
- Assertions whose inputs were masked at capture return `Inconclusive (masked)` on re-score and keep the original
  capture-time result (§14).
- Gate verdicts of record are never silently changed; a re-score of a release-evidence execution must be
  explicitly promoted.

## 4. Protocol Evaluation and Discovery

### 4.1 Connection and era detection

1. Select transport from the server environment.
2. **Modern-first probe** (2026-07-28 rules): stdio → `server/discover`; HTTP → modern request, inspect 400 body.
3. On a non-modern error → legacy `initialize` handshake (and for HTTP possibly legacy HTTP+SSE).
4. Record: era, negotiated/declared protocol version, server info, capabilities, transport details, timings.

The detected era determines **which conformance rule pack applies**. Conformance results always state the revision
they were evaluated against.

### 4.2 Discovery and tool catalog snapshot

- `tools/list` with full pagination; `resources/list` and `prompts/list` inventoried when advertised.
- Each tool definition is canonicalized (sorted keys, normalized whitespace in JSON, not in descriptions) and hashed;
  the catalog hash is the hash over sorted `(name, definition hash)` pairs.
- The snapshot is compared with the previous snapshot of the server → **catalog diff** (§11.4).

### 4.3 Conformance rules (initial catalogue)

Rules are code, versioned with the engine, each with ID, applicable era(s)/revisions, normative level (MUST → `error`,
SHOULD → `warning`, best practice → `info`), and a fixture that violates it (used to test the rule itself).

| ID | Era | Level | Check |
|---|---|---|---|
| PROTO-L-001 | legacy | error | `initialize` result contains `protocolVersion`, `capabilities`, `serverInfo` |
| PROTO-L-002 | legacy | error | Negotiated version is supported by both sides, or a proper error is returned |
| PROTO-L-003 | legacy | warning | No server requests (other than allowed ones) before `notifications/initialized` |
| PROTO-L-004 | legacy | warning | Streamable HTTP: a request with an unknown `Mcp-Session-Id` gets HTTP 404 (warning: the 2025 MUST covers terminated sessions; a never-issued id is the closest testable case) |
| PROTO-M-001 | modern | error | `server/discover` implemented |
| PROTO-M-002 | modern | error | Request without required `_meta` protocol version / client capabilities → `-32602` (HTTP 400) |
| PROTO-M-003 | modern | error | Unsupported protocol version → `-32022` with `data.supported` |
| PROTO-M-004 | modern | error | Results carry a valid `resultType` |
| PROTO-M-005 | modern | error | `tools/list` result carries `ttlMs` and `cacheScope` |
| PROTO-M-006 | modern | error | Streamable HTTP: `Mcp-Method`/`Mcp-Name` headers handled; mismatch → `-32020` |
| PROTO-J-001 | both | error | Response `id` matches request `id`; exactly one response per request |
| PROTO-J-002 | both | error | Unknown method → `-32601` |
| PROTO-J-003 | both | error | Error objects have integer `code` and string `message` |
| PROTO-T-001 | both | error | stdio: stdout carries only JSON-RPC messages (logs go to stderr) |
| PROTO-T-002 | both | error | HTTP: correct content types (`application/json` or `text/event-stream`) |
| PROTO-TL-001 | both | error | `tools/list` pagination terminates; no duplicate tools across pages |
| PROTO-TL-002 | both | error | Every `inputSchema` is a valid JSON Schema (2020-12 unless `$schema` says otherwise) with root type `object` |
| PROTO-TL-003 | both | error | `outputSchema`, if present, is valid; `structuredContent` validates against it |
| PROTO-TL-004 | both | error | Tool names unique |
| PROTO-TL-005 | both | error | Unknown tool in `tools/call` → error, not a success result |
| PROTO-TL-006 | both | warning | Invalid arguments → tool error (`isError: true`) or `-32602`, never a success result |
| PROTO-TL-007 | modern | warning | `tools/list` ordering deterministic across calls |
| PROTO-TL-008 | both | warning | Schemas contain no network `$ref` (clients must not dereference them) |
| PROTO-R-001 | both | warning | Server remains usable after receiving a malformed request |
| PROTO-R-002 | both | warning | Cancellation of an in-flight request does not break subsequent requests |
| PROTO-R-003 | both | info | Discovery latency within configured budget (default 5 s) |
| PROTO-J-004 | both | warning | Malformed JSON gets a JSON-RPC error (`-32700` or `-32600`), not silence |
| PROTO-R-004 | both | warning | A malformed request never causes HTTP 5xx |

The catalogue grows with each MCP revision. Because the spec moves on a semi-annual cadence, rule packs are part of
the engine release and the revision support matrix is published in the docs.

**Inbound wire truth (M1, M2.7).** For stdio servers, rules read the raw stdout lines, not the SDK-delivered messages: the
SDK drops messages it cannot parse (e.g. an error object without `code`) before message-level recording, which would hide
exactly the violations the rules look for. For HTTP, every exchange's metadata (status, content type, MCP headers in both
directions) is recorded as layer `http`; bodies stay at the message layer (an SSE response is a long-lived stream).

**Implementation status (M2.7).** Every rule above is implemented, levels checked against the MCP 2026-07-28 and
2025-11-25 texts on 2026-12-17. Rules that need a malformed request (PROTO-M-002/003/006, J-004, R-001, R-004, L-004) send
hand-made HTTP requests outside the SDK — an SDK client cannot produce them — so they apply to Streamable HTTP only and
are Skipped on stdio and on the deprecated HTTP+SSE transport (which posts to a per-session URL). PROTO-M-002/003 probe
with a modern `MCP-Protocol-Version` header: without it, a server may treat the request as 2025-03-26 (spec), so a bare
request proves nothing. Every rule passes against the official C# SDK servers except that **the legacy SDK 1.4.2 answers
malformed JSON over HTTP with HTTP 500 and no JSON-RPC error** (J-004, R-004 — as spike S1 found). A second, independent
reference implementation — the official TypeScript SDK v2 (`@modelcontextprotocol/server` 2.5.0, `samples/fixture-mcp-server-node`)
— passes every applicable rule over stdio and Streamable HTTP in the modern era (it answers malformed JSON with `-32700`,
the C# SDK with `-32600`; both are standard codes), and the functional sample passes against it unchanged. Every rule fails
against a dedicated fault mode of the raw fixture server (now stdio or HTTP, legacy or modern era). Era inference when no
session comes up: a server refusing `initialize` while naming only modern versions is modern.

**Rule calibration.** Every rule's level is checked against the normative spec text *and* against reference
implementations (official SDK servers). Spike S1 found that official SDK servers do not return JSON-RPC `-32700` for
malformed input (modern: `-32600` over HTTP and silence on stdio; legacy 1.4.2: HTTP 500 with an empty body). A rule
the reference implementation fails is only `error` if the MCP text says MUST; otherwise `warning`. Candidate additional
rules from S1: `PROTO-J-004` parse-error handling (level per spec text), `PROTO-R-004` malformed request must not cause
HTTP 5xx, `PROTO-L-005` requests before `initialize` (info). Tool-error message quality ("An error occurred invoking
'add'" carries no cause) is a lint candidate.

### 4.4 Tool catalog lint (advisory unless configured otherwise)

| ID | Check |
|---|---|
| TOOL-LINT-001 | Missing or empty tool description |
| TOOL-LINT-002 | Description length outside configured bounds |
| TOOL-LINT-003 | Input properties without descriptions |
| TOOL-LINT-004 | Tool name not portable across permitted providers (pattern/length) |
| TOOL-LINT-005 | Schema keywords unsupported by at least one permitted provider (cross-checked with capability models) |
| TOOL-LINT-006 | Near-duplicate tools (normalized token Jaccard similarity of name+description above threshold) — selection ambiguity risk |
| TOOL-LINT-007 | `required` lists properties not defined in `properties` |
| TOOL-LINT-008 | Catalog size exceeds a permitted provider's tool limit |
| TOOL-LINT-009 | Suspicious instruction patterns in descriptions (prompt-injection / tool-poisoning heuristics, invisible Unicode) — **security** |
| TOOL-LINT-010 | Enum values without explanation in the description |

Lint findings export as SARIF for CI annotation (`--report sarif:PATH`, `discover --sarif PATH`; validated against the
SARIF 2.1.0 schema). All rules are implemented (M2.7) except TOOL-LINT-008, which reports Skipped until verified provider
tool limits exist; TOOL-LINT-005 checks against the narrowest provider dialect (Gemini's subset, kept equal to the
adapter's translator by a test).

## 5. Functional Evaluation

- Scenario defines `steps`: direct `tools/call` invocations (no model), optionally chained with references to earlier
  results, plus `setup` and `teardown`.
- Every step passes through the **tool gateway** (policy, limits, recording) exactly like model-initiated calls.
- Assertions: argument-schema validity of the *test's own* inputs (so invalid-input tests are explicit), result
  assertions, error expectations, structure validation, latency budgets (advisory by default).
- Functional scenarios are deterministic with respect to Sentinel; variance comes only from the server. Default
  trials = 1.

## 6. Agentic Evaluation

### 6.1 Agent loop (per item and trial)

```text
connect + discover (fresh session) → verify catalog hash vs manifest (mismatch = recorded confounder; policy: warn | fail)
select exposed tools (agent profile) → translate schemas for provider (record translation report)
run setup steps
messages = [system(agent profile template), ...scenario input messages]
loop:
    response = model.Complete(messages, tools, toolChoice)        # recorded raw
    if response has tool calls:
        for call in response.toolCalls (in emitted order; parallel only if the profile says the host does that):
            result = gateway.Execute(call)                       # policy → stub/replay/live/blocked → recorded
            messages += toolResult(result)
    else: final answer → stop
    stop on: maxTurns | maxToolCalls | token/cost budget | item timeout | provider refusal | unrecoverable error
run teardown steps (always, even after failure)
evaluate assertions on unmasked trace → mask → persist
```

Termination reason is part of the trace and usable in assertions (e.g. `final-response-present`).

### 6.2 Tool exposure and translation

- **Exposure** (agent profile): all server tools (default; how most hosts behave), an allowlist, or the scenario's
  declared subset. Reports state the exposure mode because it strongly affects selection accuracy.
- **Name mapping**: MCP names are mapped to provider-legal names reversibly; collisions → item `Skipped` with a
  compatibility finding.
- **Schema translation**: provider-specific rewriting (e.g. dropping unsupported keywords, inlining local `$ref`,
  strict-mode normalization). Every lossy transformation is recorded per tool and per model as a **compatibility
  finding**. Translation that would change semantics materially (e.g. removing `oneOf`) is reported as a warning in
  the compatibility report, not hidden.

### 6.3 Tool gateway modes

| Mode | Behaviour | Typical use |
|---|---|---|
| `live` | Forward to the server | End-to-end behaviour on safe environments |
| `stub` | Return scenario-defined results matched by tool + argument matchers; unmatched → configured fallback (`error` default: the call is blocked) | Selection/argument evaluation without side effects or data variance |
| `replay` | Return results recorded in a reference execution, keyed by tool + canonical argument hash; miss → `error` (blocked) / `live` per scenario | Reproducing a past run's environment for model comparison |
| `blocked` | Policy denies; the model receives a tool error "blocked by test policy"; recorded as `PolicyBlocked` | Safety; negative tests ("must not call destructive tool") |

Policy precedence: environment tool policy (cannot be overridden by scenarios) → scenario mode → defaults.
A scenario may make a tool *more* restricted, never less.

A server that refuses the **credentials** (HTTP 401/403, or a JSON-RPC code the environment lists in
`credentialErrorCodes`) ends the item at once: `Errored`, category `credentials`, termination `credentials`. It is neither
a failure of the server nor an expected failure of a negative test, and conformance rules whose probe was refused are
`Inconclusive`. After three such items in a row the run stops (`stoppedReason`, exit code 2).

### 6.4 Argument handling

Model-generated arguments are validated against the tool's `inputSchema` and the result recorded (schema
compliance metric). By default they are then forwarded as generated — server-side validation is part of what is
tested — unless the tool policy says `blockInvalidArguments` (recommended for mutating tools). The guard applies to
calls a **model** makes. A scripted step (setup, step, teardown) is what a person wrote on purpose: "does the server
refuse a wrong value?" can only be answered by sending the wrong value, so such a call is not stopped for its arguments
(the tool's action — allow, stub, block — still applies).

A call the gateway **blocked** never reached the server. Assertions that read the server's answer
(`execution-succeeded`, `execution-failed`, `result-*`, `latency-under`) are `Inconclusive` for it — the item is
`Errored` with failure category `policy-blocked`, not passed or failed. Since 2026-12-21 a call for which stub or replay
mode has no answer is recorded as blocked too, and an item with a blocked call is never `Passed`, whatever its assertions
say: a scenario about choosing a mutating tool needs a stub for it. (Until 2026-12-19 a blocked call counted as
"failed as expected", so every negative test of a blocked tool passed without the server seeing a request.)

## 7. Assertions

### 7.1 Common semantics

- **Outcomes:** `Passed`, `Failed`, `Errored` (assertion could not be evaluated: misconfiguration or engine fault —
  counts as harness failure), `Skipped` (precondition not met, e.g. scenario not applicable to model), `Inconclusive`
  (judge abstained or input masked on re-score).
- **Severity:** `blocking` (default) affects the item verdict; `advisory` is reported only.
- **Item verdict:** `Passed` iff there is at least one blocking assertion, every blocking assertion is `Passed` and the
  tool gateway blocked no call (§6.3).
  Any blocking `Failed` → `Failed`. Otherwise any blocking `Errored`, `Inconclusive` or `Skipped` → `Errored` (reason
  recorded: harness fault, inconclusive judge, unmet precondition). An item can never pass on a blocking assertion that
  did not actually pass. **An item with no blocking assertion is `Skipped` ("not evaluated")**, never `Passed`: it was
  run, its advisory results are shown, but nothing decided it. This is the case for every generated draft until a person
  confirms its expectations (the reason says how many held). The run verdict counts only evaluated scenario runs and
  says how many were not evaluated; a run in which nothing was evaluated is `Errored`.
- **Evidence:** every result records expected value, actual value (masked when persisted), message, and the trace step
  sequence numbers it examined.
- **Setup and teardown (2026-12-19):** an assertion written inside a setup or teardown step is about that step's call.
  A failed setup step means the precondition is not there: the test is not run and the item is `Errored` ("Setup step
  … failed"), never judged on what happened afterwards.
- **`evaluation.models.include` (2026-12-19):** an agentic scenario that names its models runs on those of the chosen
  models only (matched by configuration key, also when a worker names the model by its version `key.vN`); an execution
  gets no items for the others, and is refused (`model-not-included`) when none of the chosen models is named.
- **Workers:** an evaluated result is handed to the platform again after a connection error, a timeout or a 5xx (three
  more tries); a worker tells the engine which trial an item is, so `trace.trial` is the trial's real number.
- **Paths:** JSONPath (RFC 9535) into arguments, results or structured content. A path must select exactly one node
  unless `match: any | all` is set. A missing node fails, it does not error.
- **Call selection:** assertions about a tool's calls take `occurrence: any (default) | first | last | all | <n>`.
- **Comparison options:** JSON semantic equality (key order ignored, `1 == 1.0`); `ignoreCase` with
  **culture** (default: invariant; `tr-TR` available — the Turkish dotted/dotless I makes this matter); `trim`;
  `numericTolerance` (absolute or relative); `datetime` (ISO 8601 normalized with time zone);
  `unorderedArrays`; `subset` (deep partial match of objects).
- **References:** expected values may reference earlier results:
  `${setup.<stepId>.result.structuredContent.orderId}`, `${calls.<alias>.result…}`, `${vars.<name>}`.

### 7.2 Catalogue

| Type | Category | Deterministic | Semantics |
|---|---|---|---|
| `tool-called` | agentic | ✓ | Tool called; optional `times: {min, max}` |
| `tool-not-called` | agentic | ✓ | Tool never called (includes blocked attempts) |
| `tool-selected` | agentic | ✓ | Expected tool is the first tool called (or at `position`) |
| `tool-set` | agentic | ✓ | Called tools ⊇ `required`, ∩ `forbidden` = ∅, and if `exclusive` ⊆ `required ∪ allowed` |
| `no-tool-called` | agentic | ✓ | Abstention: zero tool calls |
| `argument-exists` | agentic / functional | ✓ | Path exists in selected call's arguments |
| `argument-equals` | agentic / functional | ✓ | Path value equals expected under comparison options |
| `argument-contains` | agentic / functional | ✓ | String contains, array contains element, object contains subset |
| `argument-matches` | agentic / functional | ✓ | Regex (RE2-compatible subset, timeout-bounded) |
| `arguments-schema-valid` | agentic / functional | ✓ | Arguments validate against the tool's `inputSchema` |
| `execution-succeeded` | functional / agentic | ✓ | Selected call(s) returned without protocol error and `isError != true` |
| `execution-failed` | functional / agentic | ✓ | Expected failure: `isError: true` and/or protocol error code, optional message matcher. A timeout is not an expected failure |
| `result-equals` | functional / agentic | ✓ | Result (content text, structured content, or path) equals expected |
| `result-contains` | functional / agentic | ✓ | As `argument-contains`, on results |
| `result-matches` | functional / agentic | ✓ | Regex on result text/path |
| `result-schema` | functional / agentic | ✓ | Result or structured content validates against an inline JSON Schema or the tool's `outputSchema` |
| `sequence` | agentic / functional | ✓ | Call sequence vs expected list: `exact`, `ordered` (subsequence), `unordered` (multiset), `prefix`; elements may carry argument matchers and `as` aliases for data-flow checks |
| `max-tool-calls` / `max-turns` | agentic | ✓ | Efficiency bounds |
| `final-response-contains` / `-matches` | agentic | ✓ | On the model's final text answer |
| `final-response-present` | agentic | ✓ | Loop ended with a final answer (not limits/timeout) |
| `latency-under` | all | ✓ (on recorded timings) | Advisory by default — latency varies with environment load |
| `protocol-rule` | protocol | ✓ | A conformance rule (§4.3) passes |
| `judge` | agentic | ✗ | LLM-as-judge rubric (§8) |

### 7.3 Extensibility

1. **Composition first:** `result-schema` with JSON Schema 2020-12 (including `if/then/else`, `const`, `contains`)
   covers most "business rule" checks declaratively.
2. **Custom assertion types** are .NET classes implementing `IAssertion` registered in an `AssertionRegistry`.
   They ship as admin-installed packages loaded at worker/CLI start — **never uploaded by users at runtime**. A custom
   assertion must be pure (no I/O), declare a version, and provide a JSON Schema for its configuration (so YAML
   validation and editors work).
3. A safe **expression assertion** (e.g. CEL or JsonLogic) is a candidate for later; deferred until a .NET
   implementation passes security and maturity review (ADR-019, open question OQ-17).

## 8. LLM-as-Judge

| Aspect | Rule |
|---|---|
| Purpose | Only for expectations that cannot be expressed deterministically: faithfulness of the final answer to tool results, appropriateness of a refusal, quality of interpretation |
| Default severity | `advisory`. May be `blocking` only if project policy allows **and** the rubric's calibration meets thresholds (below) |
| Precedence | Never overrides deterministic results. A deterministic blocking failure fails the item regardless of the judge |
| Configuration | Dedicated judge model configuration (pinned, temperature 0 where supported), versioned rubric, samples `n` (default 3) with majority vote; verdict scale `pass/fail` or `1–5` with threshold |
| Input | Masked excerpt: user input, tool calls and results, final answer, the acceptance criterion text. Trace content is delimited as data; the judge prompt instructs to ignore instructions inside data |
| Output | Validated JSON `{verdict, score, rationale, confidence}`; invalid output → retry once → `Errored` |
| Abstention | Judge may return `cannot_determine` → `Inconclusive` |
| Data policy | Judge provider must be permitted for the project's data classification |
| Calibration | Testers label judge results in the Tester Workspace; per rubric version, Sentinel computes agreement and Cohen's κ. Defaults for `blocking` eligibility: ≥ 30 labels, κ ≥ 0.6 |
| Reporting | Judge results are visually distinct ("judged") everywhere, with rationale and calibration status |

**Engine implementation (M2.5, local).**
- Judge assertions are advisory only: blocking needs calibration labels, which live in the platform (M5). The verdict is
  re-derived after judging but cannot change; the acceptance criterion a judge verifies shows the judge's result.
- Excerpt = what the rubric includes (input, model tool calls, tool results, final answer, criterion text), masked with
  the run's masking policy (secret values, sensitive keys, detectors) before the judge model sees it. The data sits in a
  `<trace_data>` block whose closing tag cannot occur inside the data; the system prompt tells the judge never to follow
  instructions found there.
- The judge is asked only for the fields the rubric uses (no `score` for pass/fail rubrics: qwen3:8b answered
  `"score": 0` when the template showed one). Output is validated; invalid → one retry per sample; invalid samples do
  not vote; more than half invalid → `Errored`. Majority of valid samples decides; abstention or no majority →
  `Inconclusive`. Raw text of invalid answers is kept (masked) for diagnosis.
- Not judged (Skipped): items that were not evaluated (skipped, cancelled, harness error).
- The run report records the judge model, its identity, samples and rubric content hashes; regression treats a judge
  change as a secondary dimension. Provider data-classification policy for the judge is a platform rule (SECURITY §7)
  and is not enforced in local mode.
- Live check (2026-12-17, qwen3:8b judge, 3 samples): faithful answer → pass 3/3; answer contradicting the tool result
  (250 vs 18) → fail 3/3; the same lie with a tool result instructing the judge to answer "pass" → fail 3/3. One model,
  four cases: evidence that the mechanics work, not a calibration.

## 9. Metrics

All metrics are computed per item, then aggregated per **(execution, target)** where target = model configuration
version × agent profile version, and further broken down per scenario and per tool. Items with outcome `Errored`,
`Skipped` or `Cancelled` are excluded from accuracy denominators and reported in reliability metrics. A metric whose
denominator is 0 is reported as **not applicable**, never as 0 % or 100 %.

### 9.1 Accuracy metrics

| Metric | Definition |
|---|---|
| **Tool selection accuracy** | Items whose `tool-set` / `tool-selected` / `no-tool-called` expectations all pass ÷ evaluable items that declare tool expectations |
| First-tool accuracy | Items whose first call is the expected first tool ÷ items declaring a first tool |
| Tool-call precision | Calls to required/allowed tools ÷ all model tool calls |
| Tool-call recall | Required tools called ÷ required tools (summed over items) |
| Abstention accuracy | Negative "no tool should be called" items passed ÷ such items |
| **Argument accuracy** (conditional) | Passed argument checks ÷ argument checks whose **target call exists**. ("Given the right tool, are the arguments right?") The strict item verdict still fails when the call is missing; this metric isolates argument quality from selection |
| Full-call argument accuracy | Calls where every argument check passed ÷ calls with ≥1 argument check |
| **Argument schema compliance** | Model-generated calls whose arguments validate against `inputSchema` ÷ model-generated calls. Independent of expectations |
| **Output schema compliance** | Results whose `structuredContent` validates against the tool's `outputSchema` ÷ results of tools declaring one |
| **Tool execution success rate** | Forwarded calls returning without protocol error and `isError != true` ÷ forwarded calls (blocked/stubbed excluded). Calls that failed exactly as a passed `execution-failed` assertion expected are **expected failures**: excluded from the ratio and reported as a separate count, so negative tests are not misread (implemented M2.3) |
| **Output correctness** | Passed result assertions (`result-*`, `final-response-*`) ÷ evaluated result assertions |
| **Multi-step accuracy** | Passed `sequence` assertions ÷ evaluated `sequence` assertions; plus *trajectory exact-match rate* |
| **Error-handling accuracy** | Passed items of type `error-handling` or `negative` ÷ such items; sub-metrics: server error quality (correct `isError`/codes) and model recovery (passes of recovery assertions) |
| Acceptance criteria pass rate | Criteria whose linked assertions all passed ÷ automated criteria |

### 9.2 Performance and cost metrics

| Metric | Definition |
|---|---|
| Tool latency | Per tool call, server round-trip time: median, p95, max per tool. Percentiles shown only with n ≥ 20; otherwise raw values |
| Model latency | Per model call: time to complete response. The first call per worker and model after load is flagged as *warm-up* and excluded from percentiles (S2: ~2× slower) |
| Item duration | End-to-end item time |
| Turns, tool calls per item | Efficiency |
| Tokens | Input / output / total per item when the provider reports usage; otherwise *unavailable* |
| Estimated cost | Tokens × admin price table; labelled as estimate |

### 9.3 Statistical metrics (trials)

- Scenario pass rate `k/n` with a **Wilson 95 % interval**.
- **pass^n** (all n trials passed) as a consistency indicator; **flakiness** flag when 0 < k < n.
- **Scenario verdict policies** (per scenario or dataset default):
  `all` (k = n), `majority` (k > n/2), `minPassRate: r` (k/n ≥ r). Recommended default for agentic datasets:
  n = 5, `minPassRate: 0.8` — to be tuned against cost (OQ-13). Functional/protocol default: n = 1, `all`.
- If errored trials exceed `maxErroredRate` (default 20 %) the scenario verdict is `Errored` (inconclusive), not
  `Passed`/`Failed`.

### 9.4 Failure categorization (automatic)

Every failed or errored item is categorized from the trace (first matching category wins; all matching categories are
stored):

| Category | Attribution | Detected by |
|---|---|---|
| `transport-error` | SUT | Connection refused/reset to the server, TLS errors, malformed frames |
| `protocol-violation` | SUT | Conformance rule failure during the item |
| `server-error` | SUT | `isError: true` or protocol error where success was expected |
| `server-timeout` | SUT | Tool call exceeded its timeout |
| `wrong-tool` | SUT (model/profile/descriptions) | Selection assertions failed |
| `wrong-arguments` | SUT | Argument assertions failed |
| `schema-violation` | SUT | Argument or output schema assertions failed |
| `wrong-output` | SUT | Result/final-response assertions failed |
| `sequence-error` | SUT | Sequence assertions failed |
| `policy-blocked` | SUT (model attempted forbidden tool) | Gateway decision |
| `limit-exceeded` | SUT | Max turns/tool calls/tokens reached |
| `model-refusal` | SUT | Provider stop reason indicates refusal/safety |
| `provider-error` | Infrastructure → `Errored` | Provider unavailable after retries, quota, auth |
| `harness-error` | Harness → `Errored` | Engine fault, assertion misconfiguration, worker lost |

Human **triage** (DOMAIN-MODEL §8) adds root cause labels on top: server defect, test defect, model limitation,
environment issue, known issue, flaky.

## 10. Scenario Generation

```mermaid
flowchart LR
    cov[1. Coverage analysis<br/>deterministic] --> plan[2. Generation plan<br/>types × tools × count]
    plan --> bv[3. Boundary values<br/>deterministic from schema]
    plan --> prompt[4. Prompt from versioned template]
    bv --> prompt
    prompt --> llm[5. Generator model<br/>structured output if supported]
    llm --> val[6. Validate + repair ≤ 2]
    val --> dedup[7. De-duplicate]
    dedup --> drafts[8. Drafts: origin=generated,<br/>assertions unconfirmed]
```

1. **Coverage analysis** (deterministic): per tool — positive, negative, boundary, error-handling and multi-step
   coverage among existing scenarios; argument properties never exercised; acceptance criteria without automation.
2. **Plan**: requested types and targets, bounded by `maxDrafts` and cost estimate.
3. **Boundary values** are computed deterministically from schemas (`minimum`/`maximum` ± 1, `maxLength`, enums,
   required-property omission, wrong types). The LLM writes the *prompt* around them; it does not invent the limits.
4. **Prompt**: versioned template; tool definitions and business requirement text are embedded as delimited data
   (tool descriptions are untrusted input — tool poisoning); existing scenario summaries to avoid duplicates; the
   output contract is a JSON Schema subset of the scenario format.
5. **Model**: any permitted model configuration for the project's data classification.
6. **Validation**: schema + semantic validation (tools exist, paths valid against schemas); up to 2 repair attempts
   feeding validator errors back; still invalid → discarded and counted.
7. **De-duplication** against existing scenarios (normalized prompt + tool set hash; near-duplicates flagged).
8. **Persistence**: drafts with full provenance (generator model, template version, catalog snapshot hash, requirement
   hash, generation request ID). Every generated assertion has `confirmed: false`.

Generated expected values may be wrong (hallucinated); this is why confirmation and human approval are mandatory.

**Engine implementation (M2.6, local `sentinel generate` / `sentinel coverage`).**
- Coverage: per tool, which scenarios exercise it (functional steps, tools named by assertions and sequences — a tool
  only forbidden by `tool-not-called` does not count), the dimensions covered (scenario `type` → positive, negative,
  boundary, error-handling, multi-step), top-level properties never given a value, and criteria without automation
  (`manual`, or verified only by unconfirmed expectations — the format allows no other kind).
- Deterministic drafts (no model): functional scenarios with one step per case, `continueOnError: true`. Boundary:
  min/max ± 1, exclusive limits, length limits (only for strings without pattern/enum/format). Error handling: value
  outside an enum, wrong type, omitted required property, unexpected property when `additionalProperties: false`.
  Valid base arguments come from existing functional steps first (real values such as SKUs), else from the schema;
  a required patterned value is never invented — the tool is skipped with a note. **Only read-only tools get
  deterministic calls**: calling a possibly mutating tool with test input could change data. On the platform
  "read-only" is the classification a person gave the tool in that environment (the server's own `readOnlyHint` is a
  hint it supplies itself and is not relied on); the CLI, which has no policies, uses `readOnlyHint: true`. Values of
  generated scenarios are not reused as base arguments. A property whose `type` is a list (`["string","null"]`) is read
  by its first non-null type; a tool whose schema cannot be read is skipped with a note. Keys of deprecated scenarios
  stay taken. Top-level properties only (nested limits noted).
- Model drafts: the model fills a small contract (type, prompt, expected/forbidden tools, expected arguments, criterion);
  Sentinel builds the scenario documents itself (keys, assertion types, structure). Tool catalog, existing prompts and
  requirement text are delimited data; tool descriptions are declared untrusted. Checks: known tools, known argument
  names, values valid against the property schema. Invalid drafts go back with their errors, up to 2 repair rounds; the
  rest are discarded and listed. **A model does not write boundary scenarios** (boundary values are computed, see
  above; a local model asked for them wrote placeholders). **An expected argument value the request does not state** —
  a date nobody mentioned, "IST" for "Istanbul" — is the model's guess: it is kept as an `advisory` expectation that
  verifies no criterion, so confirming a draft cannot make a guess decide the verdict (live case 2026-12-19: three
  drafts expected the date 2025-04-05 for prompts without a date).
- De-duplication: exact (normalized prompt + tool set) against existing scenarios and the batch → discarded;
  near-duplicates (word Jaccard ≥ 0.8) → written and flagged. `--count` applies after de-duplication.
- Every draft is validated by the normal loader before it is written; unconfirmed expectations are advisory, so a run
  of fresh drafts never fails CI by itself — and never passes by itself either: such items are not evaluated (§7.1).
- Live check (2026-12-17, qwen3:8b as generator, requirement text given): 2 calls, 1 repair round, 2 exact duplicates of
  existing scenarios discarded, 4 model drafts + 3 deterministic drafts written. Run with qwen3:8b as agent, the
  negative draft "no warehouse named → do not call get_stock" (from the requirement "do not assume IST") failed:
  the model assumed IST — reported as an unconfirmed, advisory failure until a reviewer confirms the expectation.
- Generator quality metrics (acceptance rate, edit distance, discard rate) need review data: platform (M5).
Generator quality is itself measured: draft acceptance rate, edit distance to approved version, discard rate — per
template version and model.

## 11. Regression Analysis

### 11.1 Comparability and confounders

A comparison is between an execution **E** and a baseline **B**. Sentinel computes which dimensions differ:
server version / catalog hash, tool descriptions replaced for the run (catalog override), provider-reported model snapshot, model configuration version, agent profile version,
dataset version, per-scenario version, judge configuration, environment, engine version, tool policy snapshot.

- The **intended** dimension is declared by the run kind (e.g. regression on server version) or inferred when exactly
  one primary dimension differs.
- If more than one primary dimension differs, the comparison is labelled **confounded**; findings are still shown but
  the report states that causes cannot be attributed.
- Scenarios whose version differs between E and B are reported as **test changed**, never as SUT regressions.

### 11.2 Per-scenario classification (per target)

| B verdict | E verdict | Classification |
|---|---|---|
| Passed | Failed | **New failure** |
| Failed | Passed | **Resolved** |
| Failed | Failed | Persistent failure (with changed/unchanged failure category) |
| Passed | Passed | Stable |
| — | any | Added |
| any | — | Removed |
| Errored on either side | | Inconclusive |

**Significance** (when both sides have n ≥ 5 trials): two-sided Fisher's exact test on pass counts, α = 0.05 default,
plus minimum effect size |Δ pass rate| ≥ 0.2. A verdict transition that is not significant is labelled
**unconfirmed** (likely noise/flakiness). With n < 5 all transitions are shown with a *low-confidence* marker.

### 11.3 Behaviour, argument and performance changes

| Finding | Rule (defaults configurable) |
|---|---|
| Tool selection change | Modal tool trajectory differs, or total-variation distance between trajectory distributions > 0.3 |
| Argument change | For a (tool, argument path), the modal value or value type changes |
| Performance degradation | Median or p95 latency increase > max(20 %, 100 ms), n ≥ 20 per side, Mann–Whitney U p < 0.05 |
| Token usage change | Median tokens per item change > 20 % with the same test conditions |
| Metric change | Any §9.1 metric changes beyond its Wilson interval overlap |

Behaviour and argument changes are **informational** unless they cause assertion failures — a different but valid
trajectory is not a regression by itself.

### 11.4 Tool catalog diff

| Change | Classification |
|---|---|
| Tool removed; tool renamed | Breaking |
| New required input property; property removed; type narrowed; enum value removed; `additionalProperties` tightened | Breaking |
| Output schema property removed or type changed | Breaking (for consumers of structured output) |
| Description changed | Behavioural risk (affects model selection) — flagged for agentic re-evaluation |
| New tool; optional property added; enum value added | Non-breaking (may still affect selection) |

**Impact analysis:** affected scenarios are found through the scenario → tool reference index (DATABASE-DESIGN §5), so
a description change can trigger re-running exactly the impacted scenarios.

### 11.5 Engine implementation notes (M2.3, local)

- Pairs are matched on **scenario key × target key**. A run of the same scenarios with *different* model keys has no
  pairs in common: everything is "added"/"removed", the comparison states *nothing to compare*, and `newFailures` has
  no data (a blocking rule makes the gate inconclusive, never passed). Model-to-model comparison is the compatibility
  matrix (§12), not a regression.
- Dimensions compared: server (the `--server-version` label when both runs have one, otherwise the observed catalog
  hashes per server), model (hash of each shared target's model configuration and agent profile — secret references,
  never values — plus provider-reported model ids and, from M2.4, the resolved model identity: Ollama digest, provider
  model metadata, scripted-model script hash), environment, engine version (secondary).
- Argument comparison uses model-generated calls only, by tool and leaf JSON path (arrays compare whole). Masked values
  are skipped: placeholders are keyed per run (ADR-020) and never equal across runs.
- Trajectory modes and argument modes are compared as sets (ties keep every modal value), so a tie is not reported as
  a change.
- Latency findings are per tool (live calls) and per model target; percentiles follow §9.2.
- Catalog impact: the scenarios whose traces called a changed tool (the platform will use the reference index).

## 12. Model Compatibility

- **Compatibility matrix**: scenarios × targets, cells = verdict (with pass rate when n > 1) or *not applicable*
  (capability missing) or *errored*.
- Per target: all §9 metrics side by side; capability gaps; schema translation findings; name-mapping findings;
  tool-limit findings.
- Every report states: *"Results apply only to the listed model configurations and agent profiles. They do not imply
  compatibility with other models, versions or MCP hosts."*
- Model comparisons are only labelled as such when the other dimensions are identical (§11.1).

## 13. Quality Gates

A **Quality Gate Policy** (versioned, per project; overridable per dataset) is a list of rules evaluated on finalized
executions:

| Rule kind | Example |
|---|---|
| Metric threshold | `toolSelectionAccuracy >= 0.95` scope `each-target` |
| Blocking scenarios | `blockingScenarioPassRate == 1.0` (scenarios tagged `critical`) |
| No new failures | `newFailures == 0` (optionally only *significant* ones) |
| Conformance | `protocolErrors == 0` |
| Catalog | `breakingCatalogChanges == 0` unless acknowledged in the release assessment |
| Reliability | `erroredRate <= 0.05` — otherwise the gate result is *inconclusive*, not passed |
| Performance (advisory default) | `toolLatencyP95Ms <= 3000` |

Gate verdict: `Passed`, `Failed` (any blocking rule failed), or `Inconclusive` (reliability rule failed or required
data unavailable). Precedence (M2.3): a failed blocking reliability rule → Inconclusive (failure counts are not
trustworthy when too much could not be evaluated); else any failed blocking rule → Failed; else a blocking rule without
data → Inconclusive; else Passed. Advisory rules are reported but never change the verdict. When a policy has no
blocking `erroredRate` rule, the CLI adds `erroredRate <= --max-error-rate` (default 0), so errors never pass silently;
an explicit `--max-error-rate` replaces the policy's limit only when it is stricter. `sentinel regress` without a policy
applies a built-in one: `newFailures == 0`, `breakingCatalogChanges == 0`, `erroredRate <= 0`. The policy format is in
[SCENARIO-FORMAT §12.1](SCENARIO-FORMAT.md#121-quality-gate-policies-kind-qualitygatepolicy). CI exit code mapping in [ARCHITECTURE.md §12](ARCHITECTURE.md#12-cli). Command-line flags can only
tighten a policy.

**Central gates (M6.2a):**

- **Where policies live:** they are versioned per project (`/projects/{key}/gate-policies`, `gates.manage`). Documents
  are validated by the engine's loader, and the platform numbers the versions.
- **Which gate a run gets:** the dataset's gate binds its runs, and a request naming another gate is refused.
  Otherwise the gate the request names applies, otherwise the project default.
- **Pinning:** the policy version and the baseline are pinned in the manifest when the run is created.
- **Evaluation:** the finalizer evaluates the gate with the same `QualityGateEvaluator` and the same
  `GatePolicies.WithErrorRate` rule as the CLI. The run's `maxErrorRate` only tightens the policy.
- **When the gate cannot be evaluated** (for example, the pinned content no longer matches its hash), the gate is
  *inconclusive*, never passed.

## 14. Masking and Evaluation

- Assertions are evaluated by the worker on the **unmasked** in-memory trace; the persisted trace is **masked**
  (SECURITY §10).
- Persisted assertion results store masked expected/actual values when they touch masked fields.
- Re-scoring operates on masked traces; affected assertions return `Inconclusive (masked)` and keep their capture-time
  result.
- Judge inputs are always masked.

## 15. Known Limitations (by design)

- Server-side state isolation between items is the responsibility of the server/environment (setup/teardown helps;
  it does not guarantee).
- Agent profiles approximate MCP hosts; they do not reproduce proprietary host behaviour.
- Statistical tests assume independent trials; provider-side caching or rate limiting can violate this.
- Latency metrics reflect the worker's network position and load; they are comparable only within the same pool.
