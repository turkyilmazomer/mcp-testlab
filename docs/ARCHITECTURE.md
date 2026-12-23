# MCP TestLab — Architecture

> Status: **Accepted 2026-12-17** (architecture review).
> Decisions referenced as ADR-xxx are in [ARCHITECTURE-DECISIONS.md](ARCHITECTURE-DECISIONS.md).

## 1. Overview

MCP TestLab is a **modular monolith** (the Platform: API + background services + SQL Server) with **independently
deployable, stateless execution workers**, plus three clients: a React web dashboard, a VS Code extension and a CLI.
The evaluation logic lives in an **Engine** — a set of .NET libraries with no dependency on ASP.NET Core or the
database — so exactly the same code evaluates scenarios on a developer laptop, in CI, and on central workers.

The three architectural ideas everything else follows from:

1. **Trace-first evaluation (ADR-005).** Running a scenario *captures* an immutable trace (non-deterministic: it
   involves an LLM and a live server). Evaluating it is a *pure function* of the trace and the scenario
   (deterministic). Verdicts can therefore be recomputed, audited and re-scored without re-running anything.
2. **The Platform never talks to systems under test (ADR-004).** Only workers (or local clients) open connections to MCP
   servers and LLM providers. The API process — which holds database credentials — has no network path to untrusted
   endpoints and does not even reference the code that could create one.
3. **SQL Server is the system of record; RabbitMQ only carries signals (ADR-002, ADR-008).** Job state, leases and
   results live in SQL Server. Broker messages contain identifiers, never payloads or secrets, and losing the broker
   loses no data.

## 2. Quality Attributes and Architectural Style

| Quality attribute | Architectural response |
|---|---|
| Security (untrusted servers, sensitive data) | Network-zoned workers, tool execution gateway, SSRF-safe egress, masking at capture, secret bindings, API isolated from SUT |
| Reproducibility | Execution manifests with content hashes; stored traces; re-scoring; statistical trials |
| Extensibility (transports, providers, assertions) | Narrow ports with explicit capability models; assertion registry; versioned scenario format |
| Maintainability | Modular monolith, one database, module boundaries enforced by architecture tests, few deployables |
| Operability on-prem | 4 runtime components (API, Worker, SQL Server, RabbitMQ) + IdP; OpenTelemetry; health checks |
| Testability | Engine runs in-process with fixture MCP servers and a scripted model provider; Testcontainers for SQL/RabbitMQ |

**Why not microservices:** the domain is one cohesive bounded area (quality evaluation) with strong transactional needs
(approval + audit + dataset publishing), a single team owner, and on-prem operations staff who pay for every extra
deployable. The one part with genuinely different runtime characteristics — execution — *is* split out as a worker
(ADR-001).

## 3. System Context

```mermaid
flowchart LR
    dev([Developer]):::person
    tester([Tester / QA Lead]):::person
    admin([Administrator]):::person
    ci([CI/CD Pipeline]):::ext

    subgraph sentinel[MCP TestLab]
        platform[Platform<br/>API + Dashboard + Background services]
        workers[Execution Workers]
    end

    idp[(Enterprise IdP<br/>OIDC)]:::ext
    secrets[(Secret store<br/>built-in or Vault)]:::ext
    mcp[MCP servers under test]:::sut
    llm[LLM providers<br/>on-prem or permitted external]:::ext
    otel[(Monitoring stack<br/>OTLP collector)]:::ext

    dev -->|VS Code / CLI / browser| platform
    tester -->|browser| platform
    admin -->|browser| platform
    ci -->|CLI| platform
    platform --> idp
    platform --> secrets
    workers -->|HTTPS jobs + results| platform
    workers -->|MCP| mcp
    workers -->|provider APIs| llm
    dev -. local mode: CLI / VS Code engine .-> mcp
    dev -. local mode .-> llm
    platform --> otel
    workers --> otel

    classDef person fill:#dbeafe,stroke:#1e40af
    classDef ext fill:#f3f4f6,stroke:#6b7280
    classDef sut fill:#fee2e2,stroke:#b91c1c
```

The red node is the **system under test (SUT)**: treated as untrusted in every flow.

## 4. Containers

```mermaid
flowchart TB
    subgraph clients[Clients]
        web[Web Dashboard<br/>React + TypeScript SPA]
        vsc[VS Code Extension<br/>TypeScript]
        cli[CLI 'sentinel'<br/>.NET single-file]
    end

    subgraph platformzone[Platform zone]
        api[McpSentinel.Api<br/>ASP.NET Core: REST API, BFF, SPA host,<br/>scheduler, outbox publisher, finalizer]
        sql[(SQL Server<br/>system of record)]
        mq[[RabbitMQ<br/>dispatch only]]
    end

    subgraph workerzone["Worker zones — one pool per network zone"]
        w1[McpSentinel.Worker<br/>Engine host]
        w2[McpSentinel.Worker]
    end

    sut[(MCP servers)]
    llm[(LLM providers)]

    web -->|HTTPS, cookie session BFF| api
    vsc -->|spawns, JSON-RPC over stdio| cli
    vsc -->|HTTPS, bearer token| api
    cli -->|HTTPS, bearer / PAT| api
    api --> sql
    api -->|publish job ids| mq
    w1 -->|consume job ids| mq
    w2 -->|consume| mq
    w1 -->|HTTPS: claim, package, heartbeat, results| api
    w2 -->|HTTPS| api
    w1 --> sut
    w1 --> llm
    cli -. local engine .-> sut
    cli -. local engine .-> llm
```

| Container | Responsibility | Scaling | State |
|---|---|---|---|
| **Api** | REST API, dashboard BFF and static SPA hosting, authorization, all writes to SQL, scheduler, outbox publisher, lease reaper, execution finalizer, retention jobs | Horizontal; singleton background loops use a SQL Server application lock for leader election | Stateless (Data Protection keys in SQL) |
| **Worker** | Claims jobs, resolves secrets just-in-time, runs the Engine (discovery, generation, executions, judge, re-scoring), streams results to the API | Horizontal per **worker pool**; concurrency via prefetch and `MaxConcurrentItems` | Stateless; no database credentials |
| **SQL Server** | Authoritative data: configuration, scenarios, datasets, jobs, traces, metrics, audit | DBA-managed HA (Always On AG or FCI — per the organization's standard) | Persistent |
| **RabbitMQ** | Wake-up signals for workers, per pool; dead-lettering of malformed messages | 3-node cluster, quorum queues | Disposable — rebuilt from SQL by the reaper |
| **Web Dashboard** | Developer views, Tester Workspace, Admin console | Static files served by Api | None |
| **CLI** | Local engine host, platform client, CI entry point, local engine server for VS Code | Per invocation | Local files only |
| **VS Code Extension** | Developer UX; delegates execution to the CLI engine (local) or the platform (central) | Per user | Workspace files |

**Worker pools** map to **network zones**. An MCP server environment is assigned to the pool that can reach it
(e.g. `orders-zone`). Workers in a zone need outbound HTTPS to the Api and AMQPS to RabbitMQ — never inbound access, and
never SQL Server access. If AMQPS across zones is not permitted, see the HTTPS long-poll alternative in ADR-008.

## 5. Code Structure and Platform Modules

### 5.1 Repository layout

```text
mcp-sentinel/
├── src/
│   ├── engine/                         # no ASP.NET Core, no EF Core
│   │   ├── McpSentinel.Scenarios/      # scenario format model, YAML I/O, validation, canonicalization, hashing
│   │   ├── McpSentinel.Evaluation/     # PURE: trace model, assertions, metrics, regression, quality gates (no I/O)
│   │   ├── McpSentinel.Protocol/       # MCP client over official SDK: era detection, recording transports, prober, conformance rules
│   │   ├── McpSentinel.Providers/      # IModelClient port, capability model, schema translation, provider adapters
│   │   └── McpSentinel.Orchestration/  # agent loop, tool gateway, setup/teardown, masking, scenario generator, judge runner
│   ├── platform/
│   │   ├── McpSentinel.Domain/         # aggregates & invariants, organized by module folders
│   │   ├── McpSentinel.Application/    # use cases, authorization policies, ports (by module)
│   │   ├── McpSentinel.Infrastructure/ # EF Core (SQL Server), RabbitMQ, secrets, identity, Data Protection
│   │   └── McpSentinel.Api/            # endpoints, BFF, hosted services, OpenAPI
│   ├── hosts/
│   │   ├── McpSentinel.Worker/         # engine host for central execution
│   │   └── McpSentinel.Cli/            # engine host for local/CI + platform client + stdio engine server
│   └── shared/
│       └── McpSentinel.Contracts/      # public API DTOs and worker protocol DTOs (versioned)
├── schemas/                            # scenario-format JSON Schemas (single source for .NET, VS Code, dashboard)
├── dashboard/                          # React SPA
├── extensions/vscode/                  # VS Code extension
├── packages/                           # shared TypeScript: generated API client, scenario schema types
├── samples/
│   ├── fixture-mcp-server-dotnet/      # programmable fixture server (stdio + Streamable HTTP, legacy + modern era)
│   ├── fixture-mcp-server-node/        # second-language fixture using the official TypeScript SDK
│   └── scenarios/                      # example projects and scenarios 
├── tests/                              # see §18
├── deployment/                         # Dockerfiles, compose, k8s/OpenShift manifests, SQL scripts
└── docs/
```

Dependency rules (enforced by architecture tests in `tests/ArchitectureTests`):

```mermaid
flowchart LR
    Evaluation --> Scenarios
    Protocol
    Providers
    Orchestration --> Evaluation
    Orchestration --> Protocol
    Orchestration --> Providers
    Orchestration --> Scenarios
    Domain
    Application --> Domain
    Application --> Evaluation
    Application --> Scenarios
    Application --> Contracts
    Infrastructure --> Application
    Api --> Application
    Api --> Infrastructure
    Api --> Contracts
    Worker --> Orchestration
    Worker --> Contracts
    Cli --> Orchestration
    Cli --> Contracts
```

- `Evaluation` references only `Scenarios` (the assertion definitions it evaluates), the BCL and the JSON Schema / JSONPath
  libraries: it is pure and deterministic.
- **Forbidden:** `Application`, `Infrastructure`, `Api` → `Protocol`, `Providers`, `Orchestration`. This is how
  ADR-004 is enforced at compile time, not by convention.
- `Domain` has no dependencies on EF Core; EF mappings live in `Infrastructure`.

### 5.2 Platform modules

The Platform is one deployable with ten modules. Each module owns its SQL schema (DATABASE-DESIGN §2), its domain
folder, its application services, and its API endpoint group.

| Module | Owns | Key use cases |
|---|---|---|
| **Identity & Access** (`iam`) | Users, roles, permissions, teams, role assignments, API tokens | SSO login, PAT issuance, permission evaluation |
| **Workspace** (`workspace`) | Projects, environments, project settings, data classification | Create project, configure environments |
| **Server Registry** (`registry`) | MCP servers, server environments, server versions, tool-catalog snapshots, tool policies, secret bindings | Register server, request discovery, diff catalogs, set tool policy |
| **Model Registry** (`models`) | Providers, allowed models, model configurations (+versions), agent profiles (+versions) | Admin provider setup, project model selection |
| **Scenarios** (`scenarios`) | Scenarios, scenario versions, acceptance criteria, reviews, approvals, suites, generation requests | Author, generate, review, approve, deprecate, import/export |
| **Golden Datasets** (`datasets`) | Datasets, dataset versions, entries | Assemble draft version, publish, diff versions |
| **Executions** (`execution`) | Executions, items, attempts, jobs, traces, artifacts, workers, pools, outbox | Start/cancel run, schedule, dispatch, claim, ingest, reap |
| **Results & Quality** (`eval`) | Assertion results, metric values, regression comparisons, quality gates, triage, release assessments, judge calibration | Finalize run, compare, gate, assess release |
| **Audit** (`audit`) | Audit events | Record and query |
| **Administration** (`ops`) | System settings, network policy, retention policies, secrets (built-in store), quotas | Configure platform, purge data |

**Cross-module rules**

- A module calls another module only through that module's public application interfaces (`I<Module>Queries`,
  `I<Module>Commands`), never through its repositories or entities.
