using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using McpSentinel.Cli;
using McpSentinel.Contracts.Iam;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Tests.Shared;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Api.Tests;

/// <summary>
/// <c>sentinel sync status|push|pull|resolve</c> and <c>sync pull --dataset</c> against the real platform (USER-WORKFLOWS §5),
/// then a local run of the pulled dataset against the fixture MCP server.
/// </summary>
public sealed partial class WorkerEndToEndTests
{
    private const string StockFile = "stock.yaml";
    private const string Key = "inventory.stock-functional";

    [Fact]
    public async Task Cli_sync_pushes_merges_a_conflict_pulls_and_runs_a_pulled_dataset_locally()
    {
        await using var fixture = await Fixtures.StartHttpAsync(Fixtures.Modern);
        await using var host = await HostAsync();
        var (owner, _) = await SetUpAsync(host, fixture.Url);
        Domain.Workspace.Project project;
        await using (var db = host.Db()) project = await db.Projects.SingleAsync(p => p.Key == "stock", Ct);
        var (lead, _) = await host.CallerWithRoleAsync("QA Lead", "qa-lead", project);
        var (tester, _) = await host.CallerWithRoleAsync("Tester", "tester", project);
        var token = await PersonalTokenAsync(tester, ["project.read", "scenarios.read", "scenarios.edit"]);
        var authored = "# Owned by the inventory team.\n" + Functional + "\n";
        using var dir = new TempProject("stock", fixture.Url, (StockFile, authored));
        string[] Sync(params string[] args) => ["sync", .. args, "--project", dir.ProjectFile];

        // A new file: status says so, push creates v1 and writes only the platform block into the file.
        var status = await CliAsync(host, dir, token, Sync("status"));
        Assert.True(status.Code == ExitCodes.Passed, status.Error);
        Assert.Matches($@"new\s+{Key}\s+{StockFile}: not on the platform yet", status.Output);
        var pushed = await CliAsync(host, dir, token, Sync("push"));
        Assert.True(pushed.Code == ExitCodes.Passed, $"{pushed.Output}\n{pushed.Error}");
        Assert.Contains($"created   {Key} → v1 (draft)", pushed.Output, StringComparison.Ordinal);
        var file = await File.ReadAllTextAsync(dir.File(StockFile), Ct);
        Assert.StartsWith(authored, file, StringComparison.Ordinal);
        Assert.Contains("platform:", file, StringComparison.Ordinal);
        Assert.Matches($@"up-to-date\s+{Key}", (await CliAsync(host, dir, token, Sync("status"))).Output);

        // The lead edits the draft on the platform while the tester edits the file: push refuses and shows both sides.
        var draft = await ReadVersionAsync(lead, 1);
        using (var edit = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/projects/stock/scenarios/{Key}/draft")
               { Content = JsonContent.Create(new UpdateDraftRequest(Functional.Replace("title: get_stock returns structured stock", "title: Lead's title", StringComparison.Ordinal))) })
        {
            edit.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(draft.ETag));
            Assert.Equal(HttpStatusCode.OK, (await lead.SendAsync(edit, Ct)).StatusCode);
        }

        await File.WriteAllTextAsync(dir.File(StockFile), file.Replace("title: get_stock returns structured stock", "title: Tester's title", StringComparison.Ordinal), Ct);
        Assert.Matches($@"conflict\s+{Key}", (await CliAsync(host, dir, token, Sync("status"))).Output);
        var conflict = await CliAsync(host, dir, token, Sync("push"));
        Assert.True(conflict.Code == ExitCodes.Failed, $"{conflict.Output}\n{conflict.Error}");
        // The draft changed in place, so its earlier content is gone: a two-way view, platform → file.
        Assert.Contains($"differences (platform v1 → {StockFile}):", conflict.Output, StringComparison.Ordinal);
        Assert.Matches(@"\n\s+- \s*title: ""Lead's title""", conflict.Output);
        Assert.Matches(@"\n\s+\+ \s*title: ""Tester's title""", conflict.Output);
        var theirs = dir.File($".sentinel/sync/conflicts/{Key}.theirs.yaml");
        Assert.Contains("Lead's title", await File.ReadAllTextAsync(theirs, Ct), StringComparison.Ordinal);
        Assert.Equal("Lead's title", (await ReadVersionAsync(lead, 1)).Title);                       // nothing was overwritten

