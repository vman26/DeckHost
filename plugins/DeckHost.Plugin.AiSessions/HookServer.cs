using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace DeckHost.Plugin.AiSessions;

internal sealed record LocalRequest(string Method, string Path, IReadOnlyDictionary<string, string> Query, IReadOnlyDictionary<string, string> Headers, byte[] Body);

internal sealed record LocalReply(int Status, string ContentType, string Body)
{
    public static LocalReply Json(string body) => new(200, "application/json", body);

    public static LocalReply Refused { get; } = new(403, "text/plain", "Refused");

    public static LocalReply NotFound { get; } = new(404, "text/plain", "Not found");
}

/// <summary>
/// A small HTTP server on this computer only (127.0.0.1, a free port): one request per connection. The
/// handler's token is cancelled when the other side hangs up, so a hook that was stopped is noticed.
/// </summary>
internal sealed class HookServer : IDisposable
{
    /// <summary>A finished tool reports its whole output.</summary>
    private const int MaxBody = 32 * 1024 * 1024;
    private const int MaxHead = 32 * 1024;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<LocalRequest, CancellationToken, Task<LocalReply>> _handle;

    public HookServer(Func<LocalRequest, CancellationToken, Task<LocalReply>> handle)
    {
        _handle = handle;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptAsync);
    }

    public int Port { get; }

    public static string NewKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24));

    public static bool KeysMatch(string? given, string expected) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given ?? ""), Encoding.UTF8.GetBytes(expected));

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                _ = Task.Run(() => ServeAsync(client));
            }
            catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
            {
                return;
            }
            catch (SocketException)
            {
                // A connection that broke off while it was accepted.
            }
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        try
        {
            var stream = client.GetStream();
            cancel.CancelAfter(ReadTimeout);
            if (await ReadAsync(stream, cancel.Token).ConfigureAwait(false) is not { } request)
            {
                return;
            }

            cancel.CancelAfter(Timeout.InfiniteTimeSpan);

            // A web page can point a name of its own at this computer; it can't make the browser send this Host.
            var reply = request.Headers.GetValueOrDefault("Host") != $"127.0.0.1:{Port}"
                ? LocalReply.Refused
                : await HandleAsync(request, stream, cancel).ConfigureAwait(false);
            var body = Encoding.UTF8.GetBytes(reply.Body);
            var head = $"HTTP/1.1 {reply.Status} {(HttpStatusCode)reply.Status}\r\nContent-Type: {reply.ContentType}; charset=utf-8\r\nContent-Length: {body.Length}\r\n" +
                       "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n" +
                       "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), _stop.Token).ConfigureAwait(false);
            await stream.WriteAsync(body, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The other side hung up, or the plugin stops.
        }
    }

    private async Task<LocalReply> HandleAsync(LocalRequest request, NetworkStream stream, CancellationTokenSource cancel)
    {
        // Nothing more is sent on this connection: a read that ends means the other side is gone.
        using var done = new CancellationTokenSource();
        var watch = Task.Run(async () =>
        {
            try
            {
                if (await stream.ReadAsync(new byte[1], done.Token).ConfigureAwait(false) == 0)
                {
                    await cancel.CancelAsync().ConfigureAwait(false);
                }
            }
            catch (IOException)
            {
                await cancel.CancelAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
            {
            }
        });

        try
        {
            return await _handle(request, cancel.Token).ConfigureAwait(false);
        }
        finally
        {
            await done.CancelAsync().ConfigureAwait(false);
            await watch.ConfigureAwait(false);
        }
    }

    private static async Task<LocalRequest?> ReadAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxHead];
        var length = 0;
        int end;
        while ((end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8)) < 0)
        {
            var read = length < buffer.Length ? await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false) : 0;
            if (read == 0)
            {
                return null;
            }

            length += read;
        }

        var lines = Encoding.Latin1.GetString(buffer, 0, end).Split("\r\n");
        if (lines[0].Split(' ') is not [var method, var target, _])
        {
            return null;
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            if (line.IndexOf(':') is > 0 and var colon)
            {
                headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
        }

        var size = int.TryParse(headers.GetValueOrDefault("Content-Length"), out var given) ? given : 0;
        if (size is < 0 or > MaxBody)
        {
            return null;
        }

        var body = new byte[size];
        var start = Math.Min(length - end - 4, size);
        buffer.AsSpan(end + 4, start).CopyTo(body);
        await stream.ReadExactlyAsync(body.AsMemory(start), cancellationToken).ConfigureAwait(false);

        var question = target.IndexOf('?');
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in question < 0 ? [] : target[(question + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            query[Uri.UnescapeDataString(parts[0])] = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "";
        }

        return new LocalRequest(method, question < 0 ? target : target[..question], query, headers, body);
    }
}