- One `DbContext` for the whole platform (ADR-002), so a use case spanning modules (e.g. *publish dataset* + *audit*)
  can be one transaction. Modules may not query other modules' tables directly; architecture tests check entity usage
  per module namespace.
- In-process domain events (simple dispatcher, no MediatR — ADR-018) are raised in aggregates and dispatched
  **before** commit for same-transaction reactions (audit) and **after** commit via the outbox for asynchronous
  reactions (dispatch, notifications).

### 5.3 Layering inside the Platform

| Layer | Contains | Does not contain |
|---|---|---|
| Domain | Aggregates, value objects, invariants (e.g. "an approved version is immutable", "approver ≠ author when four-eyes is on"), domain events | EF attributes, DTOs, I/O |
| Application | Use-case handlers (plain classes), authorization checks (resource-based), transaction boundaries, ports (`ISecretStore`, `IJobDispatcher`, `IClock`) | HTTP, SQL |
| Infrastructure | EF Core `SentinelDbContext`, configurations, migrations, RabbitMQ publisher, secret store adapters, OIDC/PAT validation | Business rules |
| Api | Minimal-API endpoint groups per module, ProblemDetails mapping, BFF, hosted services | Business rules |

## 6. MCP Client and Protocol Layer (`McpSentinel.Protocol`)

### 6.1 Responsibilities

- Connect over **stdio**, **Streamable HTTP**, and **legacy HTTP+SSE** (fallback only).
- Speak both protocol **eras** (ADR-006):
  - *Modern* (2026-07-28+): no `initialize`; every request carries `_meta` protocol version and client capabilities;
    `server/discover` probe; no `Mcp-Session-Id`; `resultType` on results; `subscriptions/listen` for notifications.
  - *Legacy* (2024-11-05 … 2025-11-25): `initialize` / `notifications/initialized` handshake, version negotiation,
    `Mcp-Session-Id` on Streamable HTTP, optional SSE transport.
- Discover tools (with pagination), resources and prompts (inventory only), capture server info and capabilities.
- Invoke tools with timeouts, cancellation and response size limits.
- **Record every JSON-RPC message** (direction, timestamp, size, raw bytes) for traces and conformance checks.
- Run **conformance probes**: deliberately malformed or edge-case requests that a well-behaved SDK client would never
  send (unknown method, invalid params, wrong protocol version, missing required `_meta`).

### 6.2 Design

```mermaid
flowchart TB
    subgraph Protocol[McpSentinel.Protocol]
        conn[McpConnectionFactory<br/>era detection + transport selection]
        session[IMcpSession<br/>ListTools / CallTool / Discover / ServerInfo]
        rec[RecordingTransport<br/>decorates SDK transport, captures raw messages]
        probe[ConformanceProber<br/>raw JSON-RPC over the same transport]
    end
    subgraph Evaluation[McpSentinel.Evaluation — pure]
        rules[Conformance rule packs<br/>per protocol revision]
        lint[Tool catalog linter]
    end
    sdk[Official MCP C# SDK<br/>ModelContextProtocol.Core 2.x]
    egress[EgressPolicyHandler<br/>SSRF-safe HttpClient handler]

    conn --> session
    session --> sdk
    sdk --> rec
    probe --> rec
    rec --> egress
    rec -->|recorded messages, via Orchestration| rules
    rec -->|catalog| lint
```

Conformance rules and lint live in the pure `Evaluation` library (decided during M1): they are deterministic functions of
the recorded protocol trace and need JSON Schema validation, so keeping them out of `Protocol` leaves the I/O project
free of validation libraries and makes rules re-evaluable on stored traces.

- The official SDK (`ModelContextProtocol.Core`, 2.x; stable, aligned with 2026-07-28, with down-level fallback to
  `initialize` and SSE) handles normal operations. We do not re-implement the protocol for the happy path.
- `RecordingTransport` wraps the SDK's transport abstraction so every message is captured *as sent and received*,
  and raw bytes are captured below it: an `HttpMessageHandler` on the `HttpClient` given to the SDK's HTTP transport,
  and teed streams for stdio. **Verified in spike S1**:
  all seams are public SDK API; raw capture is required because the SDK silently tolerates some violations (e.g.
  non-JSON output on stdout).
- **Sentinel launches stdio server processes itself** and hands the streams to the SDK's stream transport (needed for
  raw and stderr capture; the same hook later hosts the sandbox launcher of ADR-009).
- **Cancellation strategy is per era and transport** (S1 finding): stdio → SDK cancellation (sends
  `notifications/cancelled`); modern Streamable HTTP → abort the HTTP request; **legacy Streamable HTTP → abort *and* send
  `notifications/cancelled` explicitly**, because the SDK sends no notification there and the server otherwise keeps
  running the operation. `IMcpSession` encapsulates this.
- **Error classification uses recorded payloads** (HTTP status + JSON-RPC body), never SDK exception types — e.g. a
  modern server's unknown-method error arrives as HTTP 404 and surfaces from the SDK as an HTTP exception.
- `ConformanceProber` sends crafted JSON-RPC directly through a transport instance; the SDK client would normalize
  or reject these messages, which is exactly what we must not do when testing a server.
- `IMcpSession` is Sentinel's own narrow interface. The Orchestration layer never sees SDK types, so SDK major-version
  upgrades (the spec moves on a March/September cadence) are contained in one project.
- All HTTP transports use the shared **egress policy handler** (SECURITY §8): allowlist check, DNS resolution
  pinning via `SocketsHttpHandler.ConnectCallback`, redirect re-validation, response size caps.
- stdio transport is available only where process launching is permitted: local mode always; central workers only
  through an approved sandbox launcher (ADR-009).

### 6.3 Authentication to MCP servers

Supported credential types per server environment: none, static header (API key / bearer), OAuth 2.1 client
credentials, mutual TLS, and pre-provisioned tokens. Interactive OAuth authorization-code flows are supported only in
local mode (the developer is present). Issuer (`iss`) validation per the 2026-07-28 authorization rules applies — spike S6 showed that ASP.NET Core's OIDC handler does not validate the RFC 9207 `iss` parameter by itself, so whether the MCP SDK's OAuth client does must be verified in M1; if not, `IMcpSession` enforces it.
How a given server authenticates is configured per environment.

## 7. LLM Provider Abstraction (`McpSentinel.Providers`)

### 7.1 Port

```text
IModelClient
  Capabilities  : ModelCapabilities          (static per adapter + overridable per model in registry)
  CompleteAsync(ModelRequest, CancellationToken) : ModelResponse

ModelRequest  : messages (system/user/assistant/tool), tools (provider-neutral ToolSpec[]),
                toolChoice (Auto | None | Required | Specific(name)), parameters (temperature, maxTokens, seed, …)
ModelResponse : content parts (text, tool calls, reasoning/opaque blocks), stopReason, usage (tokens),
                providerModelId, providerFingerprint, raw request/response (for trace), latency
```

