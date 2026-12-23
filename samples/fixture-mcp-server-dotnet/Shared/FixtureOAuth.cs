using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace McpSentinel.Fixtures;

/// <summary>
/// <c>--oauth</c>: the fixture's MCP endpoint requires a delegated OAuth 2.1 access token, like MCP servers that act for a person
/// (ADR-022). The fixture is its own authorization server: protected resource and authorization server metadata, dynamic
/// client registration, the device authorization grant (approved on the second poll, so "pending" is exercised), refresh
/// tokens that rotate on every use, and reuse detection — a spent refresh token revokes its whole family, as OAuth 2.1
/// recommends. <c>GET /fixture/oauth</c> reports counters for tests. Test-only, in memory.
/// </summary>
internal static class FixtureOAuth
{
    private sealed record Family(string ClientId, string Resource, string Scope)
    {
        public bool Revoked { get; set; }
    }

    private static readonly ConcurrentDictionary<string, string> Clients = new();                        // client id → registered redirect URI
    private static readonly ConcurrentDictionary<string, (string ClientId, string Redirect, string Challenge, string Resource, string Scope)> Codes = new();
    private static readonly ConcurrentDictionary<string, (string ClientId, string Resource, string Scope, int Polls)> Devices = new();
    private static readonly ConcurrentDictionary<string, Family> RefreshTokens = new();                   // live refresh token → family
    private static readonly ConcurrentDictionary<string, Family> Spent = new();                           // rotated-away tokens
    private static readonly ConcurrentDictionary<string, (string Resource, DateTimeOffset Expires)> AccessTokens = new();
    private static int s_refreshes, s_reuse, s_unauthorized;

