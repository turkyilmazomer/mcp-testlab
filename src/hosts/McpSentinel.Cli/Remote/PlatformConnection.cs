using McpSentinel.Scenarios;

namespace McpSentinel.Cli.Remote;

/// <summary>Where the platform is, the token and the project key, resolved the same way for every platform command.</summary>
internal sealed record PlatformConnection(Uri Platform, string Token, string Project)
{
    /// <summary>Where the token came from, in words for the person: the environment, or the stored sign-in.</summary>
    public string TokenSource { get; init; } = "SENTINEL_TOKEN";

    /// <summary>
    /// URL: <paramref name="platformOption"/>, then SENTINEL_URL, then <c>platform.url</c>; token: SENTINEL_TOKEN, then the
    /// sign-in <c>sentinel login</c> stored for that platform; project:
    /// <c>metadata.project</c>. Null with the reason written to <paramref name="error"/> and its exit code in <paramref name="exitCode"/>.
    /// </summary>
    public static PlatformConnection? Resolve(LoadedProject project, string? platformOption, CliHost host, TextWriter error, out int exitCode)
    {
        exitCode = ExitCodes.InvalidInput;
        var platformText = platformOption ?? host.Environment("SENTINEL_URL") ?? project.Document.Platform?.Url;
        if (Address(platformText, error) is not { } platform) return null;
        // The environment first: a pipeline's token must never be replaced by what somebody once stored on the agent.
        var token = host.Environment("SENTINEL_TOKEN");
        var stored = string.IsNullOrWhiteSpace(token);
        if (stored) token = PlatformLoginStore.For(host).Get(platform)?.Token;
        if (string.IsNullOrWhiteSpace(token))
        {
            exitCode = ExitCodes.AuthenticationFailed;
            return Fail(error, "No token: set SENTINEL_TOKEN to a personal (sntp_…) or CI (sntc_…) token, or sign in once on this machine with 'sentinel login'.");
        }

        var projectKey = project.Document.Metadata?.Project;
        if (string.IsNullOrWhiteSpace(projectKey))
            return Fail(error, "metadata.project in sentinel.yaml names the platform project; it is not set.");
        exitCode = ExitCodes.Passed;
        return new PlatformConnection(platform, token, projectKey) { TokenSource = stored ? "'sentinel login'" : "SENTINEL_TOKEN" };
    }

    /// <summary>The platform's address from what was given, or null with the reason written to <paramref name="error"/>.</summary>
    public static Uri? Address(string? platformText, TextWriter error)
    {
        if (string.IsNullOrWhiteSpace(platformText))
        {
            error.WriteLine("No platform: pass --platform, set SENTINEL_URL or platform.url in sentinel.yaml.");
            return null;
        }

        if (!Uri.TryCreate(platformText.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var platform) || platform.Scheme is not ("https" or "http"))
        {
            error.WriteLine($"Invalid platform URL '{platformText}'.");
            return null;
        }

        // The token is a bearer credential: never over plain http, except to this machine (development).
        if (platform.Scheme == "http" && !platform.IsLoopback)
        {
            error.WriteLine($"Refusing to send a token over http to {platform.Host}: use https.");
            return null;
        }

        return platform;
    }

    public PlatformApi Api(CliHost host) => PlatformApi.Create(Platform, Token, Project, host);

    private static PlatformConnection? Fail(TextWriter error, string message)
    {
        error.WriteLine(message);
        return null;
    }
}