The agent loop is **ours**, in Orchestration (ADR-007). Adapters do one round-trip per call. Automatic
function-invocation features of SDKs (e.g. Microsoft.Extensions.AI `FunctionInvokingChatClient`) are not used,
because every tool call must pass the tool gateway and be recorded.

### 7.2 Capability model (explicit differences)

| Capability | Why it matters | Behaviour when absent |
|---|---|---|
| `SupportsTools` | Agentic evaluation requires it | Model not selectable for agentic scenarios |
| `ToolChoiceModes` (auto / none / required / specific) | Scenarios may force or forbid tool use | Scenario marked *not applicable* for that model; no silent emulation |
| `SupportsParallelToolCalls`, `CanDisableParallel` | Multi-step and sequence assertions | Recorded; sequence assertions take it into account |
| `MaxTools`, `ToolNamePattern`, `MaxToolNameLength` | MCP tool names may be invalid for a provider | Reversible name mapping; collisions/overflow are reported as compatibility findings |
| `SchemaDialect` / unsupported keywords | Providers accept different JSON Schema subsets | Schema translator rewrites or drops keywords **and records a translation report** |
| `SupportsStrictSchema` | Strict mode changes argument behaviour | Configurable per model configuration; recorded |
| `SupportsTemperature`, `SupportsSeed` | Some reasoning models reject sampling parameters | Parameters omitted and recorded; never silently changed |
| `ReturnsTokenUsage` | Token metrics | Metric reported as *unavailable*, not zero |
| `PreservesReasoningBlocks` | Some providers require reasoning blocks to be echoed back during tool use | Adapter-internal handling; opaque blocks kept in trace |
| `ReportsModelSnapshot` | Detect alias drift | Drift detection disabled for that provider |

**Capabilities are verified, not assumed** (spike S2): an endpoint can accept a parameter with HTTP 200 and silently
ignore it — Ollama's OpenAI-compatible API ignored `tool_choice` and `parallel_tool_calls`. Each registered model
therefore runs a **capability probe** (a short scripted conversation set, executed as a worker job on registration and
periodically): results are stored as the model's *verified capabilities* with date and resolved model identity.
Scenarios that need an unverified capability are `Skipped (capability-unverified)`. The OpenAI-compatible adapter uses
per-endpoint **quirk profiles** filled from the probe. Adapter normalization never relies on `finish_reason` to detect
tool calls, accepts arguments as JSON object or JSON string, keeps reasoning output in a separate trace field, always
sends sampling and reasoning parameters explicitly, and records the concrete model identity (e.g. Ollama digest) at
execution start because responses only carry the alias.

**Context windows are requested, not assumed.** Ollama's native API loads a model with a small default window (4096
tokens on 0.40.22) and silently keeps only the end of a longer prompt: a 15,230-token generation prompt for a 30-tool
server was cut to 2,050 tokens, the model never saw the tool catalog and invented tool names. The Ollama adapter
therefore sends `options.num_ctx` on every request, sized from the request (two characters per token, plus room for the
answer) and rounded up to a power of two between 8k and 128k so repeated calls reuse the loaded model; Ollama itself
lowers a value above the model's trained context. Local models also read long prompts slowly (about five minutes for
30k tokens on a laptop-class machine), so the Ollama endpoint's HTTP timeout is ten minutes; a run's own model-call
timeout still bounds each call in an execution.

Adapters (implemented in M2.4; cloud adapters not yet verified against live APIs — OQ-06): **OpenAI** (Responses API —
Chat Completions restricts tool calling with reasoning on current models), **Anthropic** (Messages API), **Google Gemini**
(`generateContent`; Google now recommends its Interactions API, a possible later adapter), **OpenAI-compatible** (vLLM,
LM Studio, internal gateways; quirks configurable), **Ollama** (native API), and **Scripted** (test double returning scripted tool calls — essential
for deterministic platform tests). Azure OpenAI is common in enterprises and is expected to work through the
OpenAI-compatible adapter or a thin variant (OQ-06).

Adapters call providers over HTTP using official SDKs where they expose raw request/response and the needed controls,
otherwise plain `HttpClient` (engine v1: plain `HttpClient` for all, see ADR-007 implementation note). Provider turn state
that must be sent back verbatim — Anthropic thinking blocks, Gemini thought signatures, OpenAI reasoning items — travels
as an opaque `ProviderState` on the assistant message; only the adapter that produced it reads it. Each run resolves the
concrete **model identity** per target (Ollama digest, provider model metadata, scripted-model script hash) and records
it in the report; regression comparison treats an identity change as a model change (EVALUATION-SPEC §11.1). Every adapter has a **recorded-fixture test suite** (HTTP cassettes) and a periodic,
opt-in **live contract test** that detects provider API drift.

### 7.3 Provider policy

Admins register providers (endpoint, credentials via secret reference, network location: on-prem / external),
permitted models, and the **maximum data classification** each provider may receive. A project's data classification
determines which model configurations it may select; the Application layer enforces this at execution creation and
the worker re-checks it at claim time (SECURITY §7).

## 8. Background Execution Architecture

### 8.1 Concepts

| Concept | Meaning |
|---|---|
| **Execution** | A user- or CI-requested run: one source (suite, dataset version, or ad-hoc scenarios) × one server environment/version × N model configurations × one agent profile version × T trials. Immutable **manifest** written at creation. |
| **ExecutionItem** | One (scenario version × model configuration version × trial). The unit of evaluation and of result ingestion. Protocol/functional items have no model. |
| **Job** | The unit of dispatch and leasing. Types: `Discovery`, `ScenarioGeneration`, `ExecutionBatch` (1..n items, default 1), `Rescore`, `JudgeBatch`. |
| **Attempt** | One try of a job by one worker. A retried job gets a new attempt; previous traces are kept and marked *abandoned*. |
| **Lease** | Time-bounded ownership of a job by a worker, renewed by heartbeat. |
| **Execution Schedule** | Cron-style recurring execution definition (e.g. nightly dataset regression); the leader-elected scheduler creates executions from it with `Trigger = schedule`. |

### 8.2 Flow

```mermaid
sequenceDiagram
    autonumber
    participant U as User / CI
    participant A as Api
    participant DB as SQL Server
    participant S as Scheduler (Api, leader)
    participant MQ as RabbitMQ
    participant W as Worker (pool P)
    participant T as MCP server / LLM

    U->>A: POST /executions (idempotency key)
    A->>A: authorize, validate policy, estimate cost/budget
    A->>DB: tx: Execution + manifest + Items + Jobs(Pending)
    A-->>U: 202 Accepted (executionId)
    loop every few seconds
        S->>DB: select Pending jobs within concurrency windows<br/>(per server env, per provider, per project quota)
        S->>DB: tx: Job→Queued + OutboxMessage
    end
    S->>MQ: publish {jobId} to sentinel.jobs.P (publisher confirms), mark outbox sent
    MQ->>W: deliver {jobId}
    W->>A: POST /internal/jobs/{id}/claim
    A->>DB: UPDATE Job SET Running, lease … WHERE Status='Queued'
    A-->>W: lease token + execution package (no secret values)
    W->>MQ: ack
    W->>A: POST /internal/jobs/{id}/secrets (lease token)
    A-->>W: secret values bound to this job's targets only
    par heartbeat every 15 s
        W->>A: heartbeat (lease token)
        A-->>W: lease extended / cancel requested
    and execute
        W->>T: MCP + LLM interactions (via tool gateway and egress policy)
        W->>W: evaluate assertions on unmasked trace, then mask
        W->>A: POST /internal/items/{id}/results (idempotent per attempt)
        A->>DB: tx: steps, tool calls, assertion results, metrics, item status
    end
    W->>A: complete job
    A->>DB: when all items terminal: enqueue Finalize
    S->>DB: finalize: aggregate metrics, regression vs baseline, quality gates
```

### 8.3 Design decisions inside the flow

- **Ack after claim, not after completion.** On RabbitMQ 4.4 quorum queues a delivery held beyond the consumer timeout is
  silently taken away — the broker cancels the consumer and requeues the message while the channel stays open (spike S5) —
  so ack-on-completion would hand a still-running job to another worker. Durability comes from the SQL lease: if a
  worker dies, the **reaper** sees the expired lease, records the attempt as abandoned, and re-queues the job (bounded by
  `MaxAttempts`).
- **Message handling rules (S5):** never `nack(requeue=true)` — explicit requeues bypass the quorum delivery limit and
  loop forever (≈ 1,700 redeliveries/s observed); malformed messages are `reject(requeue=false)` → DLX; every work queue
  has a DLX (without one, crash-looping messages are dropped silently after 20 deliveries); workers handle
  broker-initiated consumer cancellation and re-subscribe deliberately; the outbox publisher uses `mandatory=true` +
  publisher confirms and keeps a returned (unroutable) message unsent with an alert.
- **Exactly-once claim, at-least-once delivery.** Duplicate deliveries lose the conditional `UPDATE` and are
  dropped. Lost messages are re-published by the reaper for jobs stuck in `Queued`.
- **Scheduler-owned concurrency.** Limits per server environment (protects the SUT), per provider
  (rate limits), and per project (fairness) are enforced by deciding *what to queue*, not by coordinating workers.
  Workers additionally cap local concurrency with prefetch.
- **Cancellation via heartbeat.** The heartbeat response carries `cancelRequested`; workers cancel within one
  heartbeat interval. No separate control channel is needed. MCP cancellation notifications are sent to in-flight
  requests.
