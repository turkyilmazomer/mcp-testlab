using System.Xml.Linq;

namespace McpSentinel.Architecture.Tests;

/// <summary>
/// Enforces the dependency rules of docs/ARCHITECTURE.md §5.1 (engine, platform, hosts) at the project-reference level.
/// Type-level rules (ArchUnitNET) are added as the engine projects gain types.
/// </summary>
public sealed class ProjectDependencyRules
{
    // Allowed project references per engine/host project. Anything not listed is a violation.
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["McpSentinel.Scenarios"] = [],
        ["McpSentinel.Evaluation"] = ["McpSentinel.Scenarios"],
        ["McpSentinel.Protocol"] = [],
        ["McpSentinel.Providers"] = [],
        ["McpSentinel.Orchestration"] = ["McpSentinel.Scenarios", "McpSentinel.Evaluation", "McpSentinel.Protocol", "McpSentinel.Providers"],
        ["McpSentinel.Cli"] = ["McpSentinel.Orchestration", "McpSentinel.Contracts"],
        ["McpSentinel.Worker"] = ["McpSentinel.Orchestration", "McpSentinel.Contracts"],
        // Platform (M3). ADR-004: the platform never references Protocol, Providers or Orchestration — it does not
        // execute anything against MCP servers or models; workers do.
        ["McpSentinel.Domain"] = [],
        ["McpSentinel.Contracts"] = [],
        ["McpSentinel.Application"] = ["McpSentinel.Domain", "McpSentinel.Contracts", "McpSentinel.Evaluation", "McpSentinel.Scenarios"],
        ["McpSentinel.Infrastructure"] = ["McpSentinel.Domain", "McpSentinel.Application"],
        ["McpSentinel.Api"] = ["McpSentinel.Application", "McpSentinel.Infrastructure", "McpSentinel.Contracts"],
    };

    // Packages that perform I/O against systems under test. The pure Evaluation library must never reference them.
    private static readonly Dictionary<string, string[]> ForbiddenPackages = new()
    {
        ["McpSentinel.Evaluation"] = ["ModelContextProtocol", "ModelContextProtocol.Core", "ModelContextProtocol.AspNetCore"],
        ["McpSentinel.Scenarios"] = ["ModelContextProtocol", "ModelContextProtocol.Core", "ModelContextProtocol.AspNetCore"],
        ["McpSentinel.Providers"] = ["ModelContextProtocol", "ModelContextProtocol.Core", "ModelContextProtocol.AspNetCore"],
        // Domain is persistence- and framework-free: EF mappings live in Infrastructure (ARCHITECTURE §5.1).
        ["McpSentinel.Domain"] = ["Microsoft.EntityFrameworkCore", "Microsoft.EntityFrameworkCore.SqlServer", "Microsoft.AspNetCore.App", "ModelContextProtocol", "ModelContextProtocol.Core"],
        ["McpSentinel.Infrastructure"] = ["ModelContextProtocol", "ModelContextProtocol.Core", "ModelContextProtocol.AspNetCore"],
        // Application has no HTTP and no SQL (ARCHITECTURE §5.3): persistence is behind ports.
        ["McpSentinel.Application"] = ["Microsoft.EntityFrameworkCore", "Microsoft.EntityFrameworkCore.SqlServer", "Microsoft.Data.SqlClient", "ModelContextProtocol", "ModelContextProtocol.Core"],
        ["McpSentinel.Contracts"] = ["Microsoft.EntityFrameworkCore", "ModelContextProtocol", "ModelContextProtocol.Core"],
        ["McpSentinel.Api"] = ["ModelContextProtocol", "ModelContextProtocol.Core", "ModelContextProtocol.AspNetCore"],
    };

    public static TheoryData<string> Projects() => [.. Allowed.Keys];

    [Theory]
    [MemberData(nameof(Projects))]
    public void Project_references_follow_the_architecture(string project)
    {
        var actual = ProjectReferences(project);
        var unexpected = actual.Except(Allowed[project]).ToList();
        Assert.True(unexpected.Count == 0, $"{project} must not reference: {string.Join(", ", unexpected)}");
    }

    [Theory]
    [MemberData(nameof(Projects))]
    public void Projects_do_not_use_forbidden_packages(string project)
    {
        if (!ForbiddenPackages.TryGetValue(project, out var forbidden)) return;
        var used = PackageReferences(project).Intersect(forbidden, StringComparer.OrdinalIgnoreCase).ToList();
        Assert.True(used.Count == 0, $"{project} must not use: {string.Join(", ", used)}");
    }

    [Fact]
    public void Every_project_is_covered_by_a_rule()
    {
        var projects = new[] { "engine", "platform", "hosts", "shared" }
            .Select(d => Path.Combine(RepoRoot(), "src", d)).Where(Directory.Exists)
            .SelectMany(Directory.GetDirectories).Select(Path.GetFileName);
        Assert.All(projects, p => Assert.True(Allowed.ContainsKey(p!), $"No dependency rule for {p}"));
    }

    [Fact]
    public void The_domain_references_no_project_package_or_framework()
    {
        // Domain references nothing at all — this also catches a FrameworkReference to ASP.NET Core.
        var doc = Load("McpSentinel.Domain");
        Assert.Empty(doc.Descendants("ProjectReference"));
        Assert.Empty(doc.Descendants("PackageReference"));
        Assert.Empty(doc.Descendants("FrameworkReference"));
    }

    [Theory]
    [InlineData("McpSentinel.Application")]
    [InlineData("McpSentinel.Contracts")]
    [InlineData("McpSentinel.Infrastructure")]
    public void Only_the_api_is_a_web_project(string project)
    {
        // ARCHITECTURE §5.3: HTTP belongs to the Api; use cases and persistence stay host-agnostic.
        var doc = Load(project);
        Assert.Equal("Microsoft.NET.Sdk", doc.Root!.Attribute("Sdk")?.Value);
        Assert.Empty(doc.Descendants("FrameworkReference"));
    }

    private static IEnumerable<string> ProjectReferences(string project) =>
        Load(project).Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value.Replace('\\', '/')));

    private static IEnumerable<string> PackageReferences(string project) =>
        Load(project).Descendants("PackageReference").Select(e => e.Attribute("Include")!.Value);

    private static XDocument Load(string project)
    {
        var path = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src"), project + ".csproj", SearchOption.AllDirectories).Single();
        return XDocument.Load(path);
    }

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Directory.Packages.props"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
