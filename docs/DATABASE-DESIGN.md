# MCP TestLab — Database Design (Microsoft SQL Server)

> Status: **Accepted 2026-12-17** (architecture review).
> Conceptual model: [DOMAIN-MODEL.md](DOMAIN-MODEL.md). Decisions: ADR-002, ADR-003, ADR-010 in
> [ARCHITECTURE-DECISIONS.md](ARCHITECTURE-DECISIONS.md).

## 1. Principles

1. **One database, one system of record.** All platform data — configuration, scenarios, datasets, jobs, traces,
   artifacts, metrics, audit — lives in one SQL Server database. No secondary store "for convenience".
2. **Immutable versions for evidence.** Anything an execution can reference (scenario versions, dataset versions,
   model configuration versions, agent profile versions, catalog snapshots, gate policy versions) is an immutable row
   identified by ID and content hash. History is a first-class part of the model, not a side effect.
3. **Relational where we query, JSON where we store documents.** Columns we filter, join, aggregate or constrain on are
   relational; document-shaped payloads (scenario content, schemas, raw arguments) are JSON.
4. **Defence in depth for invariants.** The domain enforces invariants; the database backs the critical ones
   (uniqueness, single draft, immutability of evidence, append-only audit) with constraints, filtered indexes,
   triggers and permissions.
5. **Standard Edition features only** (partitioning, compression, temporal tables, TDE, filtered indexes,
   ledger are all available in Standard on supported versions).

## 2. Schemas (one per module)

| Schema | Module | Main tables |
|---|---|---|
| `iam` | Identity & Access | Users, Teams, TeamMembers, Roles, Permissions, RolePermissions, RoleAssignments, ApiTokens |
| `workspace` | Workspace | Projects, ProjectEnvironments |
| `registry` | Server Registry | McpServers, ServerEnvironments, ServerVersions, ToolCatalogSnapshots, ToolDefinitionContents, SnapshotTools, CatalogDiffs, ToolPolicies, SecretBindings, ServerChecks |
| `models` | Model Registry | ModelProviders, AllowedModels, ModelConfigurations(+Versions), AgentProfiles(+Versions), JudgeRubrics(+Versions) |
| `scenarios` | Scenarios | Scenarios, ScenarioVersions, ScenarioVersionTags, ScenarioVersionToolRefs, AcceptanceCriteria, AssertionDefinitions, CriterionAssertionLinks, ScenarioReviews, ScenarioApprovals, TestSuites, TestSuiteEntries, GenerationRequests |
| `datasets` | Golden Datasets | GoldenDatasets, DatasetVersions, DatasetVersionEntries |
| `execution` | Executions | WorkerPools, Workers, Executions, ExecutionSchedules, ExecutionTargets, ExecutionItems, Jobs, JobItems, Attempts, ExecutionSteps, ModelCalls, ToolCalls, ToolResults, ExecutionArtifacts, OutboxMessages, IdempotencyRecords |
| `eval` | Results & Quality | AssertionResults, MetricDefinitions, MetricValues, QualityGatePolicies(+Versions), QualityGateResults, Baselines, RegressionComparisons, RegressionFindings, FailureTriage, JudgeCalibrationLabels, ReleaseAssessments |
| `audit` | Audit | AuditEvents |
| `ops` | Administration | SystemSettings, NetworkAllowRules, RetentionPolicies, Secrets, DataProtectionKeys |

One EF Core `DbContext` maps all schemas (ADR-002); architecture tests ensure each module only uses its own entity
types.

## 3. Conventions and Data Types

| Concern | Convention | Reason |
|---|---|---|
| Aggregate keys | `uniqueidentifier`, generated client-side with EF Core's SQL-Server-ordered sequential GUID generator | IDs are exposed in APIs/YAML and created before insert; sequential generation limits index fragmentation. (UUIDv7 is *not* used: SQL Server orders `uniqueidentifier` by its last bytes first, so v7's time prefix does not sort. Spike S3, 100k rows: EF sequential 0.8 % fragmentation / 3,031 pages; UUIDv7 99 % / 4,377 pages, 67 % page fullness.) |
| High-volume rows | `bigint IDENTITY` (ExecutionItems, Attempts, ExecutionSteps, ModelCalls, ToolCalls, ToolResults, ExecutionArtifacts, AssertionResults, MetricValues, RegressionFindings, AuditEvents, OutboxMessages) | Half the key size, ever-increasing clustered key, never exposed as a stable external identifier |
| Timestamps | `datetime2(3)`, UTC, columns suffixed `Utc` | Unambiguous; millisecond precision is enough. The domain truncates timestamps to milliseconds and EF restores `DateTimeKind.Utc` on read, so a value reads back exactly as written (M3.3) |
| Status/enums | `varchar(30)` + `CHECK` constraint, mapped by EF value converters | Readable for DBAs and reporting; safe evolution; compression offsets size |
| Hashes | `binary(32)` (SHA-256) | Compact, exact comparison |
| Stable keys (project/scenario/server keys) | `varchar(128)` with `COLLATE Latin1_General_100_BIN2` | Avoids case-folding surprises (Turkish dotted/dotless I under `Turkish_CI_AS`) on identifiers |
| Human text | `nvarchar(n)` / `nvarchar(max)` with the database default collation (DBA standard, likely Turkish) | Correct sorting/search for Turkish and English text |
| JSON | See §6 | |
| Concurrency | `rowversion` column `RowVersion` on editable aggregates | Optimistic concurrency, `ETag` in the API |
| Soft delete | No generic soft delete. Configuration aggregates have `Status` (`Active`/`Archived`). Evidence is never deleted except by retention | Generic soft delete pollutes every query and hides real lifecycle states |
| Isolation | Database option `READ_COMMITTED_SNAPSHOT ON` | Dashboard reads don't block result ingestion |
| Compression | `ROW` compression on large `execution`/`eval` tables; `PAGE` on artifacts metadata and audit | Storage and I/O |

## 4. Entity Relationships

### 4.1 Identity and workspace

```mermaid
erDiagram
    TEAMS ||--o{ TEAM_MEMBERS : has
    USERS ||--o{ TEAM_MEMBERS : "member of"
    TEAMS ||--o{ PROJECTS : owns
    PROJECTS ||--o{ PROJECT_ENVIRONMENTS : defines
    ROLES ||--o{ ROLE_PERMISSIONS : grants
    PERMISSIONS ||--o{ ROLE_PERMISSIONS : "granted by"
    ROLES ||--o{ ROLE_ASSIGNMENTS : "assigned via"
    USERS |o--o{ ROLE_ASSIGNMENTS : "principal (user)"
    TEAMS |o--o{ ROLE_ASSIGNMENTS : "principal (team)"
    PROJECTS |o--o{ ROLE_ASSIGNMENTS : "scope (null = global)"
    USERS ||--o{ API_TOKENS : owns
    PROJECTS |o--o{ API_TOKENS : "CI scope"
```

### 4.2 Registry and models

