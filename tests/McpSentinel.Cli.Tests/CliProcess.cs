namespace McpSentinel.Cli.Tests;

/// <summary>
/// Test classes that run the CLI in this process share what belongs to the process: the current directory, which some
/// of them change and which the CLI writes its run folder under. Run side by side, one class's run report landed in
/// another class's temporary folder just as that folder was deleted (seen as a FILE_ERROR in an unrelated test). Classes
/// in this collection run one after the other.
/// </summary>
[CollectionDefinition(Name)]
public sealed class CliProcess
{
    public const string Name = "the CLI in this process";
}
