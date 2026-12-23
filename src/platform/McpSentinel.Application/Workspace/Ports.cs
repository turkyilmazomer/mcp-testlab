using McpSentinel.Domain.Workspace;

namespace McpSentinel.Application.Workspace;

public interface IWorkspaceStore
{
    /// <summary>The project with its environments, tracked for changes.</summary>
    Task<Project?> FindProjectAsync(string projectKey, CancellationToken ct);

    Task<Project?> GetProjectAsync(Guid projectId, CancellationToken ct);

    Task<IReadOnlyList<Project>> ListProjectsAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct);

    void AddProject(Project project);

    /// <summary>Runs of the project that are waiting, running or being finalized.</summary>
    Task<int> UnfinishedExecutionsAsync(Guid projectId, CancellationToken ct);

    /// <summary>Deletes the project and everything in it (servers with their runs and results, model settings, gate policies, secrets, tokens, roles) when the unit of work is saved; the audit log stays.</summary>
    void RemoveProject(Project project);
}