```mermaid
erDiagram
    PROJECTS ||--o{ MCP_SERVERS : contains
    MCP_SERVERS ||--o{ SERVER_ENVIRONMENTS : "deployed as"
    PROJECT_ENVIRONMENTS ||--o{ SERVER_ENVIRONMENTS : "environment of"
    WORKER_POOLS ||--o{ SERVER_ENVIRONMENTS : "reached by"
    SERVER_ENVIRONMENTS ||--o{ TOOL_POLICIES : governs
    MCP_SERVERS ||--o{ TOOL_CATALOG_SNAPSHOTS : observed
    TOOL_CATALOG_SNAPSHOTS ||--o{ SNAPSHOT_TOOLS : lists
    TOOL_DEFINITION_CONTENTS ||--o{ SNAPSHOT_TOOLS : "content (by hash)"
    MCP_SERVERS ||--o{ SERVER_VERSIONS : versions
    TOOL_CATALOG_SNAPSHOTS ||--o{ SERVER_VERSIONS : "observed catalog"
    MODEL_PROVIDERS ||--o{ ALLOWED_MODELS : permits
    ALLOWED_MODELS ||--o{ MODEL_CONFIGURATION_VERSIONS : uses
    MODEL_CONFIGURATIONS ||--o{ MODEL_CONFIGURATION_VERSIONS : versions
    AGENT_PROFILES ||--o{ AGENT_PROFILE_VERSIONS : versions
    PROJECTS ||--o{ MODEL_CONFIGURATIONS : selects
    PROJECTS ||--o{ AGENT_PROFILES : defines
```

### 4.3 Scenarios and Golden Datasets

```mermaid
erDiagram
    PROJECTS ||--o{ SCENARIOS : contains
    MCP_SERVERS ||--o{ SCENARIOS : targets
    SCENARIOS ||--o{ SCENARIO_VERSIONS : versions
    SCENARIO_VERSIONS |o--o{ SCENARIO_VERSIONS : "based on"
    SCENARIO_VERSIONS ||--o{ SCENARIO_VERSION_TAGS : tagged
    SCENARIO_VERSIONS ||--o{ SCENARIO_VERSION_TOOL_REFS : references
    SCENARIO_VERSIONS ||--o{ ACCEPTANCE_CRITERIA : states
    SCENARIO_VERSIONS ||--o{ ASSERTION_DEFINITIONS : checks
    ACCEPTANCE_CRITERIA ||--o{ CRITERION_ASSERTION_LINKS : "verified by"
    ASSERTION_DEFINITIONS ||--o{ CRITERION_ASSERTION_LINKS : verifies
    SCENARIO_VERSIONS ||--o{ SCENARIO_REVIEWS : reviewed
    SCENARIO_VERSIONS ||--o| SCENARIO_APPROVALS : decided
    GENERATION_REQUESTS |o--o{ SCENARIO_VERSIONS : produced
    TEST_SUITES ||--o{ TEST_SUITE_ENTRIES : includes
    SCENARIOS ||--o{ TEST_SUITE_ENTRIES : "member of"
    GOLDEN_DATASETS ||--o{ DATASET_VERSIONS : versions
    DATASET_VERSIONS ||--o{ DATASET_VERSION_ENTRIES : contains
    SCENARIO_VERSIONS ||--o{ DATASET_VERSION_ENTRIES : "pinned in"
```

### 4.4 Executions and results

```mermaid
erDiagram
    PROJECTS ||--o{ EXECUTIONS : runs
    DATASET_VERSIONS |o--o{ EXECUTIONS : source
    SERVER_ENVIRONMENTS ||--o{ EXECUTIONS : against
    SERVER_VERSIONS |o--o{ EXECUTIONS : "version under test"
    EXECUTIONS ||--o{ EXECUTION_TARGETS : matrix
    MODEL_CONFIGURATION_VERSIONS |o--o{ EXECUTION_TARGETS : model
    AGENT_PROFILE_VERSIONS |o--o{ EXECUTION_TARGETS : profile
    EXECUTIONS ||--o{ EXECUTION_ITEMS : contains
    EXECUTION_TARGETS ||--o{ EXECUTION_ITEMS : for
    SCENARIO_VERSIONS ||--o{ EXECUTION_ITEMS : evaluates
    EXECUTIONS ||--o{ JOBS : dispatched
    JOBS ||--o{ JOB_ITEMS : covers
    EXECUTION_ITEMS ||--o{ JOB_ITEMS : "covered by"
    EXECUTION_ITEMS ||--o{ ATTEMPTS : tried
    WORKERS |o--o{ ATTEMPTS : ran
    ATTEMPTS ||--o{ EXECUTION_STEPS : records
    EXECUTION_STEPS ||--o| MODEL_CALLS : "model step"
    EXECUTION_STEPS ||--o| TOOL_CALLS : "tool step"
    TOOL_CALLS ||--o| TOOL_RESULTS : returns
    ATTEMPTS ||--o{ EXECUTION_ARTIFACTS : raw
    ATTEMPTS ||--o{ ASSERTION_RESULTS : evaluated
    ASSERTION_DEFINITIONS ||--o{ ASSERTION_RESULTS : "result of"
    EXECUTIONS ||--o{ METRIC_VALUES : measures
    EXECUTIONS ||--o{ QUALITY_GATE_RESULTS : gated
    EXECUTIONS ||--o{ REGRESSION_COMPARISONS : "compared (current)"
    EXECUTIONS ||--o{ REGRESSION_COMPARISONS : "baseline of"
    REGRESSION_COMPARISONS ||--o{ REGRESSION_FINDINGS : finds
    SERVER_VERSIONS ||--o{ RELEASE_ASSESSMENTS : assessed
```

## 5. Table Catalogue (key columns, constraints, indexes)

Only columns that matter for design decisions are listed; audit columns (`CreatedUtc`, `CreatedBy`, …) exist on all
user-editable tables. `PK` = clustered primary key unless stated.

### 5.1 `iam`

| Table | Key columns | Constraints / indexes |
|---|---|---|
| Users | Id, Issuer, Subject, DisplayName, Email, Status, IsServiceAccount, LastLoginUtc | UQ(Issuer, Subject) |
| Teams | Id, Key, Name, ExternalGroupId | UQ(Key); IX(ExternalGroupId) for IdP group mapping |
| TeamMembers | TeamId, UserId, MembershipRole | PK(TeamId, UserId); IX(UserId) |
| Roles / Permissions / RolePermissions | Key, Scope (`global`/`project`), IsSystem | UQ(Key); system roles seeded by migration |
| RoleAssignments | Id, RoleId, UserId?, TeamId?, ProjectId? | CHECK exactly one of UserId/TeamId; CHECK role scope matches ProjectId nullability; UQ(RoleId, UserId, TeamId, ProjectId); IX(UserId, ProjectId); IX(TeamId, ProjectId); **temporal** |
| ApiTokens | Id, Kind (`personal`/`ci`), OwnerUserId, ProjectId?, Name, TokenPrefix `char(12)`, TokenHash `binary(32)`, Scopes (JSON), ExpiresUtc, RevokedUtc, LastUsedUtc | UQ(TokenPrefix); token secret never stored; CHECK ExpiresUtc not null |

### 5.2 `workspace`

| Table | Key columns | Constraints / indexes |
|---|---|---|
| Projects | Id, Key, Name, TeamId, DataClassification, Settings (JSON: four-eyes, confirmation policy, default trials, budgets), Status, RowVersion | UQ(Key); **temporal** |
| ProjectEnvironments | Id, ProjectId, Key, IsProductionLike | UQ(ProjectId, Key) |

### 5.3 `registry`

