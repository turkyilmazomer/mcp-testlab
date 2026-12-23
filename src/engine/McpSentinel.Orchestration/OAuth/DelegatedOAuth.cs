using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace McpSentinel.Orchestration.OAuth;

/// <summary>
/// A person's delegated OAuth 2.1 credential for one MCP server (ADR-022): the refresh token and what is needed to use it.
/// Never written to a report, a trace or a log.
/// </summary>
public sealed record OAuthCredential
{
    /// <summary>The MCP server URL (RFC 8707 resource): the token is bound to it.</summary>
    public required string Resource { get; init; }
    public required string Issuer { get; init; }
    public required string TokenEndpoint { get; init; }
    public required string ClientId { get; init; }
    public required string RefreshToken { get; init; }
    public IReadOnlyList<string> Scopes { get; init; } = [];
    public DateTimeOffset ObtainedUtc { get; init; }
}

/// <summary>Where rotated refresh tokens are kept: a file on a developer's machine, or the platform's secret store.</summary>
public interface IOAuthCredentialStore
{
    Task<OAuthCredential?> GetAsync(string resource, CancellationToken ct);

    Task SaveAsync(OAuthCredential credential, CancellationToken ct);

    Task<bool> RemoveAsync(string resource, CancellationToken ct);
}

/// <summary>
/// Local mode: one JSON file per user (default <c>~/.config/mcp-sentinel/oauth-credentials.json</c>, or
/// <c>SENTINEL_OAUTH_CREDENTIALS</c>), readable by the user only (0600 on Unix). It holds refresh tokens, like a CLI's
/// login cache; delete it (or <c>sentinel auth logout</c>) to forget them.
/// </summary>
public sealed class FileOAuthCredentialStore(string? path = null) : IOAuthCredentialStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private string? _path = path ?? Environment.GetEnvironmentVariable("SENTINEL_OAUTH_CREDENTIALS");

    public string Path => _path ??= UserFiles.SignInFile("oauth-credentials.json", "SENTINEL_OAUTH_CREDENTIALS");

    public async Task<OAuthCredential?> GetAsync(string resource, CancellationToken ct) =>
        (await ReadAsync(ct).ConfigureAwait(false)).GetValueOrDefault(Key(resource));

    public async Task SaveAsync(OAuthCredential credential, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = await ReadAsync(ct).ConfigureAwait(false);
            all[Key(credential.Resource)] = credential;
            await WriteAsync(all, ct).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    public async Task<bool> RemoveAsync(string resource, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = await ReadAsync(ct).ConfigureAwait(false);
            if (!all.Remove(Key(resource))) return false;
            await WriteAsync(all, ct).ConfigureAwait(false);
            return true;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static string Key(string resource) => resource.TrimEnd('/');

    private async Task<Dictionary<string, OAuthCredential>> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(Path)) return new(StringComparer.Ordinal);
        await using var stream = File.OpenRead(Path);
        return await JsonSerializer.DeserializeAsync<Dictionary<string, OAuthCredential>>(stream, Json, ct).ConfigureAwait(false) ?? new(StringComparer.Ordinal);
    }

    private async Task WriteAsync(Dictionary<string, OAuthCredential> all, CancellationToken ct)
    {
        var directory = System.IO.Path.GetDirectoryName(Path)!;
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var temporary = Path + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        await using (var stream = new FileStream(temporary, options))
            await JsonSerializer.SerializeAsync(stream, all, Json, ct).ConfigureAwait(false);
        File.Move(temporary, Path, overwrite: true);   // a crash never leaves a half-written file
    }
}

/// <summary>Where this user's sign-ins are kept on a developer's machine.</summary>
public static class UserFiles
{
    /// <summary>
    /// A file in the user's own folder (<c>~/.config/mcp-sentinel</c>). Never a path relative to the current folder: a
    /// home folder that does not exist yet is created, and without any home folder the file must be named — otherwise
    /// tokens would be written into whatever folder the command ran in, such as a repository.
    /// </summary>
    public static string SignInFile(string name, string variable)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(home) || !Path.IsPathRooted(home))
            throw new ConfigurationException($"This user has no home folder, so there is no private place to keep a sign-in. Set {variable} to the file to use.");
        return Path.Combine(home, ".config", "mcp-sentinel", name);
    }
}

