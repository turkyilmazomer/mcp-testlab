namespace McpSentinel.Scenarios.Model;

// Typed view of a validated `kind: CatalogOverride` document (docs/SCENARIO-FORMAT.md §12.4).

public sealed record CatalogOverrideDocument
{
    public required string ApiVersion { get; init; }
    public required string Kind { get; init; }
    public required CatalogOverrideMetadata Metadata { get; init; }
    public required CatalogOverrideSpec Spec { get; init; }
}

public sealed record CatalogOverrideMetadata
{
    public required string Key { get; init; }
    public string? Title { get; init; }
}

public sealed record CatalogOverrideSpec
{
    public required string Server { get; init; }

    /// <summary>Tool name → what replaces parts of its definition.</summary>
    public required IReadOnlyDictionary<string, ToolOverrideSpec> Tools { get; init; }
}

public sealed record ToolOverrideSpec
{
    public required string Description { get; init; }
}

/// <summary>An override that passed validation, with the hash of its content.</summary>
public sealed record LoadedCatalogOverride(CatalogOverrideDocument Document, string ContentHash, string Source);
