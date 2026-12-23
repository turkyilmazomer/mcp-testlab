using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Executions;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Domain.Common;
using McpSentinel.Domain.Execution;

namespace McpSentinel.Application.Executions;

/// <summary>
/// Failure triage (USER-WORKFLOWS §8, EVALUATION-SPEC §9.4): a person labels why a scenario fails; the label persists
/// for the scenario and target and is shown on later runs until resolved, so known issues are not triaged every run.
/// </summary>
public sealed class TriageService(ITriageStore store, IExecutionStore executions, IResultStore results, Scenarios.IScenarioStore users, ProjectService projects,
    IUnitOfWork unitOfWork, TimeProvider clock, Audit.AuditLog audit)
{
    public async Task<TriageDto> TriageItemAsync(Caller caller, ProjectRef project, Guid executionId, string scenario, int target, int trial, TriageRequest request,
        CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var execution = await executions.GetExecutionAsync(p.Id, executionId, ct) ?? throw new NotFoundException("execution-not-found", "No such execution.");
        var item = (trial >= 1 && target >= 0 ? await results.ItemAsync(execution.Id, scenario, target, trial - 1, ct) : null)
                   ?? throw new NotFoundException("item-not-found", $"No item {scenario}/{target}/{trial} in this execution.");
        if (item.Outcome is not (ItemOutcome.Failed or ItemOutcome.Errored))
            throw new ConflictException("item-not-failed", "Only a failed or errored item is triaged.");
        var label = ApiEnum.Parse<TriageLabel>(request.Label, "Label");
        var targetKey = request.AllTargets || target == 0 ? null : Configurations(execution).GetValueOrDefault(target);

        // USER-WORKFLOWS §8: a flaky label is cross-checked with the run's trial statistics (a warning, not a refusal).
        var warnings = new List<string>();
        if (label == TriageLabel.Flaky)
        {
            var stats = await StatisticsAsync(execution, item, ct);
            if (stats is null) warnings.Add("The run has no trial statistics yet: flakiness cannot be checked.");
            else if (!stats.Flaky)
                warnings.Add($"The run's trials did not vary ({stats.Passed}/{stats.Trials} passed): its statistics do not show flakiness.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var previous = await store.ActiveTriageAsync(p.Id, scenario, targetKey, ct);
        previous?.Resolve($"Relabelled as {ApiEnum.Format(label)}.", caller.UserId, now);
        var triage = FailureTriage.Record(p.Id, scenario, targetKey, label, request.DefectRef, request.Note, execution.Id, item.Id, caller.UserId, now);
        store.Add(triage);
        await audit.RecordAsync("triage.recorded", "scenario", scenario, p.Id,
            new { label = ApiEnum.Format(label), target = targetKey, triage.DefectRef, execution = execution.Id, replaced = previous?.Id }, ct: ct);
        await SaveAsync(ct);
        return (await ToDtosAsync([triage], ct)).Single() with { Warnings = warnings };
    }

    public async Task<TriageDto> ResolveAsync(Caller caller, ProjectRef project, Guid triageId, ResolveTriageRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var triage = await store.GetTriageAsync(p.Id, triageId, ct) ?? throw new NotFoundException("triage-not-found", "No such triage.");
        triage.Resolve(string.IsNullOrWhiteSpace(request.Note) ? "Resolved." : request.Note, caller.UserId, clock.GetUtcNow().UtcDateTime);
        await audit.RecordAsync("triage.resolved", "scenario", triage.ScenarioKey, p.Id, new { triage = triage.Id, triage.Resolution }, ct: ct);
        await SaveAsync(ct);
        return (await ToDtosAsync([triage], ct)).Single();
    }

    /// <summary>The project's triage, newest first: active only by default, optionally for one scenario.</summary>
    public async Task<IReadOnlyList<TriageDto>> ListAsync(ProjectRef project, string? scenario, bool includeResolved, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        return await ToDtosAsync(await store.TriageAsync(p.Id, scenario, !includeResolved, ct), ct);
    }

    /// <summary>
    /// Every scenario × target the finalized execution did not pass, with the active triage that covers it — the target's
    /// own, else the every-target one — so a known issue shows on every later run until resolved.
    /// </summary>
    public async Task<IReadOnlyList<ExecutionFailureDto>> ExecutionFailuresAsync(ProjectRef project, Guid executionId, CancellationToken ct)
    {
        var p = await projects.RequireAsync(project, ct);
        var execution = await executions.GetExecutionAsync(p.Id, executionId, ct) ?? throw new NotFoundException("execution-not-found", "No such execution.");
        if (execution.EvaluationRevision == 0) return [];
        var configurations = Configurations(execution);
        var scenarios = (await results.ScenariosAsync(execution.Id, ct)).ToDictionary(s => s.Id, s => s.Key);
        var targets = (await results.TargetsAsync(execution.Id, ct)).ToDictionary(t => t.Id, t => t.Ordinal);
        var failing = (await results.ScenarioResultsAsync(execution.Id, execution.EvaluationRevision, ct))
            .Where(r => r.Verdict is ItemOutcome.Failed or ItemOutcome.Errored).ToList();
        var active = (await store.TriageAsync(p.Id, null, activeOnly: true, ct)).ToList();
        var firstFailing = (await results.ItemsAsync(execution.Id, ct)).Where(i => i.Outcome is ItemOutcome.Failed or ItemOutcome.Errored)
            .GroupBy(i => (i.ScenarioId, i.TargetId)).ToDictionary(g => g.Key, g => g.Min(i => i.TrialIndex) + 1);
        var covering = failing.Select(r =>
        {
            var key = scenarios[r.ScenarioId];
            var target = configurations.GetValueOrDefault(targets[r.TargetId]);
            return (Result: r, Key: key, Ordinal: targets[r.TargetId], Target: target,
                Triage: active.FirstOrDefault(t => t.ScenarioKey == key && target is not null && t.TargetKey == target)
                        ?? active.FirstOrDefault(t => t.ScenarioKey == key && t.TargetKey is null));
        }).ToList();
        var dtos = (await ToDtosAsync([.. covering.Select(c => c.Triage).OfType<FailureTriage>().DistinctBy(t => t.Id)], ct)).ToDictionary(t => t.Id);
        return [.. covering.OrderBy(c => c.Key, StringComparer.Ordinal).ThenBy(c => c.Ordinal).Select(c => new ExecutionFailureDto(c.Key, c.Ordinal, c.Target,
            ApiEnum.Format(c.Result.Verdict), c.Result.Trials, c.Result.Passed, c.Result.Failed, c.Result.Errored, c.Result.Flaky,
            firstFailing.GetValueOrDefault((c.Result.ScenarioId, c.Result.TargetId), 1), c.Triage is null ? null : dtos[c.Triage.Id]))];
    }

    private async Task<ScenarioResult?> StatisticsAsync(Execution execution, ExecutionItem item, CancellationToken ct) =>
        execution.EvaluationRevision == 0
            ? null
            : (await results.ScenarioResultsAsync(execution.Id, execution.EvaluationRevision, ct))
            .FirstOrDefault(r => r.ScenarioId == item.ScenarioId && r.TargetId == item.TargetId);

    private static Dictionary<int, string> Configurations(Execution execution) =>
        JsonNode.Parse(execution.Manifest)!["targets"]!.AsArray()
            .ToDictionary(t => t!["ordinal"]!.GetValue<int>(), t => t!["modelConfiguration"]!["key"]!.GetValue<string>());

    private async Task<List<TriageDto>> ToDtosAsync(IReadOnlyList<FailureTriage> triage, CancellationToken ct)
    {
        var names = await users.UserNamesAsync([.. triage.SelectMany(t => new[] { t.TriagedByUserId, t.ResolvedByUserId ?? Guid.Empty }).Where(id => id != Guid.Empty).Distinct()], ct);
        var items = await store.ItemAddressesAsync([.. triage.Select(t => t.ExecutionItemId)], ct);
        UserRefDto User(Guid id) => new(id, names.GetValueOrDefault(id, "?"));
        return [.. triage.Select(t => new TriageDto(t.Id, t.ScenarioKey, t.TargetKey, ApiEnum.Format(t.Label), t.DefectRef, t.Note,
            items.TryGetValue(t.ExecutionItemId, out var i) ? new TriageItemRefDto(i.Execution, i.Scenario, i.Target, i.TrialIndex + 1) : null,
            User(t.TriagedByUserId), t.TriagedUtc, t.Active, t.ResolvedByUserId is { } r ? User(r) : null, t.ResolvedUtc, t.Resolution))];
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is DuplicateKeyException or ConcurrencyConflictException)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException("changed-concurrently", "The scenario was triaged at the same time by another request; reload it.");
        }
    }
}
