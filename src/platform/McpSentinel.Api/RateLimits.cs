using System.Threading.RateLimiting;
using McpSentinel.Api.Auth;
using Microsoft.AspNetCore.RateLimiting;

namespace McpSentinel.Api;

/// <summary>Rate limits (SECURITY §5), section <c>Sentinel:RateLimits</c>.</summary>
public sealed class RateLimitOptions
{
    public const string Section = "Sentinel:RateLimits";

    public bool Enabled { get; set; } = true;

    /// <summary>Sustained requests per second per principal (a person, or a CI token) on the Api.</summary>
    public int RequestsPerSecond { get; set; } = 20;

    /// <summary>Requests a principal may make at once before the sustained rate applies (a dashboard page loads several).</summary>
    public int Burst { get; set; } = 100;

    /// <summary>Expensive operations per minute per principal: create or estimate an execution, discover, generate, issue tokens, verify the audit chain.</summary>
    public int ExpensivePerMinute { get; set; } = 60;

    /// <summary>Requests per minute per client address before sign-in (sign-in endpoints, unauthenticated calls).</summary>
    public int AnonymousPerMinute { get; set; } = 300;

    /// <summary>Password attempts per minute per client address (local sign-in, password change), on top of account lockout.</summary>
    public int SignInPerMinute { get; set; } = 10;

    public IEnumerable<string> Problems()
    {
        if (RequestsPerSecond is < 1 or > 10_000) yield return "RequestsPerSecond must be 1–10,000.";
        if (Burst < RequestsPerSecond || Burst > 100_000) yield return "Burst must be at least RequestsPerSecond and at most 100,000.";
        if (ExpensivePerMinute is < 1 or > 10_000) yield return "ExpensivePerMinute must be 1–10,000.";
        if (AnonymousPerMinute is < 1 or > 100_000) yield return "AnonymousPerMinute must be 1–100,000.";
        if (SignInPerMinute is < 1 or > 1_000) yield return "SignInPerMinute must be 1–1,000.";
    }
}

/// <summary>
/// Per-principal rate limiting (SECURITY §5): a token bucket per person or CI token on the Api, a per-minute window on
/// expensive operations, and a per-address window before sign-in. Workers (<c>/internal</c>), health and static assets are
/// not limited: a large pool must never throttle itself. A refusal is 429 with <c>Retry-After</c> and the problem
/// <c>rate-limited</c>.
/// </summary>
internal static class RateLimits
{
    public const string Expensive = "expensive";
    public const string SignIn = "sign-in";

    public static IServiceCollection AddSentinelRateLimits(this IServiceCollection services, RateLimitOptions options)
    {
        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
            {
                if (!options.Enabled || !Limited(http.Request.Path)) return RateLimitPartition.GetNoLimiter("none");
                var principal = Principal(http);
                return principal is null
                    ? RateLimitPartition.GetFixedWindowLimiter("address:" + http.Connection.RemoteIpAddress, _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = options.AnonymousPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0,
                    })
                    : RateLimitPartition.GetTokenBucketLimiter(principal, _ => new TokenBucketRateLimiterOptions
                    {
                        TokenLimit = options.Burst, TokensPerPeriod = options.RequestsPerSecond, ReplenishmentPeriod = TimeSpan.FromSeconds(1),
                        AutoReplenishment = true, QueueLimit = 0,
                    });
            });
            // Password guessing from one address is slowed here; guessing one account from many addresses hits its lockout.
            limiter.AddPolicy(SignIn, http => options.Enabled
                ? RateLimitPartition.GetFixedWindowLimiter("sign-in:" + http.Connection.RemoteIpAddress, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = options.SignInPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0,
                })
                : RateLimitPartition.GetNoLimiter("none"));
            limiter.AddPolicy(Expensive, http => options.Enabled && Principal(http) is { } principal
                ? RateLimitPartition.GetFixedWindowLimiter("expensive:" + principal, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = options.ExpensivePerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0,
                })
                : RateLimitPartition.GetNoLimiter("none"));
            limiter.OnRejected = async (context, ct) =>
            {
                var http = context.HttpContext;
                var seconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)) : 1;
                http.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(RateLimits))
                    .LogWarning("Rate limit reached for {Principal} on {Method} {Path}", Principal(http) ?? "anonymous", http.Request.Method, http.Request.Path.Value);
                await Problems.WriteAsync(http, StatusCodes.Status429TooManyRequests, "rate-limited",
                    $"Too many requests; try again in {seconds} second(s).");
            };
        });
        return services;
    }

    private static bool Limited(PathString path) =>
        path.StartsWithSegments("/api") || path.StartsWithSegments("/bff") || path.StartsWithSegments("/openapi")
        || path.StartsWithSegments("/signin-oidc") || path.StartsWithSegments("/signout-callback-oidc");

    /// <summary>A CI or personal token is its own principal (one leaked token cannot starve its owner's session); otherwise the user.</summary>
    private static string? Principal(HttpContext http)
    {
        if (http.User.Identity?.IsAuthenticated != true || !Guid.TryParse(http.User.FindFirst(SentinelClaims.UserId)?.Value, out _)) return null;
        var caller = http.GetCaller();
        return caller.TokenId is { } token ? "token:" + token : "user:" + caller.UserId;
    }
}
