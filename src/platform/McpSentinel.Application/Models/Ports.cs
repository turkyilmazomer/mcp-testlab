using McpSentinel.Domain.Models;

namespace McpSentinel.Application.Models;

public interface IModelStore
{
    /// <summary>Providers that are not deleted.</summary>
    Task<IReadOnlyList<ModelProvider>> ListProvidersAsync(CancellationToken ct);

    /// <summary>The provider with this key that is not deleted.</summary>
    Task<ModelProvider?> FindProviderAsync(string providerKey, CancellationToken ct);

    /// <summary>By id, deleted or not.</summary>
    Task<ModelProvider?> GetProviderAsync(Guid providerId, CancellationToken ct);

    void AddProvider(ModelProvider provider);

    Task<IReadOnlyList<AllowedModel>> ListAllowedModelsAsync(bool enabledOnly, CancellationToken ct);

    /// <summary>By id, deleted or not: history and model configuration versions keep naming a deleted model.</summary>
    Task<AllowedModel?> GetAllowedModelAsync(Guid allowedModelId, CancellationToken ct);

    /// <summary>The provider's models that are not deleted, tracked for a change.</summary>
    Task<IReadOnlyList<AllowedModel>> AllowedModelsOfProviderAsync(Guid providerId, CancellationToken ct);

    void AddAllowedModel(AllowedModel model);

    Task<IReadOnlyList<ModelConfiguration>> ListModelConfigurationsAsync(Guid projectId, CancellationToken ct);

    Task<ModelConfiguration?> FindModelConfigurationAsync(Guid projectId, string key, CancellationToken ct);

    void AddModelConfiguration(ModelConfiguration configuration);

    Task<IReadOnlyList<ModelConfigurationVersion>> ModelConfigurationVersionsAsync(IReadOnlyCollection<Guid> configurationIds, CancellationToken ct);

    void AddModelConfigurationVersion(ModelConfigurationVersion version);

    Task<IReadOnlyList<AgentProfile>> ListAgentProfilesAsync(Guid projectId, CancellationToken ct);

    Task<AgentProfile?> FindAgentProfileAsync(Guid projectId, string key, CancellationToken ct);

    void AddAgentProfile(AgentProfile profile);

    Task<IReadOnlyList<AgentProfileVersion>> AgentProfileVersionsAsync(IReadOnlyCollection<Guid> profileIds, CancellationToken ct);

    void AddAgentProfileVersion(AgentProfileVersion version);
}
