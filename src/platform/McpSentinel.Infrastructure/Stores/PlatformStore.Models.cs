using McpSentinel.Application.Models;
using McpSentinel.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : IModelStore
{
    public async Task<IReadOnlyList<ModelProvider>> ListProvidersAsync(CancellationToken ct) =>
        await db.ModelProviders.AsNoTracking().Where(p => p.DeletedUtc == null).ToListAsync(ct);

    public Task<ModelProvider?> FindProviderAsync(string providerKey, CancellationToken ct) =>
        db.ModelProviders.SingleOrDefaultAsync(p => p.Key == providerKey && p.DeletedUtc == null, ct);

    public Task<ModelProvider?> GetProviderAsync(Guid providerId, CancellationToken ct) => db.ModelProviders.SingleOrDefaultAsync(p => p.Id == providerId, ct);

    public void AddProvider(ModelProvider provider) => db.ModelProviders.Add(provider);

    public async Task<IReadOnlyList<AllowedModel>> ListAllowedModelsAsync(bool enabledOnly, CancellationToken ct) =>
        await db.AllowedModels.AsNoTracking().Where(m => m.DeletedUtc == null && (!enabledOnly || m.Enabled)).ToListAsync(ct);

    public async Task<IReadOnlyList<AllowedModel>> AllowedModelsOfProviderAsync(Guid providerId, CancellationToken ct) =>
        await db.AllowedModels.Where(m => m.ProviderId == providerId && m.DeletedUtc == null).ToListAsync(ct);

    public Task<AllowedModel?> GetAllowedModelAsync(Guid allowedModelId, CancellationToken ct) => db.AllowedModels.SingleOrDefaultAsync(m => m.Id == allowedModelId, ct);

    public void AddAllowedModel(AllowedModel model) => db.AllowedModels.Add(model);

    public async Task<IReadOnlyList<ModelConfiguration>> ListModelConfigurationsAsync(Guid projectId, CancellationToken ct) =>
        await db.ModelConfigurations.AsNoTracking().Where(c => c.ProjectId == projectId).ToListAsync(ct);

    public Task<ModelConfiguration?> FindModelConfigurationAsync(Guid projectId, string key, CancellationToken ct) =>
        db.ModelConfigurations.SingleOrDefaultAsync(c => c.ProjectId == projectId && c.Key == key, ct);

    public void AddModelConfiguration(ModelConfiguration configuration) => db.ModelConfigurations.Add(configuration);

    public async Task<IReadOnlyList<ModelConfigurationVersion>> ModelConfigurationVersionsAsync(IReadOnlyCollection<Guid> configurationIds, CancellationToken ct) =>
        configurationIds.Count == 0 ? [] : await db.ModelConfigurationVersions.AsNoTracking().Where(v => configurationIds.Contains(v.ModelConfigurationId)).ToListAsync(ct);

    public void AddModelConfigurationVersion(ModelConfigurationVersion version) => db.ModelConfigurationVersions.Add(version);

    public async Task<IReadOnlyList<AgentProfile>> ListAgentProfilesAsync(Guid projectId, CancellationToken ct) =>
        await db.AgentProfiles.AsNoTracking().Where(c => c.ProjectId == projectId).ToListAsync(ct);

    public Task<AgentProfile?> FindAgentProfileAsync(Guid projectId, string key, CancellationToken ct) =>
        db.AgentProfiles.SingleOrDefaultAsync(c => c.ProjectId == projectId && c.Key == key, ct);

    public void AddAgentProfile(AgentProfile profile) => db.AgentProfiles.Add(profile);

    public async Task<IReadOnlyList<AgentProfileVersion>> AgentProfileVersionsAsync(IReadOnlyCollection<Guid> profileIds, CancellationToken ct) =>
        profileIds.Count == 0 ? [] : await db.AgentProfileVersions.AsNoTracking().Where(v => profileIds.Contains(v.AgentProfileId)).ToListAsync(ct);

    public void AddAgentProfileVersion(AgentProfileVersion version) => db.AgentProfileVersions.Add(version);
}
