using McpSentinel.Contracts.Workers;
using McpSentinel.Orchestration;
using McpSentinel.Orchestration.OAuth;

namespace McpSentinel.Worker;

/// <summary>
/// The worker's side of the platform's single-flight token broker (ADR-022, M9.2): asks for an access token; when granted
/// the refresh, refreshes (through the job's egress policy) and hands the result back at once — the rotated credential
/// included — so no refresh token is ever presented twice. Waits while another worker refreshes.
/// </summary>
public sealed class PlatformOAuthBroker(PlatformClient platform, JobPackage package, Func<TimeSpan, CancellationToken, Task>? delay = null) : IOAuthTokenBroker
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(1);
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public async Task<string> AccessTokenAsync(string secretName, Func<OAuthCredential, CancellationToken, Task<AccessGrant>> refresh, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 90; attempt++)   // a grant lasts 60 s: a worker that died with it is outlived
        {
            OAuthTokenResponse answer;
            try
            {
                answer = await platform.OAuthTokenAsync(package.JobId, package.LeaseToken, secretName, ct).ConfigureAwait(false);
            }
            catch (PlatformException ex) when (ex.Code == "token-refresh-in-progress")
            {
                await _delay(Wait, ct).ConfigureAwait(false);
                continue;
            }
            catch (PlatformException ex) when (ex.Code == "oauth-sign-in-invalid")
            {
                throw new ConfigurationException($"The OAuth sign-in in secret '{secretName}' is no longer valid: sign in again and store the new credential.");
            }

            if (answer.AccessToken is { } cached) return cached;
            var credential = OAuthCredentialJson.TryParse(answer.Credential ?? "")
                             ?? throw new ConfigurationException($"Secret '{secretName}' does not hold a delegated OAuth credential (the JSON of `sentinel auth export`).");
            var grantId = answer.GrantId ?? throw new InvalidOperationException("The token broker answered neither a token nor a grant.");
            AccessGrant grant;
            try
            {
                grant = await refresh(credential, ct).ConfigureAwait(false);
            }
            catch (OAuthException ex) when (ex.Error is "invalid_grant" or "invalid_client" or "unauthorized_client")
            {
                await platform.OAuthTokenCompleteAsync(package.JobId, secretName,
                    new OAuthTokenCompletion(package.LeaseToken, grantId, null, null, null, ex.Error), CancellationToken.None).ConfigureAwait(false);
                throw new ConfigurationException($"The OAuth sign-in in secret '{secretName}' was refused ({ex.Error}): sign in again and store the new credential.");
            }

            // The rotated credential is reported even if this job is being cancelled: otherwise the sign-in would be lost.
            await platform.OAuthTokenCompleteAsync(package.JobId, secretName, new OAuthTokenCompletion(package.LeaseToken, grantId, grant.AccessToken,
                grant.ExpiresUtc.UtcDateTime, grant.Rotated ? OAuthCredentialJson.Serialize(grant.Credential) : null, null), CancellationToken.None).ConfigureAwait(false);
            return grant.AccessToken;
        }

        throw new ConfigurationException($"The OAuth token for '{secretName}' could not be obtained: another worker held the refresh for too long.");
    }
}
