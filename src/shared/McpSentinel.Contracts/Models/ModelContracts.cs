using System.Text.Json.Nodes;

namespace McpSentinel.Contracts.Models;

// Provider type openai | anthropic | gemini | ollama | openai-compatible; network location on-prem | external.

/// <summary><paramref name="CredentialSecretName"/> names a stored secret; the value is never part of a request.</summary>
public sealed record CreateProviderRequest(string Key, string Type, string? BaseUrl, string? CredentialSecretName, string NetworkLocation, string MaxDataClassification);

public sealed record UpdateProviderRequest(string? BaseUrl, string? CredentialSecretName, string NetworkLocation, string MaxDataClassification, bool Enabled);

public sealed record ProviderDto(string Key, string Type, string? BaseUrl, string? CredentialSecretName, string NetworkLocation, string MaxDataClassification, bool Enabled);

public sealed record AllowModelRequest(string ModelId, JsonObject? CapabilityOverrides, JsonObject? Pricing);

public sealed record UpdateAllowedModelRequest(bool Enabled, JsonObject? CapabilityOverrides, JsonObject? Pricing);

public sealed record AllowedModelDto(Guid Id, string ProviderKey, string ModelId, bool Enabled, string NetworkLocation, string MaxDataClassification,
    JsonObject VerifiedCapabilities, DateTime? CapabilitiesVerifiedUtc, JsonObject CapabilityOverrides, JsonObject Pricing);

/// <summary><paramref name="Parameters"/> as in <c>sentinel.yaml</c> models[].parameters (temperature, seed, maxTokens, reasoning).</summary>
public sealed record CreateModelConfigurationRequest(string Key, Guid AllowedModelId, JsonObject? Parameters);

public sealed record ModelConfigurationVersionRequest(Guid AllowedModelId, JsonObject? Parameters);

public sealed record ModelConfigurationDto(string Key, string Status, int? CurrentVersion, IReadOnlyList<ModelConfigurationVersionDto> Versions);

public sealed record ModelConfigurationVersionDto(int Version, Guid AllowedModelId, string ProviderKey, string ModelId, JsonObject Parameters, string ContentHash,
    Guid CreatedByUserId, DateTime CreatedUtc);

/// <summary><paramref name="Profile"/> as in <c>sentinel.yaml</c> agentProfiles[] without the key (systemPrompt, toolChoice, parallelToolCalls, limits).</summary>
public sealed record CreateAgentProfileRequest(string Key, JsonObject Profile);

public sealed record AgentProfileVersionRequest(JsonObject Profile);

public sealed record AgentProfileDto(string Key, string Status, int? CurrentVersion, IReadOnlyList<AgentProfileVersionDto> Versions);

public sealed record AgentProfileVersionDto(int Version, JsonObject Profile, string ContentHash, Guid CreatedByUserId, DateTime CreatedUtc);
