using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Registry;

/// <summary>
/// Whether a server environment's address answers, as a worker of its pool last saw it: one
/// row per environment, overwritten by every check. It says that something answers at the address, not that the sign-in
/// or the tools are right; the discovery says that. Kept apart from <see cref="ServerEnvironment"/>: a check must not
/// change the version a person edits against.
/// </summary>
public sealed class ServerCheck : Entity
{
    /// <summary>A check older than this says nothing any more (no worker is looking).</summary>
    public static readonly TimeSpan ValidFor = TimeSpan.FromSeconds(150);

    private ServerCheck() { }

    public Guid ServerEnvironmentId { get; private set; }

    /// <summary>The address that was tried: a check of an earlier address does not count for a changed connection.</summary>
    public string Url { get; private set; } = "";

    public bool Reachable { get; private set; }
    public DateTime CheckedUtc { get; private set; }

    /// <summary>Since when it is as it is now.</summary>
    public DateTime SinceUtc { get; private set; }

    public string? Error { get; private set; }

    public static ServerCheck First(Guid serverEnvironmentId, string url, string? error, DateTime nowUtc)
    {
        var check = new ServerCheck { Id = Guid.NewGuid(), ServerEnvironmentId = serverEnvironmentId };
        check.Record(url, error, nowUtc);
        return check;
    }

    /// <summary><paramref name="error"/>: why nothing answered; null when the server answered.</summary>
    public void Record(string url, string? error, DateTime nowUtc)
    {
        var now = Guard.Utc(nowUtc);
        var reachable = error is null;
        if (Url != url || Reachable != reachable || SinceUtc == default) SinceUtc = now;
        Url = url;
        Reachable = reachable;
        Error = error is { Length: > 500 } ? error[..500] : error;
        CheckedUtc = now;
    }

    /// <summary>True: answers; false: does not; null: not known (never tried, too long ago, or another address).</summary>
    public bool? State(string? url, DateTime nowUtc) => Url == url && nowUtc - CheckedUtc <= ValidFor ? Reachable : null;
}
