using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Tpgc.PatchGenerator;

/// <summary>One request received by <see cref="LoopbackHttpServer"/>, with the address it came from.</summary>
public sealed record LoopbackRequest(string Method, string Path, string Query, string Body, string RemoteAddress = "");

/// <summary>A reply from <see cref="LoopbackHttpServer"/>'s handler: JSON text, or raw bytes.</summary>
public sealed record LoopbackReply(int Status, byte[] Body, string ContentType = "application/json")
{
    public static implicit operator LoopbackReply((int Status, string Body) reply) =>
        new(reply.Status, Encoding.UTF8.GetBytes(reply.Body));
}

/// <summary>
/// A very small HTTP server for the patch generator: one request per connection, JSON
/// bodies (and ICC profile downloads). By default it is bound to the loopback address on a
/// port chosen by the operating system, so nothing outside this computer can reach it; a
/// Patch Companion on another computer needs it bound to every address on a known port.
/// </summary>
public sealed class LoopbackHttpServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly Func<LoopbackRequest, CancellationToken, Task<LoopbackReply>> _handler;
    private readonly CancellationTokenSource _stop = new();
    private Task? _acceptLoop;

    public LoopbackHttpServer(Func<LoopbackRequest, CancellationToken, Task<LoopbackReply>> handler)
        : this(handler, IPAddress.Loopback, 0)
    {
    }

    /// <summary>A server on <paramref name="address"/> and <paramref name="port"/> (0 lets the operating system choose).</summary>
    public LoopbackHttpServer(Func<LoopbackRequest, CancellationToken, Task<LoopbackReply>> handler, IPAddress address, int port)
    {
        _handler = handler;
        _listener = new TcpListener(address, port);
    }

    /// <summary>The port the server listens on. Valid after <see cref="Start"/>.</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public void Start()
    {
        _listener.Start();
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                var request = await ReadRequestAsync(stream, _stop.Token).ConfigureAwait(false);
                if (request is null) return;
                if (client.Client.RemoteEndPoint is IPEndPoint remote)
                    request = request with { RemoteAddress = (remote.Address.IsIPv4MappedToIPv6 ? remote.Address.MapToIPv4() : remote.Address).ToString() };
                var reply = await _handler(request, _stop.Token).ConfigureAwait(false);
                var (status, payload) = (reply.Status, reply.Body);
                var head = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Error")}\r\nContent-Type: {reply.ContentType}\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head, _stop.Token).ConfigureAwait(false);
                await stream.WriteAsync(payload, _stop.Token).ConfigureAwait(false);
                await stream.FlushAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A dropped connection only costs the generator one poll.
            }
        }
    }

    private static async Task<LoopbackRequest?> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        var used = 0;
        var headerEnd = -1;
        while (headerEnd < 0)
        {
            if (used == buffer.Length) return null;
            var read = await stream.ReadAsync(buffer.AsMemory(used), cancellationToken).ConfigureAwait(false);
            if (read == 0) return null;
            used += read;
            headerEnd = buffer.AsSpan(0, used).IndexOf("\r\n\r\n"u8);
        }

        var head = Encoding.ASCII.GetString(buffer, 0, headerEnd);
        var lines = head.Split("\r\n");
        var requestLine = lines[0].Split(' ');
        if (requestLine.Length < 2) return null;

        var contentLength = 0;
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon > 0 && line.AsSpan(0, colon).Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                int.TryParse(line.AsSpan(colon + 1).Trim(), out contentLength);
        }
        if (contentLength < 0 || contentLength > 1024 * 1024) return null;

        var bodyStart = headerEnd + 4;
        var body = new byte[contentLength];
        var have = Math.Min(contentLength, used - bodyStart);
        Array.Copy(buffer, bodyStart, body, 0, have);
        while (have < contentLength)
        {
            var read = await stream.ReadAsync(body.AsMemory(have), cancellationToken).ConfigureAwait(false);
            if (read == 0) return null;
            have += read;
        }

        var target = requestLine[1];
        var mark = target.IndexOf('?');
        var path = mark < 0 ? target : target[..mark];
        var query = mark < 0 ? "" : target[(mark + 1)..];
        return new LoopbackRequest(requestLine[0], path, query, Encoding.UTF8.GetString(body));
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.ConfigureAwait(false); } catch (Exception) { }
        }
        _stop.Dispose();
    }
}
