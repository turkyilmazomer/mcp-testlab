# MCP TestLab — User Workflows

> Status: **Accepted 2026-12-17** (architecture review).

## 1. How the Workflows Connect

Developer and Tester workflows are separate in their tools and language, and connected through **shared scenarios,
reviews and Golden Datasets** in the platform.

```mermaid
flowchart LR
    subgraph DEV[Developer — VS Code / CLI / dashboard]
        d1[Register / configure server] --> d2[Discover tools + lint]
        d2 --> d3[Generate technical scenarios]
        d3 --> d4[Edit YAML]
        d4 --> d5[Run locally / centrally]
        d5 --> d6[Technical report + trace]
        d6 --> d4
    end
    subgraph TST[Tester — Web Tester Workspace]
        t1[Business requirement] --> t2[Create scenario / AI-assist]
        t2 --> t3[Acceptance criteria + assertions]
        t3 --> t4[Submit for review]
        t4 --> t5[QA Lead approval]
        t5 --> t6[Golden Dataset version]
        t6 --> t7[Regression evaluation]
        t7 --> t8[Release readiness]
    end
    d4 -->|push drafts| t4
    t6 -->|pull dataset| d5
    t7 -->|failures + triage| d6
    d5 -->|CI: central run on new server version| t7
```

## 2. Developer Workflow

**Goal:** MCP Server → Discovery → AI Scenario Generation → Editing → Execution → Technical Report.

| Step | VS Code / CLI | Platform effect |
|---|---|---|
| 1. Configure | `sentinel init`; add server to `sentinel.yaml` (local stdio or HTTP) | Optionally register the server and environments in the project (Developer); the Project Owner binds secrets and confirms tool policies |
| 2. Connect & discover | Servers view → *Discover* / `sentinel discover --lint` | Central: discovery job on a worker; catalog snapshot, conformance and lint results, catalog diff vs previous |
| 3. Inspect | Tools view with schema viewer; lint diagnostics with SARIF in Problems panel | — |
| 4. Generate | *Generate scenarios…* (choose tools, types, count, model) / `sentinel generate` | Local: files with `origin: generated`; Central: drafts in the platform |
| 5. Edit | YAML editor with schema completion and validation; CodeLens *Run* | — |
| 6. Execute | *Run* (local engine) or *Run on platform*; choose models, trials | Central runs create executions; local runs stay local unless uploaded |
| 7. Analyze | Trace viewer: model turns, tool calls, arguments, results, raw JSON-RPC, assertion evidence, latency | — |
| 8. Share | `sentinel sync push` / *Push to platform* → drafts; *Submit for review* | Drafts visible in the Tester Workspace review queue |
| 9. Regression | Pull a Golden Dataset version; `sentinel regress --dataset name@ver --baseline latest` | Central regression with baseline comparison |

```mermaid
sequenceDiagram
    autonumber
    actor Dev as Developer
    participant VS as VS Code extension
    participant CLI as sentinel serve --stdio
    participant MCP as Local MCP server
    participant LLM as Permitted model
    Dev->>VS: Discover tools
    VS->>CLI: discover(server=inventory, env=local)
    CLI->>MCP: probe era, list tools (recorded)
    CLI-->>VS: catalog, conformance + lint findings
    Dev->>VS: Generate negative + boundary scenarios
    VS->>CLI: generate(tools, types)
    CLI->>LLM: generation prompt (tools as data)
    CLI-->>VS: validated drafts (assertions unconfirmed)
    Dev->>VS: Edit, then Run with 2 models × 3 trials
    VS->>CLI: run(...)
    loop each item
        CLI->>LLM: agent loop
        CLI->>MCP: tool calls via gateway
    end
    CLI-->>VS: results, metrics, traces
    VS-->>Dev: Report + trace viewer
```

## 3. Tester Workflow (Web only)

**Goal:** Business Requirements → Scenario Creation → Acceptance Criteria → Review → Approval → Golden Dataset →
Regression Evaluation. **No VS Code, no YAML required.**

