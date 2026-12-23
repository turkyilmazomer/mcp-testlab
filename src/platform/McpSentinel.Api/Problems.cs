using McpSentinel.Application.Common;
using McpSentinel.Domain.Common;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace McpSentinel.Api;

/// <summary>
/// RFC 9457 Problem Details with stable <c>type</c> URIs (ARCHITECTURE §15). Domain and application errors are typed
/// exceptions with a stable code; anything else is a 500 without detail.
/// </summary>
internal static class Problems
{
    public static string TypeOf(string code) => "urn:mcp-sentinel:problem:" + code;

    public static Task WriteAsync(HttpContext http, int status, string code, string detail) =>
        Results.Problem(detail: detail, statusCode: status, type: TypeOf(code)).ExecuteAsync(http);

    internal sealed class Handler(IProblemDetailsService problems, ILogger<Handler> logger) : IExceptionHandler
    {
        /// <summary>Authorization denials are audited (SECURITY §9) in their own transaction: the denied change is discarded.</summary>
        private async Task AuditDenialAsync(HttpContext http, AccessDeniedException denied, CancellationToken ct)
        {
            try
            {
                var unitOfWork = http.RequestServices.GetRequiredService<IUnitOfWork>();
                unitOfWork.DiscardChanges();
                var project = http.Items.TryGetValue(Auth.AccessRules.ProjectItem, out var p) ? (p as Application.Iam.ProjectRef)?.Id : null;
                await http.RequestServices.GetRequiredService<Application.Audit.AuditLog>().RecordAsync("authorization.denied", "endpoint",
                    $"{http.Request.Method} {http.Request.Path}", project, new { denied.Code }, Domain.Audit.AuditOutcome.Denied, ct: ct);
                await unitOfWork.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Could not audit an authorization denial");
            }
        }

        public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
        {
            var (status, code) = exception switch
            {
                AccessDeniedException e => (StatusCodes.Status403Forbidden, e.Code),
                AuthenticationFailedException e => (StatusCodes.Status401Unauthorized, e.Code),
                NotFoundException e => (StatusCodes.Status404NotFound, e.Code),
                RequestValidationException e => (StatusCodes.Status400BadRequest, e.Code),
                ConflictException e => (StatusCodes.Status409Conflict, e.Code),
                PreconditionFailedException e => (StatusCodes.Status412PreconditionFailed, e.Code),
                PreconditionRequiredException e => (StatusCodes.Status428PreconditionRequired, e.Code),
                DomainException e => (StatusCodes.Status400BadRequest, e.Code),
                BadHttpRequestException => (StatusCodes.Status400BadRequest, "bad-request"),
                _ => (0, ""),
            };
            if (status == 0) return false;
            if (exception is AccessDeniedException denied) await AuditDenialAsync(http, denied, ct);

            http.Response.StatusCode = status;
            return await problems.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = http,
                Exception = exception,
                ProblemDetails = new ProblemDetails
                {
                    Status = status,
                    Type = TypeOf(code),
                    Title = code,
                    Detail = exception is BadHttpRequestException ? "The request body or parameters are invalid." : exception.Message,
                },
            });
        }
    }
}
