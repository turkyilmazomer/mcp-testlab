# MCP TestLab — Domain Model

> Status: **Accepted 2026-12-17** (architecture review).
> Physical tables are in [DATABASE-DESIGN.md](DATABASE-DESIGN.md); evaluation semantics in [EVALUATION-SPEC.md](EVALUATION-SPEC.md).

## 1. Ubiquitous Language

| Term | Definition |
|---|---|
| **Project** | Unit of ownership and access control. Belongs to a team. Contains servers, scenarios, suites, datasets, executions. |
| **MCP Server** | A registered MCP server product (e.g. "Orders MCP"). Identity only. |
| **Server Environment** | One reachable deployment of a server (local / dev / test / preprod / prod) with transport, endpoint, auth, worker pool, data classification and tool policy. |
| **Server Version** | A version label of the server (from CI or `serverInfo.version`) tied to an observed **Tool Catalog Snapshot**. |
| **Tool Catalog Snapshot** | Immutable, hashed set of tool definitions (name, description, input/output schema, annotations) observed at discovery. |
| **Tool Policy** | Per server environment and tool: classification (read-only / mutating / destructive / unknown) and action (allow / block / stub-only). |
| **Model Provider** | An admin-registered LLM endpoint (type, URL, credentials reference, network location, max data classification). |
| **Model Configuration** | A provider + model + parameters, versioned. The *model under test*. |
| **Agent Profile** | Emulated MCP host behaviour: system prompt template, tool exposure, tool-choice default, parallel-call behaviour, max turns. Versioned. The *prompt under test*. |
| **Scenario** | Identity of a test case within a project (stable key). |
| **Scenario Version** | Immutable content of a scenario at a point in its lifecycle. What actually runs. |
| **Acceptance Criterion** | A business-language expectation inside a scenario version, linked to the assertions that verify it. |
| **Assertion** | A check over a trace. Deterministic or judge-based; blocking or advisory. |
| **Test Suite** | Mutable, named collection of scenarios for day-to-day work. May include drafts. |
| **Golden Dataset** | Named, curated baseline collection of approved scenarios for regression. |
| **Dataset Version** | Immutable published snapshot of a Golden Dataset: exact scenario versions + manifest hash. |
| **Execution** | One requested run with an immutable manifest. |
| **Execution Item** | scenario version × model configuration version × trial. |
| **Trace** | Ordered record of everything that happened in an item: model requests/responses, tool calls/results, policy decisions, protocol messages, errors. |
| **Verdict** | Outcome of an item (Passed / Failed / Errored / Skipped / Cancelled) or a scenario across trials. |
| **Baseline** | An execution designated as the reference for regression comparison. |
| **Quality Gate Policy** | Versioned set of thresholds/rules that decides pass/fail of an execution. |
| **Release Assessment** | Human sign-off of a server version's readiness based on gate results and evidence. |

## 2. Model Overview

```mermaid
flowchart TB
    subgraph IAM[Identity & Workspace]
        Team --> Project
        User --- RoleAssignment --- Project
    end
    subgraph REG[Server Registry]
        McpServer --> ServerEnvironment
        McpServer --> ServerVersion
        ServerVersion --> ToolCatalogSnapshot
        ServerEnvironment --> ToolPolicy
    end
    subgraph MOD[Model Registry]
        ModelProvider --> ModelConfiguration --> ModelConfigurationVersion
        AgentProfile --> AgentProfileVersion
    end
    subgraph ASSETS[Scenarios & Datasets]
        Scenario --> ScenarioVersion
        ScenarioVersion --> AcceptanceCriterion
        ScenarioVersion --> AssertionDefinition
        ScenarioVersion --> ScenarioApproval
        TestSuite -.-> Scenario
        GoldenDataset --> DatasetVersion -.-> ScenarioVersion
    end
    subgraph EXEC[Executions & Results]
        Execution --> ExecutionItem --> Attempt --> TraceSteps
        ExecutionItem --> AssertionResult
        Execution --> MetricValue
        Execution --> RegressionComparison
        Execution --> QualityGateResult
        ReleaseAssessment -.-> Execution
    end
    Project --> McpServer
    Project --> Scenario
    Project --> GoldenDataset
    Project --> Execution
    Execution -.-> DatasetVersion
    Execution -.-> ServerVersion
    Execution -.-> ModelConfigurationVersion
    Execution -.-> AgentProfileVersion
```

