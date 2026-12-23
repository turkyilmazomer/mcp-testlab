using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Application.Workspace;
using McpSentinel.Contracts.Models;
using McpSentinel.Domain.Common;
using McpSentinel.Domain.Models;
using McpSentinel.Scenarios;

namespace McpSentinel.Application.Models;

/// <summary>Providers and allowed models (administrators); model configurations and agent profiles (projects, versioned).</summary>
public sealed class ModelRegistryService(IModelStore store, Secrets.ISecretRepository secrets, ProjectService projects, IUnitOfWork unitOfWork, TimeProvider clock,
    Audit.AuditLog audit)
{
    public async Task<IReadOnlyList<ProviderDto>> ListProvidersAsync(CancellationToken ct) =>
        [.. (await store.ListProvidersAsync(ct)).OrderBy(p => p.Key, StringComparer.Ordinal).Select(ToDto)];

    public async Task<ProviderDto> CreateProviderAsync(CreateProviderRequest request, CancellationToken ct)
    {
        var provider = ModelProvider.Create(request.Key, ApiEnum.Parse<ProviderType>(request.Type, "Type"), request.BaseUrl, request.CredentialSecretName,
            ApiEnum.Parse<NetworkLocation>(request.NetworkLocation, "NetworkLocation"),
            ApiEnum.Parse<DataClassification>(request.MaxDataClassification, "MaxDataClassification"));
        store.AddProvider(provider);
        await audit.RecordAsync("provider.created", "model-provider", provider.Key, null, ToDto(provider), ct: ct);
        await SaveAsync("provider-exists", $"Provider '{request.Key}' already exists.", ct);
        return ToDto(provider);
    }

    public async Task<ProviderDto> UpdateProviderAsync(string providerKey, UpdateProviderRequest request, CancellationToken ct)
    {
        var provider = await RequireProviderAsync(providerKey, ct);
        var (host, credential) = (provider.EndpointHost, provider.CredentialSecretName);
        provider.Update(request.BaseUrl, request.CredentialSecretName, ApiEnum.Parse<NetworkLocation>(request.NetworkLocation, "NetworkLocation"),
            ApiEnum.Parse<DataClassification>(request.MaxDataClassification, "MaxDataClassification"));
        if (request.Enabled) provider.Enable();
        else provider.Disable();

        // SECURITY §6: a credential bound to one host never follows the provider to another host or another secret.
        var invalidated = 0;
        if (provider.EndpointHost != host || provider.CredentialSecretName != credential)
            foreach (var binding in await secrets.ActiveBindingsAsync(Domain.Registry.SecretBindingTarget.ModelProvider, provider.Id, ct))
            {
                binding.Invalidate(Now());
                invalidated++;
            }

        await audit.RecordAsync("provider.updated", "model-provider", provider.Key, null, new { provider = ToDto(provider), invalidatedBindings = invalidated }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return ToDto(provider);
    }

    public async Task<AllowedModelDto> AllowModelAsync(string providerKey, AllowModelRequest request, CancellationToken ct)
    {
        var provider = await RequireProviderAsync(providerKey, ct);
        var model = AllowedModel.Allow(provider.Id, request.ModelId);
        model.Configure(Json(request.CapabilityOverrides), Json(request.Pricing));
        store.AddAllowedModel(model);
        await audit.RecordAsync("model.allowed", "allowed-model", model.Id.ToString(), null, new { provider = providerKey, model.ModelId }, ct: ct);
        await SaveAsync("model-exists", $"Model '{request.ModelId}' is already allowed for '{providerKey}'.", ct);
        return ToDto(model, provider);
    }

    public async Task<AllowedModelDto> UpdateAllowedModelAsync(Guid allowedModelId, UpdateAllowedModelRequest request, CancellationToken ct)
    {
        var model = await RequireAllowedModelAsync(allowedModelId, ct);
        model.Configure(Json(request.CapabilityOverrides), Json(request.Pricing));
        if (request.Enabled) model.Enable();
        else model.Disable();
        await audit.RecordAsync("model.updated", "allowed-model", model.Id.ToString(), null,
            new { model.ModelId, model.Enabled, capabilityOverrides = request.CapabilityOverrides, pricing = request.Pricing }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return ToDto(model, (await store.GetProviderAsync(model.ProviderId, ct))!);
    }

    /// <summary>
    /// Deletes a provider and its models.
    /// The rows stay for the executions and model configuration versions that used them; the key can be used again. The
    /// credential binding ends, and the provider's stored key is deleted unless another provider names it.
    /// </summary>
    public async Task DeleteProviderAsync(string providerKey, CancellationToken ct)
    {
        var provider = await RequireProviderAsync(providerKey, ct);
        var now = Now();
        var models = await store.AllowedModelsOfProviderAsync(provider.Id, ct);
        foreach (var model in models) model.Delete(now);
        provider.Delete(now);
        var bindings = await secrets.ActiveBindingsAsync(Domain.Registry.SecretBindingTarget.ModelProvider, provider.Id, ct);
        foreach (var binding in bindings) binding.Invalidate(now);
        await audit.RecordAsync("provider.deleted", "model-provider", provider.Key, null,
            new { models = models.Select(m => m.ModelId).Order(StringComparer.Ordinal), invalidatedBindings = bindings.Count }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);

        if (provider.CredentialSecretName is not { } name || (await store.ListProvidersAsync(ct)).Any(p => p.CredentialSecretName == name)) return;
        if (await secrets.FindSecretAsync(Domain.Ops.SecretScope.Global, null, name, ct) is not { } secret
            || await secrets.CountActiveBindingsAsync(Domain.Ops.SecretScope.Global, null, name, ct) > 0) return;
        secrets.RemoveSecret(secret);
        await audit.RecordAsync("secret.deleted", "secret", name, null, new { scope = ApiEnum.Format(secret.Scope), secret.Version, provider = provider.Key }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>Deletes one allowed model; as <see cref="DeleteProviderAsync"/>, its row stays for the history that used it.</summary>
    public async Task DeleteAllowedModelAsync(Guid allowedModelId, CancellationToken ct)
    {
        var model = await RequireAllowedModelAsync(allowedModelId, ct);
        model.Delete(Now());
        var provider = (await store.GetProviderAsync(model.ProviderId, ct))!;
        await audit.RecordAsync("model.deleted", "allowed-model", model.Id.ToString(), null, new { provider = provider.Key, model.ModelId }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>Every model of every provider, disabled ones too, deleted ones not: what administrators manage.</summary>
    public async Task<IReadOnlyList<AllowedModelDto>> ListAllAllowedModelsAsync(CancellationToken ct)
    {
        var providers = (await store.ListProvidersAsync(ct)).ToDictionary(p => p.Id);
        return [.. (await store.ListAllowedModelsAsync(enabledOnly: false, ct))
            .Where(m => providers.ContainsKey(m.ProviderId))
            .Select(m => ToDto(m, providers[m.ProviderId]))
            .OrderBy(m => m.ProviderKey, StringComparer.Ordinal).ThenBy(m => m.ModelId, StringComparer.Ordinal)];
    }

    /// <summary>Enabled models of enabled providers, with their policy limits: what projects can choose from.</summary>
    public async Task<IReadOnlyList<AllowedModelDto>> ListAllowedModelsAsync(CancellationToken ct)
    {
        var providers = (await store.ListProvidersAsync(ct)).Where(p => p.Enabled).ToDictionary(p => p.Id);
        return [.. (await store.ListAllowedModelsAsync(enabledOnly: true, ct))
            .Where(m => providers.ContainsKey(m.ProviderId))
            .Select(m => ToDto(m, providers[m.ProviderId]))
            .OrderBy(m => m.ProviderKey, StringComparer.Ordinal).ThenBy(m => m.ModelId, StringComparer.Ordinal)];
    }

    public async Task<IReadOnlyList<ModelConfigurationDto>> ListModelConfigurationsAsync(ProjectRef project, CancellationToken ct)
    {
        var configurations = await store.ListModelConfigurationsAsync(project.Id, ct);
        var versions = await store.ModelConfigurationVersionsAsync([.. configurations.Select(c => c.Id)], ct);
        var result = new List<ModelConfigurationDto>();
        foreach (var c in configurations.OrderBy(c => c.Key, StringComparer.Ordinal))   // sequential: one DbContext per request
            result.Add(await ToDtoAsync(c, versions.Where(v => v.ModelConfigurationId == c.Id), ct));
        return result;
    }

    public async Task<ModelConfigurationDto> GetModelConfigurationAsync(ProjectRef project, string key, CancellationToken ct)
    {
        var configuration = await RequireModelConfigurationAsync(project, key, ct);
        return await ToDtoAsync(configuration, await store.ModelConfigurationVersionsAsync([configuration.Id], ct), ct);
    }

    public async Task<ModelConfigurationDto> CreateModelConfigurationAsync(Caller caller, ProjectRef project, CreateModelConfigurationRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var model = await RequirePermittedModelAsync(request.AllowedModelId, p.DataClassification, ct);
        var parameters = Parameters(request.Parameters);
        var configuration = ModelConfiguration.Create(p.Id, request.Key);
        store.AddModelConfiguration(configuration);
        var version = configuration.AddVersion(1, model.Id, parameters, caller.UserId, Now());
        store.AddModelConfigurationVersion(version);
        configuration.MakeCurrent(version);
        await audit.RecordAsync("model-configuration.created", "model-configuration", configuration.Key, p.Id,
            new { version = 1, allowedModelId = model.Id, contentHash = Convert.ToHexStringLower(version.ContentHash) }, ct: ct);
        await SaveAsync("model-configuration-exists", $"Model configuration '{request.Key}' already exists.", ct);
        return await ToDtoAsync(configuration, [version], ct);
    }

    /// <summary>Versions are immutable; a change is a new version that becomes current (executions keep theirs).</summary>
    public async Task<ModelConfigurationDto> AddModelConfigurationVersionAsync(Caller caller, ProjectRef project, string key, ModelConfigurationVersionRequest request,
        CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var configuration = await RequireModelConfigurationAsync(project, key, ct);
        RequireActive(configuration.Status, key);
        var model = await RequirePermittedModelAsync(request.AllowedModelId, p.DataClassification, ct);
        var existing = await store.ModelConfigurationVersionsAsync([configuration.Id], ct);
        var version = configuration.AddVersion(existing.Count == 0 ? 1 : existing.Max(v => v.VersionNumber) + 1, model.Id, Parameters(request.Parameters), caller.UserId, Now());
        store.AddModelConfigurationVersion(version);
        configuration.MakeCurrent(version);
        await audit.RecordAsync("model-configuration.versioned", "model-configuration", configuration.Key, p.Id,
            new { version = version.VersionNumber, allowedModelId = model.Id, contentHash = Convert.ToHexStringLower(version.ContentHash) }, ct: ct);
        await SaveAsync("version-conflict", "Another version was added at the same time; reload and retry.", ct);
        return await ToDtoAsync(configuration, [.. existing, version], ct);
    }

    public async Task<IReadOnlyList<AgentProfileDto>> ListAgentProfilesAsync(ProjectRef project, CancellationToken ct)
    {
        var profiles = await store.ListAgentProfilesAsync(project.Id, ct);
        var versions = await store.AgentProfileVersionsAsync([.. profiles.Select(c => c.Id)], ct);
        return [.. profiles.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => ToDto(c, versions.Where(v => v.AgentProfileId == c.Id)))];
    }

    public async Task<AgentProfileDto> GetAgentProfileAsync(ProjectRef project, string key, CancellationToken ct)
    {
        var profile = await RequireAgentProfileAsync(project, key, ct);
        return ToDto(profile, await store.AgentProfileVersionsAsync([profile.Id], ct));
    }

    public async Task<AgentProfileDto> CreateAgentProfileAsync(Caller caller, ProjectRef project, CreateAgentProfileRequest request, CancellationToken ct)
    {
        var p = await projects.RequireActiveAsync(project, ct);
        var profile = AgentProfile.Create(p.Id, request.Key);
        var content = Profile(request.Key, request.Profile);
        store.AddAgentProfile(profile);
        var version = profile.AddVersion(1, content, caller.UserId, Now());
        store.AddAgentProfileVersion(version);
        profile.MakeCurrent(version);
        await audit.RecordAsync("agent-profile.created", "agent-profile", profile.Key, p.Id,
            new { version = 1, contentHash = Convert.ToHexStringLower(version.ContentHash) }, ct: ct);
        await SaveAsync("agent-profile-exists", $"Agent profile '{request.Key}' already exists.", ct);
        return ToDto(profile, [version]);
    }

    public async Task<AgentProfileDto> AddAgentProfileVersionAsync(Caller caller, ProjectRef project, string key, AgentProfileVersionRequest request, CancellationToken ct)
    {
        await projects.RequireActiveAsync(project, ct);
        var profile = await RequireAgentProfileAsync(project, key, ct);
        RequireActive(profile.Status, key);
        var content = Profile(key, request.Profile);
        var existing = await store.AgentProfileVersionsAsync([profile.Id], ct);
        var version = profile.AddVersion(existing.Count == 0 ? 1 : existing.Max(v => v.VersionNumber) + 1, content, caller.UserId, Now());
        store.AddAgentProfileVersion(version);
        profile.MakeCurrent(version);
        await audit.RecordAsync("agent-profile.versioned", "agent-profile", profile.Key, project.Id,
            new { version = version.VersionNumber, contentHash = Convert.ToHexStringLower(version.ContentHash) }, ct: ct);
        await SaveAsync("version-conflict", "Another version was added at the same time; reload and retry.", ct);
        return ToDto(profile, [.. existing, version]);
    }

    /// <summary>The model must be enabled, its provider enabled, and the provider allowed to receive the project's data.</summary>
    private async Task<AllowedModel> RequirePermittedModelAsync(Guid allowedModelId, DataClassification projectClassification, CancellationToken ct)
    {
        var model = await store.GetAllowedModelAsync(allowedModelId, ct);
        if (model is not { Enabled: true }) throw new RequestValidationException("model-not-allowed", "The model is not allowed (unknown or disabled).");
        DataClassificationPolicy.RequireProviderMayReceive((await store.GetProviderAsync(model.ProviderId, ct))!, projectClassification);
        return model;
    }

    /// <summary>sentinel.yaml models[].parameters, validated with the same schema.</summary>
    private static string Parameters(JsonObject? parameters)
    {
        var p = parameters ?? new JsonObject();
        var errors = ProjectFragments.Validate(ProjectFragments.ModelParameters, p);
        if (errors.Count > 0)
            throw new RequestValidationException("invalid-parameters", "Model parameters: " + string.Join("; ", errors.Take(5).Select(e => $"{e.InstancePath} {e.Message}".Trim())));
        return p.ToJsonString();
    }

    /// <summary>sentinel.yaml agentProfiles[] without the key, validated with the same schema.</summary>
    private static string Profile(string key, JsonObject? profile)
    {
        if (profile is null) throw new RequestValidationException("invalid-profile", "The profile is required.");
        if (profile.ContainsKey("key")) throw new RequestValidationException("invalid-profile", "The key is part of the URL, not of the profile.");
        var withKey = profile.DeepClone().AsObject();
        withKey["key"] = key;
        var errors = ProjectFragments.Validate(ProjectFragments.AgentProfile, withKey);
        if (errors.Count > 0)
            throw new RequestValidationException("invalid-profile", "Agent profile: " + string.Join("; ", errors.Take(5).Select(e => $"{e.InstancePath} {e.Message}".Trim())));
        return profile.ToJsonString();
    }

    private async Task<ModelProvider> RequireProviderAsync(string key, CancellationToken ct) =>
        await store.FindProviderAsync(key, ct) ?? throw new NotFoundException("provider-not-found", $"No provider '{key}'.");

    private async Task<AllowedModel> RequireAllowedModelAsync(Guid allowedModelId, CancellationToken ct) =>
        await store.GetAllowedModelAsync(allowedModelId, ct) is { DeletedUtc: null } model ? model : throw new NotFoundException("model-not-found", "No such allowed model.");

    private async Task<ModelConfiguration> RequireModelConfigurationAsync(ProjectRef project, string key, CancellationToken ct) =>
        await store.FindModelConfigurationAsync(project.Id, key, ct) ?? throw new NotFoundException("model-configuration-not-found", $"No model configuration '{key}'.");

    private async Task<AgentProfile> RequireAgentProfileAsync(ProjectRef project, string key, CancellationToken ct) =>
        await store.FindAgentProfileAsync(project.Id, key, ct) ?? throw new NotFoundException("agent-profile-not-found", $"No agent profile '{key}'.");

    private static void RequireActive(ConfigurationStatus status, string key)
    {
        if (status != ConfigurationStatus.Active) throw new ConflictException("configuration-archived", $"'{key}' is archived.");
    }

    private async Task SaveAsync(string duplicateCode, string duplicateMessage, CancellationToken ct)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException(duplicateCode, duplicateMessage);
        }
    }

    private DateTime Now() => clock.GetUtcNow().UtcDateTime;

    private static string Json(JsonObject? value) => (value ?? new JsonObject()).ToJsonString();

    /// <summary>Stored documents carry a format version ("$v") that is not part of the API.</summary>
    private static JsonObject Document(string json)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        node.Remove("$v");
        return node;
    }

    private static ProviderDto ToDto(ModelProvider p) => new(p.Key, ApiEnum.Format(p.Type), p.BaseUrl, p.CredentialSecretName,
        ApiEnum.Format(p.NetworkLocation), ApiEnum.Format(p.MaxDataClassification), p.Enabled);

    private static AllowedModelDto ToDto(AllowedModel m, ModelProvider p) => new(m.Id, p.Key, m.ModelId, m.Enabled, ApiEnum.Format(p.NetworkLocation),
        ApiEnum.Format(p.MaxDataClassification), Document(m.VerifiedCapabilities), m.CapabilitiesVerifiedUtc, Document(m.CapabilityOverrides), Document(m.Pricing));

    private async Task<ModelConfigurationDto> ToDtoAsync(ModelConfiguration c, IEnumerable<ModelConfigurationVersion> versions, CancellationToken ct)
    {
        var list = versions.OrderBy(v => v.VersionNumber).ToList();
        var dtos = new List<ModelConfigurationVersionDto>();
        foreach (var v in list)
        {
            var model = (await store.GetAllowedModelAsync(v.AllowedModelId, ct))!;
            var provider = (await store.GetProviderAsync(model.ProviderId, ct))!;
            dtos.Add(new ModelConfigurationVersionDto(v.VersionNumber, model.Id, provider.Key, model.ModelId, Document(v.Content),
                Convert.ToHexStringLower(v.ContentHash), v.CreatedByUserId, v.CreatedUtc));
        }

        return new ModelConfigurationDto(c.Key, ApiEnum.Format(c.Status), list.FirstOrDefault(v => v.Id == c.CurrentVersionId)?.VersionNumber, dtos);
    }

    private static AgentProfileDto ToDto(AgentProfile c, IEnumerable<AgentProfileVersion> versions)
    {
        var list = versions.OrderBy(v => v.VersionNumber).ToList();
        return new AgentProfileDto(c.Key, ApiEnum.Format(c.Status), list.FirstOrDefault(v => v.Id == c.CurrentVersionId)?.VersionNumber,
            [.. list.Select(v => new AgentProfileVersionDto(v.VersionNumber, Document(v.Content), Convert.ToHexStringLower(v.ContentHash), v.CreatedByUserId, v.CreatedUtc))]);
    }
}
