using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace Tpgc.Generators.Resolve;

public enum ResolveState
{
    Disconnected,
    Connecting,
    Connected,
}

/// <summary>
/// Connects out to calibration software listening for a Resolve pattern generator and reports each patch it
/// asks for. One session at a time; <see cref="DisconnectAsync"/> or a new <see cref="ConnectAsync"/> ends it.
/// </summary>
public sealed class ResolveClient : IAsyncDisposable
{
    private readonly object _gate = new();
    private CancellationTokenSource? _session;
    private Task? _loop;
    private TcpClient? _tcp;

    /// <summary>How long to wait for the software to accept the connection.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public ResolveState State { get; private set; }
    public string Peer { get; private set; } = "";

    /// <summary>The last message that was not understood, or why the last session ended.</summary>
    public string LastError { get; private set; } = "";

    public int PatternsReceived { get; private set; }
    public ResolvePattern? LastPattern { get; private set; }

    /// <summary>Raised on the socket thread for every new patch (repeats of the same message are skipped).</summary>
    public event Func<ResolvePattern, CancellationToken, Task>? PatternReceived;

    /// <summary>Raised whenever <see cref="State"/> changes.</summary>
    public event Action<ResolveState>? StateChanged;

    /// <summary>Starts a session. Returns once connected; throws when the software cannot be reached.</summary>
    public async Task ConnectAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("Enter the address of the computer running the calibration software.");
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port), "The port must be between 1 and 65535.");
        await DisconnectAsync().ConfigureAwait(false);

        var session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tcp = new TcpClient { NoDelay = true };
        lock (_gate)
        {
            _session = session;
            _tcp = tcp;
        }
        Peer = $"{host.Trim()}:{port}";
        LastError = "";
        PatternsReceived = 0;
        LastPattern = null;
        SetState(ResolveState.Connecting);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
            timeout.CancelAfter(ConnectTimeout);
            await tcp.ConnectAsync(host.Trim(), port, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Close(tcp);
            lock (_gate)
            {
                if (ReferenceEquals(_session, session)) { _session = null; _tcp = null; }
            }
            session.Dispose();
            LastError = error is OperationCanceledException && !cancellationToken.IsCancellationRequested
                ? $"No answer from {Peer} within {ConnectTimeout.TotalSeconds:0} s."
                : error is OperationCanceledException ? "Cancelled." : $"Could not connect to {Peer}: {error.Message}";
            SetState(ResolveState.Disconnected);
            if (error is OperationCanceledException && cancellationToken.IsCancellationRequested) throw;
            throw new IOException(LastError, error);
        }
        // A reset on close makes software that never reads the socket notice the disconnect on its next send.
        tcp.LingerState = new LingerOption(true, 0);
        SetState(ResolveState.Connected);
        _loop = Task.Run(() => ReadLoopAsync(tcp, session.Token));
    }

    /// <summary>Ends the session (or cancels a connection in progress).</summary>
    public async Task DisconnectAsync()
    {
        CancellationTokenSource? session;
        TcpClient? tcp;
        Task? loop;
        lock (_gate)
        {
            session = _session;
            tcp = _tcp;
            loop = _loop;
            _session = null;
            _tcp = null;
            _loop = null;
        }
        if (session is null) return;
        session.Cancel();
        if (tcp is not null) Close(tcp);
        if (loop is not null)
        {
            try { await loop.ConfigureAwait(false); } catch { /* the loop reports its own end */ }
        }
        session.Dispose();
        SetState(ResolveState.Disconnected);
    }

    private async Task ReadLoopAsync(TcpClient tcp, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        string lastKey = "";
        string reason = "The calibration software closed the connection.";
        try
        {
            var stream = tcp.GetStream();
            while (!cancellationToken.IsCancellationRequested)
            {
                await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
                int length = BinaryPrimitives.ReadInt32BigEndian(header);
                if (length <= 0 || length > ResolveProtocol.MaxMessageLength)
                {
                    reason = $"The calibration software sent a message of {length} bytes; the session was closed.";
                    break;
                }
                var body = new byte[length];
                await stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
                var xml = Encoding.UTF8.GetString(body);
                var pattern = ResolveProtocol.Parse(xml);
                if (pattern is null)
                {
                    LastError = "A message without a colour was ignored.";
                    continue;
                }
                var key = pattern.ToString();
                if (key == lastKey) continue;
                lastKey = key;
                LastPattern = pattern;
                PatternsReceived++;
                if (PatternReceived is { } handler)
                {
                    try
                    {
                        await handler(pattern, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        LastError = error.Message;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            reason = "";
        }
        catch (EndOfStreamException)
        {
        }
        catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException)
        {
            if (cancellationToken.IsCancellationRequested) reason = "";
            else reason = $"The connection was lost: {error.Message.TrimEnd('.', ' ')}.";
        }
        if (reason.Length > 0) LastError = reason;
        bool mine;
        lock (_gate)
        {
            mine = ReferenceEquals(_tcp, tcp);
            if (mine) { _tcp = null; _session?.Dispose(); _session = null; _loop = null; }
        }
        Close(tcp);
        if (mine) SetState(ResolveState.Disconnected);
    }

    private static void Close(TcpClient tcp)
    {
        try { tcp.Close(); } catch { /* already closed */ }
    }

    private void SetState(ResolveState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(state);
    }

    public ValueTask DisposeAsync() => new(DisconnectAsync());
}
