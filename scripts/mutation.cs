#:property PublishAot=false
// Mutation testing of the code that decides a verdict (docs/TRUST-KERNEL.md): Stryker.NET changes the code in small ways
// and runs the tests; a change that no test notices "survives". Not part of CI: it takes minutes and its result is
// something to read, not a gate. Run: dotnet run scripts/mutation.cs [-- evaluation | orchestration]
//
// Works on a copy in the temporary folder, because Stryker leaves its changed assemblies in the tests' build output.
using System.Diagnostics;
using System.Text.Json.Nodes;

var targets = new[]
{
    (Name: "evaluation", Tests: "McpSentinel.Evaluation.Tests", Project: "McpSentinel.Evaluation.csproj", Files: new[] { "**/*.cs" }, Only: Array.Empty<string>(), Parallel: "4"),
    // Every test of this project starts server processes, and Stryker repeats them for each change: only the classes
    // that are about these files, and few at a time, or the machine drowns in processes.
    (Name: "orchestration", Tests: "McpSentinel.Orchestration.Tests", Project: "McpSentinel.Orchestration.csproj", Files: ["**/ToolGateway.cs", "**/ScenarioRunner.cs"],
        Only: ["ToolGatewayTests.cs", "VerdictSelfTests.cs", "AgentLoopTests.cs"], Parallel: "2"),
}.Where(t => args.Length == 0 || args.Contains(t.Name)).ToList();
if (targets.Count == 0) { Console.Error.WriteLine("Choose evaluation or orchestration, or nothing for both."); return 3; }

while (!File.Exists("McpSentinel.slnx"))
    Directory.SetCurrentDirectory(Path.GetDirectoryName(Directory.GetCurrentDirectory()) ?? throw new InvalidOperationException("repository root not found"));
var root = Directory.GetCurrentDirectory();
var copy = Directory.CreateTempSubdirectory("sentinel-mutation-").FullName;
string[] needed = ["src/engine/", "src/hosts/McpSentinel.Cli/", "src/shared/", "tests/", "samples/", "schemas/", ".config/"];
foreach (var file in (await RunAsync(root, "git", "ls-files", "-co", "--exclude-standard")).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
{
    if ((file.Contains('/', StringComparison.Ordinal) && !needed.Any(n => file.StartsWith(n, StringComparison.Ordinal))) || !File.Exists(file)) continue;
    var target = Path.Combine(copy, file);
    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
    File.Copy(file, target);
}

var failed = false;
if ((await RunAsync(copy, "dotnet", "tool", "restore")).ExitCode != 0) { Console.Error.WriteLine("dotnet tool restore failed."); return 1; }
foreach (var t in targets)
{
    Console.WriteLine($"==> {t.Name}");
    var output = Path.Combine(root, "artifacts", "mutation", t.Name);
    if (t.Only.Length > 0)
        foreach (var test in Directory.EnumerateFiles(Path.Combine(copy, "tests", t.Tests), "*.cs").Where(f => !t.Only.Contains(Path.GetFileName(f))).ToList()) File.Delete(test);
    var (exitCode, log) = await RunAsync(Path.Combine(copy, "tests", t.Tests),
        ["dotnet", "stryker", "--test-runner", "mtp", "-p", t.Project, "--configuration", "Release", "-c", t.Parallel, "-r", "json", "-r", "html", "-O", output, .. t.Files.SelectMany(f => new[] { "-m", f })]);
    if (exitCode != 0) { Console.WriteLine(log); failed = true; continue; }

    var files = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "reports", "mutation-report.json")))!["files"]!.AsObject();
    foreach (var (path, file) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
    {
        var states = file!["mutants"]!.AsArray().Select(m => m!["status"]!.GetValue<string>()).ToList();
        int noticed = states.Count(s => s is "Killed" or "Timeout"), missed = states.Count(s => s is "Survived" or "NoCoverage");
        if (noticed + missed > 0) Console.WriteLine($"{100.0 * noticed / (noticed + missed),6:0.0} %  {noticed,4} of {noticed + missed,4}  {Path.GetFileName(path)}");
    }

    Console.WriteLine(log.Split('\n').Last(l => l.Contains("final mutation score", StringComparison.Ordinal)).Trim());
    Console.WriteLine($"Report: {Path.Combine(output, "reports", "mutation-report.html")}");
}

Directory.Delete(copy, recursive: true);
return failed ? 1 : 0;

static async Task<(int ExitCode, string Output)> RunAsync(string directory, params string[] command)
{
    using var process = Process.Start(new ProcessStartInfo(command[0], command[1..]) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true })!;
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    return (process.ExitCode, await output + await error);
}