/// <summary>An OAuth error answer (RFC 6749 §5.2), e.g. <c>invalid_grant</c> when a refresh token was revoked or reused.</summary>
public sealed class OAuthException(string error, string message) : Exception(message)
{
    public string Error { get; } = error;
}

/// <summary>What the authorization server publishes (RFC 8414), as far as Sentinel needs it.</summary>
public sealed record AuthorizationServer(string Issuer, string TokenEndpoint, string? DeviceAuthorizationEndpoint, string? RegistrationEndpoint,
    IReadOnlyList<string> ScopesSupported)
{
    public string? AuthorizationEndpoint { get; init; }

    /// <summary>The server adds <c>iss</c> to the authorization response (RFC 9207): Sentinel then requires it to match.</summary>
    public bool IssuerInResponse { get; init; }
}

/// <summary>A started browser sign-in (authorization code with PKCE, RFC 7636): open <see cref="Url"/>, keep the rest.</summary>
public sealed record BrowserAuthorization(Uri Url, string State, string CodeVerifier, Uri RedirectUri);

/// <summary>A device authorization (RFC 8628 §3.2): what the person opens and types.</summary>
public sealed record DeviceAuthorization(string DeviceCode, string UserCode, string VerificationUri, string? VerificationUriComplete, int IntervalSeconds,
    int ExpiresInSeconds);

/// <summary>An access token for one connection, and the refresh token to keep (rotated or not).</summary>
public sealed record AccessGrant(string AccessToken, DateTimeOffset ExpiresUtc, OAuthCredential Credential, bool Rotated);

