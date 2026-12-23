using System.Security.Cryptography;
using System.Text;
using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Models;

public enum ProviderType { OpenAi, Anthropic, Gemini, Ollama, OpenAiCompatible }

public enum NetworkLocation { OnPrem, External }

/// <summary>An LLM provider an administrator permits, with the most sensitive data it may receive (SECURITY §7).</summary>
public sealed partial class ModelProvider : Entity
{
    private ModelProvider() { }

    public string Key { get; private set; } = "";
    public ProviderType Type { get; private set; }
    public string? BaseUrl { get; private set; }
    public string? CredentialSecretName { get; private set; }
    public NetworkLocation NetworkLocation { get; private set; }
    public DataClassification MaxDataClassification { get; private set; }
    public string RateLimits { get; private set; } = """{"$v":1}""";
    public bool Enabled { get; private set; }

    /// <summary>
    /// When an administrator deleted the provider. A deleted provider is gone from every list and its key can be used
    /// again, but the row stays: executions and model configuration versions that used it keep naming it.
    /// </summary>
    public DateTime? DeletedUtc { get; private set; }

    public static ModelProvider Create(string key, ProviderType type, string? baseUrl, string? credentialSecretName, NetworkLocation location, DataClassification maxClassification)
    {
        var provider = new ModelProvider { Key = Guard.Key(key, "Provider key"), Type = type, Enabled = true };
        provider.Update(baseUrl, credentialSecretName, location, maxClassification);
        return provider;
    }

    /// <summary>
    /// Connection and policy settings. The credential is a secret <em>name</em> in the secret store, never a value
    /// (SECURITY §6); the value is written to the store separately and cannot be read back.
    /// </summary>
    public void Update(string? baseUrl, string? credentialSecretName, NetworkLocation location, DataClassification maxClassification)
    {
        if (Type == ProviderType.OpenAiCompatible && string.IsNullOrWhiteSpace(baseUrl))
            throw new DomainException("base-url-required", "An OpenAI-compatible provider needs a base URL.");
        if (!string.IsNullOrWhiteSpace(baseUrl)
            && (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) || uri.UserInfo.Length > 0))
            throw new DomainException("invalid-base-url", "The base URL must be an absolute http(s) URL without credentials.");
        if (credentialSecretName is not null && !SecretName().IsMatch(credentialSecretName))
            throw new DomainException("invalid-secret-name", "The credential is the name of a stored secret (letters, digits, '_'), not a value.");
        if (location == NetworkLocation.External && maxClassification == DataClassification.Restricted)
            throw new DomainException("classification", "External providers may not receive restricted data.");
        BaseUrl = string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl;
        CredentialSecretName = credentialSecretName;
        NetworkLocation = location;
        MaxDataClassification = maxClassification;
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9_]{1,128}$")]
    private static partial System.Text.RegularExpressions.Regex SecretName();

    /// <summary>
    /// The host the provider credential is bound to (SECURITY §6): the base URL's host, or the provider's public API host
    /// (the same defaults as the engine's adapters). A change invalidates the credential binding.
    /// </summary>
    public string EndpointHost
    {
        get
        {
            var url = BaseUrl ?? Type switch
            {
                ProviderType.OpenAi => "https://api.openai.com/v1",
                ProviderType.Anthropic => "https://api.anthropic.com",
                ProviderType.Gemini => "https://generativelanguage.googleapis.com/v1beta",
                ProviderType.Ollama => "http://127.0.0.1:11434",
                _ => throw new InvalidOperationException("An OpenAI-compatible provider always has a base URL."),
            };
            var uri = new Uri(url);
            return uri.IsDefaultPort ? uri.IdnHost.ToLowerInvariant() : $"{uri.IdnHost.ToLowerInvariant()}:{uri.Port}";
        }
    }

    /// <summary>The policy rule: a provider may serve a request only up to its maximum classification.</summary>
    public bool MayReceive(DataClassification classification) => Enabled && classification <= MaxDataClassification;

    public void Disable() => Enabled = false;

    public void Enable()
    {
        if (DeletedUtc is not null) throw new DomainException("provider-deleted", "A deleted provider cannot be enabled again; add it again instead.");
        Enabled = true;
    }

    /// <summary>Deleted and disabled: nothing can use it any more (<see cref="MayReceive"/>).</summary>
    public void Delete(DateTime nowUtc)
    {
        Enabled = false;
        DeletedUtc ??= Guard.Utc(nowUtc);
    }
}