| Table | Key columns | Constraints / indexes |
|---|---|---|
| McpServers | Id, ProjectId, Key, Name, Status, RowVersion | UQ(ProjectId, Key); **temporal** |
| ServerEnvironments | Id, ServerId, ProjectEnvironmentId, Transport, EndpointConfig (JSON), AuthConfig (JSON, secret refs only), WorkerPoolId, DataClassification, MaxParallelItems, DefaultToolAction, RowVersion | UQ(ServerId, ProjectEnvironmentId); CHECK `ISJSON`; **temporal** |
| ToolCatalogSnapshots | Id, ServerId, ContentHash, ProtocolEra, ProtocolVersion, ServerInfo (JSON), Capabilities (JSON), CapturedUtc | UQ(ServerId, ContentHash) — dedup |
| ToolDefinitionContents | DefinitionHash `binary(32)` PK, Name, Title, Description, InputSchema (JSON), OutputSchema (JSON), Annotations (JSON) | Content-addressed: an unchanged tool is stored once across all snapshots |
| SnapshotTools | SnapshotId, ToolName, DefinitionHash | PK(SnapshotId, ToolName); IX(DefinitionHash) |
| CatalogDiffs | Id, ServerId, FromSnapshotId, ToSnapshotId, Changes (JSON), HasBreakingChanges | UQ(FromSnapshotId, ToSnapshotId) |
| ServerVersions | Id, ServerId, Label, Source, SnapshotId, CiContext (JSON), FirstSeenUtc, LabelDrift | UQ(ServerId, Label, SnapshotId); IX(ServerId, FirstSeenUtc DESC) |
| ToolPolicies | Id, ServerEnvironmentId, ToolName, Classification, Action, BlockInvalidArguments, ConfirmedBy, ConfirmedUtc | UQ(ServerEnvironmentId, ToolName); **temporal** |
| SecretBindings | Id, SecretName, TargetType, TargetId, BoundHost, BoundBy, BoundUtc, InvalidatedUtc | UQ(SecretName, TargetType, TargetId) WHERE InvalidatedUtc IS NULL |

**As implemented (M4.6):** `ToolCatalogSnapshots` (UQ(ServerId, ContentHash); `ToolCount` added), `SnapshotTools`,
`ToolDefinitionContents`, `CatalogDiffs`, `ServerVersions` as designed, with two deviations: a definition is stored
**whole and verbatim** (`Definition` JSON, plus Name/Title/Description for queries) instead of separate schema and
annotation columns, so the catalog hash can be recomputed from storage (the raw definition may carry fields beyond
those columns); `CatalogDiffs.Changes` is `{"$v":1,"changes":[…]}`. New: **`Discoveries`** (Id, ProjectId,
ServerEnvironmentId, JobId (UQ), Status, RequestedByUserId, SnapshotId?, ServerVersionId?, CatalogChanged, Error,
Findings JSON, Created/CompletedUtc) — the request and outcome of a discovery job; `ToolPolicies` gained
`SuggestedClassification` (from annotations, untrusted).
**`ServerChecks`** (Id, ServerEnvironmentId (UQ), Url, Reachable, CheckedUtc, SinceUtc, Error; migration `ServerChecks`)
holds one row per server environment, overwritten by every check of a worker (ARCHITECTURE §8.5): no history, not
temporal, and apart from `ServerEnvironments` so that a check never changes the version a person edits against.

### 5.4 `models`

| Table | Key columns | Constraints / indexes |
|---|---|---|
| ModelProviders | Id, Key, Type, BaseUrl, CredentialSecretName, NetworkLocation, MaxDataClassification, RateLimits (JSON), Enabled | UQ(Key); **temporal** |
| AllowedModels | Id, ProviderId, ModelId, VerifiedCapabilities (JSON), CapabilitiesVerifiedUtc, ResolvedModelIdentity, CapabilityOverrides (JSON), Pricing (JSON), Enabled | UQ(ProviderId, ModelId); **temporal** (keeps the history of verified capabilities) |
| ModelConfigurations | Id, ProjectId, Key, CurrentVersionId, Status | UQ(ProjectId, Key) |
| ModelConfigurationVersions | Id, ModelConfigurationId, VersionNumber, AllowedModelId, Parameters (JSON), ContentHash | UQ(ModelConfigurationId, VersionNumber); immutable |
| AgentProfiles / AgentProfileVersions | same pattern; Content (JSON) | same |
| JudgeRubrics / JudgeRubricVersions | same pattern; scope global or project; Content (JSON) | same |

Implementation notes (M3.1): `CurrentVersionId` has **no foreign key** — header and version rows would reference each other, which makes inserts
order-dependent; the application sets it in the same transaction and the integrity is covered by tests. "Immutable" is enforced in the database by
`AFTER UPDATE, DELETE` triggers `TR_<table>_Immutable` (error 51000), declared in the EF model with `HasTrigger`.
One exception (since 2026-12-22, migration `ServerPurge`): deleting a server, a test set or a
project deletes every row that names it, through the stored procedures `registry.PurgeServer`, `datasets.PurgeDataset`
and `workspace.PurgeProject`, in the transaction that writes the audit event. The application login may execute them and
is still denied deleting an approval or a release decision itself (§12); it works by ownership chaining, so all schemas
need one owner. They set the session flag `sentinel.purge`; with it the triggers let a **delete** through, never an update. `audit.AuditEvents` is not touched. The temporal history of `McpServers`,
`ServerEnvironments`, `ToolPolicies`, `RoleAssignments` and `Projects` keeps the old rows, as for any delete.

One test is deleted the same way (`scenarios.PurgeScenario`, migration `ScenarioPurge`): its versions, reviews and
approvals, and its entries in suites and draft dataset versions. The procedure removes the dataset entries before it sets
the flag, so a test in a published or retired version cannot be deleted (the Api answers `scenario-in-dataset`). Runs keep
their results: they store their own copy of what they ran. The audit event holds the approved content hash.

### 5.5 `scenarios`

| Table | Key columns | Constraints / indexes |
|---|---|---|
| Scenarios | Id, ProjectId, Key, ServerId, Status, CurrentVersionId, LatestApprovedVersionId, RowVersion | UQ(ProjectId, Key) |
| ScenarioVersions | Id, ScenarioId, VersionNumber, State, Origin, FormatVersion, Category, Type, Priority, Title, Content (JSON), ContentHash, BasedOnVersionId, GenerationRequestId, LastEditedBy, SubmittedUtc, RowVersion | UQ(ScenarioId, VersionNumber); **filtered UQ(ScenarioId) WHERE State = 'Draft'** (at most one draft); IX(ContentHash); IX(State, ScenarioId) for review queues; **immutability trigger**: rejects updates to Content/ContentHash when State ≠ 'Draft' |
| ScenarioVersionTags | ScenarioVersionId, Tag | PK(ScenarioVersionId, Tag); IX(Tag) |
| ScenarioVersionToolRefs | ScenarioVersionId, ServerId, ToolName, RefKind (`expected`/`forbidden`/`allowed`/`stubbed`/`step`/`exposed`) | PK(ScenarioVersionId, ToolName, RefKind); **IX(ServerId, ToolName)** — impact analysis for catalog changes |
| AcceptanceCriteria | Id, ScenarioVersionId, Key, Text, Verification | UQ(ScenarioVersionId, Key) |
| AssertionDefinitions | Id, ScenarioVersionId, Key, Type, Severity, IsJudge, Confirmed, Config (JSON) | UQ(ScenarioVersionId, Key); IX(Type) |
| CriterionAssertionLinks | AcceptanceCriterionId, AssertionDefinitionId | PK(both) |
| ScenarioReviews | Id, ScenarioVersionId, ReviewerId, Decision, Comment, CreatedUtc | IX(ScenarioVersionId, CreatedUtc) |
| ScenarioApprovals | Id, ScenarioVersionId, Decision, DecidedBy, DecidedUtc, ApprovedContentHash, Justification | UQ(ScenarioVersionId); **append-only** (DENY UPDATE/DELETE to the app login) |
| TestSuites | Id, ProjectId, Key, Name, Selectors (JSON), RowVersion | UQ(ProjectId, Key) |
| TestSuiteEntries | SuiteId, ScenarioId, PinnedVersionId? | PK(SuiteId, ScenarioId) |
| GenerationRequests | Id, ProjectId, ServerId, RequestedBy, ModelConfigurationVersionId, TemplateVersion, Parameters (JSON), InputHashes (JSON), Status, JobId, DraftsCreated, DraftsDiscarded, Usage (JSON) | IX(ProjectId, CreatedUtc DESC) |

