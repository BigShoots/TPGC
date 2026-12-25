using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Tpgc.Lg.Protocol;

/// <summary>Settings for opening a websocket to a TV.</summary>
public sealed class LgConnectionOptions
{
    /// <summary>The secure port a webOS TV listens on.</summary>
    public const int SecurePort = 3001;

    /// <summary>The plain port a webOS TV listens on.</summary>
    public const int PlainPort = 3000;

    /// <summary>The longest the connect phase may take per endpoint, whatever the caller asks for.</summary>
    public static readonly TimeSpan MaximumConnectTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long to wait for each endpoint to accept the connection. Values
    /// above five seconds are capped, and values below one second are raised,
    /// because a TV that is switched off drops packets silently rather than
    /// refusing the connection.
    /// </summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How often the websocket sends a keep-alive frame. The TV's pairing
    /// screen can stay open for minutes with no traffic.
    /// </summary>
    public TimeSpan KeepAliveInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The largest message accepted from the TV, in bytes. Larger messages close the connection.</summary>
    public int MaximumMessageBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Replaces the default endpoint list. Given the host, return the
    /// endpoints to try in order. The default is the secure endpoint on port
    /// 3001 followed by the plain endpoint on port 3000.
    /// </summary>
    public Func<string, IReadOnlyList<Uri>>? EndpointFactory { get; set; }

    /// <summary>Returns the endpoints tried for a host, in order.</summary>
    public IReadOnlyList<Uri> EndpointsFor(string host)
    {
        if (EndpointFactory is not null)
        {
            return EndpointFactory(host);
        }

        return new[]
        {
            new Uri($"wss://{host}:{SecurePort}/"),
            new Uri($"ws://{host}:{PlainPort}/"),
        };
    }

    internal TimeSpan EffectiveConnectTimeout(TimeSpan? requested = null)
    {
        var timeout = requested ?? ConnectTimeout;
        if (timeout <= TimeSpan.Zero)
        {
            timeout = TimeSpan.FromSeconds(5);
        }

        if (timeout > MaximumConnectTimeout)
        {
            timeout = MaximumConnectTimeout;
        }

        if (timeout < TimeSpan.FromSeconds(1))
        {
            timeout = TimeSpan.FromSeconds(1);
        }

        return timeout;
    }
}

/// <summary>
/// A websocket connection to a webOS TV. It sends JSON envelopes, matches
/// replies to requests by id, and lets callers listen for further messages
/// with the same id (the TV answers a registration twice: once to say a
/// prompt is showing and again when the viewer accepts).
/// </summary>
/// <remarks>
/// The secure endpoint uses a certificate the TV signs itself. That
/// certificate is accepted for this connection only; no machine-wide trust
/// setting is changed.
/// </remarks>
public sealed class LgConnection : IAsyncDisposable
{
    private readonly LgConnectionOptions _options;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly object _gate = new();
    private readonly List<LgMessageStream> _streams = new();
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _receiveCancel;
    private Task? _receiveLoop;
    private bool _closed;

    private LgConnection(string host, LgConnectionOptions options)
    {
        Host = host;
        _options = options;
        Endpoint = new Uri("ws://invalid/");
    }

    /// <summary>The host name or address this connection was opened to.</summary>
    public string Host { get; }

    /// <summary>The endpoint that accepted the connection.</summary>
    public Uri Endpoint { get; private set; }

    /// <summary>"wss" for the secure endpoint, "ws" for the plain one.</summary>
    public string Scheme => Endpoint.Scheme;

    /// <summary>The TCP port of the endpoint that accepted the connection.</summary>
    public int Port => Endpoint.Port;

    /// <summary>True while the websocket is open.</summary>
    public bool IsOpen
    {
        get
        {
            lock (_gate)
            {
                return !_closed && _socket is { State: WebSocketState.Open };
            }
        }
    }

    /// <summary>
    /// Opens a connection, trying each endpoint in order. Returns null when
    /// no endpoint accepts the websocket handshake in time.
    /// </summary>
    /// <param name="host">Host name or address of the TV.</param>
    /// <param name="options">Connection settings, or null for the defaults.</param>
    /// <param name="connectTimeout">Overrides the per-endpoint connect timeout for this attempt.</param>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    public static async Task<LgConnection?> TryConnectAsync(string host, LgConnectionOptions? options = null, TimeSpan? connectTimeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(host);
        var connection = new LgConnection(host, options ?? new LgConnectionOptions());
        if (await connection.OpenAsync(connectTimeout, cancellationToken).ConfigureAwait(false))
        {
            return connection;
        }

