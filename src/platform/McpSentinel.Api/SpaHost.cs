using System.Security.Cryptography;
using Microsoft.Extensions.FileProviders;
using Microsoft.Net.Http.Headers;

namespace McpSentinel.Api;

/// <summary>
/// Serves the dashboard (ADR-017) from the same origin. Every page response carries a fresh CSP nonce, in the header
/// and in <c>meta[name=csp-nonce]</c>, so Fluent UI's style elements work under a CSP without <c>'unsafe-inline'</c>.
/// Any GET outside the server-side areas returns the anonymous shell: deep links and post-login landings always reach
/// the SPA first, which then calls the Api with the session cookie (OQ-23, SameSite=Strict).
/// </summary>
internal static class SpaHost
{
    public const string RootSetting = "Sentinel:Dashboard:Root";
    private const string NoncePlaceholder = "__CSP_NONCE__";

    private static string? Root(WebApplication app)
    {
        var root = Path.GetFullPath(app.Configuration[RootSetting] ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot"));
        return File.Exists(Path.Combine(root, "index.html")) ? root : null;
    }

    /// <summary>The route constraint of the shell must be known before the routes are built.</summary>
    public static IServiceCollection AddDashboardRouting(this IServiceCollection services) =>
        services.Configure<RouteOptions>(o => o.SetParameterPolicy<PageConstraint>(PageConstraint.Name));

    /// <summary>
    /// A page address: everything except the dashboard's own files, which are at the root (favicon.svg) or under
    /// /assets. One of those that is not there is a 404, never the shell.
    /// </summary>
    private sealed class PageConstraint : IRouteConstraint
    {
        public const string Name = "dashboardpage";

        public bool Match(HttpContext? httpContext, IRouter? route, string routeKey, RouteValueDictionary values, RouteDirection routeDirection)
        {
            var path = "/" + (values.TryGetValue(routeKey, out var value) ? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) : null);
            var isFile = path.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase)
                || (path.LastIndexOf('/') == 0 && Path.HasExtension(path));
            return !isFile;
        }
    }

    private static readonly string[] ServerSide = ["/api", "/bff", "/openapi", "/internal", "/health", "/signin-oidc", "/signout-callback-oidc"];

    /// <summary>Static assets, before authentication: the shell and its scripts are public (only data needs a session).</summary>
    public static WebApplication UseDashboardAssets(this WebApplication app)
    {
        if (Root(app) is not { } root) return app;
        // index.html is the template of the shell route (it needs a nonce); it is never served as a file.
        app.UseWhen(http => !http.Request.Path.Equals("/index.html", StringComparison.OrdinalIgnoreCase), branch => branch.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(root),
            OnPrepareResponse = ctx =>
            {
                // Vite file names carry a content hash: cache them forever.
                if (ctx.Context.Request.Path.StartsWithSegments("/assets"))
                    ctx.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            },
        }));
        return app;
    }

    public static WebApplication MapDashboard(this WebApplication app)
    {
        if (Root(app) is not { } root)
        {
            app.Logger.LogWarning("No dashboard found ({Setting}); only the API is served", RootSetting);
            return app;
        }

        var index = Path.Combine(root, "index.html");
        var template = File.ReadAllText(index);
        if (!template.Contains(NoncePlaceholder, StringComparison.Ordinal))
            throw new InvalidOperationException($"{index} has no {NoncePlaceholder} placeholder; build the dashboard from this repository.");

        // Not "{*path:nonfile}": a page address may end in a key with dots (every drafted test: gen.stock.get_stock.error-1),
        // and a reload, a bookmark or a shared link of such a page must reach the shell like any other. Only the
        // dashboard's own file addresses are left out, so that the static files serve them (they skip a matched route).
        app.MapFallback("{*path:" + PageConstraint.Name + "}", (HttpContext http) =>
        {
            var path = http.Request.Path;
            if (!(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
                || ServerSide.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase)))
                return Results.Problem(statusCode: StatusCodes.Status404NotFound, type: Problems.TypeOf("not-found"), title: "not-found");

            var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
            var headers = http.Response.Headers;
            headers.ContentSecurityPolicy =
                $"default-src 'self'; script-src 'self'; style-src 'self' 'nonce-{nonce}'; img-src 'self' data:; font-src 'self'; connect-src 'self'; " +
                "object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";
            headers.CacheControl = "no-store";
            return Results.Content(template.Replace(NoncePlaceholder, nonce, StringComparison.Ordinal), "text/html; charset=utf-8");
        }).AllowAnonymous().ExcludeFromDescription();
        return app;
    }
}