/// <summary>
/// The OAuth 2.1 client side of the MCP authorization specification (ADR-022): protected resource metadata (RFC 9728),
/// authorization server metadata (RFC 8414), dynamic client registration (RFC 7591), device authorization (RFC 8628) and
/// refresh with the resource indicator (RFC 8707). Every request goes through the given handler (central mode: the
/// egress policy). No redirects are followed.
/// </summary>
public sealed class DelegatedOAuthClient(HttpMessageHandler? handler = null, TimeProvider? clock = null) : IDisposable
{
    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false }, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(30) };
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public void Dispose() => _http.Dispose();

    /// <summary>The authorization server of an MCP server, from its protected resource metadata.</summary>
    public async Task<AuthorizationServer> DiscoverAsync(Uri mcpUrl, CancellationToken ct)
    {
        var path = mcpUrl.AbsolutePath.TrimEnd('/');
        var resource = await GetJsonAsync(new Uri(mcpUrl, "/.well-known/oauth-protected-resource" + path), ct).ConfigureAwait(false)
                       ?? await GetJsonAsync(new Uri(mcpUrl, "/.well-known/oauth-protected-resource"), ct).ConfigureAwait(false)
                       ?? throw new OAuthException("no_metadata", $"{mcpUrl} publishes no OAuth protected resource metadata (RFC 9728).");
        var issuer = resource["authorization_servers"]?.AsArray().FirstOrDefault()?.GetValue<string>()
                     ?? throw new OAuthException("no_metadata", "The protected resource metadata names no authorization server.");
        var issuerUri = new Uri(issuer);
        var issuerPath = issuerUri.AbsolutePath.TrimEnd('/');
        var metadata = await GetJsonAsync(new Uri(issuerUri, "/.well-known/oauth-authorization-server" + issuerPath), ct).ConfigureAwait(false)
                       ?? await GetJsonAsync(new Uri(issuerUri, "/.well-known/openid-configuration" + issuerPath), ct).ConfigureAwait(false)
                       ?? throw new OAuthException("no_metadata", $"The authorization server {issuer} publishes no metadata (RFC 8414).");
        if (!string.Equals(metadata["issuer"]?.GetValue<string>()?.TrimEnd('/'), issuer.TrimEnd('/'), StringComparison.Ordinal))
            throw new OAuthException("issuer_mismatch", $"The metadata of {issuer} names another issuer (RFC 8414 §3.3).");
        return new AuthorizationServer(issuer,
            metadata["token_endpoint"]?.GetValue<string>() ?? throw new OAuthException("no_metadata", "The authorization server has no token endpoint."),
            metadata["device_authorization_endpoint"]?.GetValue<string>(), metadata["registration_endpoint"]?.GetValue<string>(),
            [.. (metadata["scopes_supported"]?.AsArray() ?? []).Select(s => s!.GetValue<string>())])
        {
            AuthorizationEndpoint = metadata["authorization_endpoint"]?.GetValue<string>(),
            IssuerInResponse = metadata["authorization_response_iss_parameter_supported"]?.GetValue<bool>() == true,
        };
    }

    /// <summary>
    /// Registers a public client (RFC 7591) and returns its client id: for the browser sign-in with its loopback
    /// <paramref name="redirectUri"/>, or, without one, for the device flow.
    /// </summary>
    public async Task<string> RegisterAsync(AuthorizationServer server, IReadOnlyList<string> scopes, CancellationToken ct, Uri? redirectUri = null)
    {
        var endpoint = server.RegistrationEndpoint ?? throw new OAuthException("registration_unsupported",
            "The authorization server does not offer dynamic client registration: configure auth.clientId with a pre-registered client.");
        var body = new JsonObject
        {
            ["client_name"] = "MCP TestLab",
            // Some servers require redirect_uris even for a device-flow client: then a loopback URI (RFC 8252 §7.3), never used.
            ["redirect_uris"] = new JsonArray((redirectUri ?? new Uri("http://127.0.0.1/callback")).ToString()),
            ["grant_types"] = redirectUri is null
                ? new JsonArray("urn:ietf:params:oauth:grant-type:device_code", "refresh_token")
                : new JsonArray("authorization_code", "refresh_token"),
            ["token_endpoint_auth_method"] = "none",
            ["software_id"] = "mcp-sentinel",
        };
        if (scopes.Count > 0) body["scope"] = string.Join(' ', scopes);
        if (redirectUri is not null) body["response_types"] = new JsonArray("code");
        using var response = await _http.PostAsJsonAsync(Https(endpoint), body, ct).ConfigureAwait(false);
        var json = await ReadAsync(response, ct).ConfigureAwait(false);
        return json["client_id"]?.GetValue<string>() ?? throw new OAuthException("registration_failed", "The registration answer has no client_id.");
    }

    /// <summary>The URL the person opens to sign in (authorization code with PKCE S256, state, resource indicator).</summary>
    public static BrowserAuthorization StartBrowserAuthorization(AuthorizationServer server, string clientId, IReadOnlyList<string> scopes, Uri resource, Uri redirectUri)
    {
        var endpoint = server.AuthorizationEndpoint ?? throw new OAuthException("authorization_code_unsupported", "The authorization server has no authorization endpoint.");
        var verifier = Base64Url(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        var query = new Dictionary<string, string?>
        {
            ["response_type"] = "code", ["client_id"] = clientId, ["redirect_uri"] = redirectUri.ToString(), ["state"] = state,
            ["code_challenge"] = challenge, ["code_challenge_method"] = "S256", ["resource"] = resource.ToString(),
            ["scope"] = scopes.Count > 0 ? string.Join(' ', scopes) : null,
        };
        var url = Https(endpoint) + (endpoint.Contains('?', StringComparison.Ordinal) ? "&" : "?")
                  + string.Join('&', query.Where(q => q.Value is not null).Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value!)}"));
        return new BrowserAuthorization(new Uri(url), state, verifier, redirectUri);
    }

    /// <summary>
    /// The redirect came back: checks state (CSRF) and, when the server promises it, the issuer (RFC 9207, mix-up), then
    /// exchanges the code with the PKCE verifier.
    /// </summary>
    public async Task<OAuthCredential> CompleteBrowserAuthorizationAsync(AuthorizationServer server, string clientId, BrowserAuthorization started,
        IReadOnlyDictionary<string, string> response, Uri resource, IReadOnlyList<string> scopes, CancellationToken ct)
    {
        if (response.TryGetValue("error", out var refused))
            throw new OAuthException(refused, $"The sign-in was not completed: {refused}{(response.TryGetValue("error_description", out var d) ? " — " + d : "")}");
        if (!response.TryGetValue("state", out var state) || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(state), System.Text.Encoding.ASCII.GetBytes(started.State)))
            throw new OAuthException("invalid_state", "The sign-in response does not belong to this sign-in (state mismatch).");
        if (server.IssuerInResponse && (!response.TryGetValue("iss", out var iss) || iss.TrimEnd('/') != server.Issuer.TrimEnd('/')))
            throw new OAuthException("invalid_issuer", "The sign-in response comes from another issuer (RFC 9207).");
        var code = response.GetValueOrDefault("code") ?? throw new OAuthException("invalid_response", "The sign-in response has no code.");
        var form = Form(("grant_type", "authorization_code"), ("code", code), ("redirect_uri", started.RedirectUri.ToString()), ("client_id", clientId),
            ("code_verifier", started.CodeVerifier), ("resource", resource.ToString()));
        using var answer = await _http.PostAsync(Https(server.TokenEndpoint), form, ct).ConfigureAwait(false);
        var json = await ReadAsync(answer, ct).ConfigureAwait(false);
        return new OAuthCredential
        {
            Resource = resource.ToString(), Issuer = server.Issuer, TokenEndpoint = server.TokenEndpoint, ClientId = clientId,
            RefreshToken = json["refresh_token"]?.GetValue<string>() ?? throw new OAuthException("no_refresh_token",
                "The authorization server issued no refresh token, so Sentinel could not run again without a new sign-in."),
            Scopes = scopes, ObtainedUtc = _clock.GetUtcNow(),
        };
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public async Task<DeviceAuthorization> StartDeviceAuthorizationAsync(AuthorizationServer server, string clientId, IReadOnlyList<string> scopes, Uri resource,
        CancellationToken ct)
    {
        var endpoint = server.DeviceAuthorizationEndpoint ?? throw new OAuthException("device_flow_unsupported",
            "The authorization server does not offer the device authorization grant (RFC 8628).");
        var form = Form(("client_id", clientId), ("resource", resource.ToString()), ("scope", scopes.Count > 0 ? string.Join(' ', scopes) : null));
        using var response = await _http.PostAsync(Https(endpoint), form, ct).ConfigureAwait(false);
        var json = await ReadAsync(response, ct).ConfigureAwait(false);
        return new DeviceAuthorization(Required(json, "device_code"), Required(json, "user_code"), Required(json, "verification_uri"),
            json["verification_uri_complete"]?.GetValue<string>(), json["interval"]?.GetValue<int>() ?? 5, json["expires_in"]?.GetValue<int>() ?? 600);
    }

    /// <summary>Polls the token endpoint until the person approves (or declines, or the code expires), at the server's pace.</summary>
    public async Task<OAuthCredential> CompleteDeviceAuthorizationAsync(AuthorizationServer server, string clientId, DeviceAuthorization device, Uri resource,
        IReadOnlyList<string> scopes, Func<TimeSpan, CancellationToken, Task>? delay = null, CancellationToken ct = default)
    {
        delay ??= (wait, token) => Task.Delay(wait, _clock, token);
        var interval = TimeSpan.FromSeconds(Math.Max(1, device.IntervalSeconds));
        var deadline = _clock.GetUtcNow().AddSeconds(device.ExpiresInSeconds);
        while (_clock.GetUtcNow() < deadline)
        {
            await delay(interval, ct).ConfigureAwait(false);
            var form = Form(("grant_type", "urn:ietf:params:oauth:grant-type:device_code"), ("device_code", device.DeviceCode), ("client_id", clientId),
                ("resource", resource.ToString()));
            using var response = await _http.PostAsync(Https(server.TokenEndpoint), form, ct).ConfigureAwait(false);
            var json = await JsonAsync(response, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return new OAuthCredential
                {
                    Resource = resource.ToString(), Issuer = server.Issuer, TokenEndpoint = server.TokenEndpoint, ClientId = clientId,
                    RefreshToken = json?["refresh_token"]?.GetValue<string>() ?? throw new OAuthException("no_refresh_token",
                        "The authorization server issued no refresh token, so Sentinel could not run again without a new sign-in."),
                    Scopes = scopes, ObtainedUtc = _clock.GetUtcNow(),
                };
            switch (json?["error"]?.GetValue<string>())
            {
                case "authorization_pending": continue;
                case "slow_down": interval += TimeSpan.FromSeconds(5); continue;
                default: throw Error(response, json);
            }
        }

        throw new OAuthException("expired_token", "The sign-in was not completed before the code expired.");
    }

    /// <summary>
    /// An access token for one run, from the refresh token. When the server rotates the refresh token (OAuth 2.1 for public
    /// clients), the returned credential carries the new one, which the caller must keep: the old one is spent.
    /// </summary>
    public async Task<AccessGrant> RefreshAsync(OAuthCredential credential, CancellationToken ct)
    {
        var form = Form(("grant_type", "refresh_token"), ("refresh_token", credential.RefreshToken), ("client_id", credential.ClientId),
            ("resource", credential.Resource));
        using var response = await _http.PostAsync(Https(credential.TokenEndpoint), form, ct).ConfigureAwait(false);
        var json = await ReadAsync(response, ct).ConfigureAwait(false);
        var access = Required(json, "access_token");
        if (!string.Equals(json["token_type"]?.GetValue<string>(), "bearer", StringComparison.OrdinalIgnoreCase))
            throw new OAuthException("unsupported_token_type", "The authorization server issued a token that is not a bearer token.");
        var rotated = json["refresh_token"]?.GetValue<string>();
        var kept = rotated is null || rotated == credential.RefreshToken ? credential : credential with { RefreshToken = rotated, ObtainedUtc = _clock.GetUtcNow() };
        return new AccessGrant(access, _clock.GetUtcNow().AddSeconds(json["expires_in"]?.GetValue<int>() ?? 300), kept, !ReferenceEquals(kept, credential));
    }

    private static FormUrlEncodedContent Form(params (string Name, string? Value)[] fields) =>
        new(fields.Where(f => f.Value is not null).Select(f => KeyValuePair.Create(f.Name, f.Value!)));

    /// <summary>OAuth endpoints must be HTTPS (OAuth 2.1 §1.5); http only for loopback (local fixtures).</summary>
    private static Uri Https(string url)
    {
        var uri = new Uri(url);
        if (uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback) throw new OAuthException("insecure_endpoint", $"OAuth endpoint {uri.GetLeftPart(UriPartial.Path)} is not HTTPS.");
        return uri;
    }

    private async Task<JsonNode?> GetJsonAsync(Uri url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Https(url.ToString()));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        return response.StatusCode == HttpStatusCode.OK ? await JsonAsync(response, ct).ConfigureAwait(false) : null;
    }

    private static async Task<JsonNode?> JsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        try
        {
            return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var json = await JsonAsync(response, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode || json is null) throw Error(response, json);
        return json;
    }

    private static OAuthException Error(HttpResponseMessage response, JsonNode? json)
    {
        var error = json?["error"]?.GetValue<string>() ?? $"http_{(int)response.StatusCode}";
        var description = json?["error_description"]?.GetValue<string>();
        return new OAuthException(error, $"OAuth: {error}{(description is null ? "" : " — " + description)}");
    }

    private static string Required(JsonNode json, string name) =>
        json[name]?.GetValue<string>() ?? throw new OAuthException("invalid_response", $"The authorization server's answer has no {name}.");
}

/// <summary>
/// Central mode (ADR-022, M9.2): the platform's single-flight token broker. It returns an access token for the credential
/// in secret <c>secretName</c>, calling <c>refresh</c> only when this caller was granted the one refresh in flight; the
/// credential returned by <c>refresh</c> (rotated or not) is handed back to the platform.
/// </summary>
public interface IOAuthTokenBroker
{
    Task<string> AccessTokenAsync(string secretName, Func<OAuthCredential, CancellationToken, Task<AccessGrant>> refresh, CancellationToken ct);
}

/// <summary>Serialized form for a stored credential in a secret (CI / platform): the same fields as the local file.</summary>
public static class OAuthCredentialJson
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static string Serialize(OAuthCredential credential) => JsonSerializer.Serialize(credential, Json);

    public static OAuthCredential? TryParse(string value)
    {
        try
        {
            return value.TrimStart().StartsWith('{') ? JsonSerializer.Deserialize<OAuthCredential>(value, Json) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
