namespace McpSentinel.Protocol;

/// <summary>
/// Request headers that can be renewed while a run goes on (a short-lived token). Shared by all sessions of a server
/// environment, so the renewal of one test is there for the next.
/// </summary>
public sealed class EndpointCredentials(IReadOnlyDictionary<string, string> headers, Func<CancellationToken, Task<IReadOnlyDictionary<string, string>?>> renew)
{
    private volatile IReadOnlyDictionary<string, string> _headers = headers;

    public IReadOnlyDictionary<string, string> Headers => _headers;

    /// <summary>Asks for new headers. False when there are none: the refusal stands.</summary>
    public async Task<bool> RenewAsync(CancellationToken cancellationToken)
    {
        if (await renew(cancellationToken).ConfigureAwait(false) is not { } renewed) return false;
        _headers = renewed;
        return true;
    }
}

/// <summary>Puts the endpoint's own headers on every request, as they are at that moment.</summary>
internal sealed class EndpointHeadersHandler(ServerEndpoint endpoint, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        foreach (var (name, value) in endpoint.CurrentHeaders)
        {
            request.Headers.Remove(name);
            request.Headers.TryAddWithoutValidation(name, value);
        }

        return base.SendAsync(request, cancellationToken);
    }
}
