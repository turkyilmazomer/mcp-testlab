using McpSentinel.Application.Executions;
using McpSentinel.Domain.Execution;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : IGateStore
{
    public void Add(QualityGatePolicy policy) => db.QualityGatePolicies.Add(policy);

    public void Add(QualityGatePolicyVersion version) => db.QualityGatePolicyVersions.Add(version);

    public void Add(GateEvaluation evaluation) => db.GateEvaluations.Add(evaluation);

    public Task<QualityGatePolicy?> FindPolicyAsync(Guid projectId, string key, CancellationToken ct) =>
        db.QualityGatePolicies.SingleOrDefaultAsync(p => p.ProjectId == projectId && p.Key == key, ct);

    public Task<QualityGatePolicy?> GetPolicyAsync(Guid policyId, CancellationToken ct) =>
        db.QualityGatePolicies.SingleOrDefaultAsync(p => p.Id == policyId, ct);

    public Task<QualityGatePolicy?> ProjectDefaultPolicyAsync(Guid projectId, CancellationToken ct) =>
        db.QualityGatePolicies.SingleOrDefaultAsync(p => p.ProjectId == projectId && p.IsProjectDefault, ct);

    public async Task<IReadOnlyList<QualityGatePolicy>> ListPoliciesAsync(Guid projectId, CancellationToken ct) =>
        await db.QualityGatePolicies.AsNoTracking().Where(p => p.ProjectId == projectId).OrderBy(p => p.Key).ToListAsync(ct);

    public async Task<IReadOnlyList<QualityGatePolicyVersion>> PolicyVersionsAsync(Guid policyId, CancellationToken ct) =>
        await db.QualityGatePolicyVersions.AsNoTracking().Where(v => v.PolicyId == policyId).OrderByDescending(v => v.VersionNumber).ToListAsync(ct);

    public Task<QualityGatePolicyVersion?> PolicyVersionAsync(Guid policyId, int number, CancellationToken ct) =>
        db.QualityGatePolicyVersions.AsNoTracking().SingleOrDefaultAsync(v => v.PolicyId == policyId && v.VersionNumber == number, ct);

    public Task<QualityGatePolicyVersion?> GetPolicyVersionAsync(Guid versionId, CancellationToken ct) =>
        db.QualityGatePolicyVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == versionId, ct);

    public async Task<IReadOnlyList<GateEvaluation>> GateEvaluationsAsync(Guid executionId, CancellationToken ct) =>
        await db.GateEvaluations.AsNoTracking().Include(g => g.Rules).Where(g => g.ExecutionId == executionId)
            .OrderByDescending(g => g.EvaluationRevision).ToListAsync(ct);
}
