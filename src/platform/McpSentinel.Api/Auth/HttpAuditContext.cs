using System.Diagnostics;
using McpSentinel.Application.Audit;
using McpSentinel.Application.Iam;

namespace McpSentinel.Api.Auth;

/// <summary>
/// Audit context of an HTTP request. The source address is the connection's remote address; behind a reverse proxy the
/// forwarded-headers middleware must be configured for the proxy (deployment), or this is the proxy's address.
/// </summary>
internal sealed class HttpAuditContext(IHttpContextAccessor accessor) : IAuditContext
{
    public Caller? Caller
    {
        get
        {
            var http = accessor.HttpContext;
            return http?.User.FindFirst(SentinelClaims.UserId) is null ? null : http.GetCaller();
        }
    }

    public string? CorrelationId => Activity.Current?.TraceId.ToHexString() ?? accessor.HttpContext?.TraceIdentifier;

    public string? SourceAddress => accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();
}