Dashed arrows are references to immutable versions — the reason any past execution remains interpretable.

## 3. Server Registry

```mermaid
classDiagram
    class McpServer {
      Id
      ProjectId
      Key
      Name
      Description
      Owner
    }
    class ServerEnvironment {
      Id
      Name (dev/test/...)
      Transport (stdio | streamable-http | legacy-sse)
      EndpointConfig
      AuthConfig (secret references)
      WorkerPool
      DataClassification
      IsProductionLike
      MaxParallelItems
      DefaultToolAction
    }
    class ServerVersion {
      Id
      Label
      Source (ci | discovered | manual)
      DeclaredServerInfo
      ObservedAt
    }
    class ToolCatalogSnapshot {
      Id
      ContentHash
      ProtocolEra
      ProtocolVersion
      CapturedAt
    }
    class ToolDefinition {
      Name
      Title
      Description
      InputSchema
      OutputSchema
      Annotations
      DefinitionHash
    }
    class ToolPolicy {
      ToolName
      Classification
      Action (allow | block | stub-only)
      ApprovedBy
    }
    McpServer "1" --> "*" ServerEnvironment
    McpServer "1" --> "*" ServerVersion
    ServerVersion "*" --> "1" ToolCatalogSnapshot
    ToolCatalogSnapshot "1" --> "*" ToolDefinition
    ServerEnvironment "1" --> "*" ToolPolicy
```

Rules:

- A **discovery** always produces a catalog snapshot; if its hash equals an existing snapshot of the same server, the
  existing snapshot is reused (snapshots are deduplicated by content hash).
- A **server version** is created when CI reports a new version label or discovery observes a new catalog hash
  without a label (`Source = discovered`, label = short hash). The same label observed with a different catalog hash
  is flagged as **version label drift** (a server changed without changing its version).
- **Tool policies**: newly discovered tools start as `Classification = unknown` with the environment's
  `DefaultToolAction` (default `block` in every environment — decision D2 of 2026-12-18, SECURITY §11; a Project Owner may
  choose `allow` for a non-production environment, never for a production-like one). MCP tool annotations
  (`readOnlyHint`, `destructiveHint`, `idempotentHint`) pre-fill a *suggestion* only — they are server-supplied and
  untrusted. A Project Owner confirms classifications.
- Changing an environment's endpoint host invalidates its **secret bindings** (SECURITY §6). The bound host is the
  URL host (lower case, plus a non-default port) for HTTP transports and `stdio:<command>` for stdio servers; it is
  derived from the endpoint configuration, not stored separately (M3.3).
- The platform stores a server environment's connection in the `sentinel.yaml` shape and validates it with the same
  schema (`project.schema.json` `$defs/environment`); model parameters and agent profiles likewise. Production-likeness
  belongs to the project environment, not the connection.

## 4. Scenarios and Test Suites

