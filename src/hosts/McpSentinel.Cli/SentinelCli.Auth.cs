using System.CommandLine;
using McpSentinel.Cli.Remote;
using McpSentinel.Orchestration;
using McpSentinel.Orchestration.OAuth;

namespace McpSentinel.Cli;

/// <summary>
/// <c>sentinel auth</c>: delegated OAuth sign-in to MCP servers that require a person's account (ADR-022): authorization
/// code with PKCE and a loopback redirect (RFC 8252), or the device authorization grant (RFC 8628) with <c>--device</c> —
/// the person signs in at the server's own page; Sentinel never sees the password. The refresh token is kept in this user's credential file; access tokens are obtained per run and never stored.
/// </summary>
public static partial class SentinelCli
{
    private static FileOAuthCredentialStore OAuthStore(CliHost host) => new(host.Environment("SENTINEL_OAUTH_CREDENTIALS"));

    private static Command AuthCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var command = new Command("auth", "Sign in to MCP servers (the systems under test) that require a person's OAuth account (auth.type: oauth). To sign in to the MCP TestLab platform itself, use 'sentinel login'.");
        command.Subcommands.Add(AuthLoginCommand(output, error, host));
        command.Subcommands.Add(AuthStatusCommand(output, error, host));
        command.Subcommands.Add(AuthLogoutCommand(output, error, host));
        command.Subcommands.Add(AuthExportCommand(output, error, host));
        return command;
    }

    /// <summary>The options every <c>auth</c> command takes: the server by its key in sentinel.yaml, or by its address.</summary>
    private sealed record AuthTarget(Option<string?> Project, Option<string?> Server, Option<string?> Env, Option<string?> Url, Option<string[]> Scope, Option<string?> ClientId)
    {
        public static AuthTarget Create() => new(
            ProjectOption(),
            new Option<string?>("--server") { Description = "Server key from sentinel.yaml." },
            new Option<string?>("--env") { Description = "Server environment in sentinel.yaml (default: defaults.environment)." },
            new Option<string?>("--url") { Description = "The MCP server's address, e.g. https://mcp.example.com/mcp: no sentinel.yaml needed (a server registered on the platform shows this command on its page)." },
            new Option<string[]>("--scope") { Description = "With --url: a scope to request (repeat for several).", AllowMultipleArgumentsPerToken = true },
            new Option<string?>("--client-id") { Description = "With --url: a client registered at the server beforehand (default: registered automatically)." });

        public void AddTo(Command command)
        {
            foreach (var option in new Option[] { Project, Server, Env, Url, Scope, ClientId }) command.Options.Add(option);
        }

        /// <summary>The server's address and OAuth settings, or null with the reason written to <paramref name="error"/>.</summary>
        public (Uri Url, Scenarios.Model.AuthConfig Auth, string Again)? Resolve(ParseResult parse, TextWriter error)
        {
            var server = parse.GetValue(Server);
            var url = parse.GetValue(Url);
            var scopes = parse.GetValue(Scope) ?? [];
            if (server is not null && url is not null)
            {
                error.WriteLine("Give either --server (a key from sentinel.yaml) or --url (the server's address), not both.");
                return null;
            }

            if (url is not null)
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("https" or "http"))
                {
                    error.WriteLine($"'{url}' is not an http(s) address of an MCP server, e.g. https://mcp.example.com/mcp.");
                    return null;
                }

                if (address.Scheme == "http" && !address.IsLoopback)
                {
                    error.WriteLine($"Refusing to sign in to {address.Host} over http: OAuth needs https (http only for this machine).");
                    return null;
                }

                return (address, new Scenarios.Model.AuthConfig { Type = "oauth", Scopes = [.. scopes], ClientId = parse.GetValue(ClientId) }, $"--url {address}");
            }

            if (server is null)
            {
                // As for discover: the project's only server that signs in with OAuth needs no naming.
                var here = parse.GetValue(Project) ?? FindProjectFile();
                if (here is not null && File.Exists(here) && Scenarios.DocumentLoader.LoadProjectFile(here) is { Succeeded: true } found)
                {
                    var withOAuth = found.Value!.Document.Servers.Where(s => s.Environments.Values.Any(e => e.Auth?.Type == "oauth")).Select(s => s.Key).ToList();
                    if (withOAuth.Count == 1) server = withOAuth[0];
                    else if (withOAuth.Count > 1) error.WriteLine($"sentinel.yaml has several servers that sign in with OAuth: {string.Join(", ", withOAuth)}. Name one with --server.");
                }
            }

            if (server is null)
            {
                error.WriteLine("Which server? Pass --url with its address (e.g. sentinel auth login --url https://mcp.example.com/mcp), or --server with its key in sentinel.yaml.");
                error.WriteLine("For a server registered on the platform, copy the command from the server's page in the dashboard (Servers → the server → Edit, sign-in: OAuth).");
                return null;
            }

            if (scopes.Length > 0 || parse.GetValue(ClientId) is not null)
            {
                error.WriteLine("--scope and --client-id go with --url; with --server they come from sentinel.yaml (auth.scopes, auth.clientId).");
                return null;
            }

            var path = parse.GetValue(Project) ?? FindProjectFile();
            if (path is null || !File.Exists(path))
            {
                error.WriteLine($"There is no sentinel.yaml here, so the server '{server}' cannot be looked up. Sign in by its address instead:");
                error.WriteLine($"  sentinel auth {parse.CommandResult.Command.Name} --url https://…/mcp");
                error.WriteLine("For a server registered on the platform, its page in the dashboard shows the exact command.");
                return null;
            }

            var loaded = LoadProject(path, error);
            if (loaded is null) return null;
            var resolver = new ProjectResolver(loaded, new EnvironmentSecretResolver());
            var env = resolver.ResolveEnvironmentName(parse.GetValue(Env), null);
            var defined = loaded.Document.Servers.FirstOrDefault(s => s.Key == server);
            if (defined is null)
            {
                var known = loaded.Document.Servers.Select(s => s.Key).ToList();
                error.WriteLine($"Server '{server}' is not defined in {loaded.Source}{(known.Count > 0 ? $" (it defines: {string.Join(", ", known)})" : "")}.");
                error.WriteLine("If it is registered on the platform, sign in by its address: sentinel auth login --url https://…/mcp (the server's page in the dashboard shows the command).");
                return null;
            }

            if (!defined.Environments.TryGetValue(env, out var config))
            {
                error.WriteLine($"Server '{server}' has no environment '{env}' (it has: {string.Join(", ", defined.Environments.Keys)}); pass --env.");
                return null;
            }

            if (config.Auth?.Type != "oauth" || config.Url is null)
            {
                error.WriteLine($"Server '{server}' ({env}) does not sign in with OAuth over HTTP (auth.type: oauth), so there is nothing to sign in to.");
                return null;
            }

            return (new Uri(config.Url), config.Auth, $"--server {server}");
        }
    }

    private static Command AuthLoginCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var target = AuthTarget.Create();
        var device = new Option<bool>("--device") { Description = "Sign in with a code on another device (RFC 8628), for machines without a browser; the server must allow it." };
        var command = new Command("login",
            "Sign in at the server's own page in your browser (authorization code with PKCE); the refresh token is kept on this machine.")
        {
            device,
        };
        target.AddTo(command);
        command.SetAction(async (parse, ct) => await Guard(error, async () =>
        {
            if (target.Resolve(parse, error) is not var (url, auth, again)) return ExitCodes.InvalidInput;
            using var oauth = new DelegatedOAuthClient(host.OAuthHandler?.Invoke());
            var authorizationServer = await oauth.DiscoverAsync(url, ct).ConfigureAwait(false);
            var scopes = auth.Scopes;
            var unknown = scopes.Where(s => authorizationServer.ScopesSupported.Count > 0 && !authorizationServer.ScopesSupported.Contains(s)).ToList();
            if (unknown.Count > 0)
                throw new ConfigurationException($"The server does not offer the scope(s) {string.Join(", ", unknown)} (it offers {string.Join(", ", authorizationServer.ScopesSupported)}).");
            OAuthCredential credential;
            if (parse.GetValue(device))
            {
                var clientId = auth.ClientId ?? await oauth.RegisterAsync(authorizationServer, scopes, ct).ConfigureAwait(false);
                var code = await oauth.StartDeviceAuthorizationAsync(authorizationServer, clientId, scopes, url, ct).ConfigureAwait(false);
                output.WriteLine($"Sign in to {url.Host}{(scopes.Count > 0 ? $" (scopes: {string.Join(' ', scopes)})" : "")}:");
                output.WriteLine($"  1. Open {code.VerificationUriComplete ?? code.VerificationUri}");
                output.WriteLine($"  2. {(code.VerificationUriComplete is null ? "Enter" : "Check that the page shows")} the code {code.UserCode}");
                output.WriteLine($"  3. Approve. Waiting up to {code.ExpiresInSeconds / 60} minute(s)…");
                output.Flush();
                credential = await oauth.CompleteDeviceAuthorizationAsync(authorizationServer, clientId, code, url, scopes, host.OAuthDelay, ct).ConfigureAwait(false);
            }
            else
            {
                // The redirect comes back to this machine only (RFC 8252); a client is registered for exactly this address.
                using var redirect = new LoopbackRedirect();
                var clientId = auth.ClientId ?? await oauth.RegisterAsync(authorizationServer, scopes, ct, redirect.RedirectUri).ConfigureAwait(false);
                var started = DelegatedOAuthClient.StartBrowserAuthorization(authorizationServer, clientId, scopes, url, redirect.RedirectUri);
                output.WriteLine($"Sign in to {url.Host}{(scopes.Count > 0 ? $" (scopes: {string.Join(' ', scopes)})" : "")} in your browser. If it does not open, open:");
                output.WriteLine($"  {started.Url}");
                output.WriteLine("Waiting up to 5 minutes…");
                output.Flush();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromMinutes(5));
                var waiting = redirect.WaitAsync(timeout.Token);
                await (host.OpenBrowser ?? LoopbackRedirect.OpenBrowserAsync)(started.Url).ConfigureAwait(false);
                IReadOnlyDictionary<string, string> answer;
                try
                {
                    answer = await waiting.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new OAuthException("timeout", "The sign-in was not completed within 5 minutes.");
                }

                credential = await oauth.CompleteBrowserAuthorizationAsync(authorizationServer, clientId, started, answer, url, scopes, ct).ConfigureAwait(false);
            }

            var store = OAuthStore(host);
            await store.SaveAsync(credential, ct).ConfigureAwait(false);
            output.WriteLine($"Signed in to {url}. The refresh token is kept in {store.Path} (only you can read it); `sentinel auth logout {again}` forgets it.");
            output.WriteLine($"For the platform or CI: `sentinel auth export {again}` prints the sign-in to store as a secret.");
            return ExitCodes.Passed;
        }).ConfigureAwait(false));
        return command;
    }

    private static Command AuthStatusCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var target = AuthTarget.Create();
        var command = new Command("status", "Show whether this machine is signed in to a server (never the tokens).");
        target.AddTo(command);
        command.SetAction(async (parse, ct) => await Guard(error, async () =>
        {
            if (target.Resolve(parse, error) is not var (url, _, again)) return ExitCodes.InvalidInput;
            var credential = await OAuthStore(host).GetAsync(url.ToString(), ct).ConfigureAwait(false);
            if (credential is null)
            {
                output.WriteLine($"Not signed in to {url}: sentinel auth login {again}");
                return ExitCodes.AuthenticationFailed;
            }

            output.WriteLine($"Signed in to {url}: client {credential.ClientId}, issuer {credential.Issuer}, scopes {(credential.Scopes.Count > 0 ? string.Join(' ', credential.Scopes) : "(server default)")}, since {credential.ObtainedUtc:u}.");
            return ExitCodes.Passed;
        }).ConfigureAwait(false));
        return command;
    }

    private static Command AuthLogoutCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var target = AuthTarget.Create();
        var command = new Command("logout", "Forget this machine's sign-in to a server (revoke the access at the server's account page too).");
        target.AddTo(command);
        command.SetAction(async (parse, ct) => await Guard(error, async () =>
        {
            if (target.Resolve(parse, error) is not var (url, _, again)) return ExitCodes.InvalidInput;
            output.WriteLine(await OAuthStore(host).RemoveAsync(url.ToString(), ct).ConfigureAwait(false) ? $"Signed out of {url}." : $"Not signed in to {url}.");
            return ExitCodes.Passed;
        }).ConfigureAwait(false));
        return command;
    }

    private static Command AuthExportCommand(TextWriter output, TextWriter error, CliHost host)
    {
        var target = AuthTarget.Create();
        var command = new Command("export",
            "Print the stored credential as JSON for a platform or CI secret (auth.refreshToken: ${secret:NAME}). It is a secret: paste it into a secret store only.");
        target.AddTo(command);
        command.SetAction(async (parse, ct) => await Guard(error, async () =>
        {
            if (target.Resolve(parse, error) is not var (url, _, again)) return ExitCodes.InvalidInput;
            var credential = await OAuthStore(host).GetAsync(url.ToString(), ct).ConfigureAwait(false)
                ?? throw new ConfigurationException($"Not signed in to {url} on this machine: run `sentinel auth login {again}` first, then export.");
            error.WriteLine("This is a secret (a refresh token). Store it in your CI secret store; do not commit or log it.");
            output.WriteLine(OAuthCredentialJson.Serialize(credential));
            return ExitCodes.Passed;
        }).ConfigureAwait(false));
        return command;
    }
}
