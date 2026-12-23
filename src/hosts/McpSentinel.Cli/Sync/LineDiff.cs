namespace McpSentinel.Cli.Sync;

/// <summary>A small unified line diff (longest common subsequence) for showing sync conflicts in a terminal.</summary>
internal static class LineDiff
{
    private const int MaxLines = 3000;

    /// <summary>Changed lines with <paramref name="context"/> lines around them; hunks separated by <c>@@</c>. Empty when equal.</summary>
    public static IReadOnlyList<string> Unified(string before, string after, int context = 2, int maxOutput = 80)
    {
        var a = Lines(before);
        var b = Lines(after);
        if (a.Length > MaxLines || b.Length > MaxLines) return ["  (too large to show; compare the files)"];

        // lcs[i, j] = length of the LCS of a[i..] and b[j..].
        var lcs = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
            for (var j = b.Length - 1; j >= 0; j--)
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

        var script = new List<(char Op, string Line)>();
        int x = 0, y = 0;
        while (x < a.Length || y < b.Length)
        {
            if (x < a.Length && y < b.Length && a[x] == b[y]) { script.Add((' ', a[x])); x++; y++; }
            else if (y < b.Length && (x == a.Length || lcs[x, y + 1] >= lcs[x + 1, y])) { script.Add(('+', b[y])); y++; }
            else { script.Add(('-', a[x])); x++; }
        }

        var keep = new bool[script.Count];
        for (var i = 0; i < script.Count; i++)
        {
            if (script[i].Op == ' ') continue;
            for (var k = Math.Max(0, i - context); k <= Math.Min(script.Count - 1, i + context); k++) keep[k] = true;
        }

        var output = new List<string>();
        var gap = false;
        for (var i = 0; i < script.Count; i++)
        {
            if (!keep[i]) { gap = output.Count > 0; continue; }
            if (gap) { output.Add("  @@"); gap = false; }
            output.Add($"  {script[i].Op} {script[i].Line}");
            if (output.Count >= maxOutput)
            {
                output.Add($"  … ({script.Count(s => s.Op != ' ')} changed line(s) in all)");
                break;
            }
        }

        return output;
    }

    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
}
