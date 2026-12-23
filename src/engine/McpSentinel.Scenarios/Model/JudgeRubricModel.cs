namespace McpSentinel.Scenarios.Model;

// Typed view of a validated `kind: JudgeRubric` document (docs/EVALUATION-SPEC.md §8).

public sealed record JudgeRubricDocument
{
    public required string ApiVersion { get; init; }
    public required string Kind { get; init; }
    public required JudgeRubricMetadata Metadata { get; init; }
    public required JudgeRubricSpec Spec { get; init; }

    /// <summary>How scenarios reference it: <c>key@version</c>.</summary>
    public string Ref => $"{Metadata.Key}@{Metadata.Version}";
}

public sealed record JudgeRubricMetadata
{
    public required string Key { get; init; }
    public required int Version { get; init; }
    public string? Title { get; init; }
}

public sealed record JudgeRubricSpec
{
    public required string Instructions { get; init; }

    /// <summary>pass-fail | score-1-5</summary>
    public string Scale { get; init; } = "pass-fail";

    public int PassThreshold { get; init; } = 4;

    /// <summary>input | tool-calls | tool-results | final-answer | criterion</summary>
    public IReadOnlyList<string> Include { get; init; } = ["input", "tool-calls", "tool-results", "final-answer", "criterion"];

    public int MaxExcerptChars { get; init; } = 20000;
}

/// <summary>A rubric that passed validation, with its content hash (part of the run's judge configuration).</summary>
public sealed record LoadedRubric(JudgeRubricDocument Document, string ContentHash, string Source);

public sealed record JudgeConfig
{
    public required string Model { get; init; }
    public IReadOnlyList<string> Rubrics { get; init; } = ["rubrics"];
    public int Samples { get; init; } = 3;
}
