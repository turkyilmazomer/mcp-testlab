using System.CommandLine;
using System.Text.RegularExpressions;
using McpSentinel.Cli.Remote;
using McpSentinel.Cli.Sync;
using McpSentinel.Contracts.Scenarios;
using McpSentinel.Scenarios;
using McpSentinel.Scenarios.Datasets;
using McpSentinel.Scenarios.Diagnostics;
using McpSentinel.Scenarios.Sync;
using McpSentinel.Scenarios.Yaml;

namespace McpSentinel.Cli;

/// <summary>
/// <c>sentinel sync status|pull|push|resolve</c> (USER-WORKFLOWS §5, ADR-010): the platform is authoritative, files carry
/// their base version in the platform block, and conflicts are explicit — never merged automatically.
/// </summary>
public static partial class SentinelCli
{
    private static readonly Regex KeyPattern = new("^[a-z0-9][a-z0-9._-]{2,127}$", RegexOptions.CultureInvariant);

    private static Command SyncCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var command = new Command("sync", "Synchronize scenario files with the platform (the platform is authoritative; conflicts are explicit). Paths are shown relative to the project directory.");
        command.Subcommands.Add(SyncStatusCommand(output, error, host));
        command.Subcommands.Add(SyncPullCommand(output, error, host));
        command.Subcommands.Add(SyncPushCommand(output, error, host));
        command.Subcommands.Add(SyncResolveCommand(output, error));
        return command;
    }

    private static Option<string?> PlatformOption() => new("--platform") { Description = "Platform URL (default: SENTINEL_URL, then platform.url). Token: SENTINEL_TOKEN, else the sign-in of 'sentinel login'." };

    // ------------------------------------------------------------------ status
    private static Command SyncStatusCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var paths = new Argument<string[]>("paths") { Description = "Scenario files or directories. Default: the project directory.", Arity = ArgumentArity.ZeroOrMore };
        var project = ProjectOption();
        var platform = PlatformOption();
        var command = new Command("status", "Show which scenario files are new, modified, behind, in conflict or up to date.") { paths, project, platform };
        command.SetAction(async (parse, ct) => await Guard(error, async () =>
        {
            var (s, exit) = Open(parse.GetValue(project), parse.GetValue(platform), host, error);
            if (s is null) return exit;
            var explicitPaths = parse.GetValue(paths) is { Length: > 0 } given ? given : null;
            var local = ScanScenarios(explicitPaths ?? [s.Project.BaseDirectory], s.Project.BaseDirectory, output);
            var index = (await s.Api.SyncIndexAsync(ct).ConfigureAwait(false)).ToDictionary(r => r.Key, StringComparer.Ordinal);

            var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var bad in local.Invalid)
            {
                output.WriteLine($"{"invalid",-11}{"",-40} {Show(s, bad.Path)}: {bad.Problem}");
                counts["invalid"] = counts.GetValueOrDefault("invalid") + 1;
            }

            foreach (var file in local.Files.Values.OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                var decision = SyncClassifier.Decide(file.Loaded.ContentHash, file.Loaded.Platform, Remote(index.GetValueOrDefault(file.Key)));
                var state = Label(decision.State);
                output.WriteLine($"{state,-11}{file.Key,-40} {Show(s, file.Path)}: {decision.Reason}");
                counts[state] = counts.GetValueOrDefault(state) + 1;
            }

            if (explicitPaths is null)
            {
                foreach (var remote in index.Values.Where(r => !local.Files.ContainsKey(r.Key)))
                {
                    output.WriteLine($"{"remote",-11}{remote.Key,-40} v{remote.Current.Number} ({remote.Current.State}{(remote.Status == "deprecated" ? ", deprecated" : "")}): only on the platform; pull writes it");
                    counts["remote"] = counts.GetValueOrDefault("remote") + 1;
                }
            }

            output.WriteLine(counts.Count == 0 ? "No scenarios." : string.Join(", ", counts.Select(c => $"{c.Value} {c.Key}")) + ".");
            return ExitCodes.Passed;
        }).ConfigureAwait(false));
        return command;
    }

    // ------------------------------------------------------------------ push
    private static Command SyncPushCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var paths = new Argument<string[]>("paths") { Description = "Scenario files or directories. Default: the project directory.", Arity = ArgumentArity.ZeroOrMore };
        var project = ProjectOption();
        var platform = PlatformOption();
        var command = new Command("push", "Send new and modified scenario files to the platform as drafts (approval is never carried by a file).") { paths, project, platform };
        command.SetAction(async (parse, ct) => await Guard(error, async () =>
        {
            var (s, exit) = Open(parse.GetValue(project), parse.GetValue(platform), host, error);
            if (s is null) return exit;
            var local = ScanScenarios(parse.GetValue(paths) is { Length: > 0 } given ? given : [s.Project.BaseDirectory], s.Project.BaseDirectory, output);
            foreach (var bad in local.Invalid) error.WriteLine($"{Show(s, bad.Path)}: {bad.Problem}");
            if (local.Invalid.Count > 0) return ExitCodes.InvalidInput;
            var index = (await s.Api.SyncIndexAsync(ct).ConfigureAwait(false)).ToDictionary(r => r.Key, StringComparer.Ordinal);

            int pushed = 0, unchanged = 0, refused = 0;
            foreach (var file in local.Files.Values.OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                var remote = index.GetValueOrDefault(file.Key);
                var decision = SyncClassifier.Decide(file.Loaded.ContentHash, file.Loaded.Platform, Remote(remote));
                if (decision.State is SyncState.UpToDate or SyncState.Behind)
                {
                    unchanged++;
                    continue;
                }

                if (decision.State == SyncState.Conflict)
                {
                    await ShowConflictAsync(s, file, remote!, decision.Reason, output, ct).ConfigureAwait(false);
                    refused++;
                    continue;
                }

                if (decision.Push == SyncAction.None)
                {
                    output.WriteLine($"refused   {file.Key}: {decision.Reason}");
                    refused++;
                    continue;
                }

                SyncPushResultDto result;
                try
                {
                    result = await s.Api.PushAsync(file.Text, ct).ConfigureAwait(false);
                }
                catch (PlatformException ex) when (ex.ExitCode == ExitCodes.InvalidInput)
                {
                    // The index was stale (someone pushed meanwhile) or the platform found what a file cannot know (a forged claim).
                    if (ex.Code == "sync-conflict")
                    {
                        var fresh = (await s.Api.SyncIndexAsync(ct).ConfigureAwait(false)).FirstOrDefault(r => r.Key == file.Key);
                        if (fresh is not null)
                        {
                            await ShowConflictAsync(s, file, fresh, ex.Message, output, ct).ConfigureAwait(false);
                            refused++;
                            continue;
                        }
                    }

                    output.WriteLine($"refused   {file.Key}: {ex.Message}");
                    refused++;
                    continue;
                }

                WriteBlock(file, ToBlock(result.Platform), s.Project.BaseDirectory, output);
                output.WriteLine($"{result.Outcome,-9} {file.Key} → v{result.Platform.Version} ({result.Platform.State})");
                if (result.Outcome == "unchanged") unchanged++; else pushed++;
            }

            output.WriteLine($"{pushed} pushed, {unchanged} unchanged, {refused} refused.");
            return refused > 0 ? ExitCodes.Failed : ExitCodes.Passed;
        }).ConfigureAwait(false));
        return command;
    }

    // ------------------------------------------------------------------ pull
    private static Command SyncPullCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var keys = new Argument<string[]>("keys") { Description = "Scenario keys to pull. Default: every scenario of the project.", Arity = ArgumentArity.ZeroOrMore };
        var project = ProjectOption();
        var platform = PlatformOption();
        var dir = new Option<string>("--dir") { Description = "Directory for scenarios not yet present locally (relative to the project).", DefaultValueFactory = _ => "scenarios" };
        var force = new Option<bool>("--force") { Description = "Overwrite local changes and conflicting files with the platform's version." };
        var dataset = new Option<string?>("--dataset")
        {
            Description = "Pull a published Golden Dataset version, KEY or KEY@VERSION (number or label), into .sentinel/datasets/ as a read-only lock file.",
        };
        var command = new Command("pull", "Write the platform's current scenario versions as files; local changes are kept unless --force.") { keys, project, platform, dir, force, dataset };
        command.SetAction(async (parse, ct) => await Guard(error, async () =>
        {
            var (s, exit) = Open(parse.GetValue(project), parse.GetValue(platform), host, error);
            if (s is null) return exit;
            if (parse.GetValue(dataset) is { } datasetText)
            {
                if (parse.GetValue(keys) is { Length: > 0 }) { error.WriteLine("--dataset pulls a whole dataset version: do not name scenario keys."); return ExitCodes.InvalidInput; }
                var at = datasetText.IndexOf('@', StringComparison.Ordinal);
                return await PullDatasetAsync(s, at < 0 ? datasetText : datasetText[..at], at < 0 ? null : datasetText[(at + 1)..], output, error, ct).ConfigureAwait(false);
            }

            var local = ScanScenarios([s.Project.BaseDirectory], s.Project.BaseDirectory, output);
            var index = await s.Api.SyncIndexAsync(ct).ConfigureAwait(false);
            var wanted = parse.GetValue(keys) ?? [];
            foreach (var unknown in wanted.Where(k => index.All(r => r.Key != k))) { error.WriteLine($"The platform has no scenario '{unknown}'."); return ExitCodes.InvalidInput; }
            var targetDir = Path.GetFullPath(parse.GetValue(dir)!, s.Project.BaseDirectory);
            var forced = parse.GetValue(force);

            int written = 0, kept = 0, conflicts = 0;
            foreach (var remote in index.Where(r => wanted.Length == 0 || wanted.Contains(r.Key)).OrderBy(r => r.Key, StringComparer.Ordinal))
            {
                if (!KeyPattern.IsMatch(remote.Key)) { error.WriteLine($"Skipping '{remote.Key}': not a valid scenario key."); continue; }
                if (!local.Files.TryGetValue(remote.Key, out var file))
                {
                    if (remote.Status == "deprecated" && wanted.Length == 0) continue;
                    var path = Path.Combine(targetDir, ScenarioFiles.FileName(remote.Key));
                    if (File.Exists(path))
                    {
                        output.WriteLine($"skipped   {remote.Key}: {Show(s, path)} exists and is not this scenario");
                        kept++;
                        continue;
                    }

                    Directory.CreateDirectory(targetDir);
                    await File.WriteAllTextAsync(path, (await s.Api.ScenarioFileAsync(remote.Key, remote.Current.Number, ct).ConfigureAwait(false)).Yaml, ct).ConfigureAwait(false);
                    output.WriteLine($"added     {remote.Key} v{remote.Current.Number} ({remote.Current.State}) → {Show(s, path)}");
                    written++;
                    continue;
                }

                var decision = SyncClassifier.Decide(file.Loaded.ContentHash, file.Loaded.Platform, Remote(remote));
                switch (decision.State)
                {
                    case SyncState.UpToDate:
                        break;
                    case SyncState.Unlinked:
                    case SyncState.Behind when file.Loaded.Platform!.Version == remote.Current.Number:
                        // Same content: only the platform block changes; the file keeps its comments and layout.
                        var current = await s.Api.ScenarioFileAsync(remote.Key, remote.Current.Number, ct).ConfigureAwait(false);
                        WriteBlock(file, ToBlock(current.Platform), s.Project.BaseDirectory, output);
                        output.WriteLine($"{(decision.State == SyncState.Unlinked ? "linked" : "refreshed"),-9} {remote.Key} v{remote.Current.Number} ({remote.Current.State})");
                        written++;
                        break;
                    case SyncState.Behind:
                        await OverwriteAsync(s, file, remote, output, "updated", ct).ConfigureAwait(false);
                        written++;
                        break;
                    case SyncState.Conflict when !forced:
                        await ShowConflictAsync(s, file, remote, decision.Reason, output, ct).ConfigureAwait(false);
                        conflicts++;
                        break;
                    default:
                        if (forced)
                        {
                            await OverwriteAsync(s, file, remote, output, "replaced", ct).ConfigureAwait(false);
                            written++;
                        }
                        else
                        {
                            output.WriteLine($"kept      {remote.Key}: {decision.Reason} (local changes kept; --force replaces them)");
                            kept++;
                        }

                        break;
                }
            }

            output.WriteLine($"{written} written, {kept} kept, {conflicts} conflict(s).");
            return conflicts > 0 ? ExitCodes.Failed : ExitCodes.Passed;
        }).ConfigureAwait(false));
        return command;
    }

    // ------------------------------------------------------------------ resolve
    private static Command SyncResolveCommand(TextWriter output, TextWriter error)
    {
        var files = new Argument<string[]>("files") { Description = "Scenario files whose conflict you merged.", Arity = ArgumentArity.OneOrMore };
        var project = ProjectOption();
        var command = new Command("resolve", "Mark merged conflicts: the file's base becomes the platform version it was merged with; then push.") { files, project };
        command.SetAction(parse =>
        {
            var loadedProject = LoadProject(parse.GetValue(project), error);
            if (loadedProject is null) return ExitCodes.InvalidInput;
            var failed = false;
            foreach (var path in parse.GetValue(files)!)
            {
                var loaded = File.Exists(path) ? DocumentLoader.LoadScenarioFile(path) : null;
                if (loaded is not { Succeeded: true })
                {
                    error.WriteLine($"{path}: {(loaded is null ? "not found" : string.Join("; ", loaded.Errors.Take(3).Select(e => $"{e.Code}: {e.Message}")))}");
                    failed = true;
                    continue;
                }

                var key = loaded.Value!.Document.Metadata.Key;
                var (theirsPath, basePath) = ConflictFiles(loadedProject, key);
                var theirs = File.Exists(theirsPath) ? DocumentLoader.LoadScenarioFile(theirsPath).Value?.Platform : null;
                if (theirs is null)
                {
                    error.WriteLine($"{path}: no recorded conflict for '{key}' (push or pull records one in {Path.GetRelativePath(loadedProject.BaseDirectory, theirsPath)}).");
                    failed = true;
                    continue;
                }

                WriteBlock(new LocalScenario(key, Path.GetFullPath(path), File.ReadAllText(path), loaded.Value), theirs, loadedProject.BaseDirectory, output);
                File.Delete(theirsPath);
                if (File.Exists(basePath)) File.Delete(basePath);
                output.WriteLine($"resolved  {key}: based on v{theirs.Version} ({theirs.State}) now; `sentinel sync push` sends your merge.");
            }

            return failed ? ExitCodes.InvalidInput : ExitCodes.Passed;
        });
        return command;
    }

    // ------------------------------------------------------------------ dataset pull
    private static async Task<int> PullDatasetAsync(SyncSession s, string key, string? version, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var export = await s.Api.DatasetExportAsync(key, version, ct).ConfigureAwait(false);
        // Paths come from keys the CLI checks itself: a response can never place a file outside the dataset's directory.
        if (!KeyPattern.IsMatch(export.Dataset) || export.Version < 1 ||
            export.Files.Any(f => !KeyPattern.IsMatch(f.File.Scenario) || f.Path != DatasetManifests.EntryFile(f.File.Scenario, f.File.Version)))
        {
            error.WriteLine("The platform's dataset export names invalid keys or paths; nothing was written.");
            return ExitCodes.Errored;
        }

        var target = Path.Combine(s.Project.BaseDirectory, DatasetManifests.Directory(export.Dataset, export.Version));
        var staging = target + ".pulling";
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(Path.Combine(staging, "scenarios"));
        await File.WriteAllTextAsync(Path.Combine(staging, DatasetManifests.FileName), export.Manifest, ct).ConfigureAwait(false);
        foreach (var f in export.Files) await File.WriteAllTextAsync(Path.Combine(staging, f.Path), f.File.Yaml, ct).ConfigureAwait(false);

        // Verified independently: the manifest hash recomputed here from the files' own content hashes.
        var manifest = DocumentLoader.LoadDatasetManifestFile(Path.Combine(staging, DatasetManifests.FileName));
        var issues = manifest.Succeeded ? DatasetManifests.Verify(manifest.Value!).Issues : manifest.Errors.ToList();
        var meta = manifest.Value?.Document.Metadata;
        if (issues.Count > 0 || meta is null || meta.ManifestHash != export.ManifestHash || meta.Dataset != export.Dataset || meta.Version != export.Version
            || manifest.Value!.Document.Entries.Count != export.Files.Count)
        {
            foreach (var i in issues) error.WriteLine($"  {i.Code}: {i.Message}");
            error.WriteLine($"Dataset {export.Dataset} v{export.Version} did not verify after download; nothing was kept.");
            Directory.Delete(staging, recursive: true);
            return ExitCodes.Errored;
        }

        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        Directory.Move(staging, target);
        output.WriteLine($"Pulled dataset {export.Dataset} v{export.Version}{(export.Label is null ? "" : $" ({export.Label})")}: {export.Files.Count} scenario(s), " +
                         $"manifest {export.ManifestHash} verified → {Show(s, target)}");
        output.WriteLine($"Run it locally with `sentinel run {Show(s, target)}`; files are checked against the manifest before every run.");
        return ExitCodes.Passed;
    }

    // ------------------------------------------------------------------ helpers
    private sealed record SyncSession(LoadedProject Project, PlatformApi Api);

    private sealed record LocalScenario(string Key, string Path, string Text, LoadedScenario Loaded);

    private sealed record LocalScan(Dictionary<string, LocalScenario> Files, List<(string Path, string Problem)> Invalid);

    /// <summary>The project and an API client, or null and the exit code (the reason was written to <paramref name="error"/>).</summary>
    private static (SyncSession? Session, int Exit) Open(string? projectPath, string? platform, CliHost host, TextWriter error)
    {
        var project = LoadProject(projectPath, error);
        if (project is null) return (null, ExitCodes.InvalidInput);
        return PlatformConnection.Resolve(project, platform, host, error, out var exit) is { } connection
            ? (new SyncSession(project, connection.Api(host)), ExitCodes.Passed)
            : (null, exit);
    }

    private static LocalScan ScanScenarios(IEnumerable<string> inputs, string baseDir, TextWriter output)
    {
        var scan = new LocalScan(new Dictionary<string, LocalScenario>(StringComparer.Ordinal), []);
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in ExpandYaml(inputs, output).Where(f => DocumentLoader.DetectKind(File.ReadAllText(f)) == "Scenario"))
        {
            var text = File.ReadAllText(path);
            var loaded = DocumentLoader.LoadScenario(text, path);
            if (!loaded.Succeeded)
            {
                scan.Invalid.Add((path, string.Join("; ", loaded.Errors.Take(3).Select(e => $"{e.Code}: {e.Message}"))));
                continue;
            }

            var key = loaded.Value!.Document.Metadata.Key;
            if (seen.TryGetValue(key, out var other))
            {
                scan.Invalid.Add((path, $"scenario '{key}' is also defined in {Path.GetRelativePath(baseDir, other)}"));
                scan.Files.Remove(key);
                continue;
            }

            seen[key] = path;
            scan.Files[key] = new LocalScenario(key, Path.GetFullPath(path), text, loaded.Value);
        }

        return scan;
    }

    /// <summary>Sync reports paths relative to the project directory (where sentinel.yaml is).</summary>
    private static string Show(SyncSession s, string path) => Path.GetRelativePath(s.Project.BaseDirectory, path);

    private static RemoteScenario? Remote(SyncScenarioDto? r) =>
        r is null ? null : new RemoteScenario(r.ScenarioId, r.Status == "deprecated", new RemoteVersion(r.Current.Number, r.Current.State, r.Current.ContentHash));

    private static PlatformBlock ToBlock(PlatformBlockDto b) => new(b.ScenarioId, b.Version, b.State, b.BasedOnVersion, b.ContentHash, b.Origin,
        b.Approval is { } a ? new PlatformApproval(new PlatformUser(a.ApprovedBy.UserId, a.ApprovedBy.DisplayName), a.ApprovedAt, a.ApprovedContentHash) : null)
    {
        GenerationRequestId = b.GenerationRequestId,
        Generator = b.Generator is { } g ? new PlatformGenerator(g.Provider, g.Model, g.Template) : null,
    };

    private static string Label(SyncState state) => state switch
    {
        SyncState.UpToDate => "up-to-date",
        SyncState.InReview => "in-review",
        _ => state.ToString().ToLowerInvariant(),
    };

    /// <summary>
    /// Writes the platform block into the file, keeping everything else as the person wrote it; when that is not possible
    /// (a JSON-style file), the file is rewritten from its content — same content hash, comments lost (ADR-010).
    /// </summary>
    private static void WriteBlock(LocalScenario file, PlatformBlock block, string baseDir, TextWriter output)
    {
        var text = ScenarioFiles.ReplacePlatformBlock(file.Text, block);
        if (text is null)
        {
            text = ScenarioFiles.Write(file.Loaded.Normalized, block);
            output.WriteLine($"note: {Path.GetRelativePath(baseDir, file.Path)} was rewritten in the platform's layout (its platform block could not be updated in place).");
        }

        File.WriteAllText(file.Path, text);
    }

    private static async Task OverwriteAsync(SyncSession s, LocalScenario file, SyncScenarioDto remote, TextWriter output, string verb, CancellationToken ct)
    {
        var current = await s.Api.ScenarioFileAsync(remote.Key, remote.Current.Number, ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(file.Path, current.Yaml, ct).ConfigureAwait(false);
        output.WriteLine($"{verb,-9} {remote.Key} v{remote.Current.Number} ({remote.Current.State}) → {Show(s, file.Path)}");
    }

    private static (string Theirs, string Base) ConflictFiles(LoadedProject project, string key)
    {
        var dir = Path.Combine(project.BaseDirectory, ".sentinel", "sync", "conflicts");
        return (Path.Combine(dir, key + ".theirs.yaml"), Path.Combine(dir, key + ".base.yaml"));
    }

    /// <summary>
    /// A three-way view of a conflict (USER-WORKFLOWS §5): the platform's version and the base are written next to the
    /// project, and the changes of both sides are shown against the base (compared as normalized content, not layout).
    /// </summary>
    private static async Task ShowConflictAsync(SyncSession s, LocalScenario file, SyncScenarioDto remote, string reason, TextWriter output, CancellationToken ct)
    {
        var theirs = await s.Api.ScenarioFileAsync(remote.Key, remote.Current.Number, ct).ConfigureAwait(false);
        // The base as it was pulled: a draft changes in place, so once it changed its earlier content is gone (two-way view).
        var baseFile = file.Loaded.Platform is { } b && b.Version <= remote.Current.Number
            ? await s.Api.ScenarioFileAsync(remote.Key, b.Version, ct).ConfigureAwait(false) is var f && f.ContentHash == b.ContentHash ? f : null
            : null;
        var (theirsPath, basePath) = ConflictFiles(s.Project, file.Key);
        Directory.CreateDirectory(Path.GetDirectoryName(theirsPath)!);
        await File.WriteAllTextAsync(theirsPath, theirs.Yaml, ct).ConfigureAwait(false);
        if (baseFile is not null) await File.WriteAllTextAsync(basePath, baseFile.Yaml, ct).ConfigureAwait(false);
        else if (File.Exists(basePath)) File.Delete(basePath);

        output.WriteLine($"conflict  {file.Key}: {reason}");
        var mine = Content(file.Loaded.Normalized);
        var platform = Content(DocumentLoader.LoadScenario(theirs.Yaml, theirsPath).Value!.Normalized);
        if (baseFile is not null)
        {
            var common = Content(DocumentLoader.LoadScenario(baseFile.Yaml, basePath).Value!.Normalized);
            output.WriteLine($"  your changes (v{baseFile.Version} → {Show(s, file.Path)}):");
            foreach (var line in LineDiff.Unified(common, mine)) output.WriteLine("  " + line);
            output.WriteLine($"  platform changes (v{baseFile.Version} → v{theirs.Version}, {theirs.State}):");
            foreach (var line in LineDiff.Unified(common, platform)) output.WriteLine("  " + line);
        }
        else
        {
            output.WriteLine($"  differences (platform v{theirs.Version} → {Show(s, file.Path)}):");
            foreach (var line in LineDiff.Unified(platform, mine)) output.WriteLine("  " + line);
        }

        output.WriteLine($"  Merge {Show(s, theirsPath)} into {Show(s, file.Path)}, then `sentinel sync resolve {Show(s, file.Path)}` and push.");
    }

    private static string Content(System.Text.Json.Nodes.JsonObject normalized) => YamlWriter.Write(normalized);
}
