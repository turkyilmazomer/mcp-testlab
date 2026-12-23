namespace McpSentinel.Scenarios.Diagnostics;

public enum IssueSeverity
{
    Error,
    Warning,
}

/// <summary>A single finding of the scenario/project loader or validator.</summary>
/// <param name="Code">Stable identifier, e.g. <c>YAML-ALIAS-LIMIT</c>, <c>SCHEMA</c>, <c>SCN003</c>.</param>
/// <param name="Path">JSON Pointer into the document (empty for document-level issues).</param>
/// <param name="Line">1-based source line when known.</param>
/// <param name="Column">1-based source column when known.</param>
public sealed record ValidationIssue(string Code, IssueSeverity Severity, string Message, string Path = "", int? Line = null, int? Column = null)
{
    public override string ToString()
    {
        var where = Line is { } l ? $"({l},{Column ?? 1}) " : "";
        var path = Path.Length > 0 ? $" at {Path}" : "";
        return $"{where}{Severity.ToString().ToLowerInvariant()} {Code}: {Message}{path}";
    }
}

/// <summary>Source positions of JSON Pointers, recorded while converting YAML so later errors can cite lines.</summary>
public sealed class SourceMap
{
    private readonly Dictionary<string, (int Line, int Column)> _positions = new(StringComparer.Ordinal);

    public void Record(string pointer, int line, int column) => _positions.TryAdd(pointer, (line, column));

    /// <summary>Position of the pointer, or of its nearest recorded ancestor.</summary>
    public (int Line, int Column)? Find(string pointer)
    {
        var p = pointer;
        while (true)
        {
            if (_positions.TryGetValue(p, out var pos)) return pos;
            if (p.Length == 0) return null;
            var slash = p.LastIndexOf('/');
            p = slash <= 0 ? "" : p[..slash];
        }
    }

    public ValidationIssue Locate(ValidationIssue issue) =>
        issue.Line is not null || Find(issue.Path) is not { } pos ? issue : issue with { Line = pos.Line, Column = pos.Column };
}
