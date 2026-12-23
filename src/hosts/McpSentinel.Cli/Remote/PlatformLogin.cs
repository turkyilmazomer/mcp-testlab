using System.Text.Json;
using McpSentinel.Orchestration;

namespace McpSentinel.Cli.Remote;

/// <summary>A platform sign-in kept on this machine by <c>sentinel login</c>: the platform's address and a personal token.</summary>
internal sealed record PlatformLogin(string Platform, string Token, string? User, DateTimeOffset SavedUtc);

/// <summary>
/// Where <c>sentinel login</c> keeps platform tokens: one JSON file per user (default
/// <c>~/.config/mcp-sentinel/platform-credentials.json</c>, or <c>SENTINEL_PLATFORM_CREDENTIALS</c>), readable by the
/// user only (0600 on Unix) — the same kind of file as the OAuth sign-ins of <c>sentinel auth login</c>. It is a login
/// cache: <c>SENTINEL_TOKEN</c>, when set, is used instead, and <c>sentinel logout</c> (or deleting the file) forgets it.
/// </summary>
internal sealed class PlatformLoginStore(string? path)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private string? _path = path;

    /// <summary>Always an absolute path in the user's own folder, or the file that was named (see <see cref="Orchestration.OAuth.UserFiles"/>).</summary>
    public string Path => _path ??= Orchestration.OAuth.UserFiles.SignInFile("platform-credentials.json", "SENTINEL_PLATFORM_CREDENTIALS");

    public static PlatformLoginStore For(CliHost host) => new(host.Environment("SENTINEL_PLATFORM_CREDENTIALS") ?? host.PlatformLogins);

    public static string Key(Uri platform) => platform.AbsoluteUri.TrimEnd('/');

    public PlatformLogin? Get(Uri platform) => Read().GetValueOrDefault(Key(platform));

    public IReadOnlyList<PlatformLogin> All() => [.. Read().Values.OrderBy(l => l.Platform, StringComparer.Ordinal)];

    public void Save(PlatformLogin login)
    {
        var all = Read();
        all[login.Platform] = login;
        Write(all);
    }

    public bool Remove(Uri platform)
    {
        var all = Read();
        if (!all.Remove(Key(platform))) return false;
        Write(all);
        return true;
    }

    private Dictionary<string, PlatformLogin> Read()
    {
        if (!File.Exists(Path)) return new(StringComparer.Ordinal);
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, PlatformLogin>>(File.ReadAllText(Path), Json) ?? new(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            // Never the content: it holds tokens.
            throw new ConfigurationException($"The sign-in file {Path} cannot be read. Delete it and run 'sentinel login' again.");
        }
    }

    private void Write(Dictionary<string, PlatformLogin> all)
    {
        var directory = System.IO.Path.GetDirectoryName(Path)!;
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var temporary = Path + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(temporary, options))
            JsonSerializer.Serialize(stream, all, Json);
        File.Move(temporary, Path, overwrite: true);   // a crash never leaves a half-written file
    }
}
