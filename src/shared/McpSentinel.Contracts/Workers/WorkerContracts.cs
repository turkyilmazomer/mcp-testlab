using System.Text.Json.Nodes;

namespace McpSentinel.Contracts.Workers;

// Worker protocol (/internal/v1, ARCHITECTURE §8.2): workers authenticate with client credentials at the IdP.

public sealed record RegisterWorkerRequest(string Pool, string InstanceName, string Version, JsonObject? Capabilities);

public sealed record RegisteredWorker(Guid WorkerId, string Pool, int HeartbeatSeconds, int LeaseSeconds);

public sealed record WorkerHeartbeatRequest(int Load);

/// <summary><paramref name="Status"/>: active | draining | disabled (draining: finish current jobs, claim no new ones).</summary>
public sealed record WorkerHeartbeatResponse(string Status);

public sealed record ClaimJobRequest(Guid WorkerId);

/// <summary>
/// Everything a worker needs for a job, without secret values. <paramref name="Project"/> is a <c>kind: Project</c>
/// document (sentinel.yaml shape) with credentials as <c>${secret:NAME}</c> references; the values come from
/// <c>POST /internal/v1/jobs/{id}/secrets</c> under the lease. <paramref name="Egress"/> are the network rules the worker
/// enforces for this job (its pool's and the global ones, current at claim); <paramref name="ToolPolicies"/> the
/// environment's tool policies pinned in the execution manifest.
/// </summary>
public sealed record JobPackage(Guid JobId, Guid ExecutionId, int Attempt, Guid LeaseToken, DateTime LeaseExpiresUtc, string Environment, JsonObject Project,
    IReadOnlyList<JobPackageItem> Items, IReadOnlyList<string> SecretNames, IReadOnlyList<JobEgressRule> Egress, JobToolPolicies ToolPolicies)
{
    /// <summary>
    /// execution-batch (run <see cref="Items"/>), discovery (connect, list tools, conformance; no items, no execution) or
    /// scenario-generation (drafts from <see cref="Generation"/>; no items, no execution, no connection to the server).
    /// </summary>
    public string Type { get; init; } = "execution-batch";

    /// <summary>For a discovery or a generation: the server key in <see cref="Project"/>.</summary>
    public string? Server { get; init; }

    /// <summary>For a scenario generation: what to generate from (the server is not contacted).</summary>
    public JobGeneration? Generation { get; init; }

    /// <summary>For an oauth-sign-in job: the step to take with the server's authorization server.</summary>
    public JobOAuthSignIn? OAuthSignIn { get; init; }
}

/// <summary>
/// One step of a dashboard OAuth sign-in (ADR-022). <paramref name="Phase"/> prepare: find the authorization server of
/// <paramref name="Resource"/>, register a client for <paramref name="RedirectUri"/> unless <paramref name="ClientId"/> is
/// given, and build the sign-in address. exchange: trade <paramref name="Code"/> for the credential with the PKCE
/// <paramref name="CodeVerifier"/> (single use, under the lease; never stored by the worker).
/// </summary>
public sealed record JobOAuthSignIn(string Phase, string Resource, IReadOnlyList<string> Scopes, string? ClientId, string RedirectUri)
{
    public string? Code { get; init; }
    public string? CodeVerifier { get; init; }
    public string? ReturnedIssuer { get; init; }
    public string? Issuer { get; init; }
    public string? TokenEndpoint { get; init; }
    public bool IssuerInResponse { get; init; }
}

/// <summary>
/// What a sign-in step produced. prepare: the sign-in address with its state and PKCE verifier and the authorization
/// server's details; exchange: the credential (the JSON of <c>sentinel auth export</c>). <paramref name="Error"/>: it failed.
/// </summary>
public sealed record OAuthSignInResultRequest(Guid LeaseToken, string? Error)
{
    public string? AuthorizationUrl { get; init; }
    public string? State { get; init; }
    public string? CodeVerifier { get; init; }
    public string? ClientId { get; init; }
    public string? Issuer { get; init; }
    public string? TokenEndpoint { get; init; }
    public bool IssuerInResponse { get; init; }
    public string? Credential { get; init; }
}

/// <summary>
/// A generation job's input. <paramref name="RequestId"/> goes into every draft's <c>x-generation</c> provenance;
/// <paramref name="Catalog"/> are the raw tool definitions of the platform's catalog snapshot; <paramref name="Existing"/> the
/// current versions (normalized documents) of the server's scenarios, for coverage, known-good arguments and de-duplication.
/// <paramref name="ModelKey"/>: a model of <see cref="JobPackage.Project"/>, null for deterministic-only.
/// </summary>
public sealed record JobGeneration(Guid RequestId, IReadOnlyList<string>? Tools, IReadOnlyList<string> Types, int Count, string? ModelKey, string? Requirements,
    IReadOnlyList<JsonObject> Catalog, IReadOnlyList<JsonObject> Existing)
{
    /// <summary>The tools a person classified read-only for this environment: direct calls with test inputs are generated only for these.</summary>
    public IReadOnlyList<string> ReadOnlyTools { get; init; } = [];

    /// <summary>Every scenario key of the project that is not in <see cref="Existing"/> (deprecated scenarios, other servers'): taken, never reused.</summary>
    public IReadOnlyList<string> ReservedKeys { get; init; } = [];

    /// <summary>What to produce: scenario drafts (<c>scenario-gen@1</c>) or suggestions what each tool does (<c>tool-classification@1</c>).</summary>
    public string Template { get; init; } = "scenario-gen@1";

    /// <summary>The language of texts written for people (tool classification reasons): "tr" or "en".</summary>
    public string? Language { get; init; }

    /// <summary>Only the tests the model writes; no tool tests computed from the input schemas.</summary>
    public bool AssistantOnly { get; init; }
}