/// <summary>A model a provider is allowed to serve, with its verified capabilities (capability probe, M2.4).</summary>
public sealed class AllowedModel : Entity
{
    private AllowedModel() { }

    public Guid ProviderId { get; private set; }
    public string ModelId { get; private set; } = "";
    public string VerifiedCapabilities { get; private set; } = """{"$v":1}""";
    public DateTime? CapabilitiesVerifiedUtc { get; private set; }
    public string? ResolvedModelIdentity { get; private set; }
    public string CapabilityOverrides { get; private set; } = """{"$v":1}""";
    public string Pricing { get; private set; } = """{"$v":1}""";
    public bool Enabled { get; private set; }

    /// <summary>As <see cref="ModelProvider.DeletedUtc"/>: gone from every list, kept for the history that used it.</summary>
    public DateTime? DeletedUtc { get; private set; }

    public static AllowedModel Allow(Guid providerId, string modelId) => new()
    {
        ProviderId = providerId, ModelId = Guard.Text(modelId, "Model id", 200), Enabled = true,
    };

    public void Disable() => Enabled = false;

    public void Enable()
    {
        if (DeletedUtc is not null) throw new DomainException("model-deleted", "A deleted model cannot be enabled again; allow it again instead.");
        Enabled = true;
    }

    public void Delete(DateTime nowUtc)
    {
        Enabled = false;
        DeletedUtc ??= Guard.Utc(nowUtc);
    }

    /// <summary>Manual capability overrides and the price table (admin-set; audited from M3.5).</summary>
    public void Configure(string capabilityOverrides, string pricing)
    {
        CapabilityOverrides = Guard.JsonDocument(capabilityOverrides, "Capability overrides");
        Pricing = Guard.JsonDocument(pricing, "Pricing");
    }

    public void RecordProbe(string capabilitiesJson, string? identity, DateTime nowUtc)
    {
        VerifiedCapabilities = Guard.JsonDocument(capabilitiesJson, "Verified capabilities");
        ResolvedModelIdentity = identity;
        CapabilitiesVerifiedUtc = Guard.Utc(nowUtc);
    }
}

/// <summary>
/// The versioned-configuration pattern (DATABASE-DESIGN §7): a mutable header with a pointer to the current version and
/// immutable versions that executions reference. Used for model configurations, agent profiles and judge rubrics.
/// </summary>
public abstract class VersionedConfiguration<TVersion> : Entity where TVersion : ConfigurationVersion
{
    public Guid? ProjectId { get; protected set; }
    public string Key { get; protected set; } = "";
    public Guid? CurrentVersionId { get; protected set; }
    public ConfigurationStatus Status { get; protected set; }

    /// <summary>
    /// Points the header at a version. Keys are generated when an entity is added to the persistence context, so the
    /// version must be added first; an unkeyed version is a programming error.
    /// </summary>
    public void MakeCurrent(TVersion version)
    {
        if (version.Id == Guid.Empty) throw new InvalidOperationException("Add the version to the store before making it current.");
        if (OwnerOf(version) != Id) throw new InvalidOperationException("The version belongs to another configuration.");
        CurrentVersionId = version.Id;
    }

    protected abstract Guid OwnerOf(TVersion version);

    protected void RequireKey()
    {
        if (Id == Guid.Empty) throw new InvalidOperationException("Add the configuration to the store before adding versions.");
    }

    public void Archive() => Status = ConfigurationStatus.Archived;
}

public abstract class ConfigurationVersion : Entity
{
    public int VersionNumber { get; protected set; }

    /// <summary>JSON document; immutable once written (trigger-enforced).</summary>
    public string Content { get; protected set; } = """{"$v":1}""";

    public byte[] ContentHash { get; protected set; } = [];
    public Guid CreatedByUserId { get; protected set; }
    public DateTime CreatedUtc { get; protected set; }

    protected static byte[] Hash(string content) => SHA256.HashData(Encoding.UTF8.GetBytes(content));
}

public sealed class ModelConfiguration : VersionedConfiguration<ModelConfigurationVersion>
{
    private ModelConfiguration() { }

