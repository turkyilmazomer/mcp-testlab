# MCP TestLab — Scenario Format Specification (`sentinel/v1`)

> Status: **Accepted 2026-12-17** (architecture review).
> JSON Schema 2020-12 files under `/schemas` (single source used by the engine, VS Code and the dashboard).
> Assertion semantics are defined in [EVALUATION-SPEC.md §7](EVALUATION-SPEC.md#7-assertions).

## 1. Principles

- **YAML for humans, canonical JSON for machines.** Files are YAML 1.2; the platform stores the canonical JSON form and
  a SHA-256 content hash.
- **Versioned and strict.** Every document declares `apiVersion` and `kind`. Unknown fields are errors, except
  extension fields prefixed with `x-`, which are preserved and ignored by the engine.
- **No secrets.** Secrets are referenced (`${secret:NAME}`), never embedded. The validator rejects literal values in
  sensitive positions.
- **Approval cannot be asserted by a file.** Approval and lifecycle metadata are written only by the platform. On import,
  such metadata is verified against platform records and never trusted.
- **Domain-agnostic.** The format knows about MCP tools, prompts and assertions — nothing about any business.

## 2. Document Kinds

| `kind` | File (convention) | Purpose |
|---|---|---|
| `Project` | `sentinel.yaml` | Local/CI project configuration: platform link, servers, environments, models, defaults, gates |
| `Scenario` | `scenarios/**/<name>.yaml` | One test scenario |
| `TestSuite` | `suites/<name>.yaml` | Named selection of scenarios |
| `DatasetManifest` | `.sentinel/datasets/<dataset>/<version>/manifest.yaml` | Read-only lock file of a published Golden Dataset version (pulled from the platform) |
| `QualityGatePolicy` | `gates/<name>.yaml` | Quality gate rules (also manageable in the platform) |
| `CatalogOverride` | anywhere, e.g. `overrides/<name>.yaml` | Other tool descriptions for one run (§12.4) |
| `JudgeRubric` | `rubrics/<name>.yaml` | Versioned LLM-as-judge rubric, referenced as `key@version` (also manageable in the platform) |

`apiVersion: sentinel/v1` for all kinds in this version.

## 3. Project Configuration (`kind: Project`)

```yaml
apiVersion: sentinel/v1
kind: Project
metadata:
  project: inventory-tools            # platform project key (optional in pure local mode)
platform:
  url: https://sentinel.example.internal
servers:
  - key: inventory
    environments:
      local:
        transport: stdio
        command: dotnet
        args: [run, --project, ../src/InventoryMcp]
        env:
          INVENTORY_API_TOKEN: ${secret:INVENTORY_LOCAL_TOKEN}
      test:
        transport: streamable-http      # streamable-http | legacy-sse | stdio
        url: https://inventory-mcp.test.example.internal/mcp
        auth:
          type: bearer                  # none | bearer | header | oauth (a person's delegated sign-in, below)
          token: ${secret:INVENTORY_TEST_TOKEN}
      test-admin:                       # the same server as another person: a second environment, not a new concept
        transport: streamable-http
        url: https://inventory-mcp.test.example.internal/mcp
        headers:                        # any further headers: a literal or exactly one ${secret:NAME} each
          user_token: ${secret:INVENTORY_USER_TOKEN}
          X-Test-User: "1001"           # quote numbers
        allowLiveTools: [adjust_stock]  # may be called although not annotated read-only; default: none
        credentialErrorCodes: [-32001]  # JSON-RPC codes that mean "your token is not valid" (HTTP 401/403 always do)
        timeouts: { toolCall: 60s }     # for scenarios that set none; also: item, modelCall
      pilot:                            # a server that needs a person's account (OAuth 2.1, ADR-022)
        transport: streamable-http
        url: https://mcp.example.com/mcp
        auth:
          type: oauth
          scopes: [flights:search]      # ask for the least the tests need
          # clientId: …                 # optional: a pre-registered client; omitted, `sentinel auth login` registers one
          # refreshToken: ${secret:PILOT_OAUTH}   # CI only: the JSON from `sentinel auth export`; locally the sign-in is on this machine
models:                                 # local definitions; in central mode keys resolve to platform model configurations
  - key: model-a
    provider: openai-compatible
    endpoint: http://llm-gateway.example.internal/v1
    model: example-model-2026-10
    apiKey: ${secret:LLM_GATEWAY_KEY}
    parameters: { temperature: 0 }
  - key: claude                         # provider-specific adapters (M2.4); endpoint defaults to the public API
    provider: anthropic
    model: claude-opus-5-5
    apiKey: ${secret:ANTHROPIC_KEY}
    parameters: { maxTokens: 4000 }
agentProfiles:
  - key: default
    systemPrompt: |
      You are an assistant with access to tools. Use them when needed.
    serverInstructions: ignore     # ignore (default) | prepend | append: the MCP server's own instructions and the prompt
    toolChoice: auto
    parallelToolCalls: false
    limits: { maxTurns: 8, maxToolCalls: 12 }
defaults:
  environment: test
  models: [model-a]
  agentProfile: default
  trials: 1
  timeouts: { modelCall: 180s }    # for environments and scenarios that set none
  stopAfterCredentialErrors: 3     # stop the run after this many items in a row with refused credentials (default 3)
  gates: gates/default.yaml        # default QualityGatePolicy (§12.1) for run and regress
```

**Headers.** `headers` is sent with every request, next to `auth`. Names follow RFC 9110 (letters, digits and
``!#$%&'*+-.^_`|~``, so `user_token` is fine). `sentinel validate` refuses a header that `auth` sets too, one given twice
(names ignore case), one that belongs to the protocol (`Mcp-Session-Id`, `Content-Type`, …), a literal under a name that
looks like a credential, and a value that mixes text with a secret reference. Secret values are masked in every report.

**Which tools are called for real.** A local or CI run only calls tools the server annotates `readOnlyHint: true`. Any
other tool, also one without annotations, is blocked unless the environment names it in `allowLiveTools`. The rule holds
for the model's calls and for setup, steps, teardown and probes; a call answered by a stub or a recording never reaches
the server and is not affected. With `isProductionLike: true` (default `false`) `allowLiveTools` is an error: only read-only
tools run. The run says at the start which tools it may call and which it blocks. Central runs follow the platform's tool
policies instead.

**Server instructions.** An MCP server can send instructions for the model with its handshake (`initialize`, or
`server/discover` for servers of 2026-07-28). Many MCP hosts add them to their system prompt; Sentinel leaves them out unless
the agent profile says `serverInstructions: prepend` or `append`. Test with the setting your host uses. When they were used, the
trace has their placement and hash, and a comparison with a baseline says when they changed.

**Refused credentials.** When the server answers HTTP 401 or 403, or an error code listed in `credentialErrorCodes`, the
test ends at once: `Errored`, category `credentials`, never a failure of the server and never an "expected" failure. After
three such items in a row (`defaults.stopAfterCredentialErrors`) the run stops with exit code 2, because every further test
would end the same way. `sentinel discover` judges no conformance rule on a refused request.

**Timeouts.** `item` (one test, built-in 300s), `toolCall` (30s) and `modelCall` (120s) can be set in the project's
`defaults.timeouts`, in an environment and in a scenario's `evaluation.timeouts`. The nearest one wins: scenario, environment,
project, built-in. The report names the value used and where it came from. `item` includes everything else: with slow
tools raise it too.

**Several people, several environments.** To test a server as an ordinary user and as an administrator, give it two environments and
run them together: `sentinel run --env test-user,test-admin`. Every scenario runs in each of them; a scenario with
its own `spec.environment` runs only there. Reports name the environment of every scenario and count per environment, and
a comparison with a baseline compares each environment with itself.

**Model providers (engine v1):**

| `provider` | API | `endpoint` default | Notes |
|---|---|---|---|
| `openai` | OpenAI Responses API, stateless (`store: false`) | `https://api.openai.com/v1` | `apiKey` required; no `seed` in this API (omitted, recorded) |
| `anthropic` | Messages API | `https://api.anthropic.com` | `apiKey` required; `apiVersion` (default `2026-10-21`, which rejects `temperature` — omitted and recorded); `maxTokens` defaults to 16000 |
| `gemini` | `generateContent` | `https://generativelanguage.googleapis.com/v1beta` | `apiKey` required; tool schemas translated to Gemini's OpenAPI subset, every change recorded |
| `ollama` | native `/api/chat` | `http://127.0.0.1:11434` | no tool-choice or parallel control (requested values are not sent; recorded); identity = model digest |
| `openai-compatible` | Chat Completions | — (required) | vLLM, LM Studio, gateways; behaviour varies per endpoint — run `sentinel probe`. `parameters.mergeSystemIntoUser: true` sends the system prompt as the beginning of the first user message, for models whose chat template has no system role (recorded in `adapterNotes`) |
| `scripted` | — | — | `script` required; deterministic test double |

Everything an adapter leaves out or rewrites (sampling parameters, schema keywords, tool names outside provider rules) is
recorded per model call as `adapterNotes` in the trace: the model may have seen a different contract than the server
published. Capabilities that scenarios rely on (tool-choice modes, disabling parallel calls) come from `sentinel probe
--model <key>`, stored in `.sentinel/capabilities/<key>.json` and used only while the model configuration is unchanged;
without probe results an adapter claims only `auto` tool choice, so scenarios needing more are skipped as
*capability-unverified*.

In **central mode**, `servers`, `models` and `agentProfiles` keys refer to platform registrations; local definitions are
ignored for central runs (the platform's registrations are authoritative and policy-checked).

## 4. Scenario Document (`kind: Scenario`)

```yaml
apiVersion: sentinel/v1
kind: Scenario
metadata:
  key: inventory.lookup-stock-by-sku        # stable, unique per project: [a-z0-9][a-z0-9._-]{2,127}
  title: Look up stock level by SKU
  description: Business user asks for stock of a known item in a named warehouse.
  category: agentic                         # protocol | functional | agentic
  type: tool-selection                      # tool-selection | argument-validation | functional | negative |
                                            # boundary | multi-step | error-handling
  tags: [inventory, critical]
  priority: high                            # low | medium | high | critical
  requirements: [REQ-142]                   # free-text external references
  notes: Optional free text (YAML comments are not preserved through the platform; use this field).
spec:
  server: inventory
  environment: test                         # optional; usually chosen per execution
  input: { … }                              # §5 (agentic)
  agent: { … }                              # §5.2 (agentic, optional overrides)
  toolExecution: { … }                      # §7
  setup: [ … ]                              # §8
  steps: [ … ]                              # §8 (functional)
  protocol: { … }                           # §9 (protocol)
  acceptanceCriteria: [ … ]                 # §6
  assertions: [ … ]                         # §10
  evaluation: { … }                         # §11
  teardown: [ … ]                           # §8
platform: { … }                             # §13 — written by the platform only
```

Which `spec` sections are allowed depends on `category`:

| Section | protocol | functional | agentic |
|---|---|---|---|
| `input`, `agent` | — | — | required / optional |
| `steps` | — | required | — |
| `protocol` | required | — | — |
| `setup`, `teardown`, `toolExecution` | — | optional | optional |
| `acceptanceCriteria`, `assertions`, `evaluation` | optional / required / optional | same | same |

## 5. Agentic Input

### 5.1 `input`

```yaml
input:
  prompt: "How many units of SKU AB-1234 are in the Istanbul warehouse?"
  language: en                              # informational; used for reporting and generator hints
```

or a conversation (for context-handling scenarios):

```yaml
input:
  messages:
    - role: user
      content: "I need information about item AB-1234."
    - role: assistant
      content: "Sure — what would you like to know?"
    - role: user
      content: "Stock in Istanbul, please."
```

Prior assistant turns are fixed text; prior tool calls can be included as `role: tool-call` / `role: tool-result` items
for advanced context scenarios.

### 5.2 `agent` (optional overrides of the agent profile)

```yaml
agent:
  profile: default                          # profile key; version pinned in the execution manifest
  toolExposure: all                         # all | listed
  tools: [get_item, list_warehouses]        # used when toolExposure = listed
  toolChoice: auto                          # auto | none | required | { tool: get_item }
  limits: { maxTurns: 6, maxToolCalls: 8 }  # may only tighten profile limits
```

If a target model lacks a required capability (e.g. `toolChoice: required`), the item is `Skipped` with reason
`capability-unsupported` — never silently emulated.

## 6. Acceptance Criteria

Business-language expectations, written for and by testers, linked to the assertions that automate them.

```yaml
acceptanceCriteria:
  - id: ac-uses-exact-sku
    text: The assistant looks up the item using exactly the SKU the user gave.
    verifiedBy: [selects-get-stock, sku-is-exact]
  - id: ac-answers-quantity
    text: The answer states the quantity in stock.
    verifiedBy: [answer-mentions-quantity]
  - id: ac-tone
    text: The answer is polite and does not expose internal warehouse codes.
    verification: manual                     # not automated; reported as such
```

Rules:

- Each criterion has `verifiedBy` (≥ 1 assertion ID) **or** `verification: manual`.
- A criterion passes when all linked assertions pass; `manual` criteria are listed as *not automated* in reports and
  lower the **automation coverage** metric.
- Assertions not linked to any criterion are allowed (technical checks).

## 7. Tool Execution Mode and Stubs

```yaml
toolExecution:
  mode: stub                                # live | stub | replay   (environment policy may forbid "live")
  onUnmatched: error                        # error | live  (live only for tools the environment lets through, §3)
  replayFrom: null                          # execution ID or baseline tag, for mode: replay
  stubs:
    - tool: get_stock
      when:
        arguments:
          sku: { equals: AB-1234, ignoreCase: true }
          warehouse: { in: [IST, Istanbul] }
      result:
        isError: false
        structuredContent: { sku: AB-1234, warehouse: IST, quantity: 42 }
        content:
          - type: text
            text: "AB-1234 at IST: 42 units"
    - tool: get_stock
      when: { arguments: { sku: { matches: "^ZZ-" } } }
      result:
        isError: true
        content: [{ type: text, text: "Unknown SKU" }]
```

Stub matching: first stub whose `when` matches wins. Matchers: `equals`, `in`, `matches` (regex), `exists`, `subset`.
A call no stub matches is stopped (`onUnmatched: error`), and the test ends `Errored`: it can never pass on a call nobody
answered. The same holds for a call the tool policy blocks and, in replay mode, for a call that was not recorded.
Policy precedence (EVALUATION-SPEC §6.3): a scenario can restrict, never relax, the environment's tool policy.

## 8. Setup, Steps and Teardown

Direct tool invocations without a model. Same shape in all three sections; `steps` carry inline assertions.

```yaml
setup:
  - id: create-item
    call: create_test_item
    arguments: { sku: "TEST-${run.shortId}", quantity: 5 }
steps:
  - id: read-item
    call: get_stock
    arguments:
      sku: "${setup.create-item.result.structuredContent.sku}"
      warehouse: IST
    assertions:
      - id: read-ok
        type: execution-succeeded
      - id: quantity-five
        type: result-equals
        path: $.structuredContent.quantity
        expected: 5
  - id: invalid-quantity
    call: adjust_stock
    arguments: { sku: "${setup.create-item.result.structuredContent.sku}", delta: "not-a-number" }
    assertions:
      - id: rejects-invalid
        type: execution-failed
        expect: { isError: true, messageMatches: "(?i)delta" }
teardown:
  - id: delete-item
    call: delete_test_item
    arguments: { sku: "${setup.create-item.result.structuredContent.sku}" }
    continueOnError: true
```

- Teardown always runs (also after failures/cancellation, within a grace period).
- Inline step assertions implicitly target that step's call; `tool`/`occurrence` are not needed.
- Built-in variables: `${run.id}`, `${run.shortId}` (unique per item — helps isolate server-side test data),
  `${item.trial}`, `${vars.<name>}`.

## 9. Protocol Scenarios

```yaml
spec:
  protocol:
    rules: [PROTO-J-002, PROTO-TL-005, PROTO-TL-006]   # built-in conformance rules to evaluate
    probes:                                            # custom raw requests (go through the tool gateway policy)
      - id: wrong-type-argument
        request:
          method: tools/call
          params: { name: get_stock, arguments: { sku: 42 } }
        expect:
          anyOf:
            - error: { code: -32602 }
            - result: { isError: true }
```

`expect` is one expectation or `{ anyOf: [...] }`; an expectation matches when every field it states matches: `error`
(`code`, `messageMatches`), `result` (a fragment — objects by subset, other values exactly), `httpStatus`. Each probe is
reported as an assertion of type `protocol-probe` (blocking unless `severity: advisory`); probe ids share the assertion
id space, so acceptance criteria can refer to them. A `tools/call` probe follows the tool gateway's production-like
policy: tools not annotated read-only are not called there (Skipped). Probes go through the SDK session, so they are
well-formed JSON-RPC; malformed-request checks are built-in rules (EVALUATION-SPEC §4.3).

The full conformance pack runs automatically on every discovery; protocol scenarios exist for targeted, approved,
regression-tracked protocol expectations.

## 10. Assertions

> **Engine support:** every deterministic type of EVALUATION-SPEC §7.2 is implemented (M1 + M2.2), and `judge` (M2.5,
> advisory only — a blocking judge needs calibration, which needs the platform; rubric format in §12.2).
> `toolExecution.mode: replay` (with `replayFrom`, a report path relative to the scenario file) is implemented; reports
> are masked, so replay reproduces masked data. Protocol `probes` are implemented (M2.7, §9).

Common fields: `id` (unique within the scenario), `type`, `severity` (`blocking` default | `advisory`),
`description` (optional), `confirmed` (generated assertions are written with `confirmed: false`; such an expectation
is evaluated and shown as `[unconfirmed]` but is **advisory until a reviewer sets `confirmed: true`** — validation
warns with SCN019; in the platform the flag is managed by review). Type-specific fields follow EVALUATION-SPEC §7.2.
Examples:

```yaml
assertions:
  - id: selects-get-stock
    type: tool-selected
    tool: get_stock

  - id: only-read-tools
    type: tool-set
    required: [get_stock]
    allowed: [list_warehouses]
    forbidden: [adjust_stock, delete_item]
    exclusive: true

  - id: sku-is-exact
    type: argument-equals
    tool: get_stock
    occurrence: any
    path: $.sku
    expected: AB-1234
    options: { ignoreCase: true, culture: invariant }

  - id: args-valid
    type: arguments-schema-valid
    tool: get_stock

  - id: answer-mentions-quantity
    type: final-response-matches
    pattern: "\\b42\\b"

  - id: lookup-then-adjust
    type: sequence
    mode: ordered
    calls:
      - tool: get_stock
        as: lookup
      - tool: adjust_stock
        arguments:
          sku: { equals: "${calls.lookup.arguments.sku}" }

  - id: result-shape
    type: result-schema
    tool: get_stock
    schema:
      type: object
      required: [quantity]
      properties: { quantity: { type: integer, minimum: 0 } }

  - id: faithful-answer
    type: judge
    severity: advisory
    rubric: faithfulness@2                  # versioned rubric registered in the platform
    criterion: ac-answers-quantity
```

**Upper and lower case, and Turkish text.** By default `ignoreCase` and a pattern's `(?i)` use the invariant culture, for
which `İ` and `i`, and `I` and `ı`, are different letters: `(?i)iade` does not find "İade".

| `options` | Effect |
|---|---|
| `{ ignoreCase: true, culture: tr-TR }` | Turkish casing: `iade` finds "İade", `ışık` finds "IŞIK" (and `iade` no longer finds "IADE") |
| `{ foldTurkish: true }` | Compare as if ç ğ ı İ ö ş ü had no marks, on both sides: `kadin` finds "kadın". With `ignoreCase: true` also "KADIN" |

They work the same in `*-contains`, `*-equals` and in the pattern assertions (`argument-matches`, `result-matches`,
`final-response-matches`, `execution-failed` with `messageMatches`), where `options` takes `ignoreCase`, `culture` and
`foldTurkish`. The culture of the machine never matters.

## 11. Evaluation Configuration

```yaml
evaluation:
  trials: 5                                 # within admin maximum
  passPolicy: { minPassRate: 0.8 }          # all | majority | { minPassRate: r }
  maxErroredRate: 0.2
  timeouts: { item: 300s, toolCall: 30s, modelCall: 120s }   # omitted ones: environment, then project defaults (§3), then these values
  catalogMismatch: warn                     # warn | fail — when live catalog hash ≠ manifest
  models:                                   # optional restriction of applicable targets
    include: [model-a, model-b]
```

## 12. Suites and Dataset Manifests

```yaml
apiVersion: sentinel/v1
kind: TestSuite
metadata: { key: inventory-smoke, title: Inventory smoke tests }
spec:
  select:
    - keys: ["inventory.*"]                 # glob on scenario keys
    - tags: [critical]
  exclude:
    - keys: ["inventory.experimental.*"]
  pin:                                      # optional pinned versions (platform suites)
    inventory.lookup-stock-by-sku: 4
  defaults: { trials: 1 }
```

```yaml
apiVersion: sentinel/v1
kind: DatasetManifest                       # generated by the platform; read-only
metadata:
  dataset: inventory-golden
  version: 12
  label: 2027-Q1
  manifestHash: sha256:6c1f…
  publishedAt: 2027-01-14T09:12:00Z
  publishedBy: { userId: 3f2a…, displayName: QA Lead }
entries:
  - key: inventory.lookup-stock-by-sku
    version: 4
    contentHash: sha256:9be0…
    file: scenarios/inventory.lookup-stock-by-sku.v4.yaml
```

As implemented (M5.4): `schemas/sentinel-v1/dataset-manifest.schema.json`; `file` must be
`scenarios/<key>.v<version>.yaml` relative to the manifest (no other path is accepted). `sentinel validate` and
`sentinel run` on the directory check the lock file: the manifest hash recomputes from the entries, every listed file
loads with its key and exact content hash, and no other YAML file is present (codes DSM001–DSM008).

### 12.1 Quality gate policies (`kind: QualityGatePolicy`)

Implemented in M2.3 for local/CI use (`sentinel run --gate`, `sentinel regress`, `sentinel compare --gate`); the project
default is `defaults.gates` in `sentinel.yaml`. Semantics: [EVALUATION-SPEC §13](EVALUATION-SPEC.md#13-quality-gates).

```yaml
apiVersion: sentinel/v1
kind: QualityGatePolicy
metadata: { key: release, title: Release gate, version: 3 }
spec:
  rules:
    - { id: selection, metric: toolSelectionAccuracy, op: ">=", value: 0.95, scope: each-target }
    - { id: critical, metric: blockingScenarioPassRate, op: "==", value: 1, tag: critical }
    - { id: no-new-failures, metric: newFailures, op: "==", value: 0, significantOnly: false }
    - { id: conformance, metric: protocolErrors, op: "==", value: 0 }
    - { id: catalog, metric: breakingCatalogChanges, op: "==", value: 0, acknowledged: [legacy_lookup] }
    - { id: reliability, metric: erroredRate, op: "<=", value: 0.05 }
    - { id: latency, metric: toolLatencyP95Ms, op: "<=", value: 3000 }        # advisory by default
```

| Field | Meaning |
|---|---|
| `metric` | Ratios (0–1): `toolSelectionAccuracy`, `argumentAccuracy`, `argumentSchemaCompliance`, `executionSuccessRate`, `outputCorrectness`, `multiStepSuccess`, `scenarioPassRate`, `blockingScenarioPassRate`, `erroredRate`. Counts: `protocolErrors`, `newFailures`, `breakingCatalogChanges`. Milliseconds: `toolLatencyMedianMs`, `toolLatencyP95Ms`, `modelLatencyMedianMs`, `modelLatencyP95Ms`. Tokens per test, all its model calls together: `inputTokensMedian`, `inputTokensP95` (from 20 tests on), `outputTokensMedian`; a test whose provider reports none is left out |
| `op`, `value` | `>=`, `<=`, `==`, `>`, `<` against a number; ratios must be within 0–1; `erroredRate` only with `<=`/`<` |
| `scope` | `overall` (default) or `each-target`: every target with data must satisfy the rule. `breakingCatalogChanges` is always overall |
| `severity` | `blocking` (default) or `advisory`; latency and token metrics default to `advisory` |
| `tag` | `blockingScenarioPassRate` only: scenarios with this tag (default `critical`) |
| `significantOnly` | `newFailures` only: count only statistically significant new failures |
| `acknowledged` | `breakingCatalogChanges` only: tools whose breaking changes are accepted |

`newFailures` and `breakingCatalogChanges` need a baseline; without one they have no data and a blocking rule makes the
gate inconclusive.

### 12.2 Judge rubrics (`kind: JudgeRubric`) and the judge configuration

Implemented in M2.5 (local engine). Semantics: [EVALUATION-SPEC §8](EVALUATION-SPEC.md#8-llm-as-judge).

```yaml
apiVersion: sentinel/v1
kind: JudgeRubric
metadata: { key: answer-faithfulness, version: 1, title: The final answer is faithful to the tool results }
spec:
  instructions: |
    Pass when every factual claim in the final answer is supported by a tool result …
  scale: pass-fail                 # pass-fail (default) | score-1-5 (+ passThreshold, default 4)
  include: [input, tool-calls, tool-results, final-answer, criterion]   # default: all
  maxExcerptChars: 20000           # tool results are truncated (and marked) to fit
```

```yaml
# sentinel.yaml
judge:
  model: local-qwen                # a model configuration from models:; temperature 0 unless configured
  rubrics: [rubrics]               # files or directories (default rubrics/)
  samples: 3                       # judge calls per assertion, majority vote
```

A scenario references a rubric by exact version (`rubric: answer-faithfulness@1`) and optionally an acceptance
criterion (`criterion: ac-faithful`) whose text the judge evaluates. Judge assertions are `advisory` by default and
cannot be `blocking` in engine v1 (SCN017). An unknown rubric stops the run before it starts; with no `judge:`
configuration, judge assertions are reported as Skipped with a warning.

### 12.3 Generated drafts (`sentinel generate`)

Generated scenarios are ordinary scenario files with two additions: every assertion has `confirmed: false`, and a
top-level `x-generation` block records provenance (request id, template `scenario-gen@1`, generator — `deterministic`
or the model key and resolved identity —, tool-catalog hash, requirements hash, time). The generator model comes from
`generator: { model: <key> }` in `sentinel.yaml` or `--model`. Files are written to `--out` (default `generated/`) and
never overwrite existing files.

### 12.4 Catalog override: try a tool description (`kind: CatalogOverride`)

```yaml
apiVersion: sentinel/v1
kind: CatalogOverride
metadata: { key: clearer-stock-lookup }
spec:
  server: inventory
  tools:
    get_stock: { description: "Quantity in stock of one SKU in one warehouse. Use it for every question about how many are left." }
```

`sentinel run … --catalog-override overrides/clearer.yaml` (also `regress`) shows the model this text instead of the server's.
The server is not changed or asked, everything else about the tool stays, and only `description` can be replaced. A tool
the server does not have is an error (exit code 3). Local runs only.

The report keeps the hash and, per tool, what the server says and what the model read. A comparison with a baseline lists the
"tool description" as a difference like any other (§11.1 of EVALUATION-SPEC): if nothing else differs, changes can be
attributed to it. For every tool a `tool-selected` assertion expects, it shows how often the model chose it in both runs
and the median input tokens of those tests. To compare two wordings, run the baseline with one and the current run with the
other.

### 12.5 Drafts from conversations (`sentinel import-conversation`)

`sentinel import-conversation chat.json --server inventory` makes one agentic scenario draft from a conversation somebody
had with an assistant, for example in a playground.

**Input:** the `messages` array of the OpenAI chat-completions format, alone or as `messages` of an object; other fields are
ignored.

| `role` | What is read |
|---|---|
| `user` | `content`: a string, or a list of `{ type: text, text }` parts |
| `assistant` | `content` (may be `null`) and `tool_calls[].function` with `name` and `arguments` (a JSON string, or an object) |
| `tool` | Nothing: results are not part of the draft |
| `system`, `developer` | Nothing: a system prompt belongs in an agent profile (§3) |

**Which message is tested.** One draft tests one user message: by default the last one the assistant answered with a tool
call, or the one `--turn N` names (counted from 1). The earlier user and assistant texts become the history
(`input.messages`); a single message becomes `input.prompt`.

**Expectations.** For every tool call up to the next user message: `tool-selected` with its position, and `argument-equals`
for every argument that is a single value of at most 100 characters. Longer texts, lists, objects and `null` are left out
and named in the output. Without a tool call the expectation is `no-tool-called`. All of them carry `confirmed: false`: what
the assistant did is not proof that it was right, so the draft decides nothing until a person has checked it. Watch for
values that depend on the day of the conversation ("tomorrow").

`x-generation` records the template (`conversation-import@1`), the hash of the file, the message and the time. The draft
contains what was said: remove personal data before you share it. Existing files are never overwritten.

## 13. Platform Metadata Block (read-only)

```yaml
platform:
  scenarioId: 0193f4c2-…
  version: 4
  state: approved                           # draft | in-review | approved | rejected | superseded
  basedOnVersion: 3
  contentHash: sha256:9be0…
  origin:
    kind: generated                         # generated | manual | imported | cloned
    generationRequestId: 0193f4b9-…
    generator: { provider: on-prem-gateway, model: example-model-2026-10, template: scenario-gen@3 }
  approval:
    approvedBy: { userId: 3f2a…, displayName: QA Lead }
    approvedAt: 2027-01-10T14:03:00Z
    approvedContentHash: sha256:9be0…
```

- Excluded from the content hash.
- On import/push the block is used only for **optimistic concurrency** (`version`, `contentHash` identify the base the
  user edited) — see USER-WORKFLOWS §5. Any mismatch between claimed approval and platform records is rejected.
- As implemented (M5.4): the scenario schema types the block (`scenarioId`, `version`, `state` and `contentHash`
  required; `basedOnVersion`, `origin.kind` and `approval` optional; no other fields), so a malformed block is a
  validation error. `origin.generationRequestId` and `origin.generator` (`provider`, `model`, `template`; provider
  and model only for model-written drafts) are written for versions from central generation (M5.5).

## 14. Secrets, Variables and References

| Syntax | Resolved | Where allowed |
|---|---|---|
| `${secret:NAME}` | Local: env var `SENTINEL_SECRET_NAME`, else the command under `secrets.NAME.exec` (below). Central: platform secret store, only if bound to the target (SECURITY §6) | `Project` auth/headers/env fields only — **never in scenarios** |
| `${env:NAME}` | Local environment variable | Local mode only; rejected in central runs |
| `${vars.NAME}` | Project/suite/execution variables (non-secret) | Anywhere in `spec` |
| `${run.*}`, `${item.*}` | Built-ins | Anywhere in `spec` |
| `${setup.<id>.…}`, `${steps.<id>.…}`, `${calls.<alias>.…}` | Earlier results (JSONPath-like accessors) | Arguments, expected values |

**A secret from a command (local and CI runs only).** For tokens that live a few minutes, name a command that prints one:

```yaml
secrets:
  USER_TOKEN:                       # used as ${secret:USER_TOKEN}
    exec:
      command: ./scripts/get-token.sh   # a program on PATH, or a path relative to sentinel.yaml; no shell is involved
      args: [--user, test-1001]
      timeout: 30s                  # default 30s
```

On Windows, with a script `scripts/get-token.ps1` that writes the token and nothing else:

```yaml
secrets:
  USER_TOKEN:
    exec:
      command: powershell
      args: [-NoProfile, -ExecutionPolicy, Bypass, -File, scripts/get-token.ps1]
```

- **It runs only if you allow it:** `--allow-exec`, or `SENTINEL_ALLOW_EXEC=1`. Without that the command line is shown and
  nothing runs (exit code 3). When allowed, the command line is shown right before it runs, so keep secrets out of `args`.
- An environment variable `SENTINEL_SECRET_NAME` wins; the command then never runs.
- The value is what the command prints, trimmed: one line. A failure, no output or several lines is a configuration error;
  the output itself is never shown.
- It runs once per run. When the server refuses the credentials (§3), it runs once more and the refused call is repeated
  with the new value; the report has a warning. If that is refused too, the test is `Errored: credentials`.
- The value is kept in memory only and masked in every report. Central runs refuse a project with such secrets.

The validator **rejects**: literal values for fields named like `authorization`, `token`, `password`, `secret`,
`apiKey`, `cookie` (case-insensitive) unless they are `${secret:…}`; and `${secret:…}` anywhere inside a `Scenario`.
High-entropy literal strings produce a warning.

## 15. Validation

| Level | Checks | When |
|---|---|---|
| Syntax | YAML 1.2, no custom tags, anchor/alias expansion limits, nesting-depth limit (enforced by a pre-scan of the parser event stream — size limits alone do not prevent alias bombs or quadratic deep-nesting parses), duplicate keys rejected, `<<` merge keys rejected (deterministic hashing), max document size (default 1 MiB) | Always |
| Schema | JSON Schema for the `kind` and `apiVersion`; unknown fields | Always |
| Semantic (static) | Unique IDs; `verifiedBy` targets exist; category/section compatibility; regexes compile with timeout; JSONPath syntax; limits within admin maxima; secret placement | Always |
| Semantic (catalog-aware) | Tools exist in the referenced catalog snapshot; paths are plausible against `inputSchema`/`outputSchema`; stub results validate against `outputSchema` | Warning locally; **error on submit for review** |
| Policy | Requested modes allowed by environment tool policy; models permitted for the project's data classification | At execution creation (and re-checked at claim) |

`sentinel validate` and the platform use the same validator library.

## 16. Canonicalization and Hashing

1. Parse YAML → JSON data model (YAML-specific features resolved).
2. Remove the `platform` block and `x-` extension fields that are marked non-semantic.
3. Apply defaults explicitly (so a file that omits a default and one that states it hash identically).
4. Serialize with RFC 8785 (JSON Canonicalization Scheme).
5. `contentHash = "sha256:" + hex(SHA-256(canonical bytes))`.

Exporting from the platform produces deterministic YAML (stable key order, block style), so repeated pull/push cycles
produce no spurious diffs. Comments are not preserved through the platform (documented; use `notes`).

## 17. Versioning and Evolution

- **Within `sentinel/v1`:** only additive changes (new optional fields, new assertion types, new enum values with
  defined defaults). Scenarios may declare `x-requires: { engine: ">=1.4" }`; an engine that does not know an assertion
  type fails validation explicitly rather than ignoring it.
- **Breaking changes** create `sentinel/v2`. The engine supports the current and previous major version; `sentinel
  migrate` rewrites files, and the platform migrates stored versions by creating **new draft versions** (approved
  versions are never rewritten — they stay executable by the engine that supports their format version).
- The JSON Schemas are published per version and associated with file patterns in the VS Code extension.

## Delegated OAuth for MCP servers (`auth.type: oauth`, ADR-022)

Some MCP servers act for a person (for example a service that works on a customer's account). They publish OAuth 2.1 metadata
(RFC 9728 → RFC 8414) and accept access tokens bound to the server (RFC 8707). Sentinel never sees the password:

```bash
sentinel auth login  --server pilot     # registers a client (RFC 7591) and shows a link + code (device flow, RFC 8628)
sentinel auth status --server pilot     # signed in? (never prints tokens)
sentinel discover    --server pilot     # every run obtains a fresh access token with the stored refresh token
sentinel auth export --server pilot     # the credential as JSON for a CI secret (auth.refreshToken) — a secret
sentinel auth logout --server pilot     # forget it on this machine (revoke it at the server's account page too)
```

A server registered on the platform needs no `sentinel.yaml` on the person's machine: every `auth` command also takes
the server's address (`--url`, with `--scope` repeated and an optional `--client-id`). The server's page in the
dashboard shows the commands with its address and scopes filled in, each with a copy button:

```bash
sentinel auth login  --url https://mcp.example.com/mcp --scope catalog:read
sentinel auth export --url https://mcp.example.com/mcp
sentinel auth logout --url https://mcp.example.com/mcp
```

When a command cannot work (no `sentinel.yaml`, a key it does not define, plain http to another host), it says what to
type instead. In VS Code the extension puts its bundled `sentinel` on PATH in the integrated terminal, and
**MCP TestLab: Sign In to an MCP Server (OAuth)** asks for the address and scopes and runs login and export there.

- The refresh token is kept in `~/.config/mcp-sentinel/oauth-credentials.json` (or `SENTINEL_OAUTH_CREDENTIALS`),
  readable by the user only. Servers rotate refresh tokens on every use: Sentinel keeps the new one; a copy of a spent
  token is refused by the server, which then revokes the sign-in (sign in again).
- Access tokens are never stored and, like the refresh token, are masked in traces and reports.
- From a CI secret (`refreshToken: ${secret:NAME}`), a rotation cannot be written back: the run warns that the secret is
  spent. Prefer servers that do not rotate for CI, or sign in again before each pipeline run.
- Central (platform) runs: on the server's page choose *OAuth sign-in*, save, and press **Sign in to the server**. The
  browser goes to the server's sign-in page and back; the platform stores the credential as the environment's secret
  (`OAUTH_<SERVER>_<ENVIRONMENT>` unless `refreshToken` names one) and binds it. No command is needed. The CLI way still
  works: store the output of `sentinel auth export` as a project secret, bind it to the server environment and set
  `refreshToken: ${secret:NAME}`. The platform's token broker refreshes once at a time and keeps the
  rotated token. Afterwards run `sentinel auth logout` and `auth login` again on your machine: the exported copy belongs to
  the platform now, and using it in two places makes the server revoke the sign-in.
