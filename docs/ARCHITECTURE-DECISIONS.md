# MCP TestLab — Architecture Decision Records

> **All ADRs below were accepted on 2026-12-17**, including the evidence and
> corrections from the M0 spikes. Accepted ADRs are changed only by new ADRs (status *Superseded by ADR-xxx*).

| ADR | Title | Status |
|---|---|---|
| [001](#adr-001-modular-monolith-with-independently-deployable-workers) | Modular monolith with independently deployable workers | Accepted (2026-12-17) |
| [002](#adr-002-sql-server-as-the-single-system-of-record-ef-core-plus-targeted-sql) | SQL Server as the single system of record; EF Core plus targeted SQL | Accepted (2026-12-17) |
| [003](#adr-003-json-storage-strategy) | JSON storage strategy | Accepted (2026-12-17) |
| [004](#adr-004-evaluation-engine-boundaries-the-platform-never-contacts-systems-under-test) | Evaluation Engine boundaries; the Platform never contacts systems under test | Accepted (2026-12-17) |
| [005](#adr-005-trace-first-evaluation) | Trace-first evaluation | Accepted (2026-12-17) |
| [006](#adr-006-mcp-protocol-and-transport-abstraction) | MCP protocol and transport abstraction | Accepted (2026-12-17) |
| [007](#adr-007-llm-provider-abstraction-with-explicit-capabilities) | LLM provider abstraction with explicit capabilities | Accepted (2026-12-17) |
| [008](#adr-008-background-execution-sql-owned-jobs-outbox-rabbitmq-dispatch-leases) | Background execution: SQL-owned jobs, outbox, RabbitMQ dispatch, leases | Accepted (2026-12-17) |
| [009](#adr-009-execution-isolation-and-stdio-servers) | Execution isolation and stdio servers | Accepted (2026-12-17) |
| [010](#adr-010-scenario-and-golden-dataset-versioning-platform-as-source-of-truth) | Scenario and Golden Dataset versioning; platform as source of truth | Accepted (2026-12-17) |
| [011](#adr-011-authentication-and-authorization) | Authentication and authorization | Accepted (2026-12-17) |
| [012](#adr-012-secret-management) | Secret management | Accepted (2026-12-17) |
| [013](#adr-013-vs-code-extension-reuses-the-net-engine-via-the-cli) | VS Code extension reuses the .NET engine via the CLI | Accepted (2026-12-17) |
| [014](#adr-014-observability) | Observability | Accepted (2026-12-17) |
| [015](#adr-015-statistical-evaluation-of-agentic-behaviour) | Statistical evaluation of agentic behaviour | Accepted (2026-12-17) |
| [016](#adr-016-llm-as-judge-policy) | LLM-as-judge policy | Accepted (2026-12-17) |
| [017](#adr-017-web-dashboard-stack) | Web dashboard stack | Accepted (2026-12-17) |
| [018](#adr-018-dependency-and-license-policy) | Dependency and license policy | Accepted (2026-12-17) |
| [019](#adr-019-scenario-format-and-assertion-extensibility) | Scenario format and assertion extensibility | Accepted (2026-12-17) |
| [020](#adr-020-masking-at-capture) | Masking at capture | Accepted (2026-12-17) |
| [021](#adr-021-tool-execution-gateway-and-safety-policy) | Tool execution gateway and safety policy | Accepted (2026-12-17) |

---

## ADR-001: Modular monolith with independently deployable workers

**Context.** The platform has ~10 functional areas sharing one domain (quality evaluation) and strong transactional
needs (approval + audit, dataset publishing, execution creation). It is deployed on-prem, where every deployable costs
operations effort. Execution has different characteristics: long-running, I/O-bound, network-zoned, handles untrusted
I/O.

**Decision.** One Platform deployable (Api with background services) organized as modules with enforced boundaries, plus
a separately deployable, horizontally scalable Worker. The Engine is a set of libraries shared by Worker and CLI.

**Alternatives.**
- *Microservices per module* — rejected: distributed transactions/sagas for approval and publishing, more
  deployables, no independent scaling need, one owning team.
- *Single process including execution* — rejected: untrusted I/O in the process holding DB credentials; cannot place
  execution in other network zones; execution load would affect UI responsiveness.

**Consequences.** + Simple operations and transactions; + execution isolation and placement. − Module discipline must
be enforced by architecture tests; − scaling the Api scales all modules together (acceptable at the expected load).

## ADR-002: SQL Server as the single system of record; EF Core plus targeted SQL

**Context.** SQL Server is mandatory; no separate database for convenience. Data ranges from small configuration to
large traces.

**Decision.** One database, one schema per module, one `DbContext`. EF Core 10 for the domain model, migrations, temporal
tables, concurrency tokens and JSON mapping. Hand-written SQL (EF Core raw SQL or plain `SqlCommand`) for job
claiming, lease renewal, reaping, purges and heavy aggregates. Artifacts stored compressed in `varbinary(max)` on a
separate filegroup; an `IArtifactStore` port allows a future on-prem object store only if volume evidence demands it.

**Alternatives.** *DbContext per module* — rejected for now: cross-module transactions (approve + audit) become
distributed or require shared connections; migrations multiply. *Dapper-only* — rejected: loses migrations and change
tracking for a rich domain. *Object store for traces now* — rejected: new infrastructure without evidence.

**Consequences.** + Transactional integrity, one backup, one place for retention. − One context means discipline to keep
modules from querying each other's tables (architecture tests); − large trace tables need careful indexing, retention
and possibly partitioning later.

**Evidence (spike S3, 2026-12-17, SQL Server 2022 and 2025 via Testcontainers).** Temporal tables, filtered unique index
(one draft per scenario), immutability trigger (also against raw SQL), rowversion, exactly-once job claim under duplicate
deliveries, reaper/heartbeat race and `DENY` on audit all behave as designed through EF Core 10. Corrections adopted:
`EXEC(N'…')` for raw DDL in migrations, `HasTrigger` for every trigger, non-pooled connection for applock leader election,
schema `exec` renamed `execution`.

## ADR-003: JSON storage strategy

**Context.** Scenario content, schemas, arguments and results are documents. SQL Server 2025 has a native `json` type;
EF Core 10 uses it at compatibility level ≥ 170; the operating organization's SQL Server version is not known in advance (OQ-01).

**Decision.** Relational columns for anything filtered, joined, constrained or aggregated; JSON for documents. Baseline
storage `nvarchar(max)` + `ISJSON` check (SQL Server 2022); native `json` when the target is 2025. Documents carry an
internal shape version. Scenario content is canonical (RFC 8785) for hashing.

**Correction from spike S3.** The choice is *not* a runtime configuration switch: EF generates the column type into the
migrations, and the `json` migration set cannot run on 2022. One baseline must be chosen before the first migration
(OQ-01): `nvarchar(max)` if any 2022 installation must be supported, otherwise `json`.

**Alternatives.** *Fully normalized scenarios/arguments* — rejected: brittle, lossy, slow for arbitrary JSON Schemas.
*All JSON* — rejected: unqueryable, no FKs from results to assertions.

**Consequences.** + Flexible documents with relational projections. − Projection consistency must be maintained in the
same transaction; − moving from `nvarchar(max)` to `json` later is a planned data migration.

## ADR-004: Evaluation Engine boundaries; the Platform never contacts systems under test

**Context.** The engine must be reusable by API, CLI, VS Code and CI. MCP servers are untrusted; SSRF is a top threat.

**Decision.** Split the engine into `Scenarios`, `Evaluation` (pure: assertions, metrics, regression, gates — no I/O),
`Protocol`, `Providers` and `Orchestration` (I/O). Platform projects may reference `Scenarios` and `Evaluation` only.
All connections to MCP servers and LLM providers — including discovery, generation, judge and "test connection" — run
on workers (or local clients). Enforced by project references and architecture tests.

**Alternatives.** *Api performs discovery/generation inline for responsiveness* — rejected: puts untrusted network I/O
in the process with DB credentials. *One "Evaluation" library containing everything* (as first proposed
with separate Assertions) — rejected: would make the forbidden dependency impossible to enforce.

**Consequences.** + Strong, compile-time-enforced isolation; + pure evaluation is trivially testable and re-runnable.
− Interactive actions like discovery are asynchronous (job + polling, typically seconds).

## ADR-005: Trace-first evaluation

**Context.** LLM behaviour is non-deterministic; assertions evolve; reproducibility is required.

**Decision.** Separate capture (produces an immutable trace) from evaluation (pure function of trace + scenario version +
policies). Store traces (masked) and raw artifacts (by capture policy). Support re-scoring as new evaluation revisions.

**Alternatives.** *Evaluate inline and store only verdicts* — rejected: unauditable, no re-scoring, no regression on
behaviour. *Store everything raw always* — rejected: volume and data protection.

**Consequences.** + Auditability, re-scoring, behavioural regression. − Storage volume; − masking constrains re-scoring
(handled as *Inconclusive (masked)*).

## ADR-006: MCP protocol and transport abstraction

**Context.** MCP now has two eras: initialize-based (≤ 2025-11-25) and stateless (2026-07-28, `server/discover`,
per-request `_meta`, no session header, HTTP+SSE deprecated). Servers in the enterprise will span both for years. The
official C# SDK (2.x) supports 2026-07-28 with down-level fallback. Conformance testing requires sending messages a
well-behaved client never sends.

**Decision.** Use the official SDK for normal client operations behind Sentinel's own `IMcpSession` interface; wrap
transports with a recording decorator; implement a raw JSON-RPC conformance prober; detect era per server and evaluate
conformance rules per revision. Transports: stdio, Streamable HTTP (both eras), legacy HTTP+SSE (fallback).

**Alternatives.** *Own protocol implementation* — rejected: high maintenance against a moving spec; diverges from
ecosystem behaviour. *SDK only* — rejected: cannot observe raw messages or test malformed inputs.

**Consequences.** + Low maintenance for the happy path, full observability for testing. − Dependency on SDK transport
seams; − rule packs must be updated with each spec revision (semi-annual).

**Evidence (spike S1, 2026-12-17).** Feasibility confirmed with SDK 2.4.1 against 2.4.1 (2026-07-28) and 1.4.2
(2025-11-25) fixture servers over stdio and Streamable HTTP: all required seams are public; automatic era fallback works;
raw capture detected violations the SDK hides. Refinements adopted in ARCHITECTURE §6.2: own stdio process launch,
per-era/transport cancellation (legacy HTTP needs an explicit `notifications/cancelled`), payload-based error
classification.

## ADR-007: LLM provider abstraction with explicit capabilities

**Context.** Providers differ in tool-calling: tool-choice modes, parallel calls, schema dialect support, name
constraints, sampling parameters (some reasoning models reject temperature), reasoning blocks, usage reporting. These
differences *are* what model compatibility evaluation measures. Provider types must not leak into the core.

**Decision.** Own port `IModelClient` with a `ModelCapabilities` descriptor (static per adapter, overridable per model).
The agent loop is Sentinel's, not an SDK's. Adapters: OpenAI, Anthropic, Gemini, OpenAI-compatible, Ollama, Scripted
(test double). Schema translation and name mapping are explicit, recorded, and reported as compatibility findings.
Adapters may use official SDKs internally if they expose raw payloads; otherwise `HttpClient`.

**Alternatives.** *Microsoft.Extensions.AI `IChatClient` as the core abstraction* — considered; it is a good
normalization layer, but normalization is the problem here: it can hide capability differences and its function
invocation middleware would bypass our tool gateway. It may still be used *inside* an adapter. *LangChain-style
frameworks* — rejected: wrong language, hidden prompts.

**Consequences.** + Provider differences are measurable and visible. − We maintain adapters against changing provider
APIs (mitigated by cassette tests and opt-in live contract tests).

**Evidence (spike S2, 2026-12-17; local Ollama/qwen3:8b only — cloud providers not yet measured).** Same model, two APIs:
argument encoding (object vs string), finish reason (`stop` vs `tool_calls`) and reasoning fields differ; the
OpenAI-compatible endpoint accepted `tool_choice` and `parallel_tool_calls` with HTTP 200 and ignored both. This confirms
that a normalizing abstraction would hide exactly what must be measured, and adds one refinement: capabilities are
**verified by a capability probe** and stored per model, not taken from adapter defaults.

**Implementation note (M2.4, 2026-12-17).** Adapters for OpenAI (Responses API), Anthropic (Messages API), Gemini
(`generateContent`), Ollama (native) and OpenAI-compatible endpoints, all on plain `HttpClient` through one shared
transport (retries, timeouts, no redirects). An official SDK was not used, the Anthropic C# SDK included: the trace needs
the exact bytes sent and received, cassette tests replay through the same handler for every provider, and the engine runs
on-premise with a licence-gated dependency set — this is the "otherwise plain `HttpClient`" branch of the decision above,
revisitable per provider. Cloud adapters are built from the API references and tested with documented-shape fixtures;
they are **not verified against the live APIs** (no credentials, OQ-06) — opt-in live contract tests exist for when keys
are available. The capability probe (`sentinel probe`) reproduced spike S2 automatically: on Ollama's OpenAI-compatible
API `tool_choice` and `parallel_tool_calls` were sent, accepted and not honoured.

## ADR-008: Background execution: SQL-owned jobs, outbox, RabbitMQ dispatch, leases

**Context.** Executions are long, must be retried, cancelled, isolated and concurrency-limited per SUT and provider;
RabbitMQ is requested; workers may live in other network zones; RabbitMQ consumer acknowledgement timeouts break
long-held messages.

**Decision.** SQL Server holds job state. A transactional outbox publishes job IDs to per-pool quorum queues. Workers
claim jobs through the Api (conditional update → lease), ack the message immediately, renew the lease via heartbeat
(which also carries cancellation), and post results to the Api. A reaper re-queues expired leases and lost messages.
The scheduler enforces concurrency windows. `RabbitMQ.Client` 7.x is used directly (thin wrapper), not MassTransit.

**Alternatives.**
- *RabbitMQ as the job store (ack on completion, DLQ for failures)* — rejected: consumer timeout, no queryable state,
  no cross-worker concurrency control, data loss risk.
- *SQL-only queue with HTTPS long-polling (agent pattern, like CI agents)* — viable and simpler (one less component,
  firewall-friendly). Kept as the **fallback** if AMQPS from worker zones is not permitted or RabbitMQ is not available
  (OQ-19). The claim/heartbeat/ingest protocol is identical, so the switch affects only the wake-up mechanism.
- *MassTransit* — rejected: commercial license from v9; its sagas/outbox duplicate what SQL state gives us.
- *Hangfire/Quartz* — rejected: designed for in-process/shared-DB workers; workers would need DB access.

**Consequences.** + No data loss on broker failure; + exactly-once claim; + workers without DB credentials. − More
moving parts in the Api (scheduler, outbox, reaper, finalizer — leader-elected); − dispatch latency bounded by polling
intervals (seconds).

**Evidence (spike S5, 2026-12-17, RabbitMQ 4.4.2 single node, RabbitMQ.Client 7.3.1; cross-zone AMQPS not testable
locally — OQ-19 open).** Per-pool routing, publisher confirms (unroutable messages surface as returns), redelivery after
worker crash, durability across restart and ~4 s client recovery all work. Two observations make this ADR's choices
necessary rather than optional: the broker silently reclaims deliveries held beyond the consumer timeout (consumer
cancelled, channel kept open), and it silently drops crash-looping messages when no DLX exists. Handling rules added in
ARCHITECTURE §8.3.

## ADR-009: Execution isolation and stdio servers

**Context.** stdio is a standard MCP transport; on a central worker it means executing a user-registered command —
remote code execution by design. Sandboxing options depend on the operating organization's infrastructure (Kubernetes/OpenShift, rootless
Podman, gVisor/Kata availability).

**Decision (proposed, needs approval).** Central workers support Streamable HTTP and legacy SSE only in the first
releases. stdio is fully supported in **local mode** (developer machine, CI agent — the owner's own environment).
Central stdio is added later behind an `ISandboxLauncher` with one launcher implementation chosen with operations
(e.g. Kubernetes Job per item with an approved image digest, no host mounts, dropped capabilities, network policy).
Teams needing central evaluation of stdio servers can expose them via an HTTP bridge in their own environment meanwhile.

**Alternatives.** *Run stdio commands directly on workers* — rejected: RCE, credential theft, lateral movement. *Docker
socket in worker* — rejected: root-equivalent on the host. *Never support central stdio* — possible, but limits
regression of stdio-only servers.

**Consequences.** + Safe default. − Central regression of stdio-only servers waits for the sandbox milestone or an HTTP
bridge. Depends on OQ-02 (server transport).

## ADR-010: Scenario and Golden Dataset versioning; platform as source of truth

**Context.** Developers want YAML in Git; testers work only in the browser; approvals must be trustworthy;
Golden Datasets must be immutable and reusable.

**Decision.** The platform database is authoritative for platform-managed scenarios. Scenario = identity; Scenario
Version = immutable content (only Draft is mutable; one draft at a time). Approval binds to a content hash and requires
four-eyes (configurable). Golden Dataset Version = immutable published set of approved scenario versions with a
manifest hash. YAML is the interchange and local format, synchronized with optimistic concurrency; files can never
assert approval.

**Alternatives.** *Git as source of truth (GitOps)* — rejected: testers excluded; approvals would depend on Git hosting
permissions and branch protection outside the platform's audit. *Bidirectional sync with automatic merge* — rejected:
silent conflicts in evidence.

**Consequences.** + Single trustworthy approval record; testers fully supported. − Developers' Git copies may lag; sync
conflicts are explicit and must be resolved by users; YAML comments are not preserved through the platform.

## ADR-011: Authentication and authorization

**Context.** Enterprise SSO readiness; four client types (browser, VS Code, CLI, CI) plus workers; IdP unknown.

**Decision.** OIDC for all humans. Dashboard via Api-as-BFF (server-side code flow, secure cookie, no tokens in the
browser). VS Code and CLI via PKCE/loopback or device code with bearer tokens. CI via hashed, expiring, project-scoped
tokens. Workers via client credentials or mTLS. Authorization: permission-based, project-scoped RBAC with resource-based
checks in the Application layer; roles configurable; four-eyes for approvals. Keycloak only as the development IdP.

**Alternatives.** *ASP.NET Core Identity with local passwords* — rejected as the primary mechanism (password management
burden, not SSO). *SPA with tokens in browser storage* — rejected (XSS exposure). *Bundled Keycloak in production* —
rejected unless the organization has no IdP. (2026-12-19: built-in local accounts are added for small installations without an IdP — see the log.)

**Evidence (spike S6, 2026-12-17, Keycloak 26.8.3 as stand-in IdP, ASP.NET Core 10.0.16).** BFF login (with and without
PAR), cookie flags, zero tokens reaching the browser, PKCE, device flow, client credentials, audience/signature/expiry
validation and worker/user separation all verified headlessly and in a real browser. Corrections: explicit RFC 9207 `iss`
validation (the framework handler does not do it), `OnRemoteFailure` handling, explicit clock skew, `SaveTokens=false`,
`MapInboundClaims=false`; SameSite policy needs a decision (OQ-23).

**Consequences.** + Standards-based, IdP-agnostic. − Requires IdP app registrations per client type; − device code flow
must be allowed by IdP policy.

## ADR-012: Secret management

**Decision.** `ISecretStore` port: built-in store (Data Protection–encrypted values in SQL, certificate-protected key ring)
and Vault/CyberArk adapters. Secrets are write-only, bound to target + host, delivered to workers only for leased jobs,
and registered with the masking engine. YAML holds only `${secret:NAME}` references.

**Alternatives.** *Secrets in configuration files or YAML* — forbidden by spec. *Always Vault* — not assumable on-prem.
*SQL Server Always Encrypted* — viable for column encryption but complicates key management and queries; application-level
envelope encryption with Data Protection is simpler and portable.

**Consequences.** + Works with or without an enterprise vault. − Key ring backup/escrow becomes a critical operational
duty.

## ADR-013: VS Code extension reuses the .NET engine via the CLI

**Context.** The extension must be TypeScript; the engine is .NET; local execution must behave identically to central.

**Decision.** The extension spawns `sentinel serve --stdio` and communicates via JSON-RPC (a documented, versioned local
protocol). The CLI is shipped self-contained inside platform-specific VSIX packages. The extension implements UI only.

**Alternatives.** *Re-implement the engine in TypeScript* — rejected: two engines diverge; verdicts would differ between
IDE and CI. *Extension talks only to the central platform* — rejected: no local stdio development, no offline use.
*Language Server Protocol* — the transport is similar (JSON-RPC over stdio) but our methods are not language features;
LSP adds no value.

**Consequences.** + One engine everywhere. − Larger extension packages (per-platform binaries); − protocol versioning
between extension and CLI.

## ADR-014: Observability

**Decision.** `Microsoft.Extensions.Logging` with source-generated log methods and JSON console output;
OpenTelemetry SDK for traces, metrics, logs via OTLP; trace context propagated through RabbitMQ headers and worker → Api
calls. Evaluation traces (domain data) are strictly separate from telemetry (operational, never contains prompts, tool
arguments or results). Aspire Dashboard container for development only.

**Alternatives.** *Serilog* — capable, but not needed with OTel + built-in JSON logging; can be added if the organization's log
platform requires a specific sink. *Vendor agents* — rejected: on-prem neutrality.

**Consequences.** + Vendor-neutral; − backend choice depends on the operating organization (OQ-10).

## ADR-015: Statistical evaluation of agentic behaviour

**Decision.** Agentic scenarios support T trials with explicit pass policies; reports show pass rate with Wilson
intervals and flakiness; regression uses Fisher's exact test plus minimum effect size; transitions without significance
are labelled *unconfirmed*; errored trials are excluded from accuracy and gated separately. Defaults (n = 5,
minPassRate 0.8) are tunable per dataset and subject to cost review.

**Alternatives.** *Single run, temperature 0* — rejected as sufficient: many models remain non-deterministic at
temperature 0, and some don't accept it. *Majority vote only* — loses information about flakiness.

**Consequences.** + Trustworthy gates; − cost multiplies by trials (budgets and stubbing mitigate).

## ADR-016: LLM-as-judge policy

**Decision.** Judge assertions are optional, advisory by default, never override deterministic results, use pinned judge
configurations with versioned rubrics, masked inputs, multiple samples, validated output, and may become blocking only
after calibration against human labels meets thresholds.

**Alternatives.** *Judge as primary evaluator* — rejected by spec and on reliability grounds. *No judge* — leaves
answer-faithfulness unevaluated.

**Consequences.** + Covers semantic checks honestly; − calibration requires tester effort.

## ADR-017: Web dashboard stack

**Decision.** React 19 + TypeScript + Vite; TanStack Query and Table; React Router; Monaco editor for YAML with JSON
Schema; component library Fluent UI React v9 (tentative — replaced by the organization's design system if one exists); API client
generated from OpenAPI; served by the Api (same origin, BFF); progress via polling with ETags; i18n from day one
(English, Turkish-ready); WCAG 2.2 AA; Playwright E2E.

**Alternatives.** *Next.js/SSR* — rejected: needs a Node runtime in production for no benefit in an authenticated
internal app. *SignalR for live updates* — deferred: multi-instance Api needs a backplane (Redis) — new infrastructure
for a convenience. *Blazor* — rejected: React is mandatory.

**Consequences.** + Minimal runtime footprint; − polling adds some load (bounded by ETag/304 and intervals).

## ADR-018: Dependency and license policy

**Decision.** Prefer the .NET/ASP.NET Core platform and official SDKs; every third-party dependency needs a stated
reason, a permissive license verified at the version used, and an active maintenance record. Avoid MediatR, AutoMapper
and MassTransit (moved to commercial licensing; their indirection is not needed). Plain application handler classes and
explicit mapping are used instead.

**Consequences.** + Fewer surprises in procurement and upgrades. − Some boilerplate (explicit mapping).

**Evidence (spike S4, 2026-12-17).** The policy caught a real case: json-everything (JsonSchema.Net 9.x, JsonPath.Net 3.x,
JsonPointer.Net, Json.More.Net) moved its NuGet binaries from MIT to an "Open Source Maintenance Fee" EULA on 2026-02-01
(`requireLicenseAcceptance=true`, licence file `OSMFEULA.txt` — verified on nuget.org). Selected instead: Corvus.Text.Json
(Apache-2.0), Meziantou.Framework.JsonPath (MIT), YamlDotNet (MIT), TngTech.ArchUnitNET (Apache-2.0). **Added rule:** a CI
licence gate fails the build when any package's licence expression, licence file or `requireLicenseAcceptance` flag
changes.

## ADR-019: Scenario format and assertion extensibility

**Decision.** YAML 1.2 documents with `apiVersion: sentinel/v1` and `kind`; JSON Schema 2020-12 as the normative schema;
strict unknown-field handling with `x-` extensions; JSONPath (RFC 9535) for paths; RFC 8785 canonicalization for hashes.
Custom assertions are .NET classes installed by administrators (pure, versioned, schema-described) — not user-uploaded
code. A safe expression-language assertion (CEL or JsonLogic) is deferred until a .NET implementation passes review
(OQ-17).

**Alternatives.** *JSON-only format* — rejected: poor authoring experience. *Embedded scripting (C# scripts,
JavaScript)* — rejected: code execution on workers from user content.

**Consequences.** + Safe, validatable, editor-friendly. − Some business rules need schema composition rather than code.

## ADR-020: Masking at capture

**Decision.** Mask in the worker/local engine after assertion evaluation and before upload, logging or judge calls;
versioned rule sets; secret values auto-registered; keyed-hash placeholders preserve equality.

**Alternatives.** *Mask at display time* — rejected: sensitive data would be stored. *Mask before assertions* —
rejected: would break assertions on real values.

**Consequences.** + Sensitive data never persisted (best effort for free text). − Re-scoring on masked fields is
inconclusive.

## ADR-021: Tool execution gateway and safety policy

**Decision.** Every tool call (model-initiated, setup, step, teardown, probe) passes one gateway: name mapping → policy
(allow / block / stub / replay) → argument validation → invocation with limits → recording. Environment policies cannot
be relaxed by scenarios. Production-like environments default to block-unless-read-only. No automatic retry of
non-idempotent calls.

**Alternatives.** *Trust MCP annotations* — rejected: server-supplied hints. *Per-scenario safety only* — rejected:
authors could weaken safety.

**Consequences.** + Uniform, auditable safety. − Teams must classify tools before live agentic testing on sensitive
environments.

## ADR-022: Delegated OAuth for MCP servers that act for a person

**Status:** Accepted 2026-12-18 (prompted by a pilot server that needs a person's sign-in).

**Context.** Some MCP servers (for example consumer-account services) answer 401 and publish OAuth 2.1 metadata:
authorization code with PKCE or device code, dynamic client registration, rotating refresh tokens, scopes such as a
search scope and personal-data scopes, and no client-credentials grant — every call acts for a signed-in person. The MCP
authorization specification describes exactly this. The engine supported `none`, `bearer` and `header` only.

**Decision.**
- A generic `auth.type: oauth` (not specific to any server): discovery from the server's protected resource metadata (RFC 9728) and
  the authorization server metadata (RFC 8414, issuer checked), dynamic registration of a public client (RFC 7591) unless
  `clientId` is configured, sign-in with the **device authorization grant** (RFC 8628) so the person signs in at the
  server's own page in any browser and Sentinel never handles a password, and refresh with the resource indicator
  (RFC 8707) before each connection. HTTPS only (loopback excepted for fixtures).
- The refresh token is the only stored secret: locally in a per-user file (0600); rotated tokens replace it at once.
  Access tokens live in memory for one run and are masked like other secrets.
- Least privilege: projects request only the scopes their tests need (for example a read-only search scope only).
- **Central mode: a single-flight token broker (M9.2).**
  - **Storage:** the credential (`sentinel auth export`) is a project secret bound to the server environment
    (`auth.refreshToken: ${secret:NAME}`). It is never released to a job; a connection without it is refused
    (`oauth-refresh-token-required`).
  - **Asking for a token:** a worker asks the Api (`/internal/v1/jobs/{id}/oauth/{secret}/token`) and gets one of
    three answers:
    - the cached access token, encrypted at rest under its own purpose and handed out only with a minute left;
    - if nobody is refreshing, a 60-second grant together with the credential;
    - otherwise 409 `token-refresh-in-progress`, and it asks again a second later.
  - **The refresh:** the granted worker refreshes through its own egress policy, so the Api never contacts the
    server (ADR-004). It then completes the grant: the rotated credential becomes the secret's next version in the
    same transaction as the cached access token.
  - **Refusals:** an `invalid_grant` is remembered (`oauth-sign-in-invalid`) and later jobs fail fast without
    presenting anything. A new secret version (a new sign-in) resets the state.
  - **Two outcomes are not prevented:** if a worker dies after the server rotated the token but before it completed
    the grant, the new token is lost; the next refresh presents the old one, the server revokes the sign-in, and a
    person signs in again. A copy of the credential kept on a machine is spent at the first central refresh (one
    token family): after the export, sign out locally and sign in again for local work.

**Consequences.** Such a server can be tested locally (CLI, VS Code extension) with the tester's sign-in, and centrally once the
credential is stored as a bound secret. A personal account is used for testing: use
read-only scopes only, never scopes that expose personal data, and the environment is production-like (only tools the
server marks read-only may run). Using a person's account in shared CI needs the server owner's agreement (a test account).