```mermaid
classDiagram
    class Scenario {
      Id
      ProjectId
      Key (stable, unique per project)
      ServerId
      Status (Active | Deprecated)
      CurrentVersionId
      LatestApprovedVersionId
      RowVersion
    }
    class ScenarioVersion {
      Id
      VersionNumber
      State
      Origin (generated | manual | imported | cloned)
      FormatVersion
      Content (canonical JSON)
      ContentHash
      Category (protocol | functional | agentic)
      Type
      CreatedBy
      GenerationRequestId?
      BasedOnVersionId?
    }
    class AcceptanceCriterion {
      Key
      Text
      AutomationStatus
    }
    class AssertionDefinition {
      Key
      Type
      Severity (blocking | advisory)
      IsJudge
      Confirmed
    }
    class ScenarioReview {
      Reviewer
      Decision (comment | changes-requested)
      Comments
    }
    class ScenarioApproval {
      ApprovedBy
      ApprovedAt
      ApprovedContentHash
      Decision (approved | rejected)
      Justification
    }
    class TestSuite {
      Id
      Name
      Entries (ScenarioId + optional pinned VersionId)
    }
    Scenario "1" --> "*" ScenarioVersion
    ScenarioVersion "1" --> "*" AcceptanceCriterion
    ScenarioVersion "1" --> "*" AssertionDefinition
    AcceptanceCriterion "*" --> "*" AssertionDefinition : verifiedBy
    ScenarioVersion "1" --> "*" ScenarioReview
    ScenarioVersion "1" --> "0..1" ScenarioApproval
    TestSuite "*" --> "*" Scenario
```

