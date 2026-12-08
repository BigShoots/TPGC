using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Tpgc.Core.Patterns;

namespace Tpgc.PatchGenerator;

/// <summary>A copy of TPGC this companion has paired with.</summary>
public sealed record CompanionHostPairing(string Token, string Computer);

/// <summary>What a <see cref="CompanionHost"/> is doing.</summary>
public enum CompanionHostState
{
    Stopped,
    /// <summary>Waiting for TPGC to connect.</summary>
    Listening,
    /// <summary>A copy of TPGC asked to pair; <see cref="CompanionHost.PairingCode"/> is to be typed into it.</summary>
    Pairing,
    /// <summary>TPGC is connected (the patch window runs while it shows patches).</summary>
    Connected,
}

public sealed record CompanionHostOptions
{
    /// <summary>The port TPGC connects to.</summary>
    public int Port { get; init; } = CompanionHost.DefaultPort;

    /// <summary>The address to listen on. Every address by default; tests use loopback.</summary>
    public IPAddress ListenAddress { get; init; } = IPAddress.Any;

    /// <summary>The patch window program (the same one the TPGC Pattern Generator runs).</summary>
    public string ExecutablePath { get; init; } = "";

    /// <summary>The display the patch window opens on; null lets the program ask.</summary>
    public string? Display { get; init; }

    /// <summary>The name TPGC shows for this computer.</summary>
    public string ComputerName { get; init; } = Environment.MachineName;

    /// <summary>The version TPGC shows for this companion.</summary>
    public string Version { get; init; } = "";

    /// <summary>Copies of TPGC paired before, which connect without a code.</summary>
    public IReadOnlyCollection<CompanionHostPairing> Paired { get; init; } = [];

    /// <summary>
    /// Let TPGC on this same computer (a loopback connection) in without a code. Other computers
    /// always pair. Tests turn this off to exercise pairing over loopback.
    /// </summary>
    public bool TrustThisComputer { get; init; } = true;

    /// <summary>How long a pairing code stays valid.</summary>
    public TimeSpan PairingTimeout { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>
    /// Starts the patch window for TPGC: the local port to poll, the token to present and whether to
    /// cover the display. The default runs <see cref="ExecutablePath"/>; tests replace it.
    /// </summary>
    public Func<int, string, bool, IAsyncDisposable>? Launch { get; init; }
}

/// <summary>
/// The TPGC Companion: runs on the computer whose display is measured. TPGC connects to it over the
/// network (the user types this computer's address into TPGC), pairs once with a six-digit code
/// shown here, and then the companion runs the patch window on this computer's display and passes
/// the window's requests to TPGC over that connection. One copy of TPGC is served at a time.
/// </summary>
public sealed class CompanionHost : IAsyncDisposable
{
    public const int DefaultPort = 8090;
    private const int PairingAttempts = 3;
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(60);

    private readonly CompanionHostOptions _options;
    private readonly object _gate = new();
    private readonly List<CompanionHostPairing> _paired;
    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _listener;
    private Task? _acceptLoop;
    private CompanionWire? _session;
    private CompanionHostState _state = CompanionHostState.Stopped;
    private string _pairingCode = "";
    private string _peerComputer = "";
    private string _peerAddress = "";

    public CompanionHost(CompanionHostOptions options)
    {
        _options = options;
        _paired = options.Paired.Where(p => IsValidToken(p.Token)).ToList();
    }

    /// <summary>Raised (on any thread) when the state, the code or the peer changes.</summary>
    public event Action? Changed;

    /// <summary>Raised (on any thread) when a copy of TPGC pairs; save it so it connects without a code next time.</summary>
    public event Action<CompanionHostPairing>? Paired;

    public CompanionHostState State { get { lock (_gate) return _state; } }

    /// <summary>The code to type into TPGC while <see cref="State"/> is Pairing.</summary>
    public string PairingCode { get { lock (_gate) return _pairingCode; } }

    /// <summary>The computer TPGC runs on (while pairing or connected).</summary>
    public string PeerComputer { get { lock (_gate) return _peerComputer; } }

    /// <summary>The address TPGC connected from.</summary>
    public string PeerAddress { get { lock (_gate) return _peerAddress; } }

    /// <summary>The port listened on. Valid after <see cref="Start"/>.</summary>
    public int Port => _listener?.LocalEndpoint is IPEndPoint endpoint ? endpoint.Port : 0;