- **Retries never hide flakiness.** Transient *infrastructure* failures (provider 429/5xx, network resets) are retried
  inside the adapter with backoff and `Retry-After`. *Behavioural* failures are never retried. `tools/call` is never
  automatically retried unless the tool is classified idempotent. Items that end in harness/infrastructure failure
  get outcome **Errored** and are excluded from accuracy metrics but reported in reliability metrics.
- **Timeouts at every level:** tool call, model call, item (default 5 min), job lease (60 s, renewed), execution
  (default 2 h). All configurable within admin maxima.
- **Leader election** for scheduler, outbox publisher, reaper, finalizer and retention loops uses
  `sp_getapplock` on SQL Server — no extra coordination component. The session-owned lock is held on a **dedicated
  connection opened with `Pooling=false`**: spike S3 showed that with a pooled connection the lock survives
  `Dispose()` (the connection returns to the pool still holding it), so no other instance could ever take over.
- **Results are pushed per item**, so the dashboard shows live progress by polling execution status.

**As implemented (M4.2):** one leader-elected `BackgroundService` in the Api (`sp_getapplock`, session owner, dedicated
connection with `Pooling=false`; the application name carries the instance so instances never share a pool) runs, every
`Sentinel:Dispatch:IntervalMilliseconds`: the **scheduler** (pending jobs of enabled pools and executions not being
cancelled; per server environment `MaxParallelItems` and per project `MaxActivePerProject` count queued + running jobs;
queuing and its outbox row are one transaction; the execution becomes Running), the **reaper** (expired lease → queued
again with a new message, or Dead with its items Errored `worker-lost` after the last attempt; queued longer than
`RepublishQueuedAfterSeconds` without an unsent message → published again; a discovery or test generation no worker
ever claimed within `UnclaimedInteractiveJobMinutes` (30) → failed with that reason instead of waiting for ever — runs
are not ended this way, a long queue is normal for them; an item that already has its result is not counted again when
its job dies or is cancelled) and the **outbox publisher** (in order,
persistent, `mandatory`, publisher confirms; unroutable → stays unsent and logged as an error, queue declared again on the
next try; broker unreachable → batch stops, readiness *Degraded*). Topology: exchange `sentinel.jobs` (direct), quorum
queue `sentinel.jobs.{pool}` with dead-letter exchange `sentinel.jobs.dlx` (fanout) → quorum queue `sentinel.jobs.dead`.
The publisher declares a pool's queue with its first message, so workers (M4.3) declare their pool queue with the same
arguments before subscribing. Without `Sentinel:RabbitMq:Uri` nothing is dispatched (the long-poll fallback is not
built). Lease and claim come with the worker API (M4.3).