    private static string Token(string prefix) => prefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public static void Map(WebApplication app)
    {
        string Base(HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host}";

        // The MCP endpoint is protected: a valid, unexpired token issued for this resource (RFC 8707).
        app.Use(async (http, next) =>
        {
            if (http.Request.Path.StartsWithSegments("/mcp"))
            {
                var header = http.Request.Headers.Authorization.ToString();
                var token = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header[7..] : null;
                if (token is null || !AccessTokens.TryGetValue(token, out var grant) || grant.Expires < DateTimeOffset.UtcNow
                    || grant.Resource != Base(http) + "/mcp")
                {
                    Interlocked.Increment(ref s_unauthorized);
                    http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    http.Response.Headers.WWWAuthenticate = $"Bearer resource_metadata=\"{Base(http)}/.well-known/oauth-protected-resource/mcp\"";
                    await http.Response.WriteAsJsonAsync(new { error = "unauthorized", error_description = "Authentication required." });
                    return;
                }
            }

            await next(http);
        });

        app.MapGet("/.well-known/oauth-protected-resource/mcp", (HttpContext http) => Results.Json(new
        {
            resource = Base(http) + "/mcp", authorization_servers = new[] { Base(http) + "/" }, scopes_supported = new[] { "flights:search", "bookings:read" },
        }));
        app.MapGet("/.well-known/oauth-authorization-server", (HttpContext http) => Results.Json(new
        {
            issuer = Base(http) + "/", token_endpoint = Base(http) + "/token", device_authorization_endpoint = Base(http) + "/device_authorization",
            authorization_endpoint = Base(http) + "/authorize", authorization_response_iss_parameter_supported = true,
            registration_endpoint = Base(http) + "/register", scopes_supported = new[] { "flights:search", "bookings:read" },
            grant_types_supported = new[] { "urn:ietf:params:oauth:grant-type:device_code", "refresh_token" },
            token_endpoint_auth_methods_supported = new[] { "none" },
        }));
        app.MapPost("/register", async (HttpContext http) =>
        {
            var body = await http.Request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>();
            if (body?["redirect_uris"] is not System.Text.Json.Nodes.JsonArray { Count: > 0 })   // as some real servers do: required even for the device flow
                return Results.Json(new { error = "invalid_client_metadata", error_description = "redirect_uris: expected array" }, statusCode: 400);
            var id = Token("client-");
            Clients[id] = body!["redirect_uris"]![0]!.GetValue<string>();
            return Results.Json(new { client_id = id, token_endpoint_auth_method = "none" }, statusCode: 201);
        });
        // The person signs in and approves at once (the test is the browser): back to the registered redirect, exactly.
        app.MapGet("/authorize", (HttpContext http) =>
        {
            var q = http.Request.Query;
            if (!Clients.TryGetValue(q["client_id"].ToString(), out var registered) || registered != q["redirect_uri"].ToString())
                return Results.BadRequest("unknown client or redirect_uri");
            if (q["response_type"] != "code" || q["code_challenge_method"] != "S256" || string.IsNullOrEmpty(q["code_challenge"]))
                return Results.BadRequest("PKCE S256 is required");
            var code = Token("code-");
            Codes[code] = (q["client_id"].ToString(), registered, q["code_challenge"].ToString(), q["resource"].ToString(), q["scope"].ToString());
            return Results.Redirect($"{registered}?code={code}&state={Uri.EscapeDataString(q["state"].ToString())}&iss={Uri.EscapeDataString(Base(http) + "/")}");
        });
        app.MapPost("/device_authorization", async (HttpContext http) =>
        {
            var form = await http.Request.ReadFormAsync();
            if (!Clients.ContainsKey(form["client_id"].ToString())) return Results.Json(new { error = "invalid_client" }, statusCode: 401);
            var device = Token("device-");
            var user = Convert.ToHexString(RandomNumberGenerator.GetBytes(4));
            Devices[device] = (form["client_id"].ToString(), form["resource"].ToString(), form["scope"].ToString(), 0);
            return Results.Json(new
            {
                device_code = device, user_code = user, verification_uri = Base(http) + "/device", verification_uri_complete = $"{Base(http)}/device?user_code={user}",
                interval = 1, expires_in = 60,
            });
        });
        app.MapPost("/token", async (HttpContext http) =>
        {
            var form = await http.Request.ReadFormAsync();
            var resource = form["resource"].ToString();
            if (resource != Base(http) + "/mcp") return Results.Json(new { error = "invalid_target" }, statusCode: 400);
            switch (form["grant_type"].ToString())
            {
                case "urn:ietf:params:oauth:grant-type:device_code":
                {
                    if (!Devices.TryGetValue(form["device_code"].ToString(), out var device) || device.ClientId != form["client_id"].ToString())
                        return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
                    if (device.Polls == 0)
                    {
                        Devices[form["device_code"].ToString()] = device with { Polls = 1 };
                        return Results.Json(new { error = "authorization_pending" }, statusCode: 400);
                    }

                    Devices.TryRemove(form["device_code"].ToString(), out _);
                    return Issue(new Family(device.ClientId, device.Resource, device.Scope));
                }

                case "authorization_code":
                {
                    if (!Codes.TryRemove(form["code"].ToString(), out var grant) || grant.ClientId != form["client_id"].ToString()
                        || grant.Redirect != form["redirect_uri"].ToString() || grant.Resource != resource)
                        return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
                    var challenge = Convert.ToBase64String(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(form["code_verifier"].ToString())))
                        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
                    if (challenge != grant.Challenge) return Results.Json(new { error = "invalid_grant", error_description = "PKCE verification failed" }, statusCode: 400);
                    return Issue(new Family(grant.ClientId, grant.Resource, grant.Scope));
                }

                case "refresh_token":
                {
                    var presented = form["refresh_token"].ToString();
                    if (Spent.TryGetValue(presented, out var reused))
                    {
                        reused.Revoked = true;   // reuse detected: the whole family is revoked
                        Interlocked.Increment(ref s_reuse);
                        return Results.Json(new { error = "invalid_grant", error_description = "refresh token reuse detected" }, statusCode: 400);
                    }

                    if (!RefreshTokens.TryRemove(presented, out var family) || family.Revoked || family.ClientId != form["client_id"].ToString())
                        return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
                    Spent[presented] = family;
                    Interlocked.Increment(ref s_refreshes);
                    return Issue(family);
                }

                default:
                    return Results.Json(new { error = "unsupported_grant_type" }, statusCode: 400);
            }
        });
        app.MapGet("/fixture/oauth", () => Results.Json(new
        {
            registrations = Clients.Count, refreshes = s_refreshes, reuseDetected = s_reuse, unauthorized = s_unauthorized, liveRefreshTokens = RefreshTokens.Count,
        }));
    }

    private static IResult Issue(Family family)
    {
        var refresh = Token("refresh-");
        var access = Token("access-");
        RefreshTokens[refresh] = family;
        AccessTokens[access] = (family.Resource, DateTimeOffset.UtcNow.AddMinutes(5));
        return Results.Json(new { access_token = access, token_type = "Bearer", expires_in = 300, refresh_token = refresh, scope = family.Scope });
    }
}
