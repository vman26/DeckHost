using System.Net;
using System.Net.Sockets;
using System.Text;

namespace DeckHost.Core.Api;

/// <summary>A request to the local API.</summary>
/// <param name="Path">The parts of the path, decoded.</param>
/// <param name="FromThisComputer">Whether it came over the loopback address.</param>
public sealed record ApiRequest(
    string Method,
    string[] Path,
    IReadOnlyDictionary<string, string> Query,
    IReadOnlyDictionary<string, string> Headers,
    string Body,
    bool FromThisComputer);

/// <summary>An answer of the local API.</summary>
public sealed record ApiResponse(int Status, string ContentType, byte[] Body)
{
    /// <summary>For a page: its Content-Security-Policy.</summary>
    public string? ContentPolicy { get; init; }
}

/// <summary>
/// The small HTTP server under the local API (like the Web Deck's: a TcpListener, so it needs no administrator rights
/// on Windows). One request per connection, limited in size, time and number.
/// </summary>
public sealed class LocalApiServer : IAsyncDisposable
{
    public const int MaxHeadBytes = 16 * 1024;
    public const int MaxBodyBytes = 1024 * 1024;
    private const int MaxConnections = 32;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly Func<ApiRequest, Task<ApiResponse>> _handle;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stopping = new();
    private readonly SemaphoreSlim _connections = new(MaxConnections);
    private readonly Task _accepting;

    /// <param name="port">0 for any free port.</param>
    /// <exception cref="SocketException">The port is taken.</exception>
    public LocalApiServer(int port, bool onNetwork, Func<ApiRequest, Task<ApiResponse>> handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        _handle = handle;
        _listener = new TcpListener(onNetwork ? IPAddress.Any : IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = Task.Run(AcceptAsync);
    }

    public int Port { get; }

    private async Task AcceptAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                await _connections.WaitAsync(_stopping.Token).ConfigureAwait(false);
                client = await _listener.AcceptTcpClientAsync(_stopping.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
            {
                // Stopped, also when that happened just before it was asked for the next connection (not listening any more).
                return;
            }
            catch (SocketException)
            {
                // That connection was gone before it was accepted.
                _connections.Release();
                continue;
            }

            _ = ServeAsync(client);
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        try
        {
            using (client)
            {
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
                patience.CancelAfter(Patience);
                await using var stream = client.GetStream();
                ApiResponse response;
                try
                {
                    var local = client.Client.RemoteEndPoint is IPEndPoint { Address: { } address } && IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
                    var request = await ReadAsync(stream, local, patience.Token).ConfigureAwait(false);
                    response = await _handle(request).WaitAsync(patience.Token).ConfigureAwait(false);
                }
                catch (ApiException ex)
                {
                    response = LocalApi.Error(ex.Status, ex.Message);
                }

                await WriteAsync(stream, response, patience.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The caller went away, or DeckHost is closing.
        }
        finally
        {
            _connections.Release();
        }
    }

    private static async Task<ApiRequest> ReadAsync(Stream stream, bool local, CancellationToken stopping)
    {
        var buffer = new byte[MaxHeadBytes];
        var length = 0;
        int end;
        while ((end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8)) < 0)
        {
            if (length == buffer.Length)
            {
                throw new ApiException(431, "The request's headers are too long.");
            }

            var read = await stream.ReadAsync(buffer.AsMemory(length), stopping).ConfigureAwait(false);
            if (read == 0)
            {
                throw new IOException("Connection closed.");
            }

            length += read;
        }

        var lines = Encoding.UTF8.GetString(buffer, 0, end).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
        {
            throw new ApiException(400, "That isn't an HTTP/1.1 request.");
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            if (line.IndexOf(':') is > 0 and var colon)
            {
                headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
        }

        if (headers.ContainsKey("Transfer-Encoding"))
        {
            throw new ApiException(411, "Send the body with a Content-Length, not in chunks.");
        }

        var size = 0;
        if (headers.TryGetValue("Content-Length", out var given) && (!int.TryParse(given, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out size) || size > MaxBodyBytes))
        {
            throw new ApiException(413, "The request's body is too large (1 MB at most).");
        }

        if (headers.TryGetValue("Expect", out var expect) && expect.Equals("100-continue", StringComparison.OrdinalIgnoreCase))
        {
            await stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(), stopping).ConfigureAwait(false);
        }

        var body = new byte[size];
        var already = Math.Min(size, length - end - 4);
        buffer.AsSpan(end + 4, already).CopyTo(body);
        await stream.ReadExactlyAsync(body.AsMemory(already), stopping).ConfigureAwait(false);

        var (path, query) = Split(first[1]);
        return new ApiRequest(first[0].ToUpperInvariant(), path, query, headers, Encoding.UTF8.GetString(body), local);
    }

    /// <summary>The decoded parts of a request's address.</summary>
    internal static (string[] Path, IReadOnlyDictionary<string, string> Query) Split(string target)
    {
        var mark = target.IndexOf('?');
        var path = (mark < 0 ? target : target[..mark]).Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in mark < 0 ? [] : target[(mark + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            var key = equals < 0 ? pair : pair[..equals];
            query[Decode(key)] = equals < 0 ? string.Empty : Decode(pair[(equals + 1)..]);
        }

        return (path, query);

        static string Decode(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));
    }

    private static async Task WriteAsync(Stream stream, ApiResponse response, CancellationToken stopping)
    {
        var reason = Enum.IsDefined((HttpStatusCode)response.Status) ? ((HttpStatusCode)response.Status).ToString() : "Status";
        var head = $"HTTP/1.1 {response.Status} {reason}\r\nContent-Type: {response.ContentType}\r\nContent-Length: {response.Body.Length}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n{(response.ContentPolicy is { } policy ? $"Content-Security-Policy: {policy}\r\nReferrer-Policy: no-referrer\r\n" : string.Empty)}Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), stopping).ConfigureAwait(false);
        await stream.WriteAsync(response.Body, stopping).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        _listener.Dispose();
        await _accepting.ConfigureAwait(false);
    }
}
