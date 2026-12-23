using McpSentinel.Application.Common;
using McpSentinel.Contracts.Executions;
using McpSentinel.Domain.Execution;
using McpSentinel.Domain.Ops;

namespace McpSentinel.Application.Executions;

/// <summary>
/// Egress allow rules for workers (SECURITY §8.2): where a worker may connect, per purpose (MCP servers, model
/// providers), globally or per pool. Read by the worker protocol at claim time, so a removed rule applies to the next job.
/// </summary>
public sealed class NetworkRuleService(IExecutionStore store, IUnitOfWork unitOfWork, Audit.AuditLog audit)
{
    public async Task<IReadOnlyList<NetworkRuleDto>> ListAsync(CancellationToken ct)
    {
        var pools = (await store.ListPoolsAsync(ct)).ToDictionary(p => p.Id, p => p.Key);
        return [.. (await store.NetworkRulesAsync(null, ct))
            .Select(r => ToDto(r, r.WorkerPoolId is { } id ? pools[id] : null))
            .OrderBy(r => r.WorkerPool ?? "", StringComparer.Ordinal).ThenBy(r => r.Purpose, StringComparer.Ordinal)
            .ThenBy(r => r.HostPattern ?? r.Cidr, StringComparer.Ordinal)];
    }

    public async Task<NetworkRuleDto> CreateAsync(CreateNetworkRuleRequest request, CancellationToken ct)
    {
        WorkerPool? pool = null;
        if (request.WorkerPool is { } key)
            pool = await store.FindPoolAsync(key, ct) ?? throw new NotFoundException("worker-pool-not-found", $"No worker pool '{key}'.");
        var rule = NetworkAllowRule.Create(pool?.Id, ApiEnum.Parse<EgressPurpose>(request.Purpose, "Purpose"), request.HostPattern, request.Cidr,
            request.Ports, request.AllowHttp ?? false);
        store.Add(rule);
        var dto = ToDto(rule, pool?.Key);
        await audit.RecordAsync("network-rule.created", "network-rule", rule.Id.ToString(), null, dto, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return dto;
    }

    public async Task DeleteAsync(Guid ruleId, CancellationToken ct)
    {
        var rule = await store.GetNetworkRuleAsync(ruleId, ct) ?? throw new NotFoundException("network-rule-not-found", "No such network rule.");
        store.Remove(rule);
        await audit.RecordAsync("network-rule.deleted", "network-rule", rule.Id.ToString(), null,
            new { purpose = ApiEnum.Format(rule.Purpose), target = rule.HostPattern ?? rule.Cidr, rule.Ports, rule.AllowHttp }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    private static NetworkRuleDto ToDto(NetworkAllowRule r, string? pool) =>
        new(r.Id, pool, ApiEnum.Format(r.Purpose), r.HostPattern, r.Cidr, r.Ports, r.AllowHttp);
}
