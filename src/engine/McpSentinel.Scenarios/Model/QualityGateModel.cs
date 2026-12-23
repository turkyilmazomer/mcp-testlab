namespace McpSentinel.Scenarios.Model;

// Typed view of a validated `kind: QualityGatePolicy` document (docs/EVALUATION-SPEC.md §13).

public sealed record QualityGatePolicyDocument
{
    public required string ApiVersion { get; init; }
    public required string Kind { get; init; }
    public required QualityGateMetadata Metadata { get; init; }
    public required QualityGateSpec Spec { get; init; }
}

public sealed record QualityGateMetadata
{
    public required string Key { get; init; }
    public string? Title { get; init; }
    public int? Version { get; init; }
}

public sealed record QualityGateSpec
{
    public required IReadOnlyList<GateRuleSpec> Rules { get; init; }
}

public sealed record GateRuleSpec
{
    public string? Id { get; init; }
    public required string Metric { get; init; }
    public required string Op { get; init; }
    public required double Value { get; init; }
    public string Scope { get; init; } = "overall";
    public string? Severity { get; init; }
    public string? Tag { get; init; }
    public bool SignificantOnly { get; init; }
    public IReadOnlyList<string> Acknowledged { get; init; } = [];
    public string? Description { get; init; }
}