    public static ModelConfiguration Create(Guid projectId, string key) => new()
    {
        ProjectId = projectId, Key = Guard.Key(key, "Model configuration key"), Status = ConfigurationStatus.Active,
    };

    protected override Guid OwnerOf(ModelConfigurationVersion version) => version.ModelConfigurationId;

    public ModelConfigurationVersion AddVersion(int versionNumber, Guid allowedModelId, string parameters, Guid userId, DateTime nowUtc)
    {
        RequireKey();
        var version = ModelConfigurationVersion.Create(Id, versionNumber, allowedModelId, parameters, userId, nowUtc);
        return version;
    }
}

public sealed class ModelConfigurationVersion : ConfigurationVersion
{
    private ModelConfigurationVersion() { }

    public Guid ModelConfigurationId { get; private set; }
    public Guid AllowedModelId { get; private set; }

    internal static ModelConfigurationVersion Create(Guid configurationId, int number, Guid allowedModelId, string parameters, Guid userId, DateTime nowUtc)
    {
        if (number < 1) throw new DomainException("invalid-version", "Versions start at 1.");
        var content = Guard.JsonDocument(parameters, "Model parameters");
        return new ModelConfigurationVersion
        {
            ModelConfigurationId = configurationId, VersionNumber = number, AllowedModelId = allowedModelId, Content = content,
            ContentHash = Hash(content), CreatedByUserId = userId, CreatedUtc = Guard.Utc(nowUtc),
        };
    }
}

public sealed class AgentProfile : VersionedConfiguration<AgentProfileVersion>
{
    private AgentProfile() { }

    public static AgentProfile Create(Guid projectId, string key) => new()
    {
        ProjectId = projectId, Key = Guard.Key(key, "Agent profile key"), Status = ConfigurationStatus.Active,
    };

    protected override Guid OwnerOf(AgentProfileVersion version) => version.AgentProfileId;

    public AgentProfileVersion AddVersion(int versionNumber, string content, Guid userId, DateTime nowUtc)
    {
        RequireKey();
        var version = AgentProfileVersion.Create(Id, versionNumber, content, userId, nowUtc);
        return version;
    }
}

public sealed class AgentProfileVersion : ConfigurationVersion
{
    private AgentProfileVersion() { }

    public Guid AgentProfileId { get; private set; }

    internal static AgentProfileVersion Create(Guid profileId, int number, string content, Guid userId, DateTime nowUtc)
    {
        if (number < 1) throw new DomainException("invalid-version", "Versions start at 1.");
        var json = Guard.JsonDocument(content, "Agent profile");
        return new AgentProfileVersion { AgentProfileId = profileId, VersionNumber = number, Content = json, ContentHash = Hash(json), CreatedByUserId = userId, CreatedUtc = Guard.Utc(nowUtc) };
    }
}

/// <summary>Judge rubrics: global (ProjectId null) or per project (EVALUATION-SPEC §8).</summary>
public sealed class JudgeRubric : VersionedConfiguration<JudgeRubricVersion>
{
    private JudgeRubric() { }

    public static JudgeRubric Create(Guid? projectId, string key) => new()
    {
        ProjectId = projectId, Key = Guard.Key(key, "Rubric key"), Status = ConfigurationStatus.Active,
    };

    protected override Guid OwnerOf(JudgeRubricVersion version) => version.JudgeRubricId;

    public JudgeRubricVersion AddVersion(int versionNumber, string content, Guid userId, DateTime nowUtc)
    {
        RequireKey();
        var version = JudgeRubricVersion.Create(Id, versionNumber, content, userId, nowUtc);
        return version;
    }
}

public sealed class JudgeRubricVersion : ConfigurationVersion
{
    private JudgeRubricVersion() { }

    public Guid JudgeRubricId { get; private set; }

    internal static JudgeRubricVersion Create(Guid rubricId, int number, string content, Guid userId, DateTime nowUtc)
    {
        if (number < 1) throw new DomainException("invalid-version", "Versions start at 1.");
        var json = Guard.JsonDocument(content, "Judge rubric");
        return new JudgeRubricVersion { JudgeRubricId = rubricId, VersionNumber = number, Content = json, ContentHash = Hash(json), CreatedByUserId = userId, CreatedUtc = Guard.Utc(nowUtc) };
    }
}
