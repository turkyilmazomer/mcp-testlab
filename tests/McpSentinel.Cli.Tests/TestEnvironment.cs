using System.Runtime.CompilerServices;

namespace McpSentinel.Cli.Tests;

internal static class TestEnvironment
{
    /// <summary>
    /// Tests never read or write the developer's own platform sign-in (<c>sentinel login</c>): without this, a test that
    /// expects "no token" would pass or fail depending on whether the person running it had signed in.
    /// </summary>
#pragma warning disable CA2255 // a test assembly, not a library
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void IsolatePlatformSignIns() =>
        Environment.SetEnvironmentVariable("SENTINEL_PLATFORM_CREDENTIALS",
            Path.Combine(Path.GetTempPath(), $"sentinel-tests-{Environment.ProcessId}", "platform-credentials.json"));
}
