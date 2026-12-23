using McpSentinel.Application.Registry;
using McpSentinel.Application.Workers;
using McpSentinel.Domain.Registry;
using Microsoft.EntityFrameworkCore;

namespace McpSentinel.Infrastructure.Stores;

internal sealed partial class PlatformStore : IOAuthTokenStore, IOAuthSignInStore
{
    public Task<OAuthTokenState?> GetAsync(Guid serverEnvironmentId, string secretName, CancellationToken ct) =>
        db.OAuthTokenStates.SingleOrDefaultAsync(s => s.ServerEnvironmentId == serverEnvironmentId && s.SecretName == secretName, ct);

    public void Add(OAuthTokenState state) => db.OAuthTokenStates.Add(state);

    public void Add(OAuthSignIn signIn) => db.OAuthSignIns.Add(signIn);

    public Task<OAuthSignIn?> GetOAuthSignInAsync(Guid projectId, Guid signInId, CancellationToken ct) =>
        db.OAuthSignIns.SingleOrDefaultAsync(s => s.ProjectId == projectId && s.Id == signInId, ct);

    public Task<OAuthSignIn?> OAuthSignInOfJobAsync(Guid jobId, CancellationToken ct) => db.OAuthSignIns.SingleOrDefaultAsync(s => s.JobId == jobId, ct);

    public Task<OAuthSignIn?> FindOAuthSignInByStateAsync(byte[] stateHash, CancellationToken ct) =>
        db.OAuthSignIns.SingleOrDefaultAsync(s => s.StateHash == stateHash, ct);
}
