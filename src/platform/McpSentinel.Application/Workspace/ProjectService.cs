using McpSentinel.Application.Common;
using McpSentinel.Application.Iam;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Common;
using McpSentinel.Domain.Iam;
using McpSentinel.Domain.Workspace;

namespace McpSentinel.Application.Workspace;

public sealed class ProjectService(IWorkspaceStore store, IIamStore iam, IUnitOfWork unitOfWork, AccessEvaluator access, TimeProvider clock, Audit.AuditLog audit)
{
    /// <summary>Projects the caller can read (explicit project access only; global admins see nothing implicitly).</summary>
    public async Task<IReadOnlyList<ProjectDto>> ListAsync(Caller caller, CancellationToken ct)
    {
        var permissions = await access.PermissionsOfAsync(caller, ct);
        var readable = permissions.ByProject.Where(kv => kv.Value.Contains("project.read")).Select(kv => kv.Key).ToList();
        var projects = await store.ListProjectsAsync(readable, ct);
        var teams = (await iam.ListTeamsAsync(ct)).ToDictionary(t => t.Id, t => t.Key);
        return [.. projects.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => ToDto(p, teams[p.TeamId]))];
    }

    /// <summary>Onboarding (USER-WORKFLOWS §4): a project for a team, with a named first Project Owner.</summary>
    public async Task<ProjectDto> CreateAsync(Caller caller, CreateProjectRequest request, CancellationToken ct)
    {
        var team = await iam.FindTeamAsync(request.TeamKey, ct) ?? throw new NotFoundException("team-not-found", $"No team '{request.TeamKey}'.");
        var owner = await iam.GetUserAsync(request.OwnerUserId, ct);
        if (owner is not { Status: UserStatus.Active }) throw new RequestValidationException("invalid-owner", "The first Project Owner must be an active user.");
        var ownerRole = await iam.FindRoleAsync(DirectoryService.ProjectOwnerRole, ct) ?? throw new InvalidOperationException("Seeded role missing.");

        var project = Project.Create(request.Key, request.Name, team.Id, ApiEnum.Parse<DataClassification>(request.DataClassification, "DataClassification"));
        foreach (var environment in request.Environments ?? []) project.AddEnvironment(environment.Key, environment.IsProductionLike);
        store.AddProject(project);
        iam.AddAssignment(RoleAssignment.Grant(ownerRole, owner.Id, null, project.Id, caller.UserId, clock.GetUtcNow().UtcDateTime));
        await audit.RecordAsync("project.created", "project", project.Key, project.Id, new
        {
            project.Name, team = team.Key, dataClassification = request.DataClassification, ownerUserId = owner.Id,
            environments = project.Environments.Select(e => new { e.Key, e.IsProductionLike }),
        }, ct: ct);
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException("project-exists", $"Project '{request.Key}' already exists.");
        }

        return ToDto(project, team.Key);
    }

    public async Task<ProjectDto> GetAsync(ProjectRef project, CancellationToken ct)
    {
        var p = await RequireAsync(project, ct);
        return ToDto(p, (await iam.GetTeamAsync(p.TeamId, ct))!.Key);
    }

    public async Task<ProjectDto> UpdateAsync(ProjectRef project, UpdateProjectRequest request, byte[]? expectedVersion, CancellationToken ct)
    {
        var p = await RequireAsync(project, ct);
        unitOfWork.ExpectVersion(p, Versions.Required(expectedVersion));
        p.EnsureActive();
        p.Rename(request.Name);
        var before = p.DataClassification;
        p.Classify(ApiEnum.Parse<DataClassification>(request.DataClassification, "DataClassification"));
        var previousTeam = p.TeamId;
        if (request.TeamKey is { } teamKey)
            p.MoveToTeam((await iam.FindTeamAsync(teamKey, ct) ?? throw new NotFoundException("team-not-found", $"No team '{teamKey}'.")).Id);
        await audit.RecordAsync("project.updated", "project", p.Key, p.Id,
            new { p.Name, dataClassification = request.DataClassification, previousClassification = ApiEnum.Format(before),
                team = request.TeamKey, teamChanged = previousTeam != p.TeamId }, ct: ct);
        await SaveVersionedAsync(ct);
        return ToDto(p, (await iam.GetTeamAsync(p.TeamId, ct))!.Key);
    }

    public async Task<ProjectSettingsDto> SettingsAsync(ProjectRef project, CancellationToken ct) =>
        ProjectSettings.Parse((await RequireAsync(project, ct)).Settings).ToDto();

    public async Task<ProjectSettingsDto> UpdateSettingsAsync(ProjectRef project, ProjectSettingsDto request, CancellationToken ct)
    {
        var p = await RequireActiveAsync(project, ct);
        var settings = ProjectSettings.From(request, ProjectSettings.Parse(p.Settings));
        p.ReplaceSettings(settings.Apply(p.Settings));
        await audit.RecordAsync("project.settings-updated", "project", p.Key, p.Id, new
        {
            settings.RawCapturePercent, settings.TokenBudgetPerExecution, settings.CostBudgetPerExecution, settings.Currency, settings.ServerInstructions,
        }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return settings.ToDto();
    }

    public async Task<ProjectDto> ArchiveAsync(ProjectRef project, CancellationToken ct)
    {
        var p = await RequireAsync(project, ct);
        p.Archive();
        await audit.RecordAsync("project.archived", "project", p.Key, p.Id, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
        return ToDto(p, (await iam.GetTeamAsync(p.TeamId, ct))!.Key);
    }

    /// <summary>
    /// Deletes a project, archived or not, and everything in it: its servers with their runs, results, tests and datasets, its model settings, gate
    /// policies, secrets, tokens and role assignments. The audit log keeps the deletion; its key can be used again. Runs
    /// still going must end first: a worker would otherwise report into a project that is gone.
    /// </summary>
    public async Task DeleteAsync(ProjectRef project, string? confirm, CancellationToken ct)
    {
        if (confirm != project.Key)
            throw new RequestValidationException("confirm-key", $"To delete the project, repeat its key: ?confirm={project.Key}.");
        var p = await RequireAsync(project, ct);
        if (await store.UnfinishedExecutionsAsync(p.Id, ct) is > 0 and var running)
            throw new ConflictException("executions-running", $"{running} run(s) of '{p.Key}' have not finished; cancel them or wait, then delete the project.");
        store.RemoveProject(p);
        await audit.RecordAsync("project.deleted", "project", p.Key, p.Id, new { p.Key, p.Name }, ct: ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    public async Task<ProjectDto> AddEnvironmentAsync(ProjectRef project, EnvironmentRequest request, CancellationToken ct)
    {
        var p = await RequireAsync(project, ct);
        p.EnsureActive();
        p.AddEnvironment(request.Key, request.IsProductionLike);
        await audit.RecordAsync("project.environment-added", "project", p.Key, p.Id, new { request.Key, request.IsProductionLike }, ct: ct);
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException)
        {
            unitOfWork.DiscardChanges();
            throw new ConflictException("environment-exists", $"Environment '{request.Key}' already exists.");
        }

        return ToDto(p, (await iam.GetTeamAsync(p.TeamId, ct))!.Key);
    }

    /// <summary>The project entity for a use case that changes something in it (archived projects are read-only).</summary>
    public async Task<Project> RequireActiveAsync(ProjectRef project, CancellationToken ct)
    {
        var p = await RequireAsync(project, ct);
        p.EnsureActive();
        return p;
    }

    public async Task<Project> RequireAsync(ProjectRef project, CancellationToken ct) =>
        await store.GetProjectAsync(project.Id, ct) ?? throw new NotFoundException("project-not-found", $"No project '{project.Key}'.");

    private async Task SaveVersionedAsync(CancellationToken ct)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (ConcurrencyConflictException)
        {
            throw new PreconditionFailedException("The project changed since you read it; reload and retry.");
        }
    }

    internal static ProjectDto ToDto(Project p, string teamKey) => new(
        p.Key, p.Name, teamKey, ApiEnum.Format(p.DataClassification), ApiEnum.Format(p.Status),
        [.. p.Environments.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => new EnvironmentDto(e.Key, e.IsProductionLike))],
        Versions.ETag(p.RowVersion));
}
