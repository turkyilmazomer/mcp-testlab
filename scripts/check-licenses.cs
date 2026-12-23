#:property PublishAot=false
// Licence gate (ADR-018). Run: dotnet run scripts/check-licenses.cs
// Reads every resolved package (direct + transitive) of the solution, looks up its licence in the local NuGet cache and
// fails when a licence is not an allowed SPDX expression and not explicitly approved in eng/license-policy.json.
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

var root = Directory.GetCurrentDirectory();
while (!File.Exists(Path.Combine(root, "Directory.Packages.props"))) root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("repo root not found");

var policy = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "eng", "license-policy.json")))!;
var allowed = policy["allowedExpressions"]!.AsArray().Select(x => x!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
var exceptions = policy["approvedExceptions"]!.AsArray()
    .Select(x => (Id: x!["id"]!.GetValue<string>(), Version: x["version"]!.GetValue<string>(), License: x["license"]!.GetValue<string>()))
    .ToHashSet();

var psi = new ProcessStartInfo("dotnet", ["list", Path.Combine(root, "McpSentinel.slnx"), "package", "--include-transitive", "--format", "json"])
{ RedirectStandardOutput = true, RedirectStandardError = true };
using var proc = Process.Start(psi)!;
var listing = await proc.StandardOutput.ReadToEndAsync();
await proc.WaitForExitAsync();
if (proc.ExitCode != 0) { Console.Error.WriteLine("dotnet list package failed (run dotnet restore first)."); return 2; }

var packages = new SortedSet<(string Id, string Version)>();
foreach (var p in JsonNode.Parse(listing)!["projects"]!.AsArray())
    foreach (var fw in p!["frameworks"]?.AsArray() ?? [])
        foreach (var kind in new[] { "topLevelPackages", "transitivePackages" })
            foreach (var pk in fw![kind]?.AsArray() ?? [])
                packages.Add((pk!["id"]!.GetValue<string>(), pk["resolvedVersion"]!.GetValue<string>()));

var cache = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
var failures = 0;
foreach (var (id, version) in packages)
{
    var nuspec = Path.Combine(cache, id.ToLowerInvariant(), version.ToLowerInvariant(), id.ToLowerInvariant() + ".nuspec");
    if (!File.Exists(nuspec)) { Console.WriteLine($"FAIL  {id} {version}: nuspec not found in cache"); failures++; continue; }
    var meta = XDocument.Load(nuspec).Root!.Elements().First(e => e.Name.LocalName == "metadata");
    var licenseEl = meta.Elements().FirstOrDefault(e => e.Name.LocalName == "license");
    var license = licenseEl is not null
        ? $"{licenseEl.Attribute("type")?.Value}:{licenseEl.Value.Trim()}"
        : "url:" + (meta.Elements().FirstOrDefault(e => e.Name.LocalName == "licenseUrl")?.Value.Trim() ?? "none");

    string verdict;
    if (exceptions.Contains((id, version, license))) verdict = "OK (approved exception)";
    else if (license.StartsWith("expression:", StringComparison.Ordinal) && Satisfied(license["expression:".Length..], allowed))
        verdict = "OK";
    else { verdict = "FAIL"; failures++; }
    Console.WriteLine($"{verdict,-24}{id} {version}  [{license}]");
}

Console.WriteLine(failures == 0 ? $"\nLicence gate passed: {packages.Count} packages." : $"\nLicence gate FAILED: {failures} package(s) need review (eng/license-policy.json).");
return failures == 0 ? 0 : 1;

// SPDX expression: OR needs one allowed branch, AND needs every branch; WITH (licence exceptions) is not accepted.
static bool Satisfied(string expression, HashSet<string> allowed)
{
    var tokens = Regex.Replace(expression, @"([()])", " $1 ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var i = 0;
    bool Primary()
    {
        var t = tokens[i++];
        if (t != "(") return allowed.Contains(t);
        var v = Or();
        i++;   // ")"
        return v;
    }
    bool And() { var v = Primary(); while (i < tokens.Length && tokens[i] == "AND") { i++; v = Primary() && v; } return v; }
    bool Or() { var v = And(); while (i < tokens.Length && tokens[i] == "OR") { i++; v = And() || v; } return v; }
    try
    {
        var result = Or();
        return i == tokens.Length && result;
    }
    catch (IndexOutOfRangeException)
    {
        return false;   // malformed expression: needs a human
    }
}
