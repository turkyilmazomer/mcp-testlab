using System.Security.Claims;
using McpSentinel.Application.Iam;
using McpSentinel.Domain.Iam;

namespace McpSentinel.Api.Auth;

/// <summary>Claims Sentinel puts into its own principals. Only Sentinel's ids; no IdP tokens are kept (SaveTokens=false).</summary>
internal static class SentinelClaims
{
    public const string UserId = "sub";        // the Sentinel user id; "sub" so anti-forgery binds tokens to it
    public const string Kind = "sentinel:kind";
    public const string Name = "name";
    public const string WorkerClient = "sentinel:worker-client";
    public const string WorkerPool = "sentinel:worker-pool";

    /// <summary>Local accounts: the password's last change (ticks). A change or reset ends sessions with an older stamp.</summary>
    public const string PasswordStamp = "sentinel:password-stamp";

    private const string CallerItem = "sentinel:caller";

    public static ClaimsPrincipal Principal(User user, CallerKind kind, string scheme, DateTime? passwordStamp = null)
    {
        List<Claim> claims = [new Claim(UserId, user.Id.ToString()), new Claim(Kind, KindName(kind)), new Claim(Name, user.DisplayName)];
        if (passwordStamp is { } stamp) claims.Add(new Claim(PasswordStamp, stamp.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return new(new ClaimsIdentity(claims, scheme, Name, null));
    }

    public static string KindName(CallerKind kind) => kind switch
    {
        CallerKind.Session => "session",
        CallerKind.Bearer => "bearer",
        CallerKind.PersonalToken => "personal-token",
        _ => "ci-token",
    };

    /// <summary>The token handler stores its caller (with scopes and project) for the request.</summary>
    public static void SetCaller(HttpContext http, Caller caller) => http.Items[CallerItem] = caller;

    public static bool IsSession(ClaimsPrincipal user) => user.FindFirst(Kind)?.Value == "session";

    /// <summary>The caller of this request. Only valid behind authorization (an anonymous request never gets here).</summary>
    public static Caller GetCaller(this HttpContext http)
    {
        if (http.Items.TryGetValue(CallerItem, out var stored) && stored is Caller caller) return caller;
        var user = http.User;
        if (!Guid.TryParse(user.FindFirst(UserId)?.Value, out var id))
            throw new InvalidOperationException("No authenticated Sentinel caller on this request.");
        caller = new Caller(id, user.FindFirst(Kind)?.Value == "bearer" ? CallerKind.Bearer : CallerKind.Session);
        http.Items[CallerItem] = caller;
        return caller;
    }
}
