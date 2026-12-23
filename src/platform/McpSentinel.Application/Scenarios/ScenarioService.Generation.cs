using McpSentinel.Application.Common;
using McpSentinel.Domain.Scenarios;
using McpSentinel.Scenarios;

namespace McpSentinel.Application.Scenarios;

/// <summary>Drafts returned by a generation worker: validated again here, never taken on the worker's word (SECURITY T6).</summary>
public sealed partial class ScenarioService
{
    /// <summary>
    /// Adds one generated draft as a new scenario with a v1 draft (not saved), or returns why it is refused: it must load
    /// like any document, carry this request's provenance and catalog, target the request's server, leave every
    /// expectation unconfirmed (a person confirms them — DOMAIN-MODEL §5 invariant 2) and use a key that is still free.
    /// The version is created on behalf of the requester, so four-eyes keeps them from approving it.
    /// </summary>
    internal async Task<string?> StageGeneratedDraftAsync(GenerationRequest request, string serverKey, string catalogHash, string yaml, ISet<string> keysTaken,
        Audit.AuditActor actor, CancellationToken ct)
    {
        Domain.Scenarios.ScenarioContent content;
        LoadedScenario loaded;
        try
        {
            bool generated;
            (loaded, content, generated) = Read(yaml);
            if (!generated) return "no x-generation provenance";
        }
        catch (RequestValidationException ex)
        {
            return "does not load: " + ex.Message.Split('\n')[0];
        }

        var provenance = loaded.Normalized["x-generation"] as System.Text.Json.Nodes.JsonObject;
        if (provenance?["requestId"]?.ToString() != request.Id.ToString("D")) return "its provenance names another generation request";
        if (provenance["catalogHash"]?.ToString() != catalogHash) return "its provenance names another tool catalog";
        if (content.Server != serverKey) return $"targets server '{content.Server}', not '{serverKey}'";
        var spec = loaded.Document.Spec;
        var assertions = spec.Assertions.Concat(spec.Setup.Concat(spec.Steps).Concat(spec.Teardown).SelectMany(s => s.Assertions)).ToList();
        if (assertions.FirstOrDefault(a => a.Confirmed != false) is { } confirmed) return $"assertion '{confirmed.Id}' is not marked unconfirmed";
        if (!keysTaken.Add(content.Key) || await store.FindScenarioAsync(request.ProjectId, content.Key, ct) is not null) return "the key is already used";

        var now = Now();
        var scenario = Scenario.Create(request.ProjectId, content.Key, request.ServerId, now);
        var version = scenario.NewVersion(content, ScenarioOrigin.Generated, null, request.RequestedByUserId, now, request.Id);
        store.Add(scenario);
        store.Add(version);
        await audit.RecordAsync("scenario.created", "scenario", scenario.Key, request.ProjectId,
            new { version = 1, origin = ApiEnum.Format(ScenarioOrigin.Generated), contentHash = Hash(version), via = "generation", generationRequest = request.Id }, actor: actor, ct: ct);
        return null;
    }
}