        return null;
    }

    /// <summary>
    /// Opens a connection, trying each endpoint in order, and throws
    /// <see cref="LgException"/> when none of them answers.
    /// </summary>
    public static async Task<LgConnection> ConnectAsync(string host, LgConnectionOptions? options = null, CancellationToken cancellationToken = default)
    {
        var connection = await TryConnectAsync(host, options, null, cancellationToken).ConfigureAwait(false);
        return connection ?? throw new LgException($"Unable to connect to LG WebOS TV at {host} on ws://3000 or wss://3001") { DeliveryState = "not-sent" };
    }

    /// <summary>
    /// Closes the current websocket, if any, and opens a new one to the same
    /// host. Listeners opened on the old websocket are told it closed.
    /// Returns false when the TV cannot be reached again.
    /// </summary>
    public async Task<bool> ReconnectAsync(TimeSpan? connectTimeout = null, CancellationToken cancellationToken = default)
    {
        await CloseAsync(CancellationToken.None).ConfigureAwait(false);
        return await OpenAsync(connectTimeout, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> OpenAsync(TimeSpan? connectTimeout, CancellationToken cancellationToken)
    {
        var timeout = _options.EffectiveConnectTimeout(connectTimeout);
        foreach (var endpoint in _options.EndpointsFor(Host))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var socket = new ClientWebSocket();
            socket.Options.KeepAliveInterval = _options.KeepAliveInterval;
            if (endpoint.Scheme == "wss")
            {
                // The TV presents a certificate it signed itself, so there is no
                // authority to validate it against. Scope the exception to this socket.
                socket.Options.RemoteCertificateValidationCallback = static (_, _, _, _) => true;
            }

            using var connectCancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectCancel.CancelAfter(timeout);
            try
            {
                await socket.ConnectAsync(endpoint, connectCancel.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or System.Net.Sockets.SocketException or InvalidOperationException or System.Security.Authentication.AuthenticationException)
            {
                socket.Dispose();
                cancellationToken.ThrowIfCancellationRequested();
                continue;
            }

            lock (_gate)
            {
                _socket = socket;
                _closed = false;
                Endpoint = endpoint;
                _receiveCancel = new CancellationTokenSource();
                _receiveLoop = Task.Run(() => ReceiveLoopAsync(socket, _receiveCancel.Token));
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Starts listening for messages. With an id, the listener receives every
    /// message that echoes that id and every message that carries no id at
    /// all. With <paramref name="includeUnclaimed"/>, it also receives
    /// messages whose id no listener asked for. Dispose the listener when done.
    /// </summary>
    public LgMessageStream OpenStream(string? id, bool includeUnclaimed = false)
    {
        var stream = new LgMessageStream(this, id, includeUnclaimed);
        lock (_gate)
        {
            if (_closed || _socket is null)
            {
                stream.Deliver(LgMessage.Closed());
            }
            else
            {
                _streams.Add(stream);
            }
        }

        return stream;
    }

    internal void RemoveStream(LgMessageStream stream)
    {
        lock (_gate)
        {
            _streams.Remove(stream);
        }
    }

    /// <summary>
    /// Sends one JSON envelope. Returns false when the websocket is closed or
    /// the send fails; it does not throw for a broken connection.
    /// </summary>
    public async Task<bool> SendAsync(JsonObject message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ClientWebSocket? socket;
        lock (_gate)
        {
            socket = _closed ? null : _socket;
        }

        if (socket is null || socket.State != WebSocketState.Open)
        {
            return false;
        }

        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString(LgJson.WireOptions));
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException or InvalidOperationException
            // A socket that drops during the send reports that as a cancel.
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return false;
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>
    /// Sends a request envelope and waits for the first reply that echoes its
    /// id. Returns null when the send fails or no reply arrives in time; a
    /// closed connection is returned as a message whose
    /// <see cref="LgMessage.IsClose"/> is true.
    /// </summary>
    /// <param name="id">The request id. Use a different id for every request so a late reply cannot be mistaken for the next one.</param>
    /// <param name="uri">The full request URI, including its scheme (for example <c>ssap://system/getSystemInfo</c>).</param>
    /// <param name="payload">The request payload, or null for an empty object.</param>
    /// <param name="timeout">How long to wait for the reply.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    public async Task<LgMessage?> RequestAsync(string id, string uri, JsonObject? payload, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentException.ThrowIfNullOrEmpty(uri);
        var message = new JsonObject
        {
            ["id"] = id,
            ["type"] = "request",
            ["uri"] = uri,
            ["payload"] = payload is null ? new JsonObject() : payload.DeepClone(),
        };

        using var stream = OpenStream(id);
        if (!await SendAsync(message, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return await stream.ReadAsync(timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Closes the websocket politely and stops the receive loop. Safe to call more than once.</summary>
    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        ClientWebSocket? socket;
        CancellationTokenSource? receiveCancel;
        Task? receiveLoop;
        lock (_gate)
        {
            if (_closed && _socket is null)
            {
                return;
            }

            _closed = true;
            socket = _socket;
            receiveCancel = _receiveCancel;
            receiveLoop = _receiveLoop;
            _socket = null;
            _receiveCancel = null;
            _receiveLoop = null;
        }

        if (socket is not null)
        {
            if (socket.State == WebSocketState.Open)
            {
                using var closeCancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                closeCancel.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, closeCancel.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
                {
                    // The TV may already have dropped the socket; there is nothing left to close.
                }
            }

            receiveCancel?.Cancel();
            if (receiveLoop is not null)
            {
                try
                {
                    await receiveLoop.WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
                {
                    // The loop is abandoned; disposing the socket below ends it.
                }
            }

            socket.Dispose();
            receiveCancel?.Dispose();
        }

        NotifyClosed();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await CloseAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        using var assembled = new MemoryStream();
        try
        {
            while (!cancellationToken.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                assembled.SetLength(0);
                ValueWebSocketReceiveResult result;
                var tooLarge = false;
                do
                {
                    result = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }

                    if (!tooLarge)
                    {
                        if (assembled.Length + result.Count > _options.MaximumMessageBytes)
                        {
                            tooLarge = true;
                        }
                        else
                        {
                            assembled.Write(buffer, 0, result.Count);
                        }
                    }
                }
                while (!result.EndOfMessage);

                if (tooLarge)
                {
                    return;
                }

                if (result.MessageType != WebSocketMessageType.Text)
                {
                    continue;
                }

                var json = LgJson.ParseObject(Encoding.UTF8.GetString(assembled.GetBuffer(), 0, (int)assembled.Length));
                if (json is not null)
                {
                    Dispatch(new LgMessage(json));
                }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Fall through: listeners are told the connection closed.
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_socket, socket))
                {
                    _closed = true;
                }
            }

            NotifyClosed(socket);
        }
    }

    private void Dispatch(LgMessage message)
    {
        var id = message.Id;
        lock (_gate)
        {
            var claimed = false;
            foreach (var stream in _streams)
            {
                if (id is null || (stream.Id is not null && stream.Id == id))
                {
                    stream.Deliver(message);
                    claimed = true;
                }
            }

            if (claimed)
            {
                return;
            }

            foreach (var stream in _streams)
            {
                if (stream.IncludeUnclaimed)
                {
                    stream.Deliver(message);
                }
            }
        }
    }

    private void NotifyClosed(ClientWebSocket? onlyIfCurrent = null)
    {
        LgMessageStream[] streams;
        lock (_gate)
        {
            if (onlyIfCurrent is not null && _socket is not null && !ReferenceEquals(_socket, onlyIfCurrent))
            {
                return;
            }

            streams = _streams.ToArray();
            _streams.Clear();
        }

        foreach (var stream in streams)
        {
            stream.Deliver(LgMessage.Closed());
            stream.Complete();
        }
    }
}

/// <summary>
/// A listener for messages from the TV, created by
/// <see cref="LgConnection.OpenStream"/>. Messages queue up until read.
/// </summary>
public sealed class LgMessageStream : IDisposable
{
    private readonly LgConnection _owner;
    private readonly Channel<LgMessage> _channel = Channel.CreateUnbounded<LgMessage>(new UnboundedChannelOptions { SingleReader = false, SingleWriter = false });

    internal LgMessageStream(LgConnection owner, string? id, bool includeUnclaimed)
    {
        _owner = owner;
        Id = id;
        IncludeUnclaimed = includeUnclaimed;
    }

    /// <summary>The request id this listener is bound to, or null for a listener that only takes unclaimed messages.</summary>
    public string? Id { get; }

    /// <summary>True when the listener also receives messages no other listener asked for.</summary>
    public bool IncludeUnclaimed { get; }

    internal void Deliver(LgMessage message) => _channel.Writer.TryWrite(message);

    internal void Complete() => _channel.Writer.TryComplete();

    /// <summary>
    /// Waits for the next message. Returns null when the timeout passes
    /// first, and a message whose <see cref="LgMessage.IsClose"/> is true
    /// when the connection closed.
    /// </summary>
    public async Task<LgMessage?> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (_channel.Reader.TryRead(out var ready))
        {
            return ready;
        }

        if (timeout <= TimeSpan.Zero)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }

        using var timeoutCancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCancel.CancelAfter(timeout);
        try
        {
            while (await _channel.Reader.WaitToReadAsync(timeoutCancel.Token).ConfigureAwait(false))
            {
                if (_channel.Reader.TryRead(out var message))
                {
                    return message;
                }
            }

            // The writer completed: the connection is gone.
            return LgMessage.Closed();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _owner.RemoveStream(this);
        _channel.Writer.TryComplete();
    }
}