- **Test suite entries** are *floating* (resolve to the scenario's current version at execution creation) or
  *pinned* to a specific version. The resolved versions are frozen into the execution manifest either way.
- A suite may contain drafts; its executions are never eligible as release evidence unless every resolved version is
  approved and the run is central.

**As implemented (M5.2):** a suite belongs to one server (an execution runs against one server environment) and holds
explicit entries; the API shows each entry with the version it resolves to now and whether every entry resolves to an
approved version. Suites are managed with `scenarios.edit` and read with `scenarios.read`; deleting a suite changes no
evidence.

**As implemented (M5.3):** `POST …/executions` with `suite` resolves every entry when the execution is created —
pinned versions, else each scenario's current version (drafts included) — loads each stored version exactly as the CLI
loads a file and refuses to run one whose content no longer hashes to its stored hash. The manifest's `source`
section records the suite, each entry's version, state and pin, and `allApproved`; the execution's kind is `suite`.

## 5. Scenario Version Lifecycle

```mermaid
stateDiagram-v2
    [*] --> Draft : create / generate / import / new revision
    Draft --> Draft : edit (in place, optimistic concurrency)
    Draft --> InReview : submit for review
    InReview --> Draft : changes requested (frozen version superseded by new Draft)
    InReview --> Approved : approve (authorized, four-eyes)
    InReview --> Rejected : reject
    Approved --> Superseded : newer version approved
    Approved --> [*]
    Rejected --> [*]
    Superseded --> [*]
```

Scenario-level status `Deprecated` is orthogonal: a deprecated scenario cannot be added to new dataset versions or
receive new versions, but its versions remain readable and existing dataset versions are unchanged. A scenario that no
published or retired dataset version holds can also be deleted, with all its versions; the audit log keeps the deletion.

**Invariants**

1. Only a `Draft` version is mutable. Every other state is immutable; edits create a new `Draft` with
   `BasedOnVersionId` set. At most one `Draft` per scenario at a time.
2. Submitting requires: schema-valid content, every **blocking** assertion `Confirmed = true` when its origin is
   generated (project policy, default on), and every acceptance criterion either linked to ≥1 assertion or explicitly
   marked `manual` (not automated).
3. Approval requires the `scenarios.approve` permission in the project; with four-eyes enabled (default), the approver
   must not be the creator of the version, nor the user on whose behalf it was generated, nor its last editor.
4. Approval records the **content hash**. Approval is valid only for that hash; because approved versions are immutable,
   this is a defence-in-depth check verified again when a dataset version is published.
5. AI-generated versions are visibly distinguishable in every view (`Origin = generated` + generation provenance:
   provider, model, template version, input snapshot hash). Their state rules are identical to manual versions — origin
   never grants approval.

   **As implemented (M5.5):** `POST …/generation-requests` (`scenarios.generate`) records a `GenerationRequest`: the
   server environment and its latest catalog snapshot (`409 no-catalog` without a completed discovery), tools, types,
   count, the model configuration version (checked against the environment's effective classification, SECURITY §7;
   none for deterministic-only) and the requirement text, with the input hashes (catalog, requirements, and at start the
   scenarios given for de-duplication). A worker of the environment's pool runs the engine's generator on the snapshot —
   the server under test is not contacted and none of its credentials are released; the model is called through the
   pool's egress rules with the provider credential released for that job. The platform validates every returned draft
   again (it loads; its `x-generation` names this request and catalog; it targets the request's server; every assertion
   is `confirmed: false`; its key is free) and keeps the valid ones as v1 drafts `Origin = generated` with
   `GenerationRequestId`, created on behalf of the requester (so four-eyes keeps the requester from approving them); the
   rest are listed with the reason. The platform block of an exported file carries `generationRequestId` and the
   generator (provider and model only for model-written drafts, and the template).
6. Version numbers increase per lifecycle round, not per keystroke; field-level change history of drafts is in the audit
   log.

**As implemented (M5.1):** "changes requested" freezes the version in review as `Superseded` and creates the next
draft with the same content and the same author and last editor (so the reviewer does not become its author and the
earlier editor stays excluded from deciding). Approving or rejecting requires a person signed in through the IdP — API
tokens cannot decide, even with the scope. The reviewer sends the content hash they read; a decision on any other
content is refused. Four-eyes is the default and configurable (`Sentinel:Scenarios:FourEyes`).

**Status display**:

| Label shown | Derived from |
|---|---|
| *AI-generated draft* | State = Draft, Origin = generated, not yet edited by a human |
| *Draft* | State = Draft |
| *In review* | State = InReview |
| *Approved (vN)* | State = Approved |
| *Approved, newer draft exists* | Approved version + Draft version present |
| *Rejected* | State = Rejected |
| *Deprecated* | Scenario.Status = Deprecated |

## 6. Golden Dataset Lifecycle

```mermaid
stateDiagram-v2
    [*] --> DraftVersion : create dataset / start new version
    DraftVersion --> DraftVersion : add/remove approved scenario versions
    DraftVersion --> Published : publish (datasets.publish)
    Published --> Retired : retire
    Published --> [*]
    Retired --> [*]
```

- A **DatasetVersion** contains entries `(ScenarioVersionId)`; **only `Approved` scenario versions can be added**.
- Publishing freezes the version: computes the **manifest hash** over sorted `(scenario key, version content hash)` pairs,
  records publisher and timestamp, re-verifies every entry's approval hash, and writes an audit event. Published
  versions are immutable forever.
- New version = copy of the latest published entries as a draft; the UI offers "update to latest approved versions".
- **Diff between dataset versions**: added, removed, updated (version changed) scenarios, with content diffs.
- Retiring a version prevents new executions from using it but preserves all history and baselines that reference it.
- Version identifiers: monotonically increasing integer per dataset plus optional label (`v12`, label `2027-Q1-release`).

**As implemented (M5.2):** a dataset belongs to one server and is created with an empty draft v1. Entries are added
(approved versions of active scenarios of that server only), moved, removed, or all moved to their latest approved
versions; the draft view marks entries whose scenario was deprecated or has a newer approved version. Publishing needs
`datasets.publish` and a person signed in (API tokens cannot publish, as with approvals), refuses an empty draft and
deprecated scenarios, re-verifies that every entry's content hash has an approval record, and is bound to the manifest
hash the publisher reviewed (the draft view shows it). Labels are unique per dataset. Retiring needs
`datasets.publish` and a reason; a retired version is not used by new executions (M5.3: `dataset-version-retired`). Diff: added, removed and moved scenarios between any two versions (content diffs come from the
scenario versions). Dataset reads use `scenarios.read`; draft edits `datasets.manage`.

**As implemented (M5.3):** `POST …/executions` with `dataset` (and optionally `datasetVersion`: a number or label)
runs a published version — by default the latest published one; drafts and retired versions are refused. Each entry
must still hash to the content hash recorded in the dataset version. The execution records `DatasetVersionId` (the
key for baselines, M6) and its manifest's `source` section the dataset, version, label and manifest hash. CLI:
`sentinel run --remote --dataset KEY[@VERSION|@LABEL]` and `--suite KEY`, without local files.

## 7. Execution Model

```mermaid
classDiagram
    class Execution {
      Id
      ProjectId
      Kind (adhoc | suite | dataset | regression | discovery | protocol)
      Origin (central | local-upload)
      Status
      Manifest (immutable JSON)
      ManifestHash
      RequestedBy
      Trigger (ui | cli | ci | schedule)
      CiContext (pipeline, commit, server version label)
      BaselineExecutionId?
      Budget
    }
    class ExecutionTarget {
      ModelConfigurationVersionId?
      AgentProfileVersionId?
    }
    class ExecutionItem {
      ScenarioVersionId
      TargetId
      TrialIndex
      Status
      Outcome
      FailureCategory
    }
    class Attempt {
      Number
      WorkerId
      StartedAt
      EndedAt
      Status (completed | abandoned)
    }
    class TraceStep {
      Sequence
      Kind
      Timing
      Summary
    }
    class ToolCall {
      ToolName
      ProviderToolName
      Arguments (JSON)
      PolicyDecision
      Origin (model | setup | step | teardown)
    }
    class ToolResult {
      IsError
      Content
      StructuredContent
      ProtocolError
    }
    Execution "1" --> "*" ExecutionTarget
    Execution "1" --> "*" ExecutionItem
    ExecutionItem "1" --> "*" Attempt
    Attempt "1" --> "*" TraceStep
    TraceStep "1" --> "0..1" ToolCall
    ToolCall "1" --> "0..1" ToolResult
```

Execution status: `Pending → Running → Finalizing → Completed | Failed | Cancelled`. `Completed` means all items are
terminal and finalization succeeded — not that tests passed. Pass/fail is the **gate verdict** (Passed / Failed /
NotEvaluated).

Item outcome (attribution matters):

| Outcome | Meaning | Counts toward accuracy metrics |
|---|---|---|
| Passed | All blocking assertions passed | Yes |
| Failed | ≥1 blocking assertion failed — the **SUT** (server + model + profile) did not meet expectations | Yes |
| Errored | The **harness or infrastructure** prevented a valid evaluation (provider outage, worker crash after max attempts, assertion misconfiguration) | No (reported separately) |
| Skipped | Not applicable (e.g. model lacks a required capability) or dependency failed | No |
| Cancelled | Cancelled by user or timeout of the execution | No |

A server-side timeout or server error during a tool call is a **Failed** outcome (it is SUT behaviour), while an
unreachable provider is **Errored**.

**Manifest** (immutable, hashed) contains: resolved scenario version IDs and content hashes, dataset version + manifest
hash (if any), server environment config snapshot (without secrets), server version + expected catalog hash, model
configuration versions, agent profile versions, judge configuration, gate policy version, trials, limits, engine
version, scenario format versions, tool policy snapshot, masking rule set version.

## 8. Results, Regression and Release

| Entity | Purpose |
|---|---|
| **AssertionResult** | Per item and assertion: outcome, expected, actual (masked), message, evidence pointers (step sequence numbers) |
| **MetricValue** | Per item and aggregated per (execution, target, scenario, tool) — see EVALUATION-SPEC §9 |
| **RegressionComparison** | Execution vs baseline; differing dimensions (confounders); summary counts |
| **RegressionFinding** | Per scenario/metric: classification (new failure, resolved, behaviour change, performance degradation …), significance |
| **QualityGatePolicy / Version** | Versioned gate rules per project |
| **QualityGateResult** | Per execution and rule: value, threshold, verdict |
| **FailureTriage** | Human label on a failed item/scenario: server defect, test defect, model limitation, environment issue, known issue, flaky; optional external defect reference |
| **JudgeCalibrationLabel** | Human verdict on a judge assertion result, for judge–human agreement statistics |
| **ReleaseAssessment** | Server version + evidence executions + gate results snapshot + decision (approved / rejected / approved with waiver) + justification + decided by |

**Baseline selection** (per project, per dataset): explicit baseline execution, or "latest central execution of the
same dataset version marked as baseline", or CLI `--baseline <executionId|tag>`. Promoting a baseline is an audited
action.

**As implemented (M6.1):**

- **Baseline scope:** a baseline belongs to a dataset and a tag (`default` unless named), not to one dataset version.
  A run of a newer version is still compared with it: scenarios whose content changed are classified *test changed*,
  never as regressions, and added or removed scenarios are shown as such.
- **What can be promoted** (`baselines.promote`, audited as `baseline.promoted`): only a completed, non-errored run
  of that dataset. An errored run measures the infrastructure, not the server.
- **Replacement:** promoting another run deactivates the previous baseline of the tag, and the history stays.
- **Stored comparisons:** the finalizer stores the comparison of every completed run with the baseline pinned when
  the run was created (M6.2a). A dataset run pins its active `default` baseline unless the request names a tag or an
  execution.
- **On-request comparisons:** any two completed runs of the project can be compared on request. The comparability
  statement says whether the comparison can be attributed to one change.
- **Not yet implemented:** "latest central execution" selection, and the CLI's central `--baseline` and `--gate`
  (M6.2b).

## 9. Identity and Workspace

- **User**: identity from the IdP (`sub` + issuer), display name, email, status. Local break-glass admin only if
  approved (OQ-03).
- **Team**: group of users; owns projects. Optionally mapped to IdP groups.
- **Role**: named permission set; global roles (PlatformAdmin, Auditor) and project roles (ProjectOwner, Developer,
  Tester, QALead, Viewer, CIService). See SECURITY §4.
- **RoleAssignment**: (principal = user | team) × role × scope (global | project).
- **ApiToken**: PATs and project CI tokens; hashed; expiring; scoped permissions.
- **Project**: key, name, owning team, data classification, environments, settings (four-eyes, generated-assertion
  confirmation, default trials, budget).

## 10. Model Registry

- **ModelProvider**: type (`openai`, `anthropic`, `gemini`, `openai-compatible`, `ollama`, `scripted`), base URL,
  credential secret reference, network location (`on-prem` | `external`), max data classification, rate limits,
  enabled.
- **AllowedModel**: models an admin permits per provider, with **verified capabilities** (from the capability probe:
  values, probe date, resolved model identity such as a digest), manual capability overrides (audited) and an optional
  price table for cost estimates. Reasoning mode is part of the model configuration because it changes results, cost and
  latency (S2: ≈ 7.5× tokens, ≈ 6× latency for the same decision).
- **ModelConfiguration (+Version)**: project-scoped; provider, model ID, parameters (temperature, max tokens, seed,
  strict schema, reasoning settings); versions immutable; content hash.
- **AgentProfile (+Version)**: system prompt template, tool exposure (all | allowlist | relevance-filtered), tool-choice
  default, parallel tool calls, max turns, max tool calls, final-answer requirement. The judge also uses a dedicated
  model configuration and a versioned rubric.

## 11. Domain Events (in-process)

`ServerDiscovered`, `ToolCatalogChanged`, `ServerVersionLabelDrift`, `ScenarioVersionSubmitted`, `ScenarioVersionApproved`,
`ScenarioVersionRejected`, `ScenarioDeprecated`, `DatasetVersionPublished`, `ExecutionRequested`, `ExecutionCompleted`,
`QualityGateFailed`, `BaselinePromoted`, `ReleaseAssessed`, `SecretBindingInvalidated`, `ToolPolicyChanged`.

Each security- or quality-relevant event produces an audit event in the same transaction.