    public void Start()
    {
        if (_listener is not null) return;
        var listener = new TcpListener(_options.ListenAddress, _options.Port);
        try
        {
            listener.Start();
        }
        catch (SocketException error)
        {
            throw new PatternGeneratorException(error.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? $"Port {_options.Port} is already in use on this computer. Choose another port."
                : $"The TPGC Companion could not listen on port {_options.Port}: {error.Message}", error);
        }
        _listener = listener;
        SetState(CompanionHostState.Listening);
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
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
        await using var wire = new CompanionWire(client);
        string? busyWith = null;
        lock (_gate)
        {
            if (_session is not null) busyWith = _peerComputer;
            else _session = wire;
        }
        if (busyWith is not null)
        {
            // Read the greeting first: closing with unread data resets the connection and can lose the answer.
            try
            {
                using var greeting = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                greeting.CancelAfter(TimeSpan.FromSeconds(5));
                await wire.ReceiveAsync(greeting.Token).ConfigureAwait(false);
            }
            catch (Exception) { }
            await RefuseAsync(wire, $"This TPGC Companion is in use by {(busyWith.Length > 0 ? busyWith : "another copy of TPGC")}.").ConfigureAwait(false);
            return;
        }
        IAsyncDisposable? window = null;
        LoopbackHttpServer? relay = null;
        var replies = new Dictionary<long, TaskCompletionSource<JsonObject>>();
        long nextId = 0;
        try
        {
            using var hello = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            hello.CancelAfter(TimeSpan.FromSeconds(15));
            var first = await wire.ReceiveAsync(hello.Token).ConfigureAwait(false);
            if (first is null || CompanionWire.Type(first) != "hello" || CompanionWire.Text(first, "protocol") != CompanionWire.Protocol)
            {
                await RefuseAsync(wire, "This is not a TPGC that this companion understands. Update both to the same version.").ConfigureAwait(false);
                return;
            }
            var computer = Clean(CompanionWire.Text(first, "client"));
            lock (_gate)
            {
                _peerComputer = computer;
                _peerAddress = wire.RemoteAddress;
            }
            var local = _options.TrustThisComputer && IPAddress.TryParse(wire.RemoteAddress, out var from) && IPAddress.IsLoopback(from);
            if (!local && !IsKnown(CompanionWire.Text(first, "token")) && !await PairAsync(wire, computer).ConfigureAwait(false)) return;

            var welcome = CompanionWire.Message("welcome");
            welcome["protocol"] = CompanionWire.Protocol;
            welcome["computer"] = _options.ComputerName;
            welcome["platform"] = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
            welcome["version"] = _options.Version;
            welcome["display"] = _options.Display ?? "";
            await wire.SendAsync(welcome, _stop.Token).ConfigureAwait(false);
            SetState(CompanionHostState.Connected);

            while (await wire.ReceiveAsync(_stop.Token).ConfigureAwait(false) is { } message)
            {
                switch (CompanionWire.Type(message))
                {
                    case "start":
                        await StopWindowAsync().ConfigureAwait(false);
                        try
                        {
                            relay = new LoopbackHttpServer((request, token) => RelayAsync(wire, replies, () => Interlocked.Increment(ref nextId), request, token));
                            relay.Start();
                            var fullscreen = message["fullscreen"] is JsonValue f && f.TryGetValue<bool>(out var cover) ? cover : true;
                            window = (_options.Launch ?? LaunchWindow)(relay.Port, CompanionWire.Text(message, "token"), fullscreen);
                            await wire.SendAsync(CompanionWire.Message("started"), _stop.Token).ConfigureAwait(false);
                        }
                        catch (Exception error)
                        {
                            await StopWindowAsync().ConfigureAwait(false);
                            var failed = CompanionWire.Message("error");
                            failed["message"] = error is PatternGeneratorException ? error.Message : $"The patch window could not be started: {error.Message}";
                            await wire.SendAsync(failed, _stop.Token).ConfigureAwait(false);
                        }
                        break;
                    case "reply":
                        TaskCompletionSource<JsonObject>? waiting;
                        lock (replies)
                        {
                            var id = message["id"] is JsonValue v && v.TryGetValue<long>(out var n) ? n : -1;
                            if (replies.Remove(id, out waiting)) { }
                        }
                        waiting?.TrySetResult(message);
                        break;
                    case "stop":
                        await StopWindowAsync().ConfigureAwait(false);
                        break;
                }
            }
        }
        catch (Exception)
        {
            // A dropped or broken connection ends the session; the companion keeps listening.
        }
        finally
        {
            await StopWindowAsync().ConfigureAwait(false);
            lock (_gate)
            {
                _session = null;
                _peerComputer = "";
                _peerAddress = "";
                _pairingCode = "";
            }
            SetState(_stop.IsCancellationRequested ? CompanionHostState.Stopped : CompanionHostState.Listening);
        }

        async Task StopWindowAsync()
        {
            // Answer the window's requests still waiting for TPGC first, or closing the window waits for them.
            lock (replies)
            {
                foreach (var waiting in replies.Values) waiting.TrySetCanceled();
                replies.Clear();
            }
            if (window is not null)
            {
                try { await window.DisposeAsync().ConfigureAwait(false); } catch (Exception) { }
                window = null;
            }
            if (relay is not null)
            {
                await relay.DisposeAsync().ConfigureAwait(false);
                relay = null;
            }
        }
    }

