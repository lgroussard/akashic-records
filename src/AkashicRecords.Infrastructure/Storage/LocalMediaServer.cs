using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using AkashicRecords.Infrastructure.Configuration;

namespace AkashicRecords.Infrastructure.Storage;

/// <summary>
/// A minimal HTTP server on 127.0.0.1 (random port) for players and tools that read a URL, not a stream: each
/// registered stream gets a path with a random token, served with Range support, from the stream itself (decrypted
/// as it is read, nothing written to disk). Used in a profile slot only: it starts on the first registration there
/// and stops when the last one goes (or on <see cref="Stop"/>).
/// </summary>
public static class LocalMediaServer
{
    private sealed record Entry(Func<Stream> Open, string ContentType);

    private static readonly ConcurrentDictionary<string, Entry> Entries = new(StringComparer.Ordinal);
    private static readonly object Gate = new();
    private static TcpListener? _listener;
    private static CancellationTokenSource? _stop;
    private static int _port;

    /// <summary>The URL that serves what `open` returns (a new seekable stream per request), until <see cref="Unregister"/>.</summary>
    public static string Register(Func<Stream> open, string contentType, string extension)
    {
        if (!AppPaths.InSlot) throw new InvalidOperationException("only in a profile slot");
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        Entries[token] = new Entry(open, contentType);
        EnsureStarted();
        return $"http://127.0.0.1:{_port}/{token}/v{extension.ToLowerInvariant()}";
    }

    public static void Unregister(string? url)
    {
        if (url is null || TokenOf(url) is not { } token) return;
        Entries.TryRemove(token, out _);
        if (Entries.IsEmpty) Stop();
    }

    public static bool Running => _listener is not null;

    /// <summary>Forgets every URL and closes the port.</summary>
    public static void Stop()
    {
        lock (Gate)
        {
            Entries.Clear();
            _stop?.Cancel();
            _listener?.Stop();
            _listener = null;
            _stop = null;
        }
    }

    private static string? TokenOf(string url)
    {
        var path = url.StartsWith("http://", StringComparison.Ordinal) ? new Uri(url).AbsolutePath : url;
        var parts = path.Trim('/').Split('/');
        return parts.Length >= 1 && parts[0].Length == 32 ? parts[0] : null;
    }

    private static void EnsureStarted()
    {
        lock (Gate)
        {
            if (_listener is not null) return;
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            _port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _listener = listener;
            _stop = new CancellationTokenSource();
            var ct = _stop.Token;
            _ = Task.Run(() => AcceptLoop(listener, ct));
        }
    }

    private static async Task AcceptLoop(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch (Exception) { return; } // stopped
            _ = Task.Run(() => Serve(client, ct));
        }
    }

    private static async Task Serve(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        client.NoDelay = true;
        var net = client.GetStream();
        try
        {
            // One request per connection (Connection: close): simple, and players open a new one to seek.
            var head = await ReadHead(net, ct);
            if (head is null) return;
            var lines = head.Split("\r\n");
            var first = lines[0].Split(' ');
            if (first.Length < 2) { await Status(net, 400, "Bad Request", ct); return; }
            var method = first[0];
            if (method is not ("GET" or "HEAD")) { await Status(net, 405, "Method Not Allowed", ct); return; }
            var token = TokenOf(first[1].Split('?')[0]);
            if (token is null || !Entries.TryGetValue(token, out var entry)) { await Status(net, 404, "Not Found", ct); return; }
            string? range = null;
            foreach (var line in lines.Skip(1))
                if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) range = line[6..].Trim();

            Stream source;
            try { source = entry.Open(); }
            catch (Exception) { await Status(net, 503, "Service Unavailable", ct); return; }
            await using (source)
            {
                var length = source.Length;
                long start = 0, end = length - 1;
                var partial = false;
                if (range is not null && ParseRange(range, length, out var s, out var e))
                {
                    if (s >= length || s > e)
                    {
                        await Write(net, $"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{length}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", ct);
                        return;
                    }
                    (start, end, partial) = (s, Math.Min(e, length - 1), true);
                }
                var count = length == 0 ? 0 : end - start + 1;
                var header = new StringBuilder();
                header.Append(partial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
                header.Append($"Content-Type: {entry.ContentType}\r\nAccept-Ranges: bytes\r\nContent-Length: {count}\r\n");
                if (partial) header.Append($"Content-Range: bytes {start}-{end}/{length}\r\n");
                header.Append("Cache-Control: no-store\r\nConnection: close\r\n\r\n");
                await Write(net, header.ToString(), ct);
                if (method == "HEAD" || count == 0) return;

                source.Position = start;
                var buffer = new byte[64 * 1024];
                try
                {
                    while (count > 0)
                    {
                        var n = await Task.Run(() => source.Read(buffer, 0, (int)Math.Min(buffer.Length, count)), ct);
                        if (n == 0) break;
                        await net.WriteAsync(buffer.AsMemory(0, n), ct);
                        count -= n;
                    }
                }
                finally { CryptographicOperations.ZeroMemory(buffer); }
            }
        }
        catch (Exception) { /* the player went away, or the hub did */ }
    }

    /// <summary>"bytes=a-b", "bytes=a-", "bytes=-n" (one range only).</summary>
    internal static bool ParseRange(string value, long length, out long start, out long end)
    {
        start = 0;
        end = length - 1;
        if (!value.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;
        var spec = value[6..].Split(',')[0].Trim();
        var dash = spec.IndexOf('-');
        if (dash < 0) return false;
        var a = spec[..dash].Trim();
        var b = spec[(dash + 1)..].Trim();
        if (a.Length == 0)
        {
            if (!long.TryParse(b, out var suffix) || suffix <= 0) return false;
            start = Math.Max(0, length - suffix);
            return true;
        }
        if (!long.TryParse(a, out start) || start < 0) return false;
        if (b.Length > 0 && (!long.TryParse(b, out end) || end < start)) return false;
        return true;
    }

    private static async Task<string?> ReadHead(NetworkStream net, CancellationToken ct)
    {
        var bytes = new List<byte>(1024);
        var one = new byte[1];
        while (bytes.Count < 16 * 1024)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            if (await net.ReadAsync(one, timeout.Token) == 0) return null;
            bytes.Add(one[0]);
            var c = bytes.Count;
            if (c >= 4 && bytes[c - 4] == '\r' && bytes[c - 3] == '\n' && bytes[c - 2] == '\r' && bytes[c - 1] == '\n')
                return Encoding.ASCII.GetString(bytes.ToArray(), 0, c - 4);
        }
        return null;
    }

    private static Task Status(NetworkStream net, int code, string text, CancellationToken ct) =>
        Write(net, $"HTTP/1.1 {code} {text}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", ct);

    private static async Task Write(NetworkStream net, string text, CancellationToken ct) =>
        await net.WriteAsync(Encoding.ASCII.GetBytes(text), ct);
}