### 3.1 Tester Workspace screens

| Screen | Purpose |
|---|---|
| **My Work** | Review queue, my drafts, changes requested, recent failures assigned for triage |
| **Requirements & Coverage** | Requirement references → scenarios → acceptance criteria → automation status; tool coverage by test type |
| **Scenario Wizard** | Guided creation (below) |
| **Scenario Detail** | Business view (title, requirement, criteria, expected behaviour) + technical tab; version history and diffs; review thread |
| **Review** | Side-by-side diff vs previous approved version; checklist; approve / request changes / reject |
| **Golden Datasets** | Datasets, draft version assembly, publish, version diff |
| **Run** | Run a dataset version or suite: choose environment, models, trials; cost estimate (as implemented, M4.8: `POST …/executions/estimate` with the run's request — items, model tokens per configuration from the mean of its earlier runs or a stated assumption, cost from the allowed model's price table — shown before the run starts) |
| **Results** | Expected vs actual per criterion; trial pass rates; failure category; link to trace (business-readable rendering) |
| **Triage** | Label failures (server defect, test defect, model limitation …) with external defect reference |
| **Release Readiness** | Gate results, regressions, coverage, compatibility matrix, open triage; sign-off |

### 3.2 Scenario Wizard (guided, form-based)

1. **Context:** project, server, requirement reference, title, business description, scenario type
   (positive / negative / boundary / edge case / multi-step / error handling).
2. **User input:** the prompt or conversation a business user would type (Turkish or English).
3. **Expected behaviour:** pick expected tools from the catalog (with plain-language descriptions), forbidden tools,
   whether the assistant should *not* use any tool.
4. **Expected values:** a form generated from the tool's input schema to state expected arguments (with
   comparison options in plain words: "ignore upper/lower case", "any of these values"); expected result facts
   ("the answer mentions …", "the result field *quantity* is …").
5. **Acceptance criteria:** write criteria; each must be linked to generated assertions or marked *manual*.
6. **AI assist (optional):** "Suggest assertions from my criteria" or "Generate variants (negative, boundary)" —
   suggestions are inserted **unconfirmed** and highlighted until the tester confirms each.
7. **Safety:** shows the environment's tool policy; tester chooses *stubbed* data where live calls are not allowed.
8. **Try it:** run once against selected model(s) without saving as release evidence.
9. **Save draft / Submit for review.**

### 3.3 Review and approval

```mermaid
sequenceDiagram
    autonumber
    actor T as Author (Tester or Developer)
    actor L as Reviewer (another Tester or QA Lead)
    participant P as Platform
    T->>P: Submit scenario v3 for review
    P->>P: validate (catalog-aware), confirmation policy, criteria linkage
    P-->>L: Appears in review queue
    L->>P: Open review: diff vs v2, last trial results, checklist
    alt changes needed
        L->>P: Request changes (comment)
        P-->>T: v3 frozen, new draft v4 created from it
    else approve
        L->>P: Approve (four-eyes check, content hash recorded)
        P->>P: audit event, scenario.latestApproved = v3
    end
```

Review checklist (configurable): expected behaviour matches the requirement; assertions verify the criteria (not
something incidental); no real personal data in prompts/stubs; negative cases cannot cause side effects; generated
expected values verified against a source of truth.

### 3.4 Golden Dataset curation

1. Open dataset → *New version* (copies the last published entries as a draft).
2. Add approved scenarios (filter by tag, requirement, tool, type); *Update to latest approved* per entry.
3. Review the version diff (added / removed / updated).
4. *Publish* (QA Lead): manifest hash computed, entries re-verified, audit event.
5. Optionally promote the first central run of this version as the **baseline**.

### 3.5 Regression evaluation and analysis

Trigger: tester runs a dataset version, a schedule runs it, or CI triggers it for a new server version.
Results page: gate verdict, new failures / resolved / unconfirmed changes, per-model metrics, per-criterion
expected-vs-actual. Each failure links to triage. Confounded comparisons are flagged at the top.

