using System.Text.Json;
using System.Text.RegularExpressions;

namespace McpSentinel.Architecture.Tests;

/// <summary>
/// People with an internal NuGet mirror order the packages listed in docs/tr/CLI-BAGIMLILIKLAR.md: a package missing
/// there is a build that fails on their machine.
/// </summary>
public sealed class CliDependencyListTests
{
    [Fact]
    public void The_documented_package_list_is_what_the_cli_restores()
    {
        var root = ProjectDependencyRules.RepoRoot();
        using var assets = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "src", "hosts", "McpSentinel.Cli", "obj", "project.assets.json")));
        var restored = assets.RootElement.GetProperty("targets").EnumerateObject()
            .SelectMany(target => target.Value.EnumerateObject())
            .Where(library => library.Value.GetProperty("type").GetString() == "package")
            .Select(library => library.Name).ToHashSet(StringComparer.Ordinal);

        var documented = Regex.Matches(File.ReadAllText(Path.Combine(root, "docs", "tr", "CLI-BAGIMLILIKLAR.md")), @"^\| ([\w.]+) \| (\d[\w.-]*) \|", RegexOptions.Multiline)
            .Select(row => $"{row.Groups[1].Value}/{row.Groups[2].Value}").ToHashSet(StringComparer.Ordinal);

        Assert.Equal(restored.Order(StringComparer.Ordinal), documented.Order(StringComparer.Ordinal));
    }
}