    /// <summary>Asks TPGC for the code shown here. True once paired.</summary>
    private async Task<bool> PairAsync(CompanionWire wire, string computer)
    {
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        lock (_gate) _pairingCode = code;
        SetState(CompanionHostState.Pairing);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(_options.PairingTimeout);
        try
        {
            var ask = CompanionWire.Message("pair");
            ask["computer"] = _options.ComputerName;
            await wire.SendAsync(ask, timeout.Token).ConfigureAwait(false);
            for (var attempt = 1; attempt <= PairingAttempts; attempt++)
            {
                var answer = await wire.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                if (answer is null || CompanionWire.Type(answer) != "pair-code") return false;
                if (FixedEquals(CompanionWire.Text(answer, "code").Trim(), code))
                {
                    var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
                    var pairing = new CompanionHostPairing(token, computer);
                    lock (_gate)
                    {
                        // A computer that pairs again replaces its earlier pairing.
                        if (computer.Length > 0) _paired.RemoveAll(p => string.Equals(p.Computer, computer, StringComparison.OrdinalIgnoreCase));
                        _paired.Add(pairing);
                        _pairingCode = "";
                    }
                    Paired?.Invoke(pairing);
                    var paired = CompanionWire.Message("paired");
                    paired["token"] = token;
                    await wire.SendAsync(paired, timeout.Token).ConfigureAwait(false);
                    return true;
                }
                var wrong = CompanionWire.Message(attempt < PairingAttempts ? "pair-retry" : "pair-failed");
                wrong["message"] = attempt < PairingAttempts
                    ? "That code is not the one the TPGC Companion shows. Try again."
                    : "The code was wrong too many times. Connect again to get a new code.";
                await wire.SendAsync(wrong, timeout.Token).ConfigureAwait(false);
            }
            return false;
        }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
        {
            var expired = CompanionWire.Message("pair-failed");
            expired["message"] = "The pairing code expired. Connect again to get a new code.";
            try { await wire.SendAsync(expired).ConfigureAwait(false); } catch (Exception) { }
            return false;
        }
        finally
        {
            lock (_gate) _pairingCode = "";
        }
    }

    /// <summary>Passes one patch-window request to TPGC and returns its answer.</summary>
    private static async Task<LoopbackReply> RelayAsync(CompanionWire wire, Dictionary<long, TaskCompletionSource<JsonObject>> replies,
        Func<long> nextId, LoopbackRequest request, CancellationToken cancellationToken)
    {
        var id = nextId();
        var answer = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (replies) replies[id] = answer;
        try
        {
            var message = CompanionWire.Message("request");
            message["id"] = id;
            message["method"] = request.Method;
            message["path"] = request.Path;
            message["query"] = request.Query;
            message["body"] = request.Body;
            await wire.SendAsync(message, cancellationToken).ConfigureAwait(false);
            var reply = await answer.Task.WaitAsync(ReplyTimeout, cancellationToken).ConfigureAwait(false);
            var status = reply["status"] is JsonValue s && s.TryGetValue<int>(out var code) ? code : 502;
            var body = CompanionWire.Text(reply, "body");
            return new LoopbackReply(status, body.Length > 0 ? Convert.FromBase64String(body) : [],
                CompanionWire.Text(reply, "content_type") is { Length: > 0 } type ? type : "application/json");
        }
        catch (Exception)
        {
            return new LoopbackReply(503, Encoding.UTF8.GetBytes("{\"status\":\"error\",\"message\":\"TPGC is not connected\"}"));
        }
        finally
        {
            lock (replies) replies.Remove(id);
        }
    }

    private IAsyncDisposable LaunchWindow(int port, string token, bool fullscreen)
    {
        if (!File.Exists(_options.ExecutablePath))
            throw new PatternGeneratorException($"The patch window program is missing on this computer: {_options.ExecutablePath}");
        var start = new ProcessStartInfo(_options.ExecutablePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(_options.ExecutablePath)!,
        };
        start.ArgumentList.Add($"--server=http://127.0.0.1:{port}");
        start.ArgumentList.Add($"--token={token}");
        if (!string.IsNullOrWhiteSpace(_options.Display)) start.ArgumentList.Add($"--display={_options.Display}");
        return new WindowProcess(Process.Start(start) ?? throw new PatternGeneratorException("The patch window could not be started."));
    }

    private bool IsKnown(string token)
    {
        if (!IsValidToken(token)) return false;
        lock (_gate) return _paired.Any(p => FixedEquals(p.Token, token));
    }

    private static async Task RefuseAsync(CompanionWire wire, string text)
    {
        var refused = CompanionWire.Message("error");
        refused["message"] = text;
        try { await wire.SendAsync(refused).ConfigureAwait(false); } catch (Exception) { }
    }

    private void SetState(CompanionHostState state)
    {
        lock (_gate) _state = state;
        Changed?.Invoke();
    }

    private static bool IsValidToken(string token) =>
        token.Length == 64 && token.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static string Clean(string text)
    {
        var kept = new string(text.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return kept.Length > 64 ? kept[..64] : kept;
    }

    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _listener?.Stop();
        CompanionWire? session;
        lock (_gate) session = _session;
        if (session is not null) await session.DisposeAsync().ConfigureAwait(false);
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.ConfigureAwait(false); } catch (Exception) { }
        }
        SetState(CompanionHostState.Stopped);
    }

    private sealed class WindowProcess(Process process) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync().ConfigureAwait(false);
                }
            }
            catch (Exception) { }
            process.Dispose();
        }
    }
}
