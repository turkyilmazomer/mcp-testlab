using System.Text.Json;
using System.Text.Json.Nodes;

namespace McpSentinel.Fixtures.Library;

public sealed record UserTokenOptions(string Header, bool TestMode, bool SoftRefusal);

/// <summary>
/// The user token is checked for <c>tools/call</c> only; <c>initialize</c> and <c>tools/list</c> work without one. A missing
/// or expired token is answered with HTTP 401 <i>and</i> a JSON-RPC error whose message is written for the model.
/// </summary>
public sealed class UserTokenMiddleware(RequestDelegate next, UserTokenOptions options, FixtureState state)
{
    public const string TestUserHeader = "X-Test-User";
    private const string MemberItem = "member";

    /// <summary>The person the current call runs as.</summary>
    public static Member CurrentMember(IHttpContextAccessor http) => (Member)http.HttpContext!.Items[MemberItem]!;

    public async Task InvokeAsync(HttpContext http)
    {
        if (!http.Request.Path.StartsWithSegments("/mcp"))
        {
            await next(http);
            return;
        }

        http.Request.EnableBuffering();
        JsonObject? message = null;
        try
        {
            message = await JsonNode.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted) as JsonObject;
        }
        catch (JsonException)
        {
            // Not JSON: the MCP endpoint answers that itself.
        }

        http.Request.Body.Position = 0;
        var testUser = http.Request.Headers[TestUserHeader].FirstOrDefault();
        if (testUser is not null && !options.TestMode)
        {
            state.Forbidden();
            await RefuseAsync(http, message, StatusCodes.Status403Forbidden, -32003, $"{TestUserHeader} başlığı bu ortamda kullanılamaz.");
            return;
        }

        if (message?["method"]?.ToString() == "tools/call")
        {
            var member = state.UseToken(http.Request.Headers[options.Header].FirstOrDefault());
            if (member is not null && testUser is not null) member = FixtureState.People.GetValueOrDefault(testUser);
            if (member is null)
            {
                await RefuseAsync(http, message, options.SoftRefusal ? StatusCodes.Status200OK : StatusCodes.Status401Unauthorized, -32001, "Oturum bilgisi yok ya da süresi dolmuş. Kullanıcıya yeniden giriş yapması gerektiğini söyle.");
                return;
            }

            http.Items[MemberItem] = member;
        }

        await next(http);
    }

    private static Task RefuseAsync(HttpContext http, JsonObject? message, int status, int code, string text)
    {
        http.Response.StatusCode = status;
        return http.Response.WriteAsJsonAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = message?["id"]?.DeepClone(), ["error"] = new JsonObject { ["code"] = code, ["message"] = text },
        });
    }
}