## 4. Administrator Workflows

| Workflow | Steps |
|---|---|
| Onboard a team | Create team (or map IdP group) → create project → assign Project Owner |
| Configure providers | Add provider (type, URL, network location, max classification) → store credential (write-only) → permit models with capability overrides and prices → test connection (runs as a worker job) |
| Network policy | Define worker pools per network zone → allow rules for MCP and LLM hosts per pool |
| Workers | Monitor heartbeats, load, versions; drain/disable; see job failure rates |
| Security policies | Default tool actions, four-eyes enforcement, max limits and budgets, masking rule sets, retention |
| Audit | Query and export audit events |
| Server registration oversight | Approve production-like environment registrations (if permitted at all) |

## 5. YAML ↔ Platform Synchronization

The platform is authoritative for platform-managed scenarios (ADR-010). Files carry their base version in the
`platform` block.

| Operation | Behaviour |
|---|---|
| `sync pull` | Writes current versions (drafts the user may edit, approved versions read-only marked) as deterministic YAML |
| `sync push` of a new file | Creates a scenario with a Draft v1 (`origin: imported` or `generated`) |
| `sync push` of an edited file whose base = current draft | Updates the draft (optimistic concurrency on version + content hash) |
| `sync push` of an edited file whose base = approved version | Creates a new Draft based on it; approval is not carried over |
| Base is stale (someone else changed the draft) | **Conflict**: push rejected; CLI shows a three-way diff; user merges and retries |
| File claims approval metadata that doesn't match | Rejected |
| `sync status` | Shows new / modified / conflicting / up-to-date files |
| Dataset pull | Writes the read-only `DatasetManifest` and exact scenario versions under `.sentinel/datasets/` |

**As implemented (M5.4):** one decision table (`SyncClassifier` in the engine) is used by `sentinel sync status` to
predict and by the platform (`POST /projects/{p}/sync/push`) to decide, so both always agree. A file's platform block
names its base (`version`, `contentHash`); a push applies only when the platform's current version is still exactly that
base — a draft is updated in place, a decided version gets a new draft based on it (approval not carried over), a file
without a block is created (`origin: imported`, or `generated` with `x-generation`) or, when the platform already has
that content, linked. Everything else changes nothing: base moved on → `409 sync-conflict`; current version in review →
`409 version-in-review`; deprecated → `400 scenario-deprecated`; another scenario id, an unknown version or an approval
the records do not hold → `400 platform-block-mismatch`. The base hash is not treated as a claim: a draft changes in
place, so a different stored hash means the base moved on (a conflict), and a push never applies unless the platform's
current hash is the block's. Concurrent pushes from one base apply once; the other gets `sync-conflict`.

After a push or pull the CLI rewrites only the file's `platform` block, keeping comments and layout (a JSON-style file
is rewritten from its content instead, same content hash). Pull writes new and behind files, refreshes the block of
files whose version was only decided meanwhile, and keeps local changes unless `--force`. On a conflict the CLI writes
the platform's version (and the base, when it is still available — an edited draft keeps no history) to
`.sentinel/sync/conflicts/`, shows both sides' changes as normalized content, and `sentinel sync resolve FILE` rebases the
merged file onto the platform's version for the next push. Exported files are deterministic and load back to the stored
hash (no spurious diffs through pull/push cycles). `sync pull --dataset KEY[@VERSION|LABEL]` (default: the latest
published; drafts and retired versions are refused) writes `manifest.yaml` and `scenarios/<key>.v<n>.yaml`, recomputes the
manifest hash and every content hash before keeping anything, and `sentinel run`/`validate` of that directory verify it
again (an edited, missing or extra file is an error). Not yet: a three-way merge tool (the CLI shows the changes; the person
merges), and a local `run --dataset` that resolves the pulled copy by name (run the directory instead).

## 6. CI/CD Workflow