        // The tester merges, resolves (the base becomes the lead's version) and pushes the merge.
        var merged = (await File.ReadAllTextAsync(dir.File(StockFile), Ct)).Replace("Tester's title", "Merged title", StringComparison.Ordinal);
        await File.WriteAllTextAsync(dir.File(StockFile), merged, Ct);
        var resolved = await CliAsync(host, dir, token, Sync("resolve", dir.File(StockFile)));
        Assert.True(resolved.Code == ExitCodes.Passed, resolved.Error);
        Assert.False(File.Exists(theirs));
        Assert.Matches($@"modified\s+{Key}", (await CliAsync(host, dir, token, Sync("status"))).Output);
        Assert.Contains($"updated   {Key} → v1 (draft)", (await CliAsync(host, dir, token, Sync("push"))).Output, StringComparison.Ordinal);
        var merge = await ReadVersionAsync(lead, 1);
        Assert.Equal("Merged title", merge.Title);
        Assert.StartsWith("# Owned by the inventory team.", await File.ReadAllTextAsync(dir.File(StockFile), Ct), StringComparison.Ordinal);

        // Approved on the platform: the file is behind only in its block, and pull refreshes just that.
        using (var submit = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/projects/stock/scenarios/{Key}/draft/submit"))
        {
            submit.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(merge.ETag));
            Assert.Equal(HttpStatusCode.OK, (await tester.SendAsync(submit, Ct)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync($"/api/v1/projects/stock/scenarios/{Key}/versions/1/approve",
            new DecideRequest(merge.ContentHash, null), Ct)).StatusCode);
        Assert.Matches($@"behind\s+{Key}", (await CliAsync(host, dir, token, Sync("status"))).Output);
        Assert.Contains($"refreshed {Key} v1 (approved)", (await CliAsync(host, dir, token, Sync("pull"))).Output, StringComparison.Ordinal);
        var refreshed = await File.ReadAllTextAsync(dir.File(StockFile), Ct);
        Assert.StartsWith("# Owned by the inventory team.", refreshed, StringComparison.Ordinal);
        Assert.Contains("approval:", refreshed, StringComparison.Ordinal);
        Assert.Matches($@"up-to-date\s+{Key}", (await CliAsync(host, dir, token, Sync("status"))).Output);

        // Local changes are never overwritten by a pull (only --force replaces them).
        var edited = refreshed.Replace("Merged title", "Local work", StringComparison.Ordinal);
        await File.WriteAllTextAsync(dir.File(StockFile), edited, Ct);
        Assert.Contains($"kept      {Key}", (await CliAsync(host, dir, token, Sync("pull"))).Output, StringComparison.Ordinal);
        Assert.Equal(edited, await File.ReadAllTextAsync(dir.File(StockFile), Ct));
        await File.WriteAllTextAsync(dir.File(StockFile), refreshed, Ct);

        // A fresh checkout gets the platform's files.
        using (var other = new TempProject("stock", fixture.Url))
        {
            var pulled = await CliAsync(host, other, token, ["sync", "pull", "--project", other.ProjectFile]);
            Assert.True(pulled.Code == ExitCodes.Passed, $"{pulled.Output}\n{pulled.Error}");
            Assert.Contains($"added     {Key} v1 (approved) → scenarios/{Key}.yaml", pulled.Output.Replace(other.Path + "/", "", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.Contains("Merged title", await File.ReadAllTextAsync(other.File($"scenarios/{Key}.yaml"), Ct), StringComparison.Ordinal);
            Assert.Matches($@"up-to-date\s+{Key}", (await CliAsync(host, other, token, ["sync", "status", "--project", other.ProjectFile])).Output);
        }

        // The lead publishes dataset q1; a CI token pulls it as a lock file that verifies, validates and runs locally.
        await lead.PostAsJsonAsync("/api/v1/projects/stock/datasets", new Contracts.Datasets.CreateDatasetRequest("gold", "Gold", "inventory", null), Ct);
        var entries = await (await lead.PutAsJsonAsync($"/api/v1/projects/stock/datasets/gold/draft/entries/{Key}", new Contracts.Datasets.PutDatasetEntryRequest(1), Ct))
            .Content.ReadFromJsonAsync<Contracts.Datasets.DatasetVersionDto>(Ct);
        Assert.Equal(HttpStatusCode.OK, (await lead.PostAsJsonAsync("/api/v1/projects/stock/datasets/gold/draft/publish",
            new Contracts.Datasets.PublishDatasetVersionRequest(entries!.ManifestHash, "q1"), Ct)).StatusCode);
        var ci = await CiTokenAsync(owner);
        var datasetPull = await CliAsync(host, dir, ci, Sync("pull", "--dataset", "gold@q1"));
        Assert.True(datasetPull.Code == ExitCodes.Passed, $"{datasetPull.Output}\n{datasetPull.Error}");
        Assert.Contains($"Pulled dataset gold v1 (q1): 1 scenario(s), manifest {entries.ManifestHash} verified", datasetPull.Output, StringComparison.Ordinal);
        var datasetDir = dir.File(".sentinel/datasets/gold/1");
        Assert.Equal(ExitCodes.Passed, (await CliAsync(host, dir, null, ["validate", datasetDir])).Code);
        var local = await CliAsync(host, dir, null, ["run", datasetDir, "--project", dir.ProjectFile, "--out-dir", dir.File("runs")]);
        Assert.True(local.Code == ExitCodes.Passed, $"{local.Output}\n{local.Error}");
        Assert.Contains($"Dataset gold v1 (q1): 1 scenario(s) match manifest {entries.ManifestHash}.", local.Output, StringComparison.Ordinal);
        Assert.Contains($"✔ {Key}: Passed (1/1)", local.Output, StringComparison.Ordinal);
        // Scanning the project does not pick up the pulled copy: sentinel.yaml and stock.yaml only (not the manifest and its scenario).
        Assert.Contains("2 file(s)", (await CliAsync(host, dir, null, ["validate", dir.Path])).Output.Split('\n').Last(l => l.Length > 0), StringComparison.Ordinal);

        // A changed file of the dataset is found before anything runs.
        var entryFile = Path.Combine(datasetDir, "scenarios", $"{Key}.v1.yaml");
        await File.WriteAllTextAsync(entryFile, (await File.ReadAllTextAsync(entryFile, Ct)).Replace("quantity: 18", "quantity: 17", StringComparison.Ordinal), Ct);
        var tampered = await CliAsync(host, dir, null, ["run", datasetDir, "--project", dir.ProjectFile, "--out-dir", dir.File("runs")]);
        Assert.Equal(ExitCodes.InvalidInput, tampered.Code);
        Assert.Contains("DSM007", tampered.Error, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.InvalidInput, (await CliAsync(host, dir, null, ["validate", datasetDir])).Code);
        // Pulling again restores the published version.
        Assert.Equal(ExitCodes.Passed, (await CliAsync(host, dir, ci, Sync("pull", "--dataset", "gold"))).Code);
        Assert.Equal(ExitCodes.Passed, (await CliAsync(host, dir, null, ["validate", datasetDir])).Code);
    }

    private static async Task<string> PersonalTokenAsync(HttpClient user, string[] scopes)
    {
        var response = await user.PostAsJsonAsync("/api/v1/me/tokens", new CreateTokenRequest("laptop", scopes, 30), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CreatedToken>(Ct))!.Token;
    }

    private static async Task<ScenarioVersionDto> ReadVersionAsync(HttpClient client, int version) =>
        (await client.GetFromJsonAsync<ScenarioVersionDto>($"/api/v1/projects/stock/scenarios/{Key}/versions/{version}", Ct))!;
}
