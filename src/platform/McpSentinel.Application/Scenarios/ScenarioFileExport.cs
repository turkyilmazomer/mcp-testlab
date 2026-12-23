using McpSentinel.Application.Common;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Domain.Scenarios;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Sync;

namespace McpSentinel.Application.Scenarios;

/// <summary>
/// Stored scenario versions as files (SCENARIO-FORMAT §13, §16): deterministic YAML with the platform block, for sync pulls
/// and dataset exports. A version is exported only if it still loads to its stored content hash — and the written file must
/// load back to that same hash, so a pull followed by a push never changes anything.
/// </summary>
public sealed class ScenarioFileExport(IScenarioStore store, IGenerationStore generations)
{
    public async Task<IReadOnlyList<ScenarioFileDto>> FilesAsync(IReadOnlyList<(Scenario Scenario, ScenarioVersion Version)> items, CancellationToken ct)
    {
        var blocks = await BlocksAsync(items, ct);
        return [.. items.Select((x, i) => File(x.Scenario, x.Version, blocks[i]))];
    }

    /// <summary>The platform blocks of stored versions (base version numbers and approval records looked up once).</summary>
    public async Task<IReadOnlyList<PlatformBlock>> BlocksAsync(IReadOnlyList<(Scenario Scenario, ScenarioVersion Version)> items, CancellationToken ct)
    {
        var basedOnIds = items.Select(x => x.Version.BasedOnVersionId).OfType<Guid>().Distinct().ToList();
        var basedOn = basedOnIds.Count == 0 ? [] : (await store.ScenarioVersionsByIdAsync(basedOnIds, ct)).ToDictionary(v => v.Id, v => v.VersionNumber);
        var approvals = (await store.ApprovalsAsync([.. items.Select(x => x.Version.Id)], ct)).ToDictionary(a => a.ScenarioVersionId);
        var names = await store.UserNamesAsync([.. approvals.Values.Select(a => a.DecidedByUserId).Distinct()], ct);
        var requests = (await generations.GenerationsByIdAsync([.. items.Select(x => x.Version.GenerationRequestId).OfType<Guid>().Distinct()], ct))
            .ToDictionary(g => g.Id);
        return [.. items.Select(x => new PlatformBlock(x.Scenario.Id, x.Version.VersionNumber, ApiEnum.Format(x.Version.State),
            x.Version.BasedOnVersionId is { } b ? basedOn[b] : null, Hash(x.Version.ContentHash), ApiEnum.Format(x.Version.Origin),
            approvals.TryGetValue(x.Version.Id, out var a)
                ? new PlatformApproval(new PlatformUser(a.DecidedByUserId, names.GetValueOrDefault(a.DecidedByUserId)), a.DecidedUtc, Hash(a.ApprovedContentHash))
                : null)
        {
            GenerationRequestId = x.Version.GenerationRequestId,
            Generator = x.Version.GenerationRequestId is { } id && requests.TryGetValue(id, out var request) ? Generator(request, x.Version) : null,
        })];
    }

    /// <summary>
    /// The generator of a version: the request's template, and its model only for model-written drafts (the content's
    /// <c>x-generation</c> says which; deterministic drafts are computed from the schemas without a model).
    /// </summary>
    private static PlatformGenerator Generator(GenerationRequest request, ScenarioVersion version)
    {
        var modelWritten = System.Text.Json.Nodes.JsonNode.Parse(version.Content)?["x-generation"]?["generatorModel"] is not null;
        var result = request.Result is null ? null : System.Text.Json.Nodes.JsonNode.Parse(request.Result);
        return new PlatformGenerator(modelWritten ? result?["provider"]?.GetValue<string>() : null, modelWritten ? result?["model"]?.GetValue<string>() : null,
            request.Template);
    }

    public static PlatformBlockDto ToDto(PlatformBlock b) => new(b.ScenarioId, b.Version, b.State, b.BasedOnVersion, b.ContentHash, b.Origin ?? "manual",
        b.Approval is { } a ? new PlatformApprovalDto(new PlatformUserDto(a.ApprovedBy.UserId, a.ApprovedBy.DisplayName ?? "?"), a.ApprovedAt, a.ApprovedContentHash) : null)
    {
        GenerationRequestId = b.GenerationRequestId,
        Generator = b.Generator is { } g ? new PlatformGeneratorDto(g.Provider, g.Model, g.Template) : null,
    };

    private static ScenarioFileDto File(Scenario scenario, ScenarioVersion version, PlatformBlock block)
    {
        var name = $"'{scenario.Key}' v{version.VersionNumber}";
        var stored = DocumentLoader.LoadScenario(version.Content, name);
        if (!stored.Succeeded)
            throw new ConflictException("scenario-not-loadable", $"{name} no longer loads: {string.Join("; ", stored.Errors.Take(3))}");
        if (stored.Value!.ContentHash != block.ContentHash)
            throw new ConflictException("content-hash-mismatch", $"{name} does not hash to its stored content hash; it is not exported.");

        var yaml = ScenarioFiles.Write(stored.Value.Normalized, block);
        var back = DocumentLoader.LoadScenario(yaml, name);
        if (!back.Succeeded || back.Value!.ContentHash != block.ContentHash)
            throw new InvalidOperationException($"The exported file of {name} does not load back to its content hash.");
        return new ScenarioFileDto(scenario.Key, version.VersionNumber, block.State, block.ContentHash, yaml, ToDto(block));
    }

    private static string Hash(byte[] hash) => "sha256:" + Convert.ToHexStringLower(hash);
}