```mermaid
sequenceDiagram
    autonumber
    participant CI as CI pipeline
    participant CLI as sentinel CLI
    participant P as Platform
    participant W as Workers
    CI->>CLI: sentinel run --remote --wait --dataset inventory-golden@12<br/>--server-version $BUILD_ID --env test --report junit:… --report json:…
    CLI->>P: create execution (CI token, idempotency key)
    P->>W: dispatch jobs
    W->>P: results
    P->>P: finalize: metrics, regression vs baseline, gates
    CLI->>P: poll status
    P-->>CLI: gate verdict + reports
    CLI-->>CI: exit code 0/1/2/…, JUnit, JSON, Markdown summary
```

Fast inner loop: `sentinel validate` and `sentinel run` (local engine, protocol + functional + stubbed agentic
scenarios) on every commit; central dataset regression on merge to main or before deployment.

## 7. Release Readiness Workflow

1. A new server version is deployed to the test environment; CI triggers the central regression run.
2. Catalog diff is computed automatically; breaking changes and description changes are highlighted, impacted
   scenarios listed.
3. QA Lead opens **Release Readiness** for the server version: gate results per model, regressions, coverage,
   compatibility matrix, open triage items, judge calibration status.
4. Decision: *Approve*, *Reject*, or *Approve with waiver* (waived findings and justification required).
5. The assessment is recorded (append-only) and exported as a report.

**As implemented (M6.4):**

- **The version:** the version label the server's completed central runs carry, passed with `--server-version`.
- **Evidence:** the latest completed run per source and environment. A rerun replaces the earlier run, which is listed
  as superseded.
- **What the Release Readiness page shows (Tester Workspace, per server and version):**
  - each run's source, environment, run and gate verdicts, the gate's failed or data-less blocking rules, scenario
    results per model configuration, and its regression (new failures and breaking catalog changes, with a link to the
    baseline run);
  - open triage on those scenarios;
  - the server's coverage summary;
  - the decisions made so far.
- **What blocks an approval:**
  - a failed or inconclusive gate;
  - an ungated run that did not pass;
  - breaking catalog changes;
  - a suite run whose scenario versions are not all approved;
  - no gated run at all.
- **Recommendation:** *ready*, *not ready* or *no evidence*.
- **Who decides:** a person with `release.assess`, signed in, never an API token.
- **Decision rules:**
  - Approve only when nothing blocks.
  - Approve with waiver needs one reason for each blocking issue. Waivers that name no blocking issue are refused.
  - Reject is always possible.
  - There is nothing to approve without evidence.
  - Every decision needs a justification.
- **Exactly what was reviewed:** the request carries the readiness hash the person saw. If the evidence changed since
  then (for example, someone triaged a failure), the decision is refused with 409.
- **What is stored:** the decision, append-only, together with the snapshot it was made on.
- **Not yet available:**
  - the export as a report (M6.6);
  - judge calibration status (no central judge yet);
  - a model compatibility matrix across runs (M6.5).

## 8. Failure Triage Workflow

1. Failed items are auto-categorized (EVALUATION-SPEC §9.4).
2. Tester/developer opens the failure: expected vs actual, evidence steps highlighted in the trace.
3. Assign a root-cause label and optional defect reference; flaky labels are cross-checked with trial statistics.
4. Triage labels persist per scenario and appear in subsequent runs until resolved, so known issues are not re-triaged
   every time.

**As implemented (M6.3):**

- **Where triage happens:** on a completed run, the execution page lists every scenario and target that did not pass,
  with the active label that covers it: the target's own label first, then the every-target one. A label recorded
  on an earlier run shows here, so a known issue is not triaged again.
- **Recording a label** needs `results.triage`. It uses the failure's first failing trial as evidence. A label covers
  either the item's model configuration or, when chosen, every target.
- **Flaky labels** are checked against the run's trial statistics. If the trials did not vary, the label is still
  saved but a warning is returned.
- **Project Triage page:** lists the active labels, with links to the item each was recorded from, and resolves a
  label with a note. It can also show the resolved history.
- **Not in this release:** failures assigned to a person in My Work, and showing open triage in Release Readiness
  (that comes with M6.4).
