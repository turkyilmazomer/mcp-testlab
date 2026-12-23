using System.Security.Cryptography;
using System.Text;
using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Registry;

/// <summary>Preparing (a worker finds the authorization server) → AwaitingUser (the person signs in) → CodeReceived → Exchanging → Completed | Failed.</summary>
public enum OAuthSignInStatus { Preparing, AwaitingUser, CodeReceived, Exchanging, Completed, Failed }

/// <summary>
/// A delegated OAuth sign-in started from the dashboard (ADR-022): the person is sent to the MCP server's own sign-in
/// page and comes back to the platform, which stores the credential as the environment's secret. Every call to the
/// authorization server (metadata, client registration, code exchange) is made by a worker of the environment's pool,
/// through its egress rules: the Api never contacts it (ADR-004). The PKCE verifier and the code are kept encrypted;
/// the state is kept as a hash only, and the code is exchanged only for the person who started the sign-in.
/// </summary>
public sealed class OAuthSignIn : VersionedAggregate
{
    /// <summary>A sign-in not finished in this time is refused (the authorization code itself lives for minutes only).</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private OAuthSignIn() { }

    public Guid ProjectId { get; private set; }
    public Guid ServerEnvironmentId { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public OAuthSignInStatus Status { get; private set; }

    /// <summary>The job of the current step on a worker (prepare, then exchange).</summary>
    public Guid JobId { get; private set; }

    /// <summary>The MCP server's address: the resource the tokens are bound to (RFC 8707).</summary>
    public string Resource { get; private set; } = "";
    public string Scopes { get; private set; } = "";
    public string RedirectUri { get; private set; } = "";

    /// <summary>The secret that receives the credential, referenced by the environment's <c>auth.refreshToken</c>.</summary>
    public string SecretName { get; private set; } = "";

    public string? AuthorizationUrl { get; private set; }
    public byte[]? StateHash { get; private set; }
    public string? ClientId { get; private set; }
    public string? Issuer { get; private set; }
    public string? TokenEndpoint { get; private set; }
    public bool IssuerInResponse { get; private set; }
    public byte[]? VerifierCiphertext { get; private set; }
    public byte[]? CodeCiphertext { get; private set; }
    public string? ReturnedIssuer { get; private set; }
    public string? Error { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? CompletedUtc { get; private set; }

    public bool IsFinished => Status is OAuthSignInStatus.Completed or OAuthSignInStatus.Failed;

    public IReadOnlyList<string> ScopeList => Scopes.Length == 0 ? [] : Scopes.Split(' ');

    public static OAuthSignIn Start(Guid projectId, Guid serverEnvironmentId, Guid userId, Guid jobId, string resource, IEnumerable<string> scopes,
        string redirectUri, string secretName, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, ServerEnvironmentId = serverEnvironmentId, RequestedByUserId = userId, JobId = jobId,
        Status = OAuthSignInStatus.Preparing, Resource = resource, Scopes = string.Join(' ', scopes), RedirectUri = redirectUri,
        SecretName = Ops.Secret.ValidName(secretName), CreatedUtc = Guard.Utc(nowUtc),
    };

    public static byte[] HashState(string state) => SHA256.HashData(Encoding.UTF8.GetBytes(state));

    public bool IsExpired(DateTime nowUtc) => !IsFinished && Guard.Utc(nowUtc) - CreatedUtc > Lifetime;

    /// <summary>The worker found the authorization server and built the sign-in address.</summary>
    public void Prepared(string authorizationUrl, string state, byte[] verifierCiphertext, string clientId, string issuer, string tokenEndpoint, bool issuerInResponse)
    {
        Require(OAuthSignInStatus.Preparing);
        (AuthorizationUrl, StateHash, VerifierCiphertext, ClientId, Issuer, TokenEndpoint, IssuerInResponse) =
            (authorizationUrl, HashState(state), verifierCiphertext, clientId, issuer, tokenEndpoint, issuerInResponse);
        Status = OAuthSignInStatus.AwaitingUser;
    }

    /// <summary>The browser came back with a code. The state matched (the caller found this sign-in by its hash).</summary>
    public void CodeReturned(byte[] codeCiphertext, string? issuer)
    {
        Require(OAuthSignInStatus.AwaitingUser);
        (CodeCiphertext, ReturnedIssuer) = (codeCiphertext, issuer);
        Status = OAuthSignInStatus.CodeReceived;
    }

    /// <summary>The person who started the sign-in confirmed it on the dashboard: a worker exchanges the code.</summary>
    public void Exchange(Guid userId, Guid jobId)
    {
        Require(OAuthSignInStatus.CodeReceived);
        if (userId != RequestedByUserId) throw new DomainException("not-your-sign-in", "Only the person who started this sign-in can finish it.");
        JobId = jobId;
        Status = OAuthSignInStatus.Exchanging;
    }

    public void Complete(DateTime nowUtc)
    {
        Require(OAuthSignInStatus.Exchanging);
        (CodeCiphertext, VerifierCiphertext) = (null, null);   // single use: nothing reusable stays
        Status = OAuthSignInStatus.Completed;
        CompletedUtc = Guard.Utc(nowUtc);
    }

    public void Fail(string error, DateTime nowUtc)
    {
        if (IsFinished) return;
        (CodeCiphertext, VerifierCiphertext) = (null, null);
        Error = error.Length > 1000 ? error[..1000] : error;
        Status = OAuthSignInStatus.Failed;
        CompletedUtc = Guard.Utc(nowUtc);
    }

    private void Require(OAuthSignInStatus expected)
    {
        if (Status != expected)
            throw new DomainException("oauth-sign-in-state", $"The sign-in is {Status.ToString().ToLowerInvariant()}, not {expected.ToString().ToLowerInvariant()}.");
    }
}
