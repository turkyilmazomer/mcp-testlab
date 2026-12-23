#:property PublishAot=false
// Builds the CLI for other machines: one framework-dependent ZIP per platform in artifacts/cli. The target machine needs
// the .NET 10 runtime. Run: dotnet run scripts/publish-cli.cs [-- win-x64 osx-arm64 linux-x64]
using System.Diagnostics;
using System.IO.Compression;

const string Project = "src/hosts/McpSentinel.Cli/McpSentinel.Cli.csproj";
string[] supported = ["win-x64", "osx-arm64", "linux-x64"];
var platforms = args.Length > 0 ? args : supported;
if (platforms.Except(supported).ToList() is { Count: > 0 } unknown)
{
    Console.Error.WriteLine($"Unknown platform: {string.Join(", ", unknown)} (supported: {string.Join(", ", supported)}).");
    return 3;
}

while (!File.Exists(Project))
    Directory.SetCurrentDirectory(Path.GetDirectoryName(Directory.GetCurrentDirectory()) ?? throw new InvalidOperationException($"{Project} not found"));

var results = await Task.WhenAll(platforms.Distinct().Select(PublishAsync));
foreach (var (platform, exitCode, detail) in results) Console.WriteLine($"{(exitCode == 0 ? "ok    " : "FAILED")} {platform}: {detail}");
return results.All(r => r.ExitCode == 0) ? 0 : 1;

static async Task<(string Platform, int ExitCode, string Detail)> PublishAsync(string platform)
{
    // Everything is built under its own folder: the platforms build side by side and the normal build output stays as it is.
    var work = Path.Combine("artifacts", "cli", platform);
    if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
    var files = Path.Combine(work, "sentinel");
    using var publish = Process.Start(new ProcessStartInfo("dotnet",
        ["publish", Project, "-c", "Release", "-r", platform, "--no-self-contained", "-o", files, "--artifacts-path", Path.Combine(work, "build"), "--nologo", "-v", "quiet",
         "-p:ContinuousIntegrationBuild=true"])   // no folder or user name of the building machine in the files
    { RedirectStandardOutput = true, RedirectStandardError = true })!;
    var output = publish.StandardOutput.ReadToEndAsync();
    var error = publish.StandardError.ReadToEndAsync();
    await publish.WaitForExitAsync();
    if (publish.ExitCode != 0) return (platform, publish.ExitCode, await output + await error);

    var zip = Path.Combine("artifacts", "cli", $"sentinel-cli-{platform}.zip");
    File.Delete(zip);
    await ZipFile.CreateFromDirectoryAsync(files, zip);
    Directory.Delete(work, recursive: true);
    return (platform, 0, $"{zip} ({new FileInfo(zip).Length / 1024.0 / 1024.0:0.0} MB)");
}