/// <summary>The servers of the worker's pool whose last check is not recent, with the pool's egress rules.</summary>
public sealed record DueServerChecks(IReadOnlyList<DueServerCheck> Servers, IReadOnlyList<JobEgressRule> Egress);

public sealed record DueServerCheck(Guid ServerEnvironmentId, string Url);

public sealed record ServerCheckResults(IReadOnlyList<ServerCheckResult> Servers);

/// <param name="Error">Why nothing answered at the address; null when the server answered.</param>
public sealed record ServerCheckResult(Guid ServerEnvironmentId, string Url, string? Error);

/// <summary>A model's suggestion what a tool does: read-only | mutating | destructive, with one sentence why.</summary>
public sealed record ToolSuggestionResult(string Tool, string Classification, string Reason);

public sealed record GenerationDraft(string Key, string Yaml, string Origin, string? NearDuplicateOf);

public sealed record GeneratorIdentity(string Provider, string Requested, string? Resolved, string? Digest);

/// <summary>
/// What a generation produced. <paramref name="Error"/>: it could not run (then the rest is empty). The platform validates
/// every draft again and recomputes nothing from the worker's word alone: <paramref name="CatalogHash"/> must be the snapshot's.
/// </summary>
public sealed record GenerationResultRequest(Guid LeaseToken, string? Error, IReadOnlyList<GenerationDraft> Drafts, IReadOnlyList<string> Discarded,
    IReadOnlyList<string> Notes, string? CatalogHash, GeneratorIdentity? Generator, int ModelCalls, int RepairRounds)
{
    /// <summary>For a tool-classification request: the model's suggestions (the request has no drafts then).</summary>
    public IReadOnlyList<ToolSuggestionResult>? Suggestions { get; init; }
}

/// <summary><paramref name="Purpose"/>: mcp | llm; exactly one of host pattern and CIDR; <paramref name="Ports"/>: "*" or "80,443".</summary>
public sealed record JobEgressRule(string Purpose, string? HostPattern, string? Cidr, string Ports, bool AllowHttp);

/// <summary>Actions: allow | stub | block. A tool without an entry gets <paramref name="DefaultAction"/>.</summary>
public sealed record JobToolPolicies(string DefaultAction, IReadOnlyList<JobToolPolicy> Tools);

public sealed record JobToolPolicy(string Tool, string Action, bool BlockInvalidArguments);

/// <summary><paramref name="Scenario"/> is the normalized scenario document; <paramref name="Target"/> a model key of the project (null: no model).</summary>
public sealed record JobPackageItem(long ItemId, JsonObject Scenario, string? Target, int Trial);

public sealed record LeaseRequest(Guid LeaseToken);

public sealed record LeaseResponse(DateTime LeaseExpiresUtc, bool CancelRequested);

public sealed record SecretValues(IReadOnlyDictionary<string, string> Values);

/// <summary>
/// The token broker's answer (ADR-022, M9.2): either an access token (cached by the platform), or the right to refresh it
/// now — <paramref name="GrantId"/> with the delegated <paramref name="Credential"/> (JSON), to be completed with
/// <see cref="OAuthTokenCompletion"/>. Never both. Another worker refreshing: 409 <c>token-refresh-in-progress</c>.
/// </summary>
public sealed record OAuthTokenResponse(string? AccessToken, DateTime? ExpiresUtc, Guid? GrantId, string? Credential);

/// <summary>
/// The result of a granted refresh: the new access token and, when the server rotated it, the new credential (JSON) the
/// platform must keep — or the OAuth error that refused the sign-in.
/// </summary>
public sealed record OAuthTokenCompletion(Guid LeaseToken, Guid GrantId, string? AccessToken, DateTime? ExpiresUtc, string? RotatedCredential, string? Error);

public sealed record AssertionOutcome(string Key, string Type, bool Blocking, string Outcome, string? Message);

/// <summary>
/// The evaluated result of one item for the current attempt. <paramref name="Outcome"/>: passed | failed | errored |
/// skipped | cancelled. <paramref name="Evidence"/> is the masked item evaluation (trace viewer). Idempotent per attempt.
/// </summary>
public sealed record ItemResultRequest(Guid JobId, Guid LeaseToken, string Outcome, int DurationMs, string? FailureCategory, string? CatalogHash,
    IReadOnlyList<AssertionOutcome> Assertions, JsonObject? Evidence)
{
    /// <summary>The engine's one-line outcome reason, masked like the evidence; longer than 1000 characters is cut.</summary>
    public string? Reason { get; init; }
}

/// <summary><paramref name="Error"/>: a harness failure (items without a result become errored); null when the job ran.</summary>
public sealed record CompleteJobRequest(Guid LeaseToken, string? Error);

/// <summary>
/// What a discovery observed. <paramref name="Tools"/> are the raw tool definitions exactly as received (the platform
/// recomputes the catalog hash from them). <paramref name="Error"/>: the connection failed or was refused (then the rest
/// is empty). <paramref name="Findings"/>: conformance rule results and lint findings, masked.
/// </summary>
public sealed record DiscoveryResultRequest(Guid LeaseToken, string? Error, DiscoveredServer? Server, IReadOnlyList<JsonObject> Tools, bool PaginationAborted,
    JsonObject? Findings);

public sealed record DiscoveredServer(string Era, string? ProtocolVersion, string? Name, string? Version, string Transport);