**As implemented (M4.3a, worker protocol):** `/internal/v1` accepts only worker principals: a client-credentials token
from an IdP client listed in `Sentinel:Workers:Clients` (each with the pools it may serve) carrying the worker role; people
and API tokens get 401 there, workers get 401 on `/api`. Register (pool must be allowed for the client) → claim (exactly
once: rowversion on the job plus the unique attempt row; refused when the execution is being cancelled, the worker is not
active, the job is in another pool, or the environment's connection hash differs from the manifest) returns a package:
a `kind: Project` document in the sentinel.yaml shape (server environment, pinned model configurations as
`{key}.v{n}`, agent profile) with credentials as `${secret:NAME}` only, plus the items with their normalized scenarios.
Heartbeat extends the lease and reports cancellation; secrets are released under the lease for the job's bound targets
only (names audited, never values); item results are idempotent per attempt (outcome, assertion results, the masked item
evaluation as a gzip artifact); completion errors items left without a result. When every item is terminal the execution is
`Finalizing` (a cancelled one ends `Cancelled`). The protocol is not in the public OpenAPI document.

**As implemented (M4.5):** the leader-elected **finalizer** reads each `Finalizing` execution's items and the metrics
of their masked evidence and computes, with the engine's pure `Evaluation` library (the same code as the CLI), the
trial verdict per scenario and target (pass policy and allowed errored share of the scenario snapshot), aggregated
metrics per scenario, target and execution (errored, skipped and cancelled items excluded; a ratio that does not apply
is not stored) and the run verdict (the manifest's `maxErrorRate`, default 0); it stores them as evaluation revision 1
(`eval.ScenarioResults`, `eval.MetricValues`) in the transaction that completes the execution with its verdict
(`GET …/executions/{id}/results`). Quality gate policies are M6. **Retries:** a job whose lease expired is queued
again until `MaxAttempts` (pinned in the manifest: 3, or **1** where live calls to tools classified mutating or
destructive are allowed — a re-run would repeat them); the lost attempt is recorded `Abandoned`; a job of an execution
being cancelled is cancelled instead of re-run. A harness failure reported by the worker is not retried.

**As implemented (M4.6): discovery as a worker job.** `POST …/servers/{s}/environments/{e}/discoveries`
(`discovery.run`) creates a `Discovery` and a job (type `discovery`, priority above batches, no execution, counted in
the environment's window) that the scheduler, outbox, claim, lease and reaper handle like any other; stdio is refused
(ADR-009). The worker runs the CLI's `discover` path (connect, tools/list, every conformance rule, lint) through the
egress policy with every tool call blocked and posts the raw definitions and the masked findings
(`POST /internal/v1/jobs/{id}/discovery`). The platform recomputes the catalog hash (canonical raw definitions
ordered by name — the engine's hash), stores the snapshot once per server and hash and each definition once,
computes the engine's catalog diff from the environment's previous discovery, records the server version
(`serverInfo.version`, else `catalog-<hash prefix>`; the same label with another catalog is **label drift**), and
adds an unconfirmed `unknown` policy with the environment's default action for each new tool, its annotations only
filling a suggestion. A refused or failed connection fails the discovery with the reason; a lost worker fails it once
its attempts are used up. A discovery is also the "test connection". Scenario generation as a worker job moves to
M5 with the scenario lifecycle (central generation with provenance).

**As implemented (M5.5): generation as a worker job.** A `ScenarioGeneration` job (no execution, no items) is scheduled
in its environment's window like a discovery. Its package carries the request's catalog snapshot (raw definitions), the
server's current scenarios, the model as a pinned `key.vN` with its credential as a secret reference, the pool's egress
rules and a block-all tool policy — never the server's credentials (`POST …/secrets` releases only the provider
credential). The worker runs the CLI's generator with that catalog (no connection to the server) and model calls
through its egress handler, and posts the drafts to `POST /internal/v1/jobs/{id}/generation`; a generator failure (an
unreachable or refused model) is reported as the request's error. A result for another catalog than the request's fails
the request; a completion without a result, or a job the reaper gives up on, fails it too.

### 8.4 Worker internals

```mermaid
flowchart LR
    consumer[Job consumer<br/>RabbitMQ.Client] --> claim[Claim + package fetch]
    claim --> runner[Job runner<br/>scoped DI per item]
    runner --> orch[Orchestrator]
    orch --> gw[Tool gateway<br/>policy, stubs, replay, limits]
    gw --> mcpc[IMcpSession]
    orch --> model[IModelClient]
    orch --> eval[Evaluation: assertions + metrics]
    eval --> mask[Masking]
    mask --> uploader[Result uploader<br/>batched, idempotent, retrying]
    hb[Heartbeat loop] --> claim
```

Isolation between items: each item gets a fresh DI scope, a fresh MCP connection (new session/discovery), a fresh
conversation, its own cancellation token and limits; no mutable state is shared across items. Workers run as non-root
containers with read-only filesystems and egress restricted at the network layer (SECURITY §8).

**As implemented (M4.3b):** `src/hosts/McpSentinel.Worker` (references Orchestration and Contracts only). Client
credentials at the IdP (discovery → token endpoint, cached); registers for its pool; declares the whole topology itself
(exchange, DLX, dead-letter queue, pool queue — the same arguments as the Api; a pool queue whose DLX does not exist
yet drops rejected messages); consumes with prefetch = `MaxConcurrency`; malformed message → `reject(requeue=false)`;
claim, then ack (also when the job is not claimable or the Api is unreachable: SQL and the reaper own recovery); runs
the package through the engine's own loader and `RunCoordinator` (one item, one trial, the masked report), with secrets
from the lease-scoped endpoint held in memory; lease heartbeat cancels the run on cancellation or lease loss; posts each
item's result and completes the job. Drain/disable via the worker heartbeat stops consuming. Writers of the same
execution (parallel results, the scheduler, a cancel) retry whole idempotent operations on a rowversion conflict.
M4.5: a lost channel or connection (broker restart, forced close) ends the consumer loop, which subscribes again once
the connection has recovered; a claimed job runs even when its ack can no longer be sent (the redelivery is refused at
claim); the connection is named `mcp-sentinel-worker {instance}` for operators.
M4.7: start-up order is not assumed — registration (IdP token, Api, pool) and the first broker connection are retried
with growing delays (1 s doubling to 30 s), logged as warnings, so a worker started before the Api, the IdP, the broker
or its pool keeps waiting instead of exiting.

### 8.5 Worker registry and health

Workers register on start (pool, version, capabilities: transports, sandbox availability, max concurrency) and send
heartbeats. Admins see pools, workers, load, version skew, and can **drain** (finish current jobs, take no new ones)
or **disable** a worker. A worker whose version is incompatible with the Api's worker-protocol version is refused at
claim.

**Whether the MCP servers answer**. The Api never contacts a server (ADR-004), so the workers
look: every 30 s a worker asks for its pool's servers that nobody looked at in the last 20 s
(`POST /internal/v1/workers/{id}/server-checks/due`), sends each address one HTTP HEAD through the egress rules and reports
the outcome (`…/server-checks`). No credential is sent, no MCP session opened, no tool called. Any answer means *up*, also
401 or 405; no answer or 502/503/504 means *down*, after one more try. A completed discovery also counts as an answer. While
the last check (at most 150 s old, of the address now configured) says *down*, a run or a tool try is refused with
`server-unreachable`; without a recent check nothing is known and nothing is refused.

## 9. Evaluation Engine

Detailed semantics are in [EVALUATION-SPEC.md](EVALUATION-SPEC.md). Component responsibilities:

| Component | Project | Responsibility |
|---|---|---|
| Scenario model & validator | Scenarios | Parse YAML, validate against JSON Schema and semantic rules, canonicalize, hash |
| **Orchestrator** | Orchestration | Per item: connect, discover, verify catalog, setup, agent loop or direct steps, teardown, assemble trace |
| **Tool gateway** | Orchestration | Every tool call (by model or step) passes: name mapping → policy decision (allow / block / stub / replay) → argument schema check (recorded) → invoke → size/time limits → record |
| **Assertion engine** | Evaluation | Pure evaluation of assertions over a trace; assertion registry; outcomes Passed / Failed / Errored / Skipped / Inconclusive |
| **Evaluation analyzer** | Evaluation | Item metrics → execution-level aggregates per model, per scenario, per tool; trial statistics |
| **Regression analyzer** | Evaluation | Compare two executions or an execution and a baseline; confounder detection; significance |
| **Quality gate evaluator** | Evaluation | Evaluate gate policies against aggregates and regression findings |
| **Judge runner** | Orchestration | Optional LLM-as-judge assertions on masked trace excerpts; pinned judge model and rubric |
| **Scenario generator** | Orchestration | Coverage-gap analysis (deterministic) → prompts → structured drafts → validation/repair → drafts with provenance |
| **Conformance & lint** | Evaluation (rules), Protocol (probes) | Rule packs per protocol revision and tool catalog lint evaluated on recorded traces; probes that send deliberately malformed requests |

Because `Evaluation` is pure, the Api uses it directly for finalization, re-aggregation, regression and gates, while
assertion evaluation itself (which needs the unmasked trace) runs in the worker or local engine.

## 10. Local Mode and Central Mode

| Aspect | Local mode (CLI / VS Code on a developer machine or CI agent) | Central mode (platform workers) |
|---|---|---|
| Engine | Same Orchestration + Evaluation libraries | Same |
| Scenario source | YAML files in the workspace | Database (scenario versions, dataset versions) |
| Transports | stdio, Streamable HTTP, legacy SSE | Streamable HTTP, legacy SSE; stdio only with approved sandbox |
| Secrets | Environment variables, OS keychain, or platform secrets via the user's token | Platform secret store, bound to targets |
| Results | Local `.sentinel/runs/` (JSON trace + reports); optional upload to platform | SQL Server |
| Release gates / Golden regressions of record | **Not eligible** (uncontrolled environment); uploaded runs are labelled `origin: local` | Eligible |
| Tool policy | Project policy is downloaded and enforced when connected; local defaults otherwise | Enforced |

Local results are first-class for fast feedback but never count as release evidence; this keeps the release signal
trustworthy without slowing down developers.

## 11. VS Code Extension

- TypeScript, standard VS Code APIs only: tree views (servers, tools, scenarios, runs), a webview for trace and report
  visualization, a CodeLens on scenario files ("Run", "Run with models…", "Open last trace"), diagnostics from schema
  validation, and the Red Hat YAML extension's JSON-Schema association for authoring assistance (contributes our
  `schemas/` files; degrade gracefully if that extension is absent).
- **Engine access (ADR-013):** the extension spawns `sentinel serve --stdio` (the CLI) and talks JSON-RPC to it. It
  never re-implements evaluation logic in TypeScript. The CLI is shipped as a self-contained single-file binary inside
  platform-specific VSIX packages, so developers do not need a .NET SDK.
- **Central integration:** sign-in (OAuth authorization code with PKCE via loopback, or device code), browse
  projects, pull/push scenarios (sync — ADR-010), run on central workers, view central results, pull Golden Dataset
  versions for local regression.
- Webview security: strict CSP, no remote content, all trace content rendered as text.

**As implemented (M7):**

- **Protocol:** `sentinel serve --stdio`, version 1 (docs/SERVE-PROTOCOL.md). It is JSON-RPC 2.0 framed as in LSP,
  and stdout carries protocol messages only.
  - `document/validate` runs the engine's loader for the document's kind and returns issues with 1-based positions.
  - `project/describe` and `schemas/get` describe the project and return the published schemas.
  - `server/discover` returns the CLI's masked discovery as tools and findings.
  - `cli/execute` runs any CLI command with its output captured and an environment scoped to that one command.
- **Extension** (`vscode-extension/`, TypeScript, VS Code API only, no runtime dependencies):
  - It contributes the published schemas through the Red Hat YAML extension's `yamlValidation`.
  - The engine's validation shows as problems on open and save.
  - Scenario files have CodeLens *Run*, *Run on the platform* and *Validate*.
  - *Discover Server Tools* fills an explorer tree and opens a report.
  - *Sync Status/Pull/Push* and *Pull Golden Dataset* work with the platform, using a token kept in VS Code's
    SecretStorage (the OS keychain) and passed to that one CLI command.
  - Webviews have `default-src 'none'`, no scripts, and show all text escaped.
  - The CLI is the self-contained binary bundled in the package, or `mcpSentinel.cliPath`.
- **Packaging:** `vscode-extension/scripts/package.mjs` builds a platform-specific VSIX: the compiled extension, the
  schemas and a self-contained single-file CLI (`dotnet publish -r <rid> --self-contained -p:PublishSingleFile=true`).
  No packaging tool is used, because a VSIX is a zip with a manifest. darwin-arm64 was built, about 33 MB.
- **Tests:**
  - Framing and webview escaping are tested in isolation.
  - The extension's own client drives the real engine over the protocol: Debug `sentinel.dll`, and in CI the Release
    build, where a missing CLI fails instead of skipping. The bundled single-file binary of the built VSIX was run
    through the same tests.
- **Not done here:**
  - A test inside a real VS Code extension host (`@vscode/test-electron` style). Downloading VS Code was not
    permitted in this environment.
  - Device-code or PKCE sign-in: the extension takes a personal access token instead.
  - Trace webviews of local runs: the CLI's report text is shown.

## 12. CLI

`sentinel` — a .NET single-file executable (also published as a `dotnet tool`).

| Command | Purpose |
|---|---|
| `sentinel init [--url \| --command] [--server] [--env] [--auth] [--name] [--platform]` | Create `sentinel.yaml` for one server; asks for what is missing at a terminal; never overwrites a file |
| `sentinel login [--platform] [--token-stdin]` / `logout` / `whoami` | Keep a personal platform token on this machine (as implemented: a pasted token in a user-only file; the designed device code flow and OS keychain are **not implemented**) |
| `sentinel auth login\|status\|logout\|export` | A person's delegated OAuth sign-in to an MCP server (ADR-022) |
| `sentinel validate [paths]` | Schema + semantic validation of YAML; non-zero exit on errors |
| `sentinel discover --server S --env E [--out file] [--sarif file]` | Discovery, catalog snapshot, conformance & lint findings |
| `sentinel probe --model M [--no-save]` | Capability probe: verifies tool-choice modes, parallel calls and tool-result handling; stores verified capabilities and the model identity |
| `sentinel coverage --server S [paths]` | Coverage of a server's tools by existing scenarios (positive/negative/boundary/error-handling/multi-step) |
| `sentinel generate --server S [--types] [--count] [--model] [--requirements f] [--no-llm] [--out dir]` | Scenario drafts into files (local) or platform (central); deterministic boundary/error cases plus model drafts, all unconfirmed |
| `sentinel run [paths \| --suite \| --dataset name@ver] [--models] [--trials] [--env] [--remote --wait] [--baseline] [--gate] [--report fmt:path …]` | Execute locally or centrally (as implemented: `--suite` and `--dataset` name platform sources and need `--remote`; local suite files come later) |
| `sentinel regress [paths \| --dataset name@ver] --baseline <ref>` | Regression run with comparison and gates (local: `--baseline report.json`) |
| `sentinel compare <baseline> <current> [--gate]` | Compare two run reports without executing |
| `sentinel report export --execution ID --report json\|junit\|html\|md\|sarif:PATH …` | Export reports of a finished central run (as implemented, M6.6) |
| `sentinel sync status\|pull\|push\|resolve`, `sentinel sync pull --dataset name@ver` | Scenario synchronization with the platform (USER-WORKFLOWS §5); a dataset pull writes a verified read-only lock file under `.sentinel/datasets/` that `sentinel run` checks before running it |
| `sentinel serve --stdio` | Engine server for the VS Code extension |

Run verdict: a scenario run that could not be evaluated (Errored) counts against `--max-error-rate`, default **0** — an
inconclusive run never passes CI silently. Output is locale-independent (invariant culture) on every machine.

Exit codes: `0` all gates passed · `1` quality gate failed / test failures · `2` execution errors above the allowed
error rate (harness, infrastructure) · `3` invalid input or configuration · `4` authentication / authorization ·
`5` platform unreachable · `130` cancelled. Precedence: 3/4/5 → 2 → 1 → 0.

**As implemented (developer experience, 2026-12-19)** — no command, option, report format or exit code of a valid
invocation changed:

- **Finding the way:** `sentinel` without arguments prints a quick start with the project's own server key and exits 0
  (it used to print an error and the full help, exit 1). `sentinel --help` groups the commands by purpose (this
  machine · the platform · sign-in and editors) and lists the exit codes; every command's `--help` ends with examples,
  and each example is parsed by a test, as is every command line in `docs/tr/CLI-QUICKSTART.md`.
- **A mistyped command line is invalid input (3), not a failed test (1):** unknown command or option (with "Did you
  mean …?"), a missing required option, a value of the wrong kind. A mistyped option is no longer taken for a path.
  Such invocations exited 1 before.
- **Errors** name what happened, what it concerns, a fix and a stable code (`PROJECT_NOT_FOUND`, `NO_SCENARIOS`,
  `SERVER_REQUIRED`, `MODEL_REQUIRED`, `MCP_CONNECTION_FAILED`, `SERVER_NOT_STARTED`, `PLATFORM_UNREACHABLE`,
  `UNEXPECTED_ERROR`); the first
  line of existing messages is unchanged. Validation issues keep `file(line,column)`. `--verbose` adds the exception
  with its causes and stack; without it an unexpected error is two lines and exit 2, not a stack trace. Tokens and
  secret values are in neither.
- **`--server` and `--model` are optional when the project has one.** With several, a person at a terminal is asked
  to choose; with redirected input or output, or a CI variable set, nothing is asked and the error lists the keys.
  Commands run for an editor through `serve --stdio` never ask and never color.
- **`discover` on a server that cannot be reached** prints the cause, where (the address without user information
  and query string; a command without its arguments) and what to check, instead of every conformance rule as "could
  not run". Exit code as before (1). **A stdio server whose program cannot be started** got no message at all, every
  rule as "?" and **exit code 0**; it now gets the same block and exit code 2 (nothing was evaluated).
- **`run`** starts with what runs where (local or central, project, environment, models) and ends with a count
  summary that shows what was not evaluated apart from what passed.
- **Colors** (✔ ✘ ! and the result line) only when the stream is a terminal; never with `NO_COLOR`, `TERM=dumb` or
  `--no-color`. Redirected output is byte-for-byte the plain text.
- **`sentinel init`** writes a first `sentinel.yaml` for one server from `--url` or `--command` (asked for at a
  terminal when missing, an error that names the options otherwise). Values are written as quoted YAML scalars, the
  result is loaded with the CLI's own loader before it is written, the file is created with "create new" (an existing
  file is never touched), and a bearer token is always a `${secret:NAME}` reference.
- **`sentinel login`** asks for a personal token without showing it (the terminal's echo is switched off before the
  question is printed), or reads it from standard input with `--token-stdin`; there is no option that takes a token,
  because arguments end up in the shell history and the process list. The token is checked with `GET /api/v1/me`
  before it is kept, in `~/.config/mcp-sentinel/platform-credentials.json` (0600, `SENTINEL_PLATFORM_CREDENTIALS`
  overrides), per platform address. `SENTINEL_TOKEN` always wins, so a pipeline's token is never replaced by what was
  stored on the agent. `whoami` shows the account and where the token comes from, never the token; `logout` removes
  the stored token (it does not revoke it). A sign-in file is never written relative to the current folder: a user
  without a home folder must name the file (this also applies to the OAuth sign-ins of `sentinel auth login`).
  Not implemented: the device code flow and the OS keychain of the original design (both need more than the CLI).
- **On a terminal** the step that is running is one row, redrawn in place with the time it has taken, and removed
  when the next line is printed (shared by standard output and standard error); a line wider than the terminal
  continues under its last column, and a word — a path, a hash — is never cut. Neither happens when output is
  redirected, a CI variable is set or `TERM=dumb`: a log has every step on a line of its own, as before.
- **One experience across the three interfaces** (2026-12-20): a central run opens like a local one — where it is
  sent (platform, project, server or dataset, environment, models) and as whom (the token's origin, `SENTINEL_TOKEN`
  or `sentinel login`, never the token) — before anything is sent. Every help text that needs the platform token names
  both ways; `login` (the platform) and `auth login` (an MCP server under test, OAuth) say what they are and point to
  each other. The dashboard's Account page shows `sentinel login --platform <this address>` instead of an
  `export SENTINEL_TOKEN=<token>` line (the token is on the page once and in no copyable command). The VS Code
  extension uses the CLI's stored sign-in when it holds no token of its own, and names results with the CLI's exit
  code words. `sentinel auth …` takes the project's only OAuth server without `--server`. A mistyped option is one
  error ("Unrecognized option", its value is not reported as a second unknown), and `sentinel help` is answered with
  the option to use.
- **An unreachable platform** is said with the innermost reason; for a certificate this machine does not trust, the
  fix is to add the organization's CA — there is no option to skip the check.

**As implemented (M4.7):** `sentinel run --remote [--wait]` sends the scenario files (as written) to
`POST /projects/{metadata.project}/executions` with one `Idempotency-Key` per invocation (transient failures are retried
with it, so a lost response never starts a second run), trigger `ci` when a CI system's standard variable is set
(`CI`, `TF_BUILD`, `JENKINS_URL`, `GITLAB_CI`, `GITHUB_ACTIONS`), otherwise `cli`, and a CI context (`--server-version`,
commit, build, branch from those systems' variables — never secrets). Platform: `--platform`, else `SENTINEL_URL`,
else `platform.url`; a token is never sent over plain http except to loopback. Token: `SENTINEL_TOKEN` (personal or CI
token); `sentinel login` (device code, keychain) is not implemented yet. With `--wait` the CLI polls the execution with
its ETag (304 while unchanged; up to 30 consecutive transient failures are tolerated), then prints the platform's
scenario verdicts, target metrics and, for up to 25 failed or errored items, their reasons and non-passed assertions,
writes `--report json|junit|md` (a versioned `CentralRunReport`, not the local `report.json`; `html` and `sarif` are
refused for central runs) and exits with the platform's run verdict (0/1/2), 130 if the run was cancelled. Cancelling
the waiting CLI (Ctrl+C, a cancelled pipeline) asks the platform to cancel the run. Model keys in
`--models`/`defaults.models` name the platform project's model configurations.

**As implemented (M6.2b):**

- **`--gate KEY` with `--remote`** names a quality gate policy of the platform project. A dataset's own gate cannot
  be replaced. Without `--gate`, the dataset's gate or the project default applies.
- **`--baseline ID|TAG` with `--remote`** names a completed central run, or for a dataset a baseline tag. Without it,
  a dataset run uses its active `default` baseline.
- **Local files are refused** for both, with exit code 3. Paths, `.yaml`/`.yml`/`.json` names and existing files
  gate and compare only local runs. `defaults.gates` (a local file) does not gate central runs, and the CLI says so.
- **What the CLI prints:** the pinned gate and baseline when the run starts. After the run: the regression statement
  and counts with each new failure, and the gate's verdict with each rule's condition, status and value.
- **Exit code:** when the run is gated, **the gate decides it**, exactly as for a local gate: passed 0, failed 1,
  inconclusive 2.
- **Reports:** the `CentralRunReport` JSON gains `gate` and `regression`. JUnit gains a `quality-gate` test suite: a
  failed blocking rule is a failure, a blocking rule without data is an error. The Markdown headline is the gate's
  verdict, and the report has a rule table and a regression section.

## 13. CI/CD Integration

- **Two modes:** run the engine on the CI agent (fast, local-mode results, not release evidence) or trigger a
  **central run** (`--remote --wait`) whose result is release evidence.
- **Version tracking:** the pipeline passes `--server-version <build id / git SHA>`; the platform links it to the
  server version and the observed tool-catalog hash.
- **Reports:** JUnit XML (consumed natively by Azure DevOps, Jenkins, GitLab), JSON (full machine-readable, versioned
  schema), Markdown summary (PR comments), SARIF for tool-lint/conformance findings, HTML for humans.
- **Quality gates** come from the project's versioned gate policy (EVALUATION-SPEC §13), optionally tightened (never
  loosened) on the command line.
- Templates for Azure DevOps, GitLab CI, Jenkins and GitHub Actions in `deployment/ci/` — which ones matter depends on
  OQ-11.
- CI authenticates with **project-scoped CI tokens** (hashed at rest, expiring, least privilege: run + read results).

**As implemented (M6.6):**

- **Templates:** `deployment/ci/azure-devops/sentinel-central-run.yml`, a job template, and
  `deployment/ci/gitlab/sentinel-central-run.gitlab-ci.yml`, a hidden job `.sentinel-central-run`. Both are the
  OQ-11 default and run in the CLI image `deployment/docker/cli.Dockerfile` (.NET runtime with a shell, non-root).
- **What a template job does:** it calls `sentinel run --remote --wait` for a dataset with `--server-version` (default:
  the commit), an optional `--gate` and `--baseline`, and writes all five reports. It publishes JUnit as test results
  and the rest as artifacts, and the gate decides the job's result.
- **How the templates are tested:** a test runs each template's script in a real shell with a stand-in `sentinel` that
  records its arguments. It then gives those arguments to the real CLI against a refused connection and expects exit
  code 5. This proves the arguments parse.
- **Report export:** `sentinel report export --execution ID --report json|junit|md|html|sarif:PATH …` writes the
  reports of any finished central run. It exits 0 once the reports are written, because an export is not a gate.
  `run --remote --wait` now also writes `html` and `sarif`.
- **Central SARIF:** it carries the failed conformance rules and the tool lint of the server's latest completed
  discovery in the run's environment. Item traces would need `results.read-raw`.
- **Central HTML:** a self-contained page with no scripts, in which every platform text is encoded.
- **Published report schemas:** `schemas/reports/central-run-report.v1.schema.json` and
  `schemas/reports/run-report.v1.schema.json` (JSON Schema 2020-12).
  - They are exported from the report types and serializer options (`ReportSchemas`). A nullable property is not
    required, because null values are not written.
  - A test compares the files with the export (`SENTINEL_UPDATE_SCHEMAS=1` rewrites them).
  - Written reports are validated against the schemas: a local `report.json` and a central `run.json` from the
    end-to-end test.
- **Version tracking:** at finalization, a run whose CI context names `serverVersion` and whose completed items all
  observed one tool catalog is linked to that catalog. This works when the catalog was discovered, and creates a
  server version with source `ci`. A label seen before with another catalog is marked as drifted. A run with no
  discovered catalog links nothing.

## 14. Web Dashboard and Tester Workspace

- React + TypeScript + Vite SPA, served by the Api under the same origin (BFF: HTTP-only, SameSite cookies; no tokens
  in the browser) — ADR-011, ADR-017.
- Data access via a client **generated from the Api's OpenAPI document** (`packages/api-client`), TanStack Query for
  caching/polling. Live progress uses polling with ETags (no SignalR backplane in v1).
- Monaco editor (YAML with the scenario JSON Schema) for advanced users; form-based editors for everyone else.

**As implemented (M4.7b):** execution views (developer lens) — `/projects/{key}/executions` (newest first, cursor
paging), `/projects/{key}/executions/{id}` (status, verdict and reason, progress, targets, manifest hash, scenario
results with pass rate and Wilson interval, target metrics, items with their masked reasons; cancel for callers with
`executions.cancel` or `executions.run`, the Api decides) and `/projects/{key}/executions/{id}/items/{scenario}/{target}/{trial}`
(assertion results, attempts with worker, and the trace for callers with `results.read-raw`: tool calls and model turns
in sequence, arguments, results, final response, raw protocol messages). The execution page polls every 2 s with the
last ETag while the run is not terminal (304 keeps what is shown; polling stops at completion); items and results are
refetched when the ETag changes, not polled separately. All server and model output is rendered as text.
**As implemented (M5.6a): Tester Workspace, scenarios.** `/projects/{key}/work` (My Work: versions in review that the
user neither wrote nor last edited — the queue four-eyes allows them to decide —, drafts that came back with changes
requested, AI-generated drafts created on their behalf, their other drafts), `/projects/{key}/scenarios` (filter by
state, tag, tool), `/projects/{key}/scenarios/{scenario}` (business view: what the user says, tool calls, acceptance
criteria with their verifying assertions or *manual*, every expectation in plain words with unconfirmed ones flagged;
technical view: the normalized content; version history; review thread; submit a draft with its ETag; start a new
revision) and `…/versions/{n}/review` (side by side with the latest approved version and a line diff of the content;
the USER-WORKFLOWS §3.3 checklist must be confirmed to approve and is recorded in the approval's justification; approve
and reject bind to the shown content hash; request changes and reject need a comment). The scenario list reports
each current version's author and last editor and whether changes were requested. English and Turkish. Not yet: the
Scenario Wizard, dataset curation, Run and Results screens, Requirements & Coverage (M5.6b–c).

**As implemented (M5.6b): Scenario Wizard** at `/projects/{key}/scenarios/new` (USER-WORKFLOWS §3.2) for agentic
scenarios: context (server, title with a suggested key — Turkish letters folded —, description, requirement
references, type, priority), the user's message, expected and forbidden tools picked from the server's latest
discovered catalog with their descriptions (or "no tool"), expected argument values from a form generated from each
tool's input schema (enums and booleans as choices, values typed by the schema, "ignore upper/lower case" for text),
what the answer mentions (advisory or required), acceptance criteria linked to the generated expectations or marked
manual, and the environment's tool policies with a warning for expected tools that would not run live. A live preview
shows the business view and the JSON; problems are listed and block saving; *Save draft* and *Save and submit* post the
JSON document, which the platform validates with the engine's loader. Not in the wizard yet (USER-WORKFLOWS §3.2): AI
assist (step 6; central generation exists as an API), choosing stubbed data (step 7) and *Try it* (step 8, with M5.6c).

**Navigation (2026-12-22, replaces the menus described in the milestone notes below and above).** The menu follows
server → tests → results → quality; `shell/navigation.tsx` is its only definition. A group's tabs come from the same
table; a page marked `hidden` is opened from the page named in `tab` and leads back to it. `movedPages` redirects the
addresses of removed pages. The four administration entries group people, AI models, infrastructure and the audit log.

**As implemented (M5.6c): Golden Datasets, Run, Results.** `/projects/{key}/datasets` (list; create with
`datasets.manage`) and `/datasets/{dataset}` (versions; the draft's entries with their notes — deprecated, newer
approved version —; add an approved scenario of the dataset's server at its approved version, remove, update all to the
latest approved; publish with an optional label, bound to the manifest hash shown, for `datasets.publish`; retire with a
reason; start a new version; compare two versions: added, removed, moved, unchanged). `/projects/{key}/run`: a published
dataset version (number or label, default latest) or a suite, an environment, active model configurations, trials;
started with an `Idempotency-Key` and recorded as triggered from the UI. Results: the execution page of a finished run
adds the acceptance criteria per scenario and target from `GET …/executions/{id}/criteria` (`results.read`): met / not
met / met in some trials / checked by a person / not evaluated, the number of trials that met it, and each verifying
assertion's outcome and message (expected and actual, masked) per trial; errored, skipped and cancelled trials are not
evaluations. Not yet: Triage and Release Readiness (M6), a cost estimate before a run (deferred with budgets), *Try it*
from the wizard.

**As implemented (M5.8): Requirements & Coverage** at `/projects/{key}/coverage` from `GET …/coverage?server=`
(`scenarios.read`), computed from the stored versions when asked (no projection tables yet): requirement references
(`metadata.requirements`) → scenarios with their status and acceptance criteria by how they are checked (automated,
manual, verified only by unconfirmed expectations); active scenarios naming no requirement; and the engine's coverage
analysis (the CLI's `sentinel coverage`) against the server's latest discovered catalog, per tool and test type
(positive, negative, boundary, error handling, multi-step) as approved, draft only or missing, with the inputs no
scenario gives a value and the tools scenarios name that the catalog does not have. Deprecated scenarios are not counted.
- Component library: Fluent UI React v9 tentatively (accessibility, enterprise look); replaced by the organization's design system
  if one exists (OQ-16).

Information architecture — one data model, two lenses:

| Area | Developer lens | Tester lens (Tester Workspace) |
|---|---|---|
| Scenarios | YAML/JSON view, raw expectations, tool schemas | Business title, requirement, acceptance criteria, guided assertion builder |
| Results | Raw JSON-RPC, provider payloads, latency breakdown | Expected vs actual side by side, criterion-level pass/fail, triage |
| Datasets | Pull into VS Code, run locally | Curate, publish, compare versions |
| Releases | Gate details | Release readiness report and sign-off |

Admin console: users & roles, teams, providers & allowed models, network policy, worker pools, retention, audit,
system settings.

**As implemented (M6.5a, execution report):**

- **Gate verdict:** shown in the execution list and in the header of the execution page. An inconclusive gate is
  never shown as a pass.
- **Quality gate section:** the policy version, the reason, and every rule with its condition, scope, severity
  (blocking or advisory), result (passed, failed or no data) and actual value.
- **Model compatibility matrix** (EVALUATION-SPEC §12): scenarios × targets. A cell holds the verdict, with the pass
  rate when there were several trials, or *not applicable* when the scenario does not run on that target. The matrix
  always carries the scope statement.
- **Regression section** (EVALUATION-SPEC §11):
  - It shows the comparison stored with the run's pinned baseline, or one computed now against another completed run
    of the project, optionally with an intended dimension.
  - A confounded comparison is flagged first, as a warning.
  - It also lists what differs (primary and secondary), the counts, each compared scenario with its classification,
    confidence, p-value and pass rates, the findings, and the tool catalog changes with the scenarios that use the
    changed tools.
- **Not shown yet:** the compatibility findings of schema translation and name mapping. The engine does not store
  them in item evidence yet.

**As implemented (M6.5b):**

- **Catalog changes and impact** (`GET …/servers/{s}/catalog-impact?from=&to=`, `scenarios.read`):
  - The engine's catalog diff runs between two discovered snapshots of the server. By default these are the latest
    snapshot and the one it was diffed from; any two can be chosen, in either direction.
  - For each changed tool, the page lists the active scenarios that exercise it, using the same rule as coverage
    (`CoverageAnalyzer.ToolsOf`) applied to their current and latest approved versions.
  - Each scenario row shows whether its approved version uses the tool, and the golden datasets whose latest
    published version contains it.
- **Quality trends** (`GET …/datasets/{d}/trends?environment=&limit=`, `results.read`):
  - Every completed run of any version of the dataset is listed, oldest first, with its dataset version,
    environment, server version label, run and gate verdicts, scenario results passed, and execution-scope metrics.
  - The page plots one measure at a time on one axis: ratios on a fixed 0–100 % scale, other measures from 0 to
    their maximum. Runs are evenly spaced.
  - A run without the value leaves a gap and is never interpolated.
  - Each run is a hover and keyboard-focus target with a tooltip, and a table lists every value.
  - The chart was checked rendered in Chrome, in the light and dark themes.

**As implemented (M3.6, shell only):** npm workspace at the repository root (`packages/api-client`, `dashboard`).
The client is generated by `openapi-typescript` from `packages/api-client/openapi.json`, a snapshot of the Api's
document that a .NET test compares with the served one (`scripts/update-api-client.sh` regenerates both), and wrapped
with `openapi-fetch` (same-origin credentials; the anti-forgery header on state changes). Dashboard: React 19, Vite 8,
Fluent UI v9, TanStack Query, React Router 8; own typed message catalogue (English, Turkish; a missing Turkish text is a
compile error) instead of an i18n library; screens: sign-in, projects, project, teams, users, model providers, audit
log with chain verification. The Api serves the build from `Sentinel:Dashboard:Root` (default `wwwroot`): hashed assets
cached immutably, and every other GET outside `/api`, `/bff`, `/openapi`, `/internal` and the OIDC callbacks answered
with the shell and a fresh CSP nonce. TypeScript stays on 5.9 (openapi-typescript 7 requires TypeScript 5).

## 15. API Conventions

- REST over HTTPS, base path `/api/v1`; internal worker API under `/internal/v1` (separate authentication scheme and
  authorization policy; can be bound to a separate port/listener).
- OpenAPI document generated by ASP.NET Core; TypeScript client generated from it; breaking changes require a new
  version path.
- Errors: RFC 9457 Problem Details with stable `type` URIs and a correlation ID.
- Pagination: cursor-based (`?cursor=&limit=`); filtering via explicit query parameters (no generic query language).
- Idempotency: `Idempotency-Key` header on execution creation and other non-idempotent POSTs used by CI.
- Concurrency: `ETag`/`If-Match` backed by `rowversion` for editable resources.
- Long operations return `202 Accepted` with a resource to poll.

## 16. Cross-Cutting Concerns

| Concern | Approach |
|---|---|
| Logging | `Microsoft.Extensions.Logging` with source-generated log methods; JSON console output; OpenTelemetry log exporter (ADR-014) |
| Tracing/metrics | OpenTelemetry SDK; OTLP export to the on-prem collector; `traceparent` propagated Api → RabbitMQ message headers → Worker → Api |
| Evaluation traces vs telemetry | Different things: evaluation traces are domain data (SQL Server, retained, masked); telemetry is operational (sampled, short-lived) and never contains prompts, tool arguments or results |
| Error handling | Central exception handler → Problem Details (`type` = `urn:mcp-sentinel:problem:<code>`); domain and application errors are typed exceptions with a stable code (`DomainException`, `AccessDeniedException` → 403, `NotFoundException` → 404, `RequestValidationException` → 400); anything else is a 500 without detail |
| Validation | DTO shape validation at the edge; invariants in the domain; scenario validation in `Scenarios` |
| Time | `TimeProvider` everywhere; UTC `datetime2(3)` in SQL |
| IDs | Sequential GUIDs for aggregates; `bigint` identity for high-volume trace rows (DATABASE-DESIGN §3) |
| Configuration | `appsettings` + environment variables; secrets never in config files; options validated at startup |
| Resilience | `Microsoft.Extensions.Http.Resilience` for provider/API HTTP clients (justified: standard, Polly-based, no extra infrastructure) |
| Feature limits | Admin-configured maxima (trials, models per run, items per run, tokens, budget) enforced in Application |

## 17. Technology Choices

| Area | Choice | Evaluation / justification |
|---|---|---|
| Runtime | **.NET 10 (LTS)**, C# 14 | Mandatory .NET; LTS support until Nov 2028. .NET 11 is STS — not for an enterprise baseline. |
| Web | **ASP.NET Core 10**, minimal APIs with endpoint groups | Mandatory; built-in OpenAPI and validation reduce dependencies |
| Persistence | **EF Core 10** for the domain model + hand-written SQL for hot paths (claim, reaper, purge, aggregates) | EF gives migrations, temporal tables, concurrency tokens, JSON mapping; raw SQL where set-based efficiency or locking semantics matter (ADR-002) |
| Database | **SQL Server 2022+**, 2025 recommended | Mandatory. 2025 adds a native `json` type used by EF Core 10 at compatibility level 170 (ADR-003) |
| Messaging | **RabbitMQ 4.x**, quorum queues, `RabbitMQ.Client` 7.x directly | Required by spec "where appropriate"; used for dispatch only. MassTransit v9 is commercially licensed and its features (sagas, outbox) are not needed given SQL-owned state (ADR-008) |
| MCP | **Official MCP C# SDK** (`ModelContextProtocol.Core` 2.x) | Official, stable, dual-era; wrapped behind `IMcpSession` (ADR-006) |
| LLM access | Own `IModelClient` port; official provider SDKs or `HttpClient` inside adapters | Microsoft.Extensions.AI evaluated; its normalization hides capability differences we must measure (ADR-007) |
| JSON Schema | **Corvus.Text.Json** runtime evaluator (Apache-2.0), called directly with an in-memory resolver — never the convenience facade (its defaults fetch HTTP/file `$ref`s and cache schemas process-wide). Fallback: LateApexEarlySpeed (BSD-3) | Spike S4: 1298/1298 required + all optional/format tests (draft2020-12 suite), linear-time regex engine (catastrophic pattern 23 ms). JsonSchema.Net equally conformant but binaries moved to a maintenance-fee EULA on 2026-02-01 (v9+); NJsonSchema 847/1298 and crashes on a remote-ref schema |
| JSONPath | **Meziantou.Framework.JsonPath** (MIT) | Spike S4: 753/753 on the RFC 9535 compliance suite, rejects 270/270 invalid selectors. JsonPath.Net equally conformant but same EULA change (v3+) |
| YAML | **YamlDotNet** (MIT) **parser event stream** + Sentinel's own limit-checking converter to the JSON data model (alias-expansion, depth, size, duplicate-key and tag checks); `<<` merge keys rejected | Spike S4: size limits alone are insufficient — an alias bomb exhausts memory on conversion to JSON and the parser is quadratic on deep nesting (200 KB → 20.8 s); a pre-scan rejects both in < 40 ms (+41 % parse time on 1 MiB). Unknown tags are rejected (no type activation) |
| AuthN | OIDC (enterprise IdP) via ASP.NET Core; BFF cookie for SPA; JWT for CLI/VS Code; hashed PATs for CI | Standard, IdP-agnostic (ADR-011) |
| Secrets | `ISecretStore`: built-in encrypted store (Data Protection with certificate-protected keys) + HashiCorp Vault / CyberArk adapters | the organization's secret platform varies (OQ-07) (ADR-012) |
| Observability | OpenTelemetry .NET + OTLP; Aspire Dashboard container in dev only | Vendor-neutral; on-prem backends (Grafana stack, Elastic, Splunk) all accept OTLP |
| Frontend | React 19, TypeScript, Vite, TanStack Query/Table, React Router, Monaco, Fluent UI v9 (tentative) | Mandatory React; choices minimize custom infrastructure |
| VS Code | TypeScript, VS Code Extension API, `@vscode/test-electron` | Mandatory |
| Testing | xUnit v3 on Microsoft.Testing.Platform, Testcontainers (SQL Server, RabbitMQ), Playwright, WireMock.Net / HTTP cassettes; **TngTech.ArchUnitNET** (Apache-2.0) for architecture rules | Real dependencies in integration tests, not in-memory fakes. Spike S4: xUnit v3 4.x fails under legacy VSTest `dotnet test` on the .NET 10 SDK — the solution must opt into Microsoft.Testing.Platform |
| Canonicalization | Own RFC 8785 implementation on System.Text.Json (~110 lines) | Spike S4: byte-identical to reference files; 0 mismatches on the first 10 M official number vectors. Existing packages are tiny 0.x single-maintainer projects |
| Not used | MediatR, AutoMapper, MassTransit (licensing + unnecessary indirection); Redis (no need: no cache/backplane requirement); separate object store (SQL Server holds artifacts; revisit only if volume requires — DATABASE-DESIGN §8); Kafka; PostgreSQL/MongoDB (forbidden) | ADR-018 |

## 18. Testing Strategy for the Platform

| Level | Scope | Tooling |
|---|---|---|
| Unit | Domain invariants, assertion semantics, metrics math, schema translation, YAML canonicalization | xUnit v3, property-based tests for canonicalization/hashing |
| Engine integration | Orchestrator against **fixture MCP servers** (both eras, stdio + HTTP, programmable faults) and the **Scripted** model provider | In-process + child-process fixtures |
| Protocol conformance self-test | Conformance rules validated against fixture servers that deliberately violate each rule | Fixture fault catalogue |
| Provider adapter | Recorded HTTP cassettes per provider; opt-in live contract tests | WireMock.Net / cassette replayer |
| Database | Migrations apply on empty and on previous-version databases; constraints; concurrency; temporal tables | Testcontainers SQL Server |
| API | Endpoint contracts, authorization matrix (every endpoint × role), Problem Details | `WebApplicationFactory` + Testcontainers |
| Execution | Scheduler/outbox/lease/reaper/cancellation under failure injection (kill worker, drop broker) | Testcontainers RabbitMQ + SQL |
| End-to-end | Dashboard flows (tester lifecycle, admin), CLI in CI mode, VS Code extension | Playwright, `@vscode/test-electron` |
| Regression (of Sentinel itself) | Golden traces: stored traces + expected verdicts; any change in verdict fails the build | Engine golden files |
| Architecture | Dependency rules, module boundaries | ArchUnitNET or NetArchTest (license check) |

The Scripted provider and fixture servers make the entire pipeline testable without any real LLM — required for
deterministic CI of Sentinel itself.
