#:property PublishAot=false
// The gate of the engine and the CLI (McpSentinel.Cli.slnf): warnings-as-errors build and all their tests. Needs the
// .NET SDK only: no Docker, Node or Helm. The full gate, platform included, is scripts/ci.sh.
// Run scripts/ci-cli.sh or scripts/ci-cli.ps1: they only start this file, so every system runs the same steps.
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

const string Filter = "McpSentinel.Cli.slnf";
const string Slowest = "McpSentinel.Cli.Tests";   // one collection, so its classes run one by one: several processes cut the wait
string[] split = ["McpSentinel.Cli.Tests.CliTests", "McpSentinel.Cli.Tests.CiTemplateTests"];

while (!File.Exists(Filter))
    Directory.SetCurrentDirectory(Path.GetDirectoryName(Directory.GetCurrentDirectory()) ?? throw new InvalidOperationException($"{Filter} not found"));
var config = Environment.GetEnvironmentVariable("CONFIG") is { Length: > 0 } c ? c : "Release";

Console.WriteLine("==> build");
using (var build = Process.Start(new ProcessStartInfo("dotnet", ["build", Filter, "-c", config, "-warnaserror"]))!)
{
    await build.WaitForExitAsync();
    if (build.ExitCode != 0) return build.ExitCode;
}

Console.WriteLine("==> tests");
// The list comes from the solution filter, so a test project added there cannot be forgotten here.
var projects = JsonNode.Parse(File.ReadAllText(Filter))!["solution"]!["projects"]!.AsArray()
    .Select(p => p!.GetValue<string>()).Where(p => p.StartsWith("tests/", StringComparison.Ordinal)).Select(p => Path.GetFileNameWithoutExtension(p)).ToList();
var runs = projects.SelectMany(p => p == Slowest
    ? split.Select(c => RunAsync(p, $"{p} ({c.Split('.')[^1]})", "-class", c))
        .Append(RunAsync(p, $"{p} (the others)", [.. split.SelectMany(c => new[] { "-class-", c })]))   // exactly the tests the other parts leave out
    : [RunAsync(p, p)]).ToList();

var failed = projects.Count == 0;
foreach (var run in runs)
{
    var (name, ok, output) = await run;
    var total = Regex.Matches(output, @"Total: \d+.*").LastOrDefault()?.Value.TrimEnd();
    ok &= total is not null;   // a runner that reports no tests has proven nothing
    failed |= !ok;
    Console.WriteLine($"{(ok ? "ok    " : "FAILED")} {name}: {total ?? "no test summary"}");
    if (!ok) Console.WriteLine(output);
}

Console.WriteLine(failed ? "==> CLI gate FAILED" : "==> CLI gate passed");
return failed ? 1 : 0;

async Task<(string Name, bool Ok, string Output)> RunAsync(string project, string name, params string[] arguments)
{
    var dll = Path.Combine("tests", project, "bin", config, "net10.0", project + ".dll");
    using var process = Process.Start(new ProcessStartInfo("dotnet", [dll, .. arguments]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    return (name, process.ExitCode == 0, await output + await error);
}
