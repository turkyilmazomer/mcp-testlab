using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace McpSentinel.Cli.Remote;

/// <summary>
/// The loopback redirect of a browser sign-in (RFC 8252 §7.3): listens on 127.0.0.1 at a free port for exactly one
/// <c>GET /callback?…</c>, answers a short page (echoing nothing from the request), and hands the query to the caller.
/// </summary>
internal sealed class LoopbackRedirect : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public LoopbackRedirect()
    {
        _listener.Start();
        RedirectUri = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/callback");
    }

    public Uri RedirectUri { get; }

    public void Dispose() => _listener.Stop();

    public async Task<IReadOnlyDictionary<string, string>> WaitAsync(CancellationToken ct)
    {
        while (true)
        {
            using var client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            await using var stream = client.GetStream();
            var requestLine = await ReadLineAsync(stream, ct).ConfigureAwait(false);
            var parts = requestLine.Split(' ');
            var target = parts.Length >= 2 && parts[0] == "GET" ? parts[1] : "";
            if (!target.StartsWith("/callback?", StringComparison.Ordinal))
            {
                await RespondAsync(stream, "404 Not Found", "Not found.", ct).ConfigureAwait(false);   // e.g. /favicon.ico
                continue;
            }

            var query = ParseQuery(target["/callback?".Length..]);
            await RespondAsync(stream, "200 OK", query.ContainsKey("code")
                ? "Signed in to MCP TestLab. You can close this window and return to the terminal."
                : "The sign-in was not completed. Return to the terminal for details.", ct).ConfigureAwait(false);
            return query;
        }
    }

    /// <summary>Opens the system browser; the URL is printed as well, for machines without one.</summary>
    public static Task OpenBrowserAsync(Uri url)
    {
        try
        {
            var start = OperatingSystem.IsMacOS() ? new ProcessStartInfo("open", url.ToString())
                : OperatingSystem.IsWindows() ? new ProcessStartInfo(url.ToString()) { UseShellExecute = true }
                : new ProcessStartInfo("xdg-open", url.ToString());
            using var _ = Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            // No browser here: the person opens the printed URL elsewhere.
        }

        return Task.CompletedTask;
    }

    internal static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = pair.IndexOf('=', StringComparison.Ordinal);
            static string Decode(string v) => Uri.UnescapeDataString(v.Replace('+', ' '));
            var key = Decode(at < 0 ? pair : pair[..at]);
            if (!result.ContainsKey(key)) result[key] = at < 0 ? "" : Decode(pair[(at + 1)..]);   // the first value wins
        }

        return result;
    }

    private static async Task<string> ReadLineAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[8192];
        var line = new StringBuilder();
        while (line.Length < 8192)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (read == 0 || buffer[0] == '\n') break;
            if (buffer[0] != '\r') line.Append((char)buffer[0]);
        }

        return line.ToString();
    }

    private static async Task RespondAsync(NetworkStream stream, string status, string text, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes($"<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>MCP TestLab</title></head><body><p>{WebUtility.HtmlEncode(text)}</p></body></html>");
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\n" +
                                           "Cache-Control: no-store\r\nContent-Security-Policy: default-src 'none'\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head, ct).ConfigureAwait(false);
        await stream.WriteAsync(body, ct).ConfigureAwait(false);
    }
}
