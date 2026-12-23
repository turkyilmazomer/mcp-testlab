using McpSentinel.Application.Common;
using McpSentinel.Domain.Iam;

namespace McpSentinel.Application.Iam;

public enum CallerKind { Session, Bearer, PersonalToken, CiToken }

/// <summary>
/// The authenticated caller of one request, as the Api established it. Always a Sentinel user (CI tokens act for the
/// user who created them, limited to the CI Service role in one project).
/// </summary>
public sealed record Caller(Guid UserId, CallerKind Kind, Guid? TokenId = null, IReadOnlySet<string>? TokenScopes = null, Guid? TokenProjectId = null)
{
    /// <summary>Signed in through the identity provider (dashboard session or IdP access token), not an API token.</summary>
    public bool IsInteractive => Kind is CallerKind.Session or CallerKind.Bearer;

    public string AuthenticatedBy => Kind switch
    {
        CallerKind.Session => "session",
        CallerKind.Bearer => "bearer",
        CallerKind.PersonalToken => "personal-token",
        _ => "ci-token",
    };
}

/// <summary>
/// What a caller may do. Global permissions never imply project permissions: a Platform Admin reads a project only
/// through an explicit project role (SECURITY §4.2).
/// </summary>
public sealed class EffectivePermissions
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    public EffectivePermissions(IReadOnlySet<string> global, IReadOnlyDictionary<Guid, IReadOnlySet<string>> byProject)
    {
        Global = global;
        ByProject = byProject;
    }

    public IReadOnlySet<string> Global { get; }

    public IReadOnlyDictionary<Guid, IReadOnlySet<string>> ByProject { get; }

    /// <summary>Global permissions are checked with no project; project permissions only within their project.</summary>
    public bool Has(string permission, Guid? projectId) =>
        projectId is null ? Global.Contains(permission) : ByProject.GetValueOrDefault(projectId.Value, None).Contains(permission);

    public bool HoldsAnywhere(string permission) => Global.Contains(permission) || ByProject.Values.Any(p => p.Contains(permission));

    public static EffectivePermissions From(IEnumerable<PermissionGrant> grants)
    {
        var global = new HashSet<string>(StringComparer.Ordinal);
        var byProject = new Dictionary<Guid, HashSet<string>>();
        foreach (var g in grants)
        {
            if (g.ProjectId is { } p)
            {
                if (!byProject.TryGetValue(p, out var set)) byProject[p] = set = new HashSet<string>(StringComparer.Ordinal);
                set.Add(g.Permission);
            }
            else
            {
                global.Add(g.Permission);
            }
        }

        return new EffectivePermissions(global, byProject.ToDictionary(kv => kv.Key, kv => (IReadOnlySet<string>)kv.Value));
    }

    /// <summary>Intersection with a token's scopes: a token never carries more than its owner holds now.</summary>
    public EffectivePermissions LimitTo(IReadOnlySet<string> scopes) => new(
        Global.Where(scopes.Contains).ToHashSet(StringComparer.Ordinal),
        ByProject.ToDictionary(kv => kv.Key, kv => (IReadOnlySet<string>)kv.Value.Where(scopes.Contains).ToHashSet(StringComparer.Ordinal)));
}

/// <summary>
/// Evaluates permissions against the database on every request (no cross-request cache), so a revoked role or a
/// disabled user takes effect immediately. Scoped: one evaluation per caller per request.
/// </summary>
public sealed class AccessEvaluator(IIamStore store)
{
    public const string CiServiceRole = "ci-service";

    private Caller? _cachedFor;
    private EffectivePermissions? _cached;

    public async Task<EffectivePermissions> PermissionsOfAsync(Caller caller, CancellationToken ct)
    {
        if (_cached is not null && ReferenceEquals(_cachedFor, caller)) return _cached;

        EffectivePermissions result;
        if (caller.Kind == CallerKind.CiToken)
        {
            // A CI token acts in one project with (a subset of) the CI Service role, independent of its creator's roles.
            var ci = (await store.PermissionsOfRoleAsync(CiServiceRole, ct)).Where(caller.TokenScopes!.Contains).ToHashSet(StringComparer.Ordinal);
            result = new EffectivePermissions(new HashSet<string>(), new Dictionary<Guid, IReadOnlySet<string>> { [caller.TokenProjectId!.Value] = ci });
        }
        else
        {
            result = EffectivePermissions.From(await store.GrantsOfUserAsync(caller.UserId, ct));
            if (caller.Kind == CallerKind.PersonalToken) result = result.LimitTo(caller.TokenScopes!);
        }

        _cachedFor = caller;
        _cached = result;
        return result;
    }

    public async Task RequireAsync(Caller caller, string permission, Guid? projectId, CancellationToken ct)
    {
        if (!(await PermissionsOfAsync(caller, ct)).Has(permission, projectId))
            throw new AccessDeniedException("permission-required", $"This needs the '{permission}' permission{(projectId is null ? "" : " in this project")}.");
    }

    /// <summary>Token management needs a person signed in through the IdP: an API token cannot mint or manage tokens.</summary>
    public static void RequireInteractive(Caller caller)
    {
        if (!caller.IsInteractive)
            throw new AccessDeniedException("interactive-sign-in-required", "API tokens cannot manage tokens; sign in through the identity provider.");
    }

    public static IReadOnlySet<string> AllPermissionKeys { get; } =
        PermissionCatalog.GlobalPermissions.Concat(PermissionCatalog.ProjectPermissions).ToHashSet(StringComparer.Ordinal);
}
