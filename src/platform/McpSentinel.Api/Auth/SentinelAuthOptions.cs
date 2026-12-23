using Microsoft.AspNetCore.Http;

namespace McpSentinel.Api.Auth;

/// <summary>
/// Identity provider settings (section <c>Sentinel:Authentication</c>). Claim names are configuration because IdPs differ
/// (spike S6: Keycloak needs mappers for flat <c>roles</c>/<c>groups</c>; Entra ID uses <c>oid</c> for a stable subject
/// and <c>appid</c>/<c>azp</c> for the client). The client secret comes from the environment, never from a file in the
/// repository (SECURITY §6).
/// </summary>
public sealed class SentinelAuthOptions
{
    public const string Section = "Sentinel:Authentication";

    public string Authority { get; set; } = "";
    public string ClientId { get; set; } = "sentinel-dashboard";
    public string ClientSecret { get; set; } = "";

    /// <summary>Required <c>aud</c> of bearer access tokens.</summary>
    public string Audience { get; set; } = "sentinel-api";

    /// <summary>IdP clients whose access tokens are accepted for people (CLI, VS Code). Empty: no bearer tokens.</summary>
    public string[] BearerClientIds { get; set; } = [];

    public string ClientIdClaim { get; set; } = "azp";
    public string SubjectClaim { get; set; } = "sub";
    public string NameClaim { get; set; } = "name";
    public string EmailClaim { get; set; } = "email";

    /// <summary>
    /// Claim with IdP group ids for team mapping (e.g. <c>groups</c>). Empty: no group mapping, team membership is managed
    /// in Sentinel only. When set, membership of teams with an ExternalGroupId follows this claim at sign-in.
    /// </summary>
    public string GroupsClaim { get; set; } = "";

    /// <summary>Worker principals carry this role; they are refused on user endpoints (SECURITY §3, S6 §3.5).</summary>
    public string WorkerRoleClaim { get; set; } = "roles";
    public string WorkerRole { get; set; } = "sentinel-worker";

    /// <summary>The JwtBearer default is 300 s (measured in S6); 60 s assumes NTP-synchronised hosts.</summary>
    public int ClockSkewSeconds { get; set; } = 60;

    /// <summary>OQ-23 default: Strict, so every login lands on the anonymous SPA shell.</summary>
    public SameSiteMode SameSite { get; set; } = SameSiteMode.Strict;

    /// <summary>Absolute session lifetime; no sliding renewal.</summary>
    public int SessionHours { get; set; } = 8;

    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>Where a login lands when no (safe) return path is given: the SPA shell.</summary>
    public string PostLoginPath { get; set; } = "/";

    /// <summary>An identity provider is configured (OIDC sign-in, IdP bearer tokens, worker client credentials).</summary>
    public bool OidcEnabled => !string.IsNullOrWhiteSpace(Authority);

    /// <param name="localAccounts">Built-in local accounts are enabled: then an identity provider is optional.</param>
    public IReadOnlyList<string> Problems(bool localAccounts = false)
    {
        var problems = new List<string>();
        if (!OidcEnabled && !localAccounts)
            problems.Add("Configure an identity provider (Authority) or enable local accounts (LocalAccounts:Enabled).");
        if (OidcEnabled)
        {
            if (!Uri.TryCreate(Authority, UriKind.Absolute, out var authority))
                problems.Add("Authority must be an absolute URL.");
            else if (RequireHttpsMetadata && authority.Scheme != Uri.UriSchemeHttps)
                problems.Add("Authority must use HTTPS.");
            if (string.IsNullOrWhiteSpace(ClientId)) problems.Add("ClientId is required.");
            if (string.IsNullOrWhiteSpace(ClientSecret)) problems.Add("ClientSecret is required (set it through the environment).");
            if (string.IsNullOrWhiteSpace(Audience)) problems.Add("Audience is required.");
        }

        if (ClockSkewSeconds is < 0 or > 300) problems.Add("ClockSkewSeconds must be 0–300.");
        if (SessionHours is < 1 or > 24) problems.Add("SessionHours must be 1–24.");
        if (SameSite == SameSiteMode.None || SameSite == SameSiteMode.Unspecified) problems.Add("SameSite must be Strict or Lax.");
        if (!PostLoginPath.StartsWith('/') || PostLoginPath.StartsWith("//", StringComparison.Ordinal)) problems.Add("PostLoginPath must be a local path.");
        return problems;
    }
}
