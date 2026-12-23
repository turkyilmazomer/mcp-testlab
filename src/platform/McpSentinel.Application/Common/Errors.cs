namespace McpSentinel.Application.Common;

/// <summary>
/// Application errors with a stable code. The Api maps each type to one HTTP status and the code to a stable Problem
/// Details <c>type</c> (ARCHITECTURE §15); nothing else about the exception reaches the client.
/// </summary>
public abstract class ApplicationError(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>The caller is authenticated but lacks a permission (HTTP 403).</summary>
public sealed class AccessDeniedException(string code, string message) : ApplicationError(code, message);

/// <summary>Who the caller is could not be established (a wrong user name or password): HTTP 401.</summary>
public sealed class AuthenticationFailedException(string code, string message) : ApplicationError(code, message);

/// <summary>The resource does not exist or is not visible to the caller (HTTP 404).</summary>
public sealed class NotFoundException(string code, string message) : ApplicationError(code, message);

/// <summary>The request is malformed or not allowed as asked (HTTP 400).</summary>
public sealed class RequestValidationException(string code, string message) : ApplicationError(code, message);

/// <summary>Thrown by persistence ports when a unique key already exists (another request won a race).</summary>
public sealed class DuplicateKeyException(string message, Exception inner) : Exception(message, inner);

/// <summary>The request conflicts with the current state (HTTP 409), e.g. a duplicate key or removing the last owner.</summary>
public sealed class ConflictException(string code, string message) : ApplicationError(code, message);

/// <summary>The If-Match version is stale (HTTP 412): someone else changed the resource first.</summary>
public sealed class PreconditionFailedException(string message) : ApplicationError("precondition-failed", message);

/// <summary>An update of a versioned resource without If-Match (HTTP 428): lost updates are never silent.</summary>
public sealed class PreconditionRequiredException(string message) : ApplicationError("precondition-required", message);

/// <summary>Thrown by persistence when a row changed since it was read (rowversion mismatch).</summary>
public sealed class ConcurrencyConflictException(string message, Exception inner) : Exception(message, inner);
