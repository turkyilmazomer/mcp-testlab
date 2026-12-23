using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Infrastructure.Tests;

namespace McpSentinel.Api.Tests;

/// <summary>
/// The OpenAPI document is the contract the TypeScript client is generated from (ARCHITECTURE §15). The committed
/// snapshot must equal what the Api serves; regenerate with <c>SENTINEL_UPDATE_OPENAPI=1</c> (scripts/update-api-client.sh).
/// </summary>
public sealed class OpenApiTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    private static readonly string SnapshotPath = Path.Combine(RepoRoot(), "packages", "api-client", "openapi.json");

    [Fact]
    public async Task The_committed_snapshot_equals_the_served_document()
    {
        var served = await DocumentAsync();
        var text = served.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        if (Environment.GetEnvironmentVariable("SENTINEL_UPDATE_OPENAPI") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SnapshotPath)!);
            await File.WriteAllTextAsync(SnapshotPath, text, Ct);
        }

        Assert.True(File.Exists(SnapshotPath), $"Missing {SnapshotPath}: run scripts/update-api-client.sh.");
        Assert.True(JsonNode.DeepEquals(served, JsonNode.Parse(await File.ReadAllTextAsync(SnapshotPath, Ct))),
            "The Api's OpenAPI document changed: run scripts/update-api-client.sh and commit the snapshot and the generated client.");
    }

    [Fact]
    public async Task Every_api_operation_documents_its_success_and_problem_responses()
    {
        var document = await DocumentAsync();
        var failures = new List<string>();
        foreach (var (path, item) in document["paths"]!.AsObject())
        {
            if (!path.StartsWith("/api/", StringComparison.Ordinal)) continue;
            foreach (var (method, operation) in item!.AsObject())
            {
                if (method == "parameters") continue;
                var declared = (operation!["parameters"]?.AsArray() ?? []).Where(p => p!["in"]!.GetValue<string>() == "path").Select(p => p!["name"]!.GetValue<string>()).ToHashSet();
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(path, @"\{([^}]+)\}"))
                    if (!declared.Contains(m.Groups[1].Value)) failures.Add($"{method} {path}: path parameter {m.Groups[1].Value} not declared");
                var responses = operation["responses"]!.AsObject();
                var success = responses.Where(r => r.Key.StartsWith('2')).ToList();
                if (success.Count == 0) failures.Add($"{method} {path}: no 2xx response");
                foreach (var (status, response) in success)
                    if (status != "204" && response!["content"]?["application/json"]?["schema"] is null)
                        failures.Add($"{method} {path}: {status} has no JSON schema");
                foreach (var problem in new[] { "400", "401", "403", "404" })
                    if (responses[problem]?["content"]?["application/problem+json"] is null)
                        failures.Add($"{method} {path}: no problem response {problem}");
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
        Assert.NotNull(document["components"]!["securitySchemes"]!["bearer"]);
        Assert.NotNull(document["components"]!["securitySchemes"]!["session"]);
    }

    [Fact]
    public async Task The_document_needs_authentication()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Host.Browser().GetAsync("/openapi/v1.json", Ct)).StatusCode);
        await DocumentAsync();
    }

    private async Task<JsonNode> DocumentAsync()
    {
        var response = await Host.WithBearer(Idp.AccessToken(new IdpUser("reader", "Reader"))).GetAsync("/openapi/v1.json", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "Directory.Packages.props"))) dir = Path.GetDirectoryName(dir) ?? throw new InvalidOperationException("Repository root not found.");
        return dir;
    }
}