The relational projections (tags, tool refs, criteria, assertion definitions) are **derived from `Content`** when a
version is saved, inside the same transaction. `Content` stays the authoritative form; projections exist for querying,
foreign keys from results, and impact analysis.

**As implemented (M5.1):** `Scenarios` (plus `LatestVersionNumber`, `CreatedUtc`, `DeprecationReason`),
`ScenarioVersions` (plus `CreatedByUserId`, `EditedByHuman`, `DecidedUtc`; `GenerationRequestId` arrives with
generation jobs in M5.5), `ScenarioVersionTags`, `ScenarioVersionToolRefs`, `ScenarioReviews`, `ScenarioApprovals`
(migration `ScenarioLifecycle`). The immutability trigger refuses changes to `Content`/`ContentHash` and deletion of
any version not in state `Draft`; the filtered unique index `UX_ScenarioVersions_OneDraft` enforces one draft per
scenario; `sentinel_app` is denied UPDATE/DELETE on `ScenarioApprovals`. `AcceptanceCriteria`, `AssertionDefinitions`
and `CriterionAssertionLinks` are not created yet (no reader before per-assertion results and coverage);
`GenerationRequests` comes with M5.5.

**As implemented (M5.5, migration `GenerationRequests`):** `GenerationRequests` with `ServerEnvironmentId` and
`SnapshotId` (the catalog snapshot generated from — the environment's latest discovery at request time), `Template`
(instead of `TemplateVersion`), `Requirements` (the requirement text, ≤ 20,000 characters; it inherits the project's
classification), `Error`, `Result` (JSON: generator identity, model calls, repair rounds, notes, discard reasons — the
`Usage` of the design), `CreatedUtc`/`CompletedUtc`; statuses Pending, Running, Completed, Failed; UQ(JobId). FKs to
the project, server, environment, snapshot, job, requesting user and model configuration version (null for
deterministic-only). `ScenarioVersions.GenerationRequestId` (nullable FK, filtered index) is set on the v1 drafts a
request created and carried by their revisions.

**As implemented (M5.2):** `TestSuites` (plus `ServerId` — an execution runs against one server, so a suite selects
scenarios of one server —, `Description`, `CreatedUtc`, `UpdatedUtc`; no `Selectors` column yet: suites are explicit
entries until the `kind: TestSuite` selectors of SCENARIO-FORMAT §12 get a reader) and `TestSuiteEntries` (FKs to the
scenario and the pinned version) in migration `SuitesAndDatasets`.

### 5.6 `datasets`

| Table | Key columns | Constraints / indexes |
|---|---|---|
| GoldenDatasets | Id, ProjectId, Key, Name, ServerId, GatePolicyId?, Status, RowVersion | UQ(ProjectId, Key) |
| DatasetVersions | Id, DatasetId, VersionNumber, Label, State, ManifestHash, PublishedBy, PublishedUtc, RetiredUtc, RowVersion | UQ(DatasetId, VersionNumber); **filtered UQ(DatasetId) WHERE State = 'Draft'** |
| DatasetVersionEntries | DatasetVersionId, ScenarioId, ScenarioVersionId, ContentHash | PK(DatasetVersionId, ScenarioId) — one version per scenario; IX(ScenarioVersionId); **immutability trigger** once the dataset version is Published |

**As implemented (M5.2, migration `SuitesAndDatasets`):** `GoldenDatasets` without `GatePolicyId` (gates are M6) and
without `Status` (no archive operation yet), plus `LatestVersionNumber`, `Description`, `CreatedUtc`;
`DatasetVersions` plus `BasedOnVersionId`, `CreatedByUserId`, `CreatedUtc`, `UpdatedUtc` (every change of a draft's
entries touches the version row, so publishing and editing the same draft at once conflict on its rowversion instead
of publishing a changed manifest), `RetiredByUserId`, `RetirementReason`; filtered unique `(DatasetId, Label) WHERE
Label IS NOT NULL`; CHECK `CK_DatasetVersions_Manifest` (a non-draft has a manifest hash and a publication time).
Triggers: `TR_DatasetVersions_Immutable` refuses deleting a non-draft and changing its manifest hash, number, label or
publication, moving it back to Draft, or a Retired version back to Published; `TR_DatasetVersionEntries_Immutable`
refuses any insert, update or delete of entries of a non-draft version. A trigger error that reaches the application
(error 51000) is reported as a concurrent change (409), because the domain refuses such changes itself. The manifest
hash is SHA-256 over the RFC 8785 JSON array of `{"contentHash": "sha256:…", "key": "…"}` sorted by key (ordinal).

### 5.7 `execution`

(Not `exec`: that is a reserved keyword and breaks every hand-written statement — spike S3.)

| Table | Key columns | Constraints / indexes |
|---|---|---|
| WorkerPools | Id, Key, NetworkZone, Enabled | UQ(Key) |
| Workers | Id, PoolId, InstanceName, Version, Capabilities (JSON), Status, LastHeartbeatUtc, CurrentLoad | IX(PoolId, Status) |
| Executions | Id, ProjectId, Kind, Origin, Status, GateVerdict, Manifest (JSON), ManifestHash, DatasetVersionId?, ServerEnvironmentId, ServerVersionId?, BaselineExecutionId?, RequestedBy, Trigger, CiContext (JSON), IdempotencyKey, Budget (JSON), counters (Total/Completed/Passed/Failed/Errored), EvaluationRevision, CancelRequestedUtc, RowVersion | IX(ProjectId, CreatedUtc DESC) INCLUDE(Status, GateVerdict); IX(DatasetVersionId, ServerVersionId); filtered IX(Status) WHERE Status IN ('Pending','Running','Finalizing'); filtered UQ(ProjectId, IdempotencyKey) WHERE IdempotencyKey IS NOT NULL |
| ExecutionTargets | Id, ExecutionId, Ordinal, ModelConfigurationVersionId?, AgentProfileVersionId? | UQ(ExecutionId, Ordinal) |
| ExecutionItems | Id `bigint`, ExecutionId, TargetId, ScenarioVersionId, TrialIndex, Status, Outcome, FailureCategory, DurationMs, CompletedUtc | UQ(ExecutionId, TargetId, ScenarioVersionId, TrialIndex); IX(ExecutionId, Status); IX(ScenarioVersionId, CompletedUtc) for scenario history |
| Jobs | Id, Type, ProjectId, ExecutionId?, PoolId, Status, Priority, Payload (JSON — IDs only), Attempt, MaxAttempts, LeaseWorkerId, LeaseToken, LeaseExpiresUtc, QueuedUtc, StartedUtc, CompletedUtc, LastError, RowVersion | filtered IX(PoolId, Priority, CreatedUtc) WHERE Status IN ('Pending','Queued'); filtered IX(LeaseExpiresUtc) WHERE Status = 'Running' (reaper) |
| JobItems | JobId, ExecutionItemId | PK(JobId, ExecutionItemId) |
| ExecutionSchedules | Id, ProjectId, Name, CronExpression, TimeZone, ExecutionTemplate (JSON: source, environment, targets, trials, gate policy), Enabled, NextRunUtc, LastExecutionId, RowVersion | filtered IX(NextRunUtc) WHERE Enabled = 1; **temporal** |
| Attempts | Id `bigint`, ExecutionItemId, JobId, AttemptNumber, WorkerId, Status (`completed`/`abandoned`), TerminationReason, ObservedCatalogHash, ProviderModelIds (JSON), StartedUtc, EndedUtc | UQ(ExecutionItemId, AttemptNumber) |
| ExecutionSteps | Id `bigint`, AttemptId, Sequence, Kind, StartedUtc, DurationMs, Summary, Data (JSON, masked, size-capped) | UQ(AttemptId, Sequence); ROW compression |
| ModelCalls | StepId PK/FK, ProviderModelId, StopReason, InputTokens, OutputTokens, LatencyMs, ToolCallCount | IX for token analytics via ExecutionItem join |
| ToolCalls | Id `bigint`, StepId, AttemptId, Sequence, ToolName, ProviderToolName, Origin, Arguments (JSON, masked), ArgumentsHash, ArgumentsSchemaValid, PolicyDecision, Mode, LatencyMs | IX(AttemptId, Sequence); IX(ToolName) INCLUDE(LatencyMs) |
| ToolResults | ToolCallId PK/FK, IsError, ProtocolErrorCode, ContentText (masked, truncated at configurable cap), StructuredContent (JSON, masked), Truncated, SizeBytes, OutputSchemaValid | — |
| ExecutionArtifacts | Id `bigint`, AttemptId, Kind (`provider-raw`, `jsonrpc-log`, `full-trace`), Encoding (`gzip`), Content `varbinary(max)`, SizeBytes, Sha256 | IX(AttemptId); placed on a separate filegroup |
| OutboxMessages | Id `bigint`, Type, Destination, Payload (JSON), CreatedUtc, SentUtc, PublishAttempts | filtered IX(CreatedUtc) WHERE SentUtc IS NULL |
| IdempotencyRecords | Scope, Key, RequestHash, ResourceId, ExpiresUtc | PK(Scope, Key) |

**As implemented (M4.1):** `WorkerPools`, `Executions`, `ExecutionTargets`, `ExecutionItems`, `Jobs`, `JobItems`
(migration `ExecutionSchema`; the `execution` schema is granted to `sentinel_app` in `10-roles.sql`), plus one
refinement: **`ExecutionScenarios`** (Id, ExecutionId, Key, Title, Category, Content JSON, ContentHash) holds the exact
normalized scenario each execution runs, and `ExecutionItems.ScenarioId` points to it instead of `ScenarioVersionId`.
Ad-hoc executions (M4) carry their scenarios before managed scenario versions exist (M5); when they do, a snapshot gets
a link to its scenario version, and results still point at the content that was actually evaluated. Idempotency is a
filtered unique index on `Executions(ProjectId, IdempotencyKey)` with the request hash stored on the execution (same
key, different request → 409); a separate `IdempotencyRecords` table is not needed for executions. Results tables
(steps, tool calls, assertion results, metrics), `Workers`, `Attempts` and `OutboxMessages` arrive with the steps that
write them (M4.2–M4.5). M4.3a added `Workers`, `Attempts`, `ExecutionArtifacts` and `eval.AssertionResults` (keyed by
the assertion id of the scenario snapshot instead of `AssertionDefinitionId`, which needs managed scenario versions, M5).
`ExecutionSteps`, `ModelCalls`, `ToolCalls` and `ToolResults` are not created yet: the masked item evaluation (trace
included) is stored as one gzip artifact per attempt; the relational projections follow when analytics need them.
M4.7 added `ExecutionItems.OutcomeReason` (`nvarchar(1000)`, migration `ItemOutcomeReason`): the engine's one-line
outcome reason, masked by the worker, or a platform-written reason (worker lost, environment changed, no result); the
API addresses items by (scenario key, target ordinal, trial), never by the `bigint` id.

**As implemented (M5.3):** `Executions.DatasetVersionId` (nullable FK to `datasets.DatasetVersions`, filtered index;
set exactly for executions of kind `dataset` — the domain enforces it), migration `ExecutionSource`. The manifest's
`source` section (`ad-hoc` | `suite` | `dataset`) records what was resolved; `ServerVersionId` and
`BaselineExecutionId` come with regression baselines (M6).

**Tool tries (2026-12-22):** one call a person makes to look at a tool is an execution of kind `ToolTry` with one
functional scenario (`tool-try`) of one step, so the job, the tool policy, the evidence, masking, retention and purges are
the same (migration `ToolTryKind` widens `CK_Executions_Kind`; its manifest `source.kind` is `tool-try`). It is not a test result: the
list of executions leaves it out, no gate is pinned, and it has neither a dataset version nor a CI context, so no baseline,
trend or release evidence can contain it.

### 5.8 `eval`

| Table | Key columns | Constraints / indexes |
|---|---|---|
| AssertionResults | Id `bigint`, AttemptId, ExecutionItemId, AssertionDefinitionId, EvaluationRevision, Outcome, Expected (JSON, masked), Actual (JSON, masked), Message, EvidenceSteps (JSON), JudgeDetails (JSON) | IX(ExecutionItemId, EvaluationRevision); IX(AssertionDefinitionId, Outcome) |
| MetricDefinitions | Key PK, Name, Unit, Direction, Description | seeded |
| MetricValues | Id `bigint`, ExecutionId, EvaluationRevision, ScopeType (`item`/`scenario`/`tool`/`target`/`execution`), TargetId?, ScenarioId?, ToolName?, ExecutionItemId?, MetricKey, Value `float`, Numerator, Denominator, SampleCount, CiLow, CiHigh | IX(ExecutionId, EvaluationRevision, MetricKey, ScopeType) INCLUDE(Value); IX(MetricKey, ScenarioId) for trends. A nonclustered columnstore index is an option once trend queries justify it |
| QualityGatePolicies / Versions | Id, ProjectId, Key; Version: Content (JSON), ContentHash | immutable versions |
| QualityGateResults | Id, ExecutionId, EvaluationRevision, PolicyVersionId, RuleKey, Scope, Value, Threshold, Verdict, Severity | IX(ExecutionId, EvaluationRevision) |
| Baselines | Id, ProjectId, DatasetId, ExecutionId, Tag, PromotedBy, PromotedUtc, Active | filtered UQ(DatasetId, Tag) WHERE Active = 1 |
| RegressionComparisons | Id, ExecutionId, BaselineExecutionId, EvaluationRevision, IntendedDimension, DifferingDimensions (JSON), IsConfounded, Summary (JSON) | UQ(ExecutionId, BaselineExecutionId, EvaluationRevision) |
| RegressionFindings | Id `bigint`, ComparisonId, Kind, ScenarioId?, TargetKey?, ToolName?, MetricKey?, BaselineValue, CurrentValue, PValue, Significance, Details (JSON) | IX(ComparisonId, Kind) |
| FailureTriage | Id, ProjectId, ScenarioId, ExecutionItemId?, Label, DefectRef, Note, TriagedBy, TriagedUtc, Active | IX(ScenarioId, Active) |
| JudgeCalibrationLabels | Id, AssertionResultId, RubricVersionId, HumanVerdict, LabeledBy, LabeledUtc | UQ(AssertionResultId, LabeledBy) |
| ReleaseAssessments | Id, ProjectId, ServerId, ServerVersionId, Decision, Justification, Evidence (JSON: executions, gate snapshot, waivers), DecidedBy, DecidedUtc | **append-only**; IX(ServerVersionId) |

**As implemented (M4.5):** `MetricValues` as designed (scope `Execution`/`Target`/`Scenario` with a CHECK on which ids
are set; `ScenarioId` points to the execution's scenario snapshot; metric keys are code constants, `MetricDefinitions`
is not seeded yet), plus **`ScenarioResults`** (Id, ExecutionId, EvaluationRevision, ScenarioId, TargetId, Verdict,
Trials/Passed/Failed/Errored/Skipped with a CHECK that they add up, PassRate, WilsonLow/High, Flaky, Policy;
UQ(ExecutionId, EvaluationRevision, ScenarioId, TargetId)) — the trial verdict is not a metric. `Executions` gained
`Verdict`, `VerdictReason` and `EvaluationRevision`; `GateVerdict` waits for quality gate policies (M6).

**As implemented (M6.1, migration `Regression`):**

- **`Baselines`:** as designed, plus `ReplacedUtc`. Promoting a run deactivates the previous active baseline of the
  same tag in the same transaction. The filtered unique index `UX_Baselines_Active` (DatasetId, Tag) WHERE
  Active = 1 makes a concurrent second promotion fail rather than create two active baselines. Rows are never
  deleted, so the history stays.
- **`RegressionComparisons`:** keeps the uniqueness and the IntendedDimension column from the design. It differs from
  the design in these columns:
  - `BaselineId?`: the baseline record used, null for an on-request comparison.
  - `Confounded` and `Statement`: the comparability statement.
  - The counts `Matched`, `NewFailures` and `SignificantNewFailures`.
  - `Result`: the engine's whole `RegressionResult` as JSON, holding masked evidence only.
  - These replace `DifferingDimensions` and `Summary`, which the result contains.
- **`RegressionFindings`:** has Kind, Subject, Description and Degradation instead of per-value columns. The values
  are in the comparison's result.
- **Stored only by the finalizer:** a comparison is stored only when the finalizer completes a run of a golden
  dataset that has an active `default` baseline. The comparison is written in the same transaction, with the new
  evaluation revision.
- **On-request comparisons are not stored:** `GET …/compare` computes a comparison and returns it without writing
  it.
- `Executions.BaselineExecutionId` and `ServerVersionId` are still not added. The comparison rows carry the baseline.
  The server version comes from the CI context's `serverVersion` label when one is given; otherwise the comparer
  falls back to the observed catalog hashes.

**As implemented (M6.2a, migration `QualityGates`):**

- **`QualityGatePolicies`:** Id, ProjectId, Key (unique per project), Title, LatestVersionNumber, IsProjectDefault,
  RowVersion. The filtered unique index `UX_QualityGatePolicies_ProjectDefault` (ProjectId) WHERE
  IsProjectDefault = 1 allows at most one project default.
- **`QualityGatePolicyVersions`:** PolicyId, VersionNumber (unique per policy), Content (the YAML as submitted),
  ContentHash (SHA-256 of the UTF-8 content as stored — trimmed; the domain computes it, so the two never disagree), CreatedBy. The trigger `TR_QualityGatePolicyVersions_Immutable` refuses
  every UPDATE and DELETE.
- **Gate results** take two tables instead of the designed per-rule `QualityGateResults`:
  - `QualityGateEvaluations`: ExecutionId and EvaluationRevision (unique together), PolicyVersionId, ComparisonId?
    (the regression comparison it read), Verdict, Reason.
  - `QualityGateRuleResults` (`bigint`): Ordinal, RuleId, Metric, Condition, Scope, Blocking, Status, Actual,
    Detail.
- **Other columns:** `Executions.GateVerdict` (latest revision; null when not gated) and
  `GoldenDatasets.GatePolicyId?` (the dataset's binding gate).
- **Pinned at creation in the execution manifest:**
  - `gate`: policy key, version, content hash, source, and the run's own error-rate limit.
  - `baseline`: the execution, plus the tag and baseline id when it came from a dataset baseline.
- **Changes M6.1's behaviour:** M6.1 resolved the dataset baseline at finalization. It is now resolved when the run
  is created.
- **Finalizer check:** the finalizer recomputes the hash from the stored content and refuses a version that does not
  match what the run pinned. The gate is then inconclusive.

**As implemented (M6.3, migration `FailureTriage`):** `FailureTriage` (Id, ProjectId, **ScenarioKey** instead of
ScenarioId — ad-hoc runs' scenarios need not exist on the platform —, **TargetKey?** (model configuration key; null =
every target), Label, DefectRef (an issue key or an http(s) link, validated by the domain), Note, ExecutionId +
ExecutionItemId (the failed or errored item it was triaged from), TriagedBy/Utc, Active, ResolvedBy/Utc, Resolution).
Filtered unique index `UX_FailureTriage_Active` (ProjectId, ScenarioKey, TargetKey) WHERE Active = 1: one active label
per scenario and target (NULL counts as one value); relabelling resolves the previous label ("Relabelled as …") in the
same transaction, so the history stays.

**As implemented (M6.4, migration `ReleaseAssessments`):**

- **Table:** `ReleaseAssessments` (Id, ProjectId, ServerId, **VersionLabel** instead of ServerVersionId, Decision,
  Justification, **Waivers** JSON, **Evidence** JSON, **EvidenceHash**, DecidedBy/Utc). VersionLabel is the label the
  evidence runs carry in their CI context (`serverVersion`). Evidence is the whole readiness snapshot the decider
  reviewed, and EvidenceHash is that snapshot's RFC 8785 SHA-256, which the request had to name.
- **Index:** IX(ProjectId, ServerId, VersionLabel, DecidedUtc).
- **Append-only, enforced twice:** by the trigger `TR_ReleaseAssessments_AppendOnly`, and by
  `DENY UPDATE, DELETE … TO sentinel_app` in `deployment/sql/10-roles.sql`. The role test checks the DENY.
- **Finding evidence runs:** they are found with `JSON_VALUE(CiContext, '$.serverVersion')`, with the label passed as a
  parameter. There is no index on it yet; add a persisted computed column when volumes need one.

### 5.9 `audit` and `ops`

| Table | Key columns | Constraints / indexes |
|---|---|---|
| audit.AuditEvents | Id `bigint`, OccurredUtc, ActorType (`user`/`token`/`worker`/`system`), ActorId, ActorDisplay, OnBehalfOfUserId, Action, EntityType, EntityId, ProjectId, Outcome (`success`/`denied`/`failed`), CorrelationId, SourceAddress, Changes (JSON, masked), PrevHash?, Hash? | Clustered on Id; IX(EntityType, EntityId, OccurredUtc); IX(ActorId, OccurredUtc); IX(ProjectId, OccurredUtc); IX(Action, OccurredUtc); **append-only** (§7) |
| ops.SystemSettings | Key PK, Value (JSON) | **temporal** |
| ops.NetworkAllowRules | Id, PoolId?, Purpose (`mcp`/`llm`), HostPattern / Cidr, Ports | **temporal** |
| ops.RetentionPolicies | Id, ProjectId?, DataClass, RetainDays | **temporal** |
| ops.Secrets | Id, Scope, ProjectId?, Name, Ciphertext `varbinary(max)`, KeyId, Version, Description, RotatedUtc | UQ(Scope, ProjectId, Name); never selected by read APIs |
| ops.DataProtectionKeys | Standard ASP.NET Core Data Protection EF table | Required for multi-instance Api and secret decryption |

## 6. JSON Storage Strategy

### 6.1 Type

| SQL Server version | Storage | Notes |
|---|---|---|
| 2022 (minimum) | `nvarchar(max)` + `CHECK (ISJSON(col) = 1)` | Works with EF Core JSON mapping and `JSON_VALUE`/`OPENJSON` |
| 2025 (recommended) | Native `json` type | EF Core 10 uses it at database compatibility level ≥ 170 (`UseCompatibilityLevel(170)`); binary storage, faster parsing. EF can migrate existing `nvarchar(max)` JSON columns — must be planned and tested, not left to an accidental migration (ADR-003) |

The choice does not affect the domain, but it **is baked into the migrations** (spike S3: compatibility level 160
generates `nvarchar(max)`, 170 generates `json`; the `json` set cannot be applied to 2022). Therefore the SQL Server
baseline (OQ-01) must be decided before M3. If 2022 must be supported, the baseline is `nvarchar(max)` and moving to
`json` is a later planned migration. Observed difference: with `nvarchar(max)` EF escapes non-ASCII characters
(`\u0130stanbul`), the `json` type stores them as-is — `JSON_VALUE`/`OPENJSON` results are identical, ad-hoc SQL on the
raw column is not. LINQ into JSON (scalar, primitive collection, nested collection `Any`) translated correctly on both.

### 6.2 What is JSON and why

| JSON column | Why JSON |
|---|---|
| ScenarioVersions.Content | A versioned document whose schema is defined by the scenario format; stored canonical for hashing; queried through relational projections |
| ToolDefinitionContents.InputSchema / OutputSchema / Annotations | Arbitrary JSON Schema documents from servers |
| ToolCalls.Arguments, ToolResults.StructuredContent | Arbitrary, nested, tool-specific payloads |
| Executions.Manifest | Immutable experiment description; read as a whole |
| Model/agent/judge/gate version content | Versioned configuration documents |
| AssertionDefinitions.Config, AssertionResults.Expected/Actual | Type-specific shapes |
| Settings, capabilities, CI context | Sparse, evolving key/value sets |

**Rules:** every JSON document carries an internal shape version (`"$v": 1`) for evolution; nothing in a hot query path
filters on JSON — such values are promoted to columns or projection tables; JSON is size-capped per column at the
application level.

### 6.3 Tool arguments

Tool arguments are not an entity of their own. Arguments are arbitrary nested JSON; normalizing them into rows
(entity–attribute–value) would make storage larger, queries slower and reconstruction lossy (types, ordering, nulls).

Design: arguments are stored as JSON on `ToolCalls` (with `ArgumentsHash` for grouping/replay), and the **analytical
need** — per-argument correctness and change detection — is served by:

- `AssertionResults` for argument assertions (path, expected, actual, outcome), and
- argument-level regression findings (`RegressionFindings` with `Kind = argument-change` and the JSONPath in `Details`).

If argument-level ad-hoc analytics beyond this is required later, a derived `ToolCallArgumentValues` projection (top-level
paths only) can be added without changing the source of truth.

## 7. Audit and History

| Mechanism | Used for | Why |
|---|---|---|
| **Domain versioning** (immutable version tables) | Scenarios, datasets, model configs, agent profiles, rubrics, gate policies, catalogs | History *is* the domain: executions reference versions |
| **System-versioned temporal tables** | Mutable configuration: projects, servers, environments, tool policies, providers, allowed models, role assignments, settings, network rules, retention | "What was the configuration at time T" for investigations; EF Core supports temporal tables natively |
| **AuditEvents** | Who did what: logins, permission changes, approvals, publishes, executions, policy changes, secret creation/rotation (never values), denied authorization attempts, data exports | Business-level audit trail; written in the same transaction as the change |

Audit integrity:

- The application login has `INSERT` and `SELECT` on `audit.AuditEvents` only (`DENY UPDATE, DELETE`); purging runs
  under a separate maintenance login.
- Optional **tamper evidence**: either SQL Server **ledger** (append-only ledger table, SQL Server 2022+) or an
  application hash chain (`PrevHash`, `Hash`). Ledger tables cannot be purged by row, which conflicts with retention;
  the choice depends on the organization's audit retention policy (OQ-09). Default proposal: hash chain + DENY permissions.
- **As implemented (M3.5): hash chain.** Each event has a `ChainSequence` (1, 2, 3 …, unique) and
  `Hash = SHA-256(versioned JSON array of every recorded field + ChainSequence + PrevHash)`. An audited unit of work
  takes a transaction-owned app lock (`sp_getapplock`, `mcp-sentinel/audit-chain`), reads the head of the chain, seals
  its events after it and commits them **with** the business change (one transaction, inside the EF retry strategy; a
  retry re-seals). Identity order is not used for the chain: SQL Server does not guarantee that identity values follow
  row order in a batched insert. A CHECK rejects unsealed rows. Verification (`POST /api/v1/audit-events/verify`,
  `audit.read`) walks the chain and reports the first changed, missing or re-linked event.
- Limits: a hash chain detects edits by anyone who does not rewrite the rest of the chain; a sysadmin can recompute
  the whole chain. Export the reported head hash regularly to a system outside the database (SIEM, OQ-10) — that
  anchor is what detects a full rewrite. A retention purge (M8) removes the oldest events; verification then starts at
  the oldest kept event (reported as `firstSequence`), so purges must record the last purged hash.
- Audit stores user IDs plus a display-name snapshot; personal data handling (KVKK) for departed users is done by
  pseudonymizing `Users`, not rewriting audit rows.

## 8. Execution Data Volume and Artifacts

Rough sizing against the proposed NFR-06 (50,000 items/day) — **to be validated by load tests**:

| Data | Rows/day (est.) | Notes |
|---|---|---|
| ExecutionItems | 50 k | |
| ExecutionSteps | ~1 M | ~20 steps per agentic item |
| ToolCalls / ToolResults | ~300 k | |
| AssertionResults | ~400 k | |
| Artifacts | up to 50 k | Size dominates: raw provider payloads |

Consequences:

- **Raw artifact capture policy:** always for failed/errored items and release-evidence executions; sampled for
  passed items (default 10 %); configurable per project. *As implemented (M4.8):*
  - The raw protocol messages (`trace.messages`) are what the policy drops. Evaluation, assertions, metrics, tool
    calls and model turns are always kept.
  - Golden dataset runs count as release evidence.
  - For other passed items, an item keeps its raw messages when `itemId % 100 < share`. The share (0–100) is pinned
    in the manifest, so the same items are chosen every time.
  - A dropped item's evidence carries `capture { rawMessages: false, droppedMessages, reason }`, and the trace viewer
    shows it.
  - `Executions` gained `InputTokens`, `OutputTokens` and `CancelReason` (migration `ExecutionBudgets`). Artifacts are gzip-compressed in `varbinary(max)` on a separate
  filegroup.
- `ToolResults.ContentText` and step `Data` are size-capped; full content is in the artifact when captured.
- SQL Server remains the store. If artifact volume exceeds what the DBA team accepts, the escape hatch is an
  `IArtifactStore` adapter to an on-prem object store — introduced only with evidence (ADR-002).
- **Partitioning** of the largest tables by month is a later option; it constrains clustered keys and foreign keys, so the
  decision is deferred to load testing (M10) rather than adopted speculatively.

## 9. Data Retention

| Data class | Default (proposal) | Mechanism |
|---|---|---|
| Raw artifacts | 30 days | Batched delete by `CreatedUtc` |
| Trace detail (steps, tool calls/results, assertion results) | 90 days | Batched delete per execution |
| Executions, targets, items (summary), metric values, gate results, regression findings | 2 years | Batched delete per execution |
| Scenario/dataset versions, approvals, release assessments | Indefinite while the project exists | Never purged automatically |
| Audit events | ≥ 7 years | Purge by age under maintenance login |
| Discovery snapshots | Indefinite (deduplicated, small) | — |

- **Evidence hold:** executions referenced by an active baseline, a release assessment, or a manual legal hold are
  exempt from trace purging.
- Purge runs as a leader-elected background job in small batches (e.g. 5,000 rows, with a delay) during a maintenance
  window to limit log growth and lock escalation; each run writes an audit event with counts.
- Retention values require legal/compliance confirmation (KVKK, internal audit) — OQ-09. **Decided 2026-12-18 (D4):** the
  proposals above are the policy; legal review can change the configuration without a code change.

**As implemented (M8.1).** The Api's platform loop runs `RetentionService` (leader-elected with the other loops) at most
once per `Sentinel:Retention:IntervalMinutes` (default 60):

- Two stages, as in the table and NFR-12. The item evidence (`execution.ExecutionArtifacts`, one gzipped document per
  attempt: evaluation, trace and raw protocol messages) of executions completed more than `RawArtifactDays` (30) ago
  loses its raw messages: it is rewritten without them, notes `capture.reason` ("removed by retention after 30 days",
  shown in the trace viewer) and is marked `RawRemovedUtc`. After `TraceDetailDays` (90) the evidence and the assertion
  results are deleted. Every stage runs in batches of `BatchSize` (5,000) rows, at most `MaxBatchesPerRound` (20)
  batches per stage and round, so one round never holds long locks; the rest follows in the next round.
- The evidence hold is computed every round: executions pinned by an active baseline, executions on legal hold
  (`PUT /projects/{p}/executions/{id}/legal-hold`, needs `project.manage` and a reason, audited), and every execution a
  release assessment's stored evidence names (its runs, the runs it superseded, and their regression baselines).
- Each round that changed something writes the audit event `retention.purged` with the counts and cut-offs.
- Summaries stay: executions, items, verdicts, metrics, gate evaluations and regression findings are not purged yet
  (the 2-year class), and audit events are not purged (that needs the `sentinel_maintenance` login). Both purges are
  due before the first data reaches 2 years (December 2028, decision D4).
- The trace viewer says that a missing trace was either never recorded or removed by retention.

## 10. Transactions and Concurrency

| Use case | Transaction boundary | Concurrency control |
|---|---|---|
| Edit draft scenario | Version content + projections + audit | `rowversion` (`If-Match`) |
| Submit / approve / reject | Version state + approval row + scenario pointers + audit | `rowversion` on version; filtered unique draft index |
| Publish dataset version | State, manifest hash, re-verification of entries, audit | `rowversion`; immutability trigger after commit |
| Create execution | Execution + manifest + targets + items + jobs + outbox + audit (bulk insert for large matrices) | Idempotency key |
| Claim job | Single `UPDATE … WHERE Id = @id AND Status = 'Queued'` with `OUTPUT` | Row-level conditional update |
| Heartbeat | `UPDATE … WHERE Id = @id AND LeaseToken = @token` | Lease token |
| Ingest item result | Steps, calls, results, artifacts, assertion results, item metrics, item status, execution counters | Idempotent per (item, attempt); stale lease token rejected |
| Finalize execution | Aggregates, regression, gates, status | Leader-elected; idempotent per evaluation revision |

Leader election for background loops: `sp_getapplock` (session-owned) per loop name, on a **dedicated non-pooled
connection** (`Pooling=false`) held for the leadership period, released with `sp_releaseapplock`, health-checked every
iteration (step down if the connection breaks). Verified in spike S3: with pooling, a "closed" connection kept the lock.
Claim and reaper/heartbeat races were also verified: 1,000 jobs × 3 duplicate deliveries → each claimed exactly once;
reaper vs heartbeat → no heartbeat succeeded on a reaped job.

## 11. Migrations

- EF Core migrations are the source of schema changes; hand-written SQL inside migrations for triggers, permissions and
  anything EF cannot express.
- **Rules from spike S3:** (1) all hand-written DDL inside migrations is wrapped in `EXEC(N'…')` — otherwise the idempotent
  script fails (`CREATE TRIGGER` must start a batch, EF wraps migrations in `IF … BEGIN … END`); (2) every trigger is
  declared in the EF model with `HasTrigger(...)` — an undeclared trigger makes every EF insert fail (error 334); a test
  compares `sys.triggers` with the model; (3) CI generates the idempotent script and applies it **twice** to a fresh SQL
  Server container on every build.
- Migration sets are specific to the database **compatibility level** (the JSON column type is generated into them), so
  the SQL Server baseline (OQ-01) must be fixed before the first migration is written (§6.1).
- **Production:** migrations are delivered as **idempotent SQL scripts** (`dotnet ef migrations script --idempotent`)
  or an EF migration bundle, reviewed by a DBA and applied by the deployment pipeline under the migrator login. The Api
  never migrates on startup in production; it checks the schema version and reports *not ready* if behind.
- **Expand/contract** for zero-downtime upgrades: add columns/tables → deploy code that writes both → backfill →
  remove old.
- Migration tests: apply all migrations to an empty database, and upgrade from the previous release's schema with
  representative data (Testcontainers). Implemented in M3.1 for the empty-database case (`tests/McpSentinel.Infrastructure.Tests`);
  the upgrade test starts with the first released schema. Database options and roles live in `deployment/sql/` and are applied
  by the DBA / deployment, not by EF migrations. `ROW`/`PAGE` compression (§3) is not in the migrations yet: it is left to the DBA
  until the execution tables exist (M4).

## 12. Database Security

| Login / role | Rights |
|---|---|
| `sentinel_app` | DML on application schemas; `DENY UPDATE, DELETE` on `audit.AuditEvents`, `scenarios.ScenarioApprovals`, `eval.ReleaseAssessments`; `EXECUTE` on the four purge procedures; no DDL |
| `sentinel_migrator` | DDL; used only by deployments |
| `sentinel_maintenance` | Purge rights for retention jobs |
| `sentinel_reporting` (optional) | `SELECT` on curated reporting views for enterprise BI |

Encryption at rest with **TDE**; TLS for connections (`Encrypt=True`, validated certificate); encrypted backups.
Secret values in `ops.Secrets` are additionally encrypted by the application (SECURITY §6).
