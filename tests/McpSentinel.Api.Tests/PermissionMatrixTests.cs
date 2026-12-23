using System.Net;
using System.Net.Http.Json;
using McpSentinel.Api.Auth;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Iam;
using McpSentinel.Contracts.Models;
using McpSentinel.Contracts.Secrets;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Iam;
using McpSentinel.Infrastructure.Tests;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace McpSentinel.Api.Tests;

/// <summary>
/// SECURITY §4: "every endpoint has an authorization test across all roles". The endpoint list comes from the running
/// Api, so a new endpoint without an access rule or without a sample request here fails the build.
/// </summary>
public sealed class PermissionMatrixTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    /// <summary>A valid request per endpoint ("METHOD pattern"); the matrix varies only the caller.</summary>
    private static readonly Dictionary<string, Func<string, HttpRequestMessage>> Samples = new()
    {
        ["GET /api/v1/me"] = _ => Get("/api/v1/me"),
        ["GET /api/v1/me/tokens"] = _ => Get("/api/v1/me/tokens"),
        ["POST /api/v1/me/tokens"] = _ => Json(HttpMethod.Post, "/api/v1/me/tokens", new CreateTokenRequest("t", ["project.read"], 1)),
        ["DELETE /api/v1/me/tokens/{tokenId:guid}"] = _ => new(HttpMethod.Delete, $"/api/v1/me/tokens/{Guid.NewGuid()}"),
        ["GET /api/v1/projects/{projectKey}/ci-tokens"] = p => Get($"/api/v1/projects/{p}/ci-tokens"),
        ["POST /api/v1/projects/{projectKey}/ci-tokens"] = p => Json(HttpMethod.Post, $"/api/v1/projects/{p}/ci-tokens", new CreateTokenRequest("t", null, 1)),
        ["DELETE /api/v1/projects/{projectKey}/ci-tokens/{tokenId:guid}"] = p => new(HttpMethod.Delete, $"/api/v1/projects/{p}/ci-tokens/{Guid.NewGuid()}"),

        ["GET /api/v1/roles"] = _ => Get("/api/v1/roles"),
        ["GET /api/v1/teams"] = _ => Get("/api/v1/teams"),
        ["POST /api/v1/teams"] = _ => Json(HttpMethod.Post, "/api/v1/teams", new CreateTeamRequest("team-" + Guid.NewGuid().ToString("N")[..8], "T", null)),
        ["PUT /api/v1/teams/{teamKey}"] = _ => Json(HttpMethod.Put, "/api/v1/teams/team-inventory", new UpdateTeamRequest("T", null)),
        ["DELETE /api/v1/teams/{teamKey}"] = _ => new(HttpMethod.Delete, "/api/v1/teams/nope"),
        ["GET /api/v1/teams/{teamKey}/members"] = _ => Get("/api/v1/teams/team-inventory/members"),
        ["PUT /api/v1/teams/{teamKey}/members/{userId:guid}"] = _ => Json(HttpMethod.Put, $"/api/v1/teams/team-inventory/members/{Guid.NewGuid()}", new SetTeamMemberRequest("member")),
        ["DELETE /api/v1/teams/{teamKey}/members/{userId:guid}"] = _ => new(HttpMethod.Delete, $"/api/v1/teams/team-inventory/members/{Guid.NewGuid()}"),
        ["GET /api/v1/users"] = _ => Get("/api/v1/users?search=x"),
        ["POST /api/v1/users/{userId:guid}/disable"] = _ => new(HttpMethod.Post, $"/api/v1/users/{Guid.NewGuid()}/disable"),
        ["POST /api/v1/users/{userId:guid}/enable"] = _ => new(HttpMethod.Post, $"/api/v1/users/{Guid.NewGuid()}/enable"),
        ["GET /api/v1/role-assignments"] = _ => Get("/api/v1/role-assignments"),
        ["POST /api/v1/role-assignments"] = _ => Json(HttpMethod.Post, "/api/v1/role-assignments", new GrantRoleRequest("auditor", Guid.NewGuid(), null)),
        ["DELETE /api/v1/role-assignments/{assignmentId:guid}"] = _ => new(HttpMethod.Delete, $"/api/v1/role-assignments/{Guid.NewGuid()}"),

        ["GET /api/v1/projects"] = _ => Get("/api/v1/projects"),
        ["POST /api/v1/projects"] = _ => Json(HttpMethod.Post, "/api/v1/projects",
            new CreateProjectRequest("p-" + Guid.NewGuid().ToString("N")[..8], "P", "team-inventory", "internal", Guid.NewGuid(), null)),
        ["GET /api/v1/projects/{projectKey}"] = p => Get($"/api/v1/projects/{p}"),
        ["PUT /api/v1/projects/{projectKey}"] = p => Json(HttpMethod.Put, $"/api/v1/projects/{p}", new UpdateProjectRequest("P", "internal")),
        ["DELETE /api/v1/projects/{projectKey}"] = p => new(HttpMethod.Delete, $"/api/v1/projects/{p}?confirm=not-{p}"),   // refused after the permission check: the project stays
        ["POST /api/v1/projects/{projectKey}/archive"] = p => new(HttpMethod.Post, $"/api/v1/projects/{p}/archive"),
        ["POST /api/v1/projects/{projectKey}/environments"] = p => Json(HttpMethod.Post, $"/api/v1/projects/{p}/environments", new EnvironmentRequest("e" + Guid.NewGuid().ToString("N")[..6], false)),
        ["GET /api/v1/projects/{projectKey}/member-candidates"] = p => Get($"/api/v1/projects/{p}/member-candidates?search=a"),
        ["GET /api/v1/projects/{projectKey}/members"] = p => Get($"/api/v1/projects/{p}/members"),
        ["POST /api/v1/projects/{projectKey}/members"] = p => Json(HttpMethod.Post, $"/api/v1/projects/{p}/members", new GrantRoleRequest("viewer", Guid.NewGuid(), null)),
        ["DELETE /api/v1/projects/{projectKey}/members/{assignmentId:guid}"] = p => new(HttpMethod.Delete, $"/api/v1/projects/{p}/members/{Guid.NewGuid()}"),
        ["GET /api/v1/projects/{projectKey}/servers"] = p => Get($"/api/v1/projects/{p}/servers"),
        ["POST /api/v1/projects/{projectKey}/servers"] = p => Json(HttpMethod.Post, $"/api/v1/projects/{p}/servers", new RegisterServerRequest("s" + Guid.NewGuid().ToString("N")[..6], "S")),
        ["GET /api/v1/projects/{projectKey}/servers/{serverKey}"] = p => Get($"/api/v1/projects/{p}/servers/stock"),
        ["POST /api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/discoveries"] = p =>
            new(HttpMethod.Post, $"/api/v1/projects/{p}/servers/stock/environments/test/discoveries"),
        ["GET /api/v1/projects/{projectKey}/servers/{serverKey}/discoveries"] = p => Get($"/api/v1/projects/{p}/servers/stock/discoveries"),
        ["GET /api/v1/projects/{projectKey}/servers/{serverKey}/versions"] = p => Get($"/api/v1/projects/{p}/servers/stock/versions"),
        ["GET /api/v1/projects/{projectKey}/servers/{serverKey}/catalog-snapshots/{snapshotId:guid}"] = p =>
            Get($"/api/v1/projects/{p}/servers/stock/catalog-snapshots/{Guid.NewGuid()}"),
        ["GET /api/v1/projects/{projectKey}/discoveries/{discoveryId:guid}"] = p => Get($"/api/v1/projects/{p}/discoveries/{Guid.NewGuid()}"),
        ["PUT /api/v1/projects/{projectKey}/servers/{serverKey}"] = p => Json(HttpMethod.Put, $"/api/v1/projects/{p}/servers/stock", new UpdateServerRequest("S")),
        ["POST /api/v1/projects/{projectKey}/servers/{serverKey}/archive"] = p => new(HttpMethod.Post, $"/api/v1/projects/{p}/servers/nope/archive"),
        ["DELETE /api/v1/projects/{projectKey}/servers/{serverKey}"] = p => new(HttpMethod.Delete, $"/api/v1/projects/{p}/servers/nope"),
        ["POST /api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/oauth-sign-ins"] = p => new(HttpMethod.Post, $"/api/v1/projects/{p}/servers/nope/environments/test/oauth-sign-ins"),
        ["GET /api/v1/projects/{projectKey}/oauth-sign-ins/{signInId:guid}"] = p => Get($"/api/v1/projects/{p}/oauth-sign-ins/{Guid.NewGuid()}"),
        ["POST /api/v1/projects/{projectKey}/oauth-sign-ins/{signInId:guid}/confirm"] = p => new(HttpMethod.Post, $"/api/v1/projects/{p}/oauth-sign-ins/{Guid.NewGuid()}/confirm"),
        ["PUT /api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}"] = p => Json(HttpMethod.Put, $"/api/v1/projects/{p}/servers/stock/environments/test",
            new PutServerEnvironmentRequest(new JsonObject { ["transport"] = "streamable-http", ["url"] = "https://stock.test/mcp" }, "internal", null, null)),
        ["GET /api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/tool-policies"] = p => Get($"/api/v1/projects/{p}/servers/stock/environments/test/tool-policies"),
        ["PUT /api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/tool-policies/{toolName}"] = p =>
            Json(HttpMethod.Put, $"/api/v1/projects/{p}/servers/stock/environments/test/tool-policies/get_stock", new PutToolPolicyRequest("read-only", "allow", true)),
        ["GET /api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/secret-bindings"] = p => Get($"/api/v1/projects/{p}/servers/stock/environments/test/secret-bindings"),
        ["GET /api/v1/projects/{projectKey}/model-configurations"] = p => Get($"/api/v1/projects/{p}/model-configurations"),
        ["POST /api/v1/projects/{projectKey}/model-configurations"] = p => Json(HttpMethod.Post, $"/api/v1/projects/{p}/model-configurations",
            new CreateModelConfigurationRequest("m" + Guid.NewGuid().ToString("N")[..6], Guid.NewGuid(), null)),
        ["GET /api/v1/projects/{projectKey}/model-configurations/{key}"] = p => Get($"/api/v1/projects/{p}/model-configurations/nope"),
        ["POST /api/v1/projects/{projectKey}/model-configurations/{key}/versions"] = p => Json(HttpMethod.Post, $"/api/v1/projects/{p}/model-configurations/nope/versions",
            new ModelConfigurationVersionRequest(Guid.NewGuid(), null)),
        ["GET /api/v1/projects/{projectKey}/agent-profiles"] = p => Get($"/api/v1/projects/{p}/agent-profiles"),
        ["POST /api/v1/projects/{projectKey}/agent-profiles"] = p => Json(HttpMethod.Post, $"/api/v1/projects/{p}/agent-profiles",
            new CreateAgentProfileRequest("a" + Guid.NewGuid().ToString("N")[..6], new JsonObject { ["toolChoice"] = "auto" })),
        ["GET /api/v1/projects/{projectKey}/agent-profiles/{key}"] = p => Get($"/api/v1/projects/{p}/agent-profiles/nope"),
        ["POST /api/v1/projects/{projectKey}/agent-profiles/{key}/versions"] = p => Json(HttpMethod.Post, $"/api/v1/projects/{p}/agent-profiles/nope/versions",
            new AgentProfileVersionRequest(new JsonObject { ["toolChoice"] = "auto" })),

        ["GET /api/v1/projects/{projectKey}/secrets"] = p => Get($"/api/v1/projects/{p}/secrets"),
        ["PUT /api/v1/projects/{projectKey}/secrets/{name}"] = p => Json(HttpMethod.Put, $"/api/v1/projects/{p}/secrets/STOCK_TOKEN", new PutSecretRequest("v", null)),
        ["DELETE /api/v1/projects/{projectKey}/secrets/{name}"] = p => new(HttpMethod.Delete, $"/api/v1/projects/{p}/secrets/NOPE"),
        ["POST /api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/secret-bindings"] = p =>
            Json(HttpMethod.Post, $"/api/v1/projects/{p}/servers/stock/environments/test/secret-bindings", new BindSecretRequest("STOCK_TOKEN")),
        ["DELETE /api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/secret-bindings/{secretName}"] = p =>
            new(HttpMethod.Delete, $"/api/v1/projects/{p}/servers/stock/environments/test/secret-bindings/STOCK_TOKEN"),
        ["GET /api/v1/secrets"] = _ => Get("/api/v1/secrets"),
        ["PUT /api/v1/secrets/{name}"] = _ => Json(HttpMethod.Put, "/api/v1/secrets/LLM_KEY", new PutSecretRequest("v", null)),
        ["DELETE /api/v1/secrets/{name}"] = _ => new(HttpMethod.Delete, "/api/v1/secrets/NOPE"),
        ["GET /api/v1/model-providers/{providerKey}/credential-binding"] = _ => Get("/api/v1/model-providers/nope/credential-binding"),
        ["POST /api/v1/model-providers/{providerKey}/credential-binding"] = _ => new(HttpMethod.Post, "/api/v1/model-providers/nope/credential-binding"),
        ["DELETE /api/v1/model-providers/{providerKey}/credential-binding"] = _ => new(HttpMethod.Delete, "/api/v1/model-providers/nope/credential-binding"),

        ["GET /api/v1/audit-events"] = _ => Get("/api/v1/audit-events?limit=5"),
        ["POST /api/v1/audit-events/verify"] = _ => new(HttpMethod.Post, "/api/v1/audit-events/verify"),

        ["POST /api/v1/projects/{projectKey}/executions"] = p => Json(HttpMethod.Post, $"/api/v1/projects/{p}/executions",
            new McpSentinel.Contracts.Executions.CreateExecutionRequest("nope", "test", ["kind: Scenario"], null, null, null, null, null)),
        ["POST /api/v1/projects/{projectKey}/tool-tries"] = p => Json(HttpMethod.Post, $"/api/v1/projects/{p}/tool-tries",
            new McpSentinel.Contracts.Executions.ToolTryRequest("nope", "test", "x", null)),
        ["GET /api/v1/projects/{projectKey}/scenarios"] = p => Get($"/api/v1/projects/{p}/scenarios"),
        ["POST /api/v1/projects/{projectKey}/scenarios"] = p => Json(HttpMethod.Post, $"/api/v1/projects/{p}/scenarios", new Contracts.Scenarios.CreateScenarioRequest("kind: Scenario", null)),
        ["GET /api/v1/projects/{projectKey}/scenarios/{scenarioKey}"] = p => Get($"/api/v1/projects/{p}/scenarios/s.a"),
        ["GET /api/v1/projects/{projectKey}/scenarios/{scenarioKey}/versions/{number:int}"] = p => Get($"/api/v1/projects/{p}/scenarios/s.a/versions/1"),
        ["PUT /api/v1/projects/{projectKey}/scenarios/{scenarioKey}/draft"] = p => Json(HttpMethod.Put, $"/api/v1/projects/{p}/scenarios/s.a/draft", new Contracts.Scenarios.UpdateDraftRequest("kind: Scenario")),
        ["POST /api/v1/projects/{projectKey}/scenarios/{scenarioKey}/revisions"] = p => new(HttpMethod.Post, $"/api/v1/projects/{p}/scenarios/s.a/revisions"),
        ["POST /api/v1/projects/{projectKey}/scenarios/{scenarioKey}/draft/submit"] = p => new(HttpMethod.Post, $"/api/v1/projects/{p}/scenarios/s.a/draft/submit"),
        ["POST /api/v1/projects/{projectKey}/scenarios/{scenarioKey}/versions/{number:int}/reviews"] = p =>
            Json(HttpMethod.Post, $"/api/v1/projects/{p}/scenarios/s.a/versions/1/reviews", new Contracts.Scenarios.AddReviewRequest("comment", "x")),
        ["POST /api/v1/projects/{projectKey}/scenarios/{scenarioKey}/versions/{number:int}/approve"] = p =>
            Json(HttpMethod.Post, $"/api/v1/projects/{p}/scenarios/s.a/versions/1/approve", new Contracts.Scenarios.DecideRequest("sha256:00", null)),
        ["POST /api/v1/projects/{projectKey}/scenarios/{scenarioKey}/versions/{number:int}/reject"] = p =>
            Json(HttpMethod.Post, $"/api/v1/projects/{p}/scenarios/s.a/versions/1/reject", new Contracts.Scenarios.DecideRequest("sha256:00", "x")),
        ["POST /api/v1/projects/{projectKey}/scenarios/{scenarioKey}/deprecate"] = p =>
            Json(HttpMethod.Post, $"/api/v1/projects/{p}/scenarios/s.a/deprecate", new Contracts.Scenarios.DeprecateScenarioRequest("x")),
        ["DELETE /api/v1/projects/{projectKey}/scenarios/{scenarioKey}"] = p => new(HttpMethod.Delete, $"/api/v1/projects/{p}/scenarios/s.a"),
        ["GET /api/v1/projects/{projectKey}/suites"] = p => Get($"/api/v1/projects/{p}/suites"),
        ["POST /api/v1/projects/{projectKey}/suites"] = p => Json(HttpMethod.Post, $"/api/v1/projects/{p}/suites", new Contracts.Scenarios.CreateSuiteRequest("smoke", "Smoke", "srv", null)),
        ["GET /api/v1/projects/{projectKey}/suites/{suiteKey}"] = p => Get($"/api/v1/projects/{p}/suites/smoke"),
        ["PUT /api/v1/projects/{projectKey}/suites/{suiteKey}"] = p => Json(HttpMethod.Put, $"/api/v1/projects/{p}/suites/smoke", new Contracts.Scenarios.UpdateSuiteRequest("Smoke", null)),
        ["DELETE /api/v1/projects/{projectKey}/suites/{suiteKey}"] = p => new(HttpMethod.Delete, $"/api/v1/projects/{p}/suites/smoke"),
        ["PUT /api/v1/projects/{projectKey}/suites/{suiteKey}/entries/{scenarioKey}"] = p =>
            Json(HttpMethod.Put, $"/api/v1/projects/{p}/suites/smoke/entries/s.a", new Contracts.Scenarios.PutSuiteEntryRequest(null)),
        ["DELETE /api/v1/projects/{projectKey}/suites/{suiteKey}/entries/{scenarioKey}"] = p => new(HttpMethod.Delete, $"/api/v1/projects/{p}/suites/smoke/entries/s.a"),
        ["POST /api/v1/projects/{projectKey}/generation-requests"] = p =>
            Json(HttpMethod.Post, $"/api/v1/projects/{p}/generation-requests", new Contracts.Scenarios.CreateGenerationRequest("srv", "test", null, null, null, null, null, true)),
        ["POST /api/v1/projects/{projectKey}/servers/{serverKey}/environments/{environmentKey}/tool-classification-suggestions"] = p =>
            Json(HttpMethod.Post, $"/api/v1/projects/{p}/servers/stock/environments/test/tool-classification-suggestions", new Contracts.Scenarios.CreateToolClassificationRequest("m", null)),
        ["GET /api/v1/projects/{projectKey}/generation-requests"] = p => Get($"/api/v1/projects/{p}/generation-requests"),
        ["GET /api/v1/projects/{projectKey}/generation-requests/{id:guid}"] = p => Get($"/api/v1/projects/{p}/generation-requests/{Guid.Empty}"),
        ["GET /api/v1/projects/{projectKey}/executions/{executionId:guid}/criteria"] = p => Get($"/api/v1/projects/{p}/executions/{Guid.Empty}/criteria"),
        ["GET /api/v1/projects/{projectKey}/coverage"] = p => Get($"/api/v1/projects/{p}/coverage?server=srv"),
        ["GET /api/v1/projects/{projectKey}/sync/scenarios"] = p => Get($"/api/v1/projects/{p}/sync/scenarios"),
        ["GET /api/v1/projects/{projectKey}/sync/scenarios/{scenarioKey}/versions/{number:int}"] = p => Get($"/api/v1/projects/{p}/sync/scenarios/s.a/versions/1"),
        ["POST /api/v1/projects/{projectKey}/sync/push"] = p => Json(HttpMethod.Post, $"/api/v1/projects/{p}/sync/push", new Contracts.Scenarios.SyncPushRequest("kind: Scenario")),
        ["GET /api/v1/projects/{projectKey}/sync/datasets/{datasetKey}"] = p => Get($"/api/v1/projects/{p}/sync/datasets/gold"),
        ["GET /api/v1/projects/{projectKey}/datasets"] = p => Get($"/api/v1/projects/{p}/datasets"),
        ["POST /api/v1/projects/{projectKey}/datasets"] = p => Json(HttpMethod.Post, $"/api/v1/projects/{p}/datasets", new Contracts.Datasets.CreateDatasetRequest("gold", "Gold", "srv", null)),
        ["GET /api/v1/projects/{projectKey}/datasets/{datasetKey}"] = p => Get($"/api/v1/projects/{p}/datasets/gold"),
        ["DELETE /api/v1/projects/{projectKey}/datasets/{datasetKey}"] = p => new(HttpMethod.Delete, $"/api/v1/projects/{p}/datasets/nope"),
        ["GET /api/v1/projects/{projectKey}/datasets/{datasetKey}/versions/{number:int}"] = p => Get($"/api/v1/projects/{p}/datasets/gold/versions/1"),
        ["GET /api/v1/projects/{projectKey}/datasets/{datasetKey}/diff"] = p => Get($"/api/v1/projects/{p}/datasets/gold/diff?from=1&to=2"),
        ["POST /api/v1/projects/{projectKey}/datasets/{datasetKey}/versions"] = p => new(HttpMethod.Post, $"/api/v1/projects/{p}/datasets/gold/versions"),
        ["PUT /api/v1/projects/{projectKey}/datasets/{datasetKey}/draft/entries/{scenarioKey}"] = p =>
            Json(HttpMethod.Put, $"/api/v1/projects/{p}/datasets/gold/draft/entries/s.a", new Contracts.Datasets.PutDatasetEntryRequest(1)),
        ["DELETE /api/v1/projects/{projectKey}/datasets/{datasetKey}/draft/entries/{scenarioKey}"] = p => new(HttpMethod.Delete, $"/api/v1/projects/{p}/datasets/gold/draft/entries/s.a"),
        ["POST /api/v1/projects/{projectKey}/datasets/{datasetKey}/draft/update-to-latest"] = p => new(HttpMethod.Post, $"/api/v1/projects/{p}/datasets/gold/draft/update-to-latest"),
        ["POST /api/v1/projects/{projectKey}/datasets/{datasetKey}/draft/publish"] = p =>
            Json(HttpMethod.Post, $"/api/v1/projects/{p}/datasets/gold/draft/publish", new Contracts.Datasets.PublishDatasetVersionRequest("sha256:00", null)),
        ["POST /api/v1/projects/{projectKey}/datasets/{datasetKey}/versions/{number:int}/retire"] = p =>
            Json(HttpMethod.Post, $"/api/v1/projects/{p}/datasets/gold/versions/1/retire", new Contracts.Datasets.RetireDatasetVersionRequest("x")),
        ["GET /api/v1/projects/{projectKey}/datasets/{datasetKey}/baselines"] = p => Get($"/api/v1/projects/{p}/datasets/gold/baselines"),
        ["POST /api/v1/projects/{projectKey}/datasets/{datasetKey}/baselines"] = p =>
            Json(HttpMethod.Post, $"/api/v1/projects/{p}/datasets/gold/baselines", new Contracts.Executions.PromoteBaselineRequest(Guid.NewGuid())),
        ["PUT /api/v1/projects/{projectKey}/datasets/{datasetKey}/gate"] = p =>
            Json(HttpMethod.Put, $"/api/v1/projects/{p}/datasets/gold/gate", new Contracts.Executions.SetDatasetGateRequest(null)),
        ["GET /api/v1/projects/{projectKey}/gate-policies"] = p => Get($"/api/v1/projects/{p}/gate-policies"),
        ["POST /api/v1/projects/{projectKey}/gate-policies"] = p =>
            Json(HttpMethod.Post, $"/api/v1/projects/{p}/gate-policies", new Contracts.Executions.GatePolicyContentRequest("x")),
        ["GET /api/v1/projects/{projectKey}/gate-policies/{policyKey}"] = p => Get($"/api/v1/projects/{p}/gate-policies/release"),
        ["GET /api/v1/projects/{projectKey}/gate-policies/{policyKey}/versions/{number:int}"] = p => Get($"/api/v1/projects/{p}/gate-policies/release/versions/1"),
        ["POST /api/v1/projects/{projectKey}/gate-policies/{policyKey}/versions"] = p =>
            Json(HttpMethod.Post, $"/api/v1/projects/{p}/gate-policies/release/versions", new Contracts.Executions.GatePolicyContentRequest("x")),
        ["PUT /api/v1/projects/{projectKey}/gate-policies/{policyKey}/project-default"] = p =>
            Json(HttpMethod.Put, $"/api/v1/projects/{p}/gate-policies/release/project-default", new Contracts.Executions.SetProjectDefaultGateRequest(true)),
        ["GET /api/v1/workers"] = _ => Get("/api/v1/workers"),
        ["GET /api/v1/worker-keys"] = _ => Get("/api/v1/worker-keys"),
        ["POST /api/v1/worker-keys"] = _ => Json(HttpMethod.Post, "/api/v1/worker-keys",
            new Contracts.Executions.CreateWorkerKeyRequest("key-" + Guid.NewGuid().ToString("N")[..6], ["general"])),
        ["DELETE /api/v1/worker-keys/{keyId:guid}"] = _ => new(HttpMethod.Delete, $"/api/v1/worker-keys/{Guid.NewGuid()}"),
        ["POST /api/v1/users/local"] = _ => Json(HttpMethod.Post, "/api/v1/users/local",
            new Contracts.Iam.CreateLocalUserRequest("u" + Guid.NewGuid().ToString("N")[..8], "Local user", null)),
        ["POST /api/v1/users/{userId:guid}/password-reset"] = _ => new(HttpMethod.Post, $"/api/v1/users/{Guid.NewGuid()}/password-reset"),
        ["DELETE /api/v1/workers/{workerId:guid}"] = _ => new(HttpMethod.Delete, $"/api/v1/workers/{Guid.NewGuid()}"),
        ["POST /api/v1/workers/{workerId:guid}/{action:regex(^(drain|disable|activate)$)}"] = _ => new(HttpMethod.Post, $"/api/v1/workers/{Guid.NewGuid()}/drain"),
        ["PUT /api/v1/projects/{projectKey}/executions/{executionId:guid}/legal-hold"] = p =>
            Json(HttpMethod.Put, $"/api/v1/projects/{p}/executions/{Guid.NewGuid()}/legal-hold", new Contracts.Executions.LegalHoldRequest(true, "x")),
        ["GET /api/v1/projects/{projectKey}/executions/{executionId:guid}/failures"] = p => Get($"/api/v1/projects/{p}/executions/{Guid.NewGuid()}/failures"),
        ["POST /api/v1/projects/{projectKey}/executions/{executionId:guid}/items/{scenario}/{target:int}/{trial:int}/triage"] = p =>
            Json(HttpMethod.Post, $"/api/v1/projects/{p}/executions/{Guid.NewGuid()}/items/s/0/1/triage", new Contracts.Executions.TriageRequest("flaky", null, null)),
        ["GET /api/v1/projects/{projectKey}/servers/{serverKey}/release-versions"] = p => Get($"/api/v1/projects/{p}/servers/inventory/release-versions"),
        ["GET /api/v1/projects/{projectKey}/servers/{serverKey}/release-readiness"] = p => Get($"/api/v1/projects/{p}/servers/inventory/release-readiness?version=1"),
        ["GET /api/v1/projects/{projectKey}/servers/{serverKey}/release-assessments"] = p => Get($"/api/v1/projects/{p}/servers/inventory/release-assessments"),
        ["GET /api/v1/projects/{projectKey}/servers/{serverKey}/release-assessments/{assessmentId:guid}"] = p =>
            Get($"/api/v1/projects/{p}/servers/inventory/release-assessments/{Guid.NewGuid()}"),
        ["POST /api/v1/projects/{projectKey}/servers/{serverKey}/release-assessments"] = p =>
            Json(HttpMethod.Post, $"/api/v1/projects/{p}/servers/inventory/release-assessments", new Contracts.Executions.ReleaseDecisionRequest("1", "rejected", "x", null, "sha256:00")),
        ["GET /api/v1/projects/{projectKey}/servers/{serverKey}/catalog-impact"] = p => Get($"/api/v1/projects/{p}/servers/inventory/catalog-impact"),
        ["GET /api/v1/projects/{projectKey}/datasets/{datasetKey}/trends"] = p => Get($"/api/v1/projects/{p}/datasets/gold/trends"),
        ["GET /api/v1/projects/{projectKey}/settings"] = p => Get($"/api/v1/projects/{p}/settings"),
        ["PUT /api/v1/projects/{projectKey}/settings"] = p => Json(HttpMethod.Put, $"/api/v1/projects/{p}/settings", new ProjectSettingsDto(10, null, null, "USD")),
        ["POST /api/v1/projects/{projectKey}/executions/estimate"] = p =>
            Json(HttpMethod.Post, $"/api/v1/projects/{p}/executions/estimate", new Contracts.Executions.CreateExecutionRequest("x", "test", ["x"], null, null, null, null, null)),
        ["GET /api/v1/projects/{projectKey}/triage"] = p => Get($"/api/v1/projects/{p}/triage"),
        ["POST /api/v1/projects/{projectKey}/triage/{triageId:guid}/resolve"] = p =>
            Json(HttpMethod.Post, $"/api/v1/projects/{p}/triage/{Guid.NewGuid()}/resolve", new Contracts.Executions.ResolveTriageRequest(null)),
        ["GET /api/v1/projects/{projectKey}/executions/{executionId:guid}/gate"] = p => Get($"/api/v1/projects/{p}/executions/{Guid.NewGuid()}/gate"),
        ["GET /api/v1/projects/{projectKey}/executions/{executionId:guid}/regression"] = p => Get($"/api/v1/projects/{p}/executions/{Guid.NewGuid()}/regression"),
        ["GET /api/v1/projects/{projectKey}/executions/{executionId:guid}/compare"] = p =>
            Get($"/api/v1/projects/{p}/executions/{Guid.NewGuid()}/compare?baseline={Guid.NewGuid()}"),
        ["GET /api/v1/projects/{projectKey}/executions"] = p => Get($"/api/v1/projects/{p}/executions"),
        ["GET /api/v1/projects/{projectKey}/executions/{executionId:guid}"] = p => Get($"/api/v1/projects/{p}/executions/{Guid.NewGuid()}"),
        ["GET /api/v1/projects/{projectKey}/executions/{executionId:guid}/results"] = p => Get($"/api/v1/projects/{p}/executions/{Guid.NewGuid()}/results"),
        ["GET /api/v1/projects/{projectKey}/executions/{executionId:guid}/items"] = p => Get($"/api/v1/projects/{p}/executions/{Guid.NewGuid()}/items"),
        ["GET /api/v1/projects/{projectKey}/executions/{executionId:guid}/items/{scenario}/{target:int}/{trial:int}"] = p => Get($"/api/v1/projects/{p}/executions/{Guid.NewGuid()}/items/s.a/0/1"),
        ["GET /api/v1/projects/{projectKey}/executions/{executionId:guid}/items/{scenario}/{target:int}/{trial:int}/trace"] = p => Get($"/api/v1/projects/{p}/executions/{Guid.NewGuid()}/items/s.a/0/1/trace"),
        ["POST /api/v1/projects/{projectKey}/executions/{executionId:guid}/cancel"] = p => new(HttpMethod.Post, $"/api/v1/projects/{p}/executions/{Guid.NewGuid()}/cancel"),
        ["GET /api/v1/worker-pools"] = _ => Get("/api/v1/worker-pools"),
        ["POST /api/v1/worker-pools"] = _ => Json(HttpMethod.Post, "/api/v1/worker-pools",
            new McpSentinel.Contracts.Executions.CreateWorkerPoolRequest("pool-" + Guid.NewGuid().ToString("N")[..6], "Pool", "zone")),
        ["GET /api/v1/network-rules"] = _ => Get("/api/v1/network-rules"),
        ["POST /api/v1/network-rules"] = _ => Json(HttpMethod.Post, "/api/v1/network-rules",
            new McpSentinel.Contracts.Executions.CreateNetworkRuleRequest("mcp", null, "mcp.example.com", null, "443", null)),
        ["DELETE /api/v1/network-rules/{ruleId:guid}"] = _ => new(HttpMethod.Delete, $"/api/v1/network-rules/{Guid.NewGuid()}"),

        ["GET /api/v1/model-providers"] = _ => Get("/api/v1/model-providers"),
        ["POST /api/v1/model-providers"] = _ => Json(HttpMethod.Post, "/api/v1/model-providers",
            new CreateProviderRequest("prov-" + Guid.NewGuid().ToString("N")[..6], "ollama", "http://ollama.test:11434", null, "on-prem", "confidential")),
        ["PUT /api/v1/model-providers/{providerKey}"] = _ => Json(HttpMethod.Put, "/api/v1/model-providers/nope", new UpdateProviderRequest(null, null, "on-prem", "internal", true)),
        ["DELETE /api/v1/model-providers/{providerKey}"] = _ => new(HttpMethod.Delete, "/api/v1/model-providers/nope"),
        ["POST /api/v1/model-providers/{providerKey}/models"] = _ => Json(HttpMethod.Post, "/api/v1/model-providers/nope/models", new AllowModelRequest("m", null, null)),
        ["GET /api/v1/allowed-models"] = _ => Get("/api/v1/allowed-models"),
        ["GET /api/v1/allowed-models/all"] = _ => Get("/api/v1/allowed-models/all"),
        ["DELETE /api/v1/allowed-models/{allowedModelId:guid}"] = _ => new(HttpMethod.Delete, $"/api/v1/allowed-models/{Guid.NewGuid()}"),
        ["PUT /api/v1/allowed-models/{allowedModelId:guid}"] = _ => Json(HttpMethod.Put, $"/api/v1/allowed-models/{Guid.NewGuid()}", new UpdateAllowedModelRequest(true, null, null)),
    };

    private static HttpRequestMessage Get(string path) => new(HttpMethod.Get, path);

    [Fact]
    public void Every_api_endpoint_declares_one_access_rule_and_has_a_sample()
    {
        var endpoints = ApiEndpoints();
        Assert.NotEmpty(endpoints);
        foreach (var (key, endpoint) in endpoints)
        {
            Assert.True(endpoint.Metadata.GetOrderedMetadata<IAccessRule>().Count == 1, $"{key} must declare exactly one access rule.");
            Assert.Null(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
            Assert.True(Samples.ContainsKey(key), $"{key} has no sample request in the permission matrix.");
        }

        Assert.Empty(Samples.Keys.Except(endpoints.Keys));
    }

    [Fact]
    public void Permission_rules_name_catalog_permissions_in_their_scope()
    {
        foreach (var (key, endpoint) in ApiEndpoints())
        {
            if (endpoint.Metadata.GetMetadata<PermissionRule>() is not { } rule) continue;
            var isProject = PermissionCatalog.ProjectPermissions.Contains(rule.Permission);
            Assert.True(isProject || PermissionCatalog.GlobalPermissions.Contains(rule.Permission), $"{key}: unknown permission {rule.Permission}");
            Assert.True(isProject == (rule.ProjectRouteValue is not null), $"{key}: project permissions need a project route value, global ones must not have one.");
        }
    }

    [Fact]
    public async Task Anonymous_callers_get_401_everywhere()
    {
        await Host.ProjectAsync("inventory");
        foreach (var (key, _) in ApiEndpoints())
        {
            var response = await Host.Browser().SendAsync(Samples[key]("inventory"), Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{key}: {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task Each_role_gets_exactly_its_permissions_on_every_permission_endpoint()
    {
        var inventory = await Host.ProjectAsync("inventory");
        var billing = await Host.ProjectAsync("billing");
        var callers = new Dictionary<string, HttpClient>();
        foreach (var (role, definition) in PermissionCatalog.Roles)
        {
            var person = new IdpUser("matrix-" + role, role);
            await Host.GrantAsync(await Host.UserAsync(person), role, definition.Scope == PermissionScope.Project ? inventory : null);
            callers[role] = Host.WithBearer(Idp.AccessToken(person));
        }

        // The same role in another project gives nothing here.
        var elsewhere = new IdpUser("matrix-elsewhere", "Elsewhere");
        await Host.GrantAsync(await Host.UserAsync(elsewhere), "project-owner", billing);
        callers["project-owner@billing"] = Host.WithBearer(Idp.AccessToken(elsewhere));

        var failures = new List<string>();
        foreach (var (key, endpoint) in ApiEndpoints())
        {
            if (endpoint.Metadata.GetMetadata<PermissionRule>() is not { } rule) continue;
            foreach (var (name, client) in callers)
            {
                var role = name.Split('@')[0];
                var expected = !name.Contains('@') && PermissionCatalog.Roles[role].Permissions.Contains(rule.Permission)
                               && PermissionCatalog.Roles[role].Scope == PermissionScope.Project == (rule.ProjectRouteValue is not null);
                var response = await client.SendAsync(Samples[key]("inventory"), Ct);
                var allowed = response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized);
                if (allowed != expected) failures.Add($"{key} as {name}: expected {(expected ? "allowed" : "403")}, got {(int)response.StatusCode}");
                if (allowed && (int)response.StatusCode >= 500) failures.Add($"{key} as {name}: {(int)response.StatusCode}");
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public async Task Any_caller_endpoints_accept_a_user_without_roles()
    {
        var nobody = Host.WithBearer(Idp.AccessToken(new IdpUser("matrix-nobody", "Nobody")));
        foreach (var (key, endpoint) in ApiEndpoints())
        {
            if (endpoint.Metadata.GetMetadata<AnyCallerRule>() is null) continue;
            var response = await nobody.SendAsync(Samples[key]("inventory"), Ct);
            var body = await response.Content.ReadAsStringAsync(Ct);
            // Allowed to reach the use case: any refusal is the use case's own (scope not held, not found), never a missing permission.
            Assert.True(response.StatusCode != HttpStatusCode.Unauthorized && !body.Contains("permission-required", StringComparison.Ordinal),
                $"{key}: {(int)response.StatusCode} {body}");
        }
    }

    private Dictionary<string, RouteEndpoint> ApiEndpoints()
    {
        _ = Host.Server;   // build the host
        return Host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/", StringComparison.Ordinal) == true)
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"])
                .Select(m => (Key: $"{m} {e.RoutePattern.RawText!.TrimEnd('/')}", Endpoint: e)))
            .ToDictionary(x => x.Key, x => x.Endpoint);
    }

    private static HttpRequestMessage Json(HttpMethod method, string path, object body) => new(method, path) { Content = JsonContent.Create(body) };
}
