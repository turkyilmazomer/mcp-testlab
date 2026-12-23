using System.Net;

namespace McpSentinel.Cli.Remote;

/// <summary>
/// Honours the platform's rate limits (SECURITY §5): a 429 is retried after its <c>Retry-After</c> (at most
/// <see cref="MaxRetries"/> times, each wait capped at a minute). The limiter refuses before any endpoint runs, so a retry
/// is safe for every method; a pipeline whose CI token is busy waits instead of failing.
/// </summary>
internal sealed class RateLimitRetryHandler(HttpMessageHandler inner, Func<TimeSpan, CancellationToken, Task>? delay = null) : DelegatingHandler(inner)
{
    public const int MaxRetries = 5;

    private static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(1);
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        for (var retry = 0; ; retry++)
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.TooManyRequests || retry == MaxRetries) return response;
            var wait = response.Headers.RetryAfter switch
            {
                { Delta: { } delta } => delta,
                { Date: { } date } => date - DateTimeOffset.UtcNow,
                _ => TimeSpan.FromSeconds(1 << retry),
            };
            response.Dispose();
            await _delay(wait < TimeSpan.Zero ? TimeSpan.Zero : wait > MaxWait ? MaxWait : wait, cancellationToken).ConfigureAwait(false);
        }
    }
}
