using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Workspace;

/// <summary>A project owned by a team: the unit of permission, data classification and configuration.</summary>
public sealed class Project : VersionedAggregate
{
    private readonly List<ProjectEnvironment> _environments = [];

    private Project() { }

    public string Key { get; private set; } = "";
    public string Name { get; private set; } = "";
    public Guid TeamId { get; private set; }
    public DataClassification DataClassification { get; private set; }

    /// <summary>JSON: four-eyes, confirmation policy, default trials, budgets (DATABASE-DESIGN §5.2).</summary>
    public string Settings { get; private set; } = """{"$v":1}""";

    public ConfigurationStatus Status { get; private set; }
    public IReadOnlyList<ProjectEnvironment> Environments => _environments;

    public static Project Create(string key, string name, Guid teamId, DataClassification classification) => new()
    {
        Key = Guard.Key(key, "Project key"), Name = Guard.Text(name, "Project name", 200), TeamId = teamId,
        DataClassification = classification, Status = ConfigurationStatus.Active,
    };

    public void Rename(string name) => Name = Guard.Text(name, "Project name", 200);

    /// <summary>Hands the project to another team (e.g. before that team is deleted); project role assignments stay.</summary>
    public void MoveToTeam(Guid teamId) => TeamId = teamId;

    public void Classify(DataClassification classification) => DataClassification = classification;

    public void ReplaceSettings(string json) => Settings = Guard.JsonDocument(json, "Project settings");

    public ProjectEnvironment AddEnvironment(string key, bool isProductionLike)
    {
        Guard.Key(key, "Environment key");
        if (_environments.Any(e => e.Key == key)) throw new DomainException("duplicate-environment", $"Environment '{key}' already exists.");
        var environment = new ProjectEnvironment(Id, key, isProductionLike);
        _environments.Add(environment);
        return environment;
    }

    public void Archive() => Status = ConfigurationStatus.Archived;

    /// <summary>
    /// When the project was deleted. It is
    /// gone from every list and route and its key is free; the rows stay, because runs, audit events and the hash chain
    /// refer to it by id.
    /// </summary>
    public DateTime? DeletedUtc { get; private set; }

    public void Delete(DateTime nowUtc)
    {
        Archive();
        DeletedUtc ??= Guard.Utc(nowUtc);
    }

    /// <summary>An archived project is read-only.</summary>
    public void EnsureActive()
    {
        if (Status != ConfigurationStatus.Active) throw new DomainException("project-archived", $"Project '{Key}' is archived and read-only.");
    }
}

public sealed class ProjectEnvironment : Entity
{
    private ProjectEnvironment() { }

    internal ProjectEnvironment(Guid projectId, string key, bool isProductionLike)
    {
        ProjectId = projectId;
        Key = key;
        IsProductionLike = isProductionLike;
    }

    public Guid ProjectId { get; private set; }
    public string Key { get; private set; } = "";

    /// <summary>Production-like environments only allow read-only tools unless a policy says otherwise (SECURITY §8).</summary>
    public bool IsProductionLike { get; private set; }
}
