using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Tpgc.Core.Patterns;

namespace Tpgc.Generators.MadTpg;

/// <summary>How to reach madTPG and how long to wait for it.</summary>
public sealed record MadTpgOptions
{
    /// <summary>Host name or IP address of the PC that runs madTPG.</summary>
    public required string Host { get; init; }

    /// <summary>Ports to try, in order.</summary>
    public IReadOnlyList<int> Ports { get; init; } = MadTpgProtocol.DefaultPorts;

    /// <summary>Longest wait for one port to accept the connection.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary>Longest wait for each step of the greeting.</summary>
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(4);

    /// <summary>Longest wait for the answer to an ordinary command.</summary>
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How long a refused pattern command is retried. madTPG refuses pattern commands for
    /// a moment while it re-initialises its output after an HDR switch or a LUT load.
    /// </summary>
    public TimeSpan SettleTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Pause between two tries of a refused pattern command.</summary>
    public TimeSpan SettleRetryDelay { get; init; } = TimeSpan.FromMilliseconds(150);

    /// <summary>Longest wait for madTPG to enter or leave fullscreen.</summary>
    public TimeSpan FullscreenTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Longest wait for madVR to take a 3D LUT.</summary>
    public TimeSpan LutLoadTimeout { get; init; } = TimeSpan.FromSeconds(300);

    /// <summary>Receives short progress and problem messages, for a log.</summary>
    public Action<string>? Log { get; init; }
}

/// <summary>
/// Shows patches through madTPG, the test pattern generator of the madVR video renderer,
/// over the network. Measurements then go through madVR's real video pipeline: its 3D LUT,
/// output levels, dithering and HDR handling. The PC only needs madTPG running with LAN
/// access enabled in the madVR tray menu.
/// </summary>
/// <remarks>
/// Session: both ends send "hello" (component empty, UTF-16 <c>key=value</c> pairs each
/// ended by a tab). madTPG's hello carries component "madTPG", its instance and its
/// version. The end with the numerically larger IPv4 address (on one host: the larger
/// process id) sends "confirm". "StartTestPattern" then opens pattern mode. Command
/// parameters are plain text such as <c>0.5|0.5|0.5</c>; a command is answered by a
/// "reply" message with the same number, normally "+" or "-". ShowRGB values are signal
/// levels, black 0.0 and white 1.0, and madTPG replies once the pattern has been output.
/// </remarks>
public sealed class MadTpgGenerator : IPatternGenerator
{
    private const string Component = "madTPG";
    private static readonly double[] Bt2020D65 = [0.708, 0.292, 0.170, 0.797, 0.131, 0.046, 0.3127, 0.3290];

    private readonly MadTpgOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly byte[] _module = new byte[8];
    private readonly uint _processId = (uint)Environment.ProcessId;

    private TcpClient? _client;
    private NetworkStream? _stream;
    private byte[] _buffer = new byte[8192];
    private int _buffered;
    private int _commandNo;
    private byte[] _instance = new byte[8];
    private Dictionary<string, string> _peer = new(StringComparer.Ordinal);
    private uint? _peerProcessId;
    private bool _confirmed;
    private bool _wanted;
    private bool _disposed;
    private string _error = "";

    // What madTPG was last told, so unchanged settings are not sent again.
    private int? _area;
    private int? _background;
    private bool? _lut3d;
    private bool? _hdr;
    private string _hdrMetadata = "";

    /// <summary>Creates a generator for the madTPG named in <paramref name="options"/>.</summary>
    public MadTpgGenerator(MadTpgOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.Host))
            throw new ArgumentException("A host name or IP address is required.", nameof(options));
        _options = options;
        BinaryPrimitives.WriteUInt32LittleEndian(_module, _processId);
        BinaryPrimitives.WriteUInt32LittleEndian(_module.AsSpan(4), 0x43475054);
        Info = new GeneratorInfo("madtpg", $"madTPG ({options.Host})",
            GeneratorCapabilities.WindowSize | GeneratorCapabilities.ConstantApl | GeneratorCapabilities.Hdr10 |
            GeneratorCapabilities.SignalSwitching | GeneratorCapabilities.HdrMetadata | GeneratorCapabilities.TenBit |
            GeneratorCapabilities.Lut3D);
    }

    /// <inheritdoc />
    public GeneratorInfo Info { get; }

    /// <inheritdoc />
    public bool IsConnected => _stream is not null && _confirmed;

    /// <summary>
    /// Whether patches go through the 3D LUT loaded in madVR. Off measures the display
    /// without correction; on verifies the result of a calibration.
    /// </summary>
    public bool UseMadVr3dLut { get; set; }

    /// <summary>madVR's version as announced in the greeting; empty before connecting.</summary>
    public string MadVrVersion => _peer.GetValueOrDefault("mvrVersion", "");

    /// <summary>Name of the PC madTPG runs on, as announced in the greeting.</summary>
    public string PeerComputerName => _peer.GetValueOrDefault("computerName", "");

    /// <summary>The port the session uses; 0 when not connected.</summary>
    public int Port { get; private set; }

    /// <summary>The PC's output black level (0 or 16), when madTPG reported it.</summary>
    public int? BlackLevel { get; private set; }

    /// <summary>The PC's output white level (235 or 255), when madTPG reported it.</summary>
    public int? WhiteLevel { get; private set; }

    /// <summary>The most recent problem reported by the connection; empty when there was none.</summary>
    public string LastError => _error;

    /// <summary>
    /// Connects to madTPG: tries its ports in turn, exchanges the greeting, settles which
    /// end confirms the session, then starts pattern mode.
    /// </summary>
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _wanted = true;
            await ConnectCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Leaves pattern mode, says goodbye and closes the connection.</summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _wanted = false;
            if (_stream is null) return;
            try
            {
                await OkAsync("StopTestPattern", null, TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
                if (_stream is not null) await SendAsync("bye", [], "", cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Close("disconnected");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Shows a patch. The code values are turned into signal levels (black 0.0, white 1.0);
    /// madTPG maps those to the PC's output levels itself. The madVR 3D LUT state, the HDR
    /// switch with its metadata, and the window size are sent only when they change.
    /// </summary>
    public async Task ShowPatchAsync(PatchRequest patch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(patch);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (patch.Signal is SignalMode.Hlg or SignalMode.DolbyVision)
            throw new PatternGeneratorException("madTPG shows SDR and HDR10 patches only; switch the signal mode");

        var levels = SignalLevels(patch);
        var (area, background) = PatternArea(patch);
        var hdr = patch.Signal == SignalMode.Hdr10;
        double[]? metadata = hdr ? [.. Bt2020D65, patch.MinLuminance, patch.MaxLuminance, patch.MaxCll, patch.MaxFall] : null;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            await ShowCoreAsync(levels, area, background, UseMadVr3dLut, hdr, metadata, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Removes the patch by showing full-field black.</summary>
    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            await ShowCoreAsync([0, 0, 0], 100, 0, null, null, null, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Makes madTPG's window fullscreen, or returns it to a normal window.</summary>
    public async Task SetFullscreenAsync(bool fullscreen, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            if (!await OkAsync(fullscreen ? "EnterFullscreen" : "LeaveFullscreen", null, _options.FullscreenTimeout, cancellationToken).ConfigureAwait(false))
                throw Failure("madTPG did not change fullscreen");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Loads a 3D LUT into one of madVR's slots (0 BT.709, 1 SMPTE-C, 2 EBU/PAL, 3 BT.2020,
    /// 4 DCI-P3).
    /// </summary>
    /// <param name="lutData">
    /// The LUT block of a .3dlut file: everything from its LUT offset, which is the lattice
    /// plus any trailer. See <see cref="ExtractLutBlock"/>.
    /// </param>
    /// <param name="slot">The gamut slot, 0 to 4.</param>
    /// <param name="save">Keep the LUT in madVR's settings; otherwise it lasts for the session.</param>
    /// <param name="hdr">Load it as the HDR LUT of the slot, for HDR output.</param>
    /// <param name="cancellationToken">Cancels the wait for madVR.</param>
    public async Task Load3dLutAsync(ReadOnlyMemory<byte> lutData, int slot, bool save, bool hdr, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (slot is < 0 or > 4) throw new ArgumentOutOfRangeException(nameof(slot), "The madVR LUT slot is 0 to 4.");
        var parameters = new byte[8 + lutData.Length + (hdr ? 4 : 0)];
        BinaryPrimitives.WriteInt32LittleEndian(parameters, save ? 1 : 0);
        BinaryPrimitives.WriteInt32LittleEndian(parameters.AsSpan(4), slot);
        lutData.Span.CopyTo(parameters.AsSpan(8));
        // The trailing zero of an HDR load selects "HDR output" rather than "HDR to SDR".

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            var ok = await OkAsync(hdr ? "LoadHdr3dlut" : "Load3dlut", parameters, _options.LutLoadTimeout, cancellationToken).ConfigureAwait(false);
            // madVR selects and enables the loaded LUT, so everything is sent again next time.
            ResetSentState();
            if (!ok) throw Failure("madVR did not accept the 3D LUT");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Reads a madVR .3dlut file and loads it into madVR.</summary>
    public async Task Load3dLutFileAsync(string path, int slot, bool save, bool hdr, CancellationToken cancellationToken = default)
    {
        byte[] file;
        try
        {
            file = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PatternGeneratorException($"Could not read the LUT file ({ex.Message}).", ex);
        }
        await Load3dLutAsync(ExtractLutBlock(file), slot, save, hdr, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Returns the part of a madVR .3dlut file that is sent to madVR: everything from the
    /// LUT offset stored in the file header.
    /// </summary>
    public static ReadOnlyMemory<byte> ExtractLutBlock(ReadOnlyMemory<byte> file)
    {
        if (file.Length <= 96 || !file.Span[..4].SequenceEqual("3DLT"u8))
            throw new PatternGeneratorException("Not a madVR .3dlut file.");
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(file.Span[80..]);
        if (offset < 96 || offset >= file.Length)
            throw new PatternGeneratorException("The .3dlut file has an invalid LUT offset.");
        return file[(int)offset..];
    }

    /// <summary>
    /// Turns the code values of a patch into signal levels, black 0.0 and white 1.0. For
    /// limited range, black is code 16 and white is code 235 at 8 bits, scaled for higher
    /// bit depths. Levels are rounded to six decimal places.
    /// </summary>
    public static double[] SignalLevels(PatchRequest patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        var inputMax = patch.InputMax < 1 ? 255 : patch.InputMax;
        double scale = inputMax switch { 255 => 1, 1023 => 4, 4095 => 16, _ => inputMax / 255.0 };
        var (low, high) = patch.Range == SignalRange.Limited ? (16 * scale, 235 * scale) : (0.0, inputMax);
        double Level(double code) => Math.Round((code - low) / (high - low), 6, MidpointRounding.ToEven);
        return [Level(patch.R), Level(patch.G), Level(patch.B)];
    }

    /// <summary>
    /// The window area and background level madTPG is given. A constant-APL patch is a 10%
    /// window on a background at the APL percentage; otherwise the window percentage on black.
    /// A <see cref="PatchRequest.Background"/> wins over the APL background: madTPG takes one grey
    /// level in whole percent, so the colour is approximated by its luma-weighted grey (any tint is
    /// lost) on the requested window (10% for a constant-APL patch).
    /// </summary>
    public static (int Area, int Background) PatternArea(PatchRequest patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        if (PatchBackground.Visible(patch) is { } background)
        {
            int area = patch.AplPercent is not null ? PatchBackground.SurroundWindowPercent
                : patch.WindowPercent is >= 1 and <= 100 ? patch.WindowPercent : 100;
            var level = (int)Math.Round(PatchBackground.SignalLevel(patch, background) * 100, MidpointRounding.AwayFromZero);
            return (area, Math.Clamp(level, 0, 100));
        }
        if (patch.AplPercent is { } apl) return (10, Math.Clamp(apl, 0, 100));
        return (patch.WindowPercent is >= 1 and <= 100 ? patch.WindowPercent : 100, 0);
    }

    /// <summary>
    /// Formats a number the way command parameters carry it: up to eight decimal places,
    /// no trailing zeros.
    /// </summary>
    public static string FormatNumber(double value)
    {
        var text = value.ToString("F8", CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.');
        return text is "-0" or "" ? "0" : text;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await DisconnectAsync(limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or PatternGeneratorException)
        {
            Close("disconnected");
        }
        _disposed = true;
    }

    private async Task ShowCoreAsync(double[] levels, int area, int background, bool? lut3d, bool? hdr, double[]? metadata, CancellationToken ct)
    {
        // madVR 3D LUT on or off: madTPG keeps it until the connection closes.
        if (lut3d is { } useLut && _lut3d != useLut)
        {
            if (!await OkAsync(useLut ? "Enable3dlut" : "Disable3dlut", null, null, ct).ConfigureAwait(false))
                throw Failure($"madTPG refused to {(useLut ? "enable" : "disable")} the madVR 3D LUT");
            _lut3d = useLut;
        }

        // The HDR button switches madTPG's output to HDR10. Toggling it makes madTPG
        // re-initialise its output, so it is only sent on a change; the mastering metadata
        // follows the switch.
        if (hdr is { } wantHdr)
        {
            if (_hdr != wantHdr)
            {
                if (!await OkAsync("SetHdrButton", Ascii(wantHdr ? "+" : "-"), null, ct).ConfigureAwait(false))
                    throw Failure($"madTPG refused to switch HDR {(wantHdr ? "on" : "off")}");
                _hdr = wantHdr;
                _hdrMetadata = "";
            }
            if (wantHdr && metadata is not null)
            {
                var text = string.Join("|", metadata.Select(FormatNumber));
                if (_hdrMetadata != text)
                {
                    if (await SettledAsync(() => OkAsync("SetHdrMetadata", Ascii(text), null, ct), ct).ConfigureAwait(false))
                        _hdrMetadata = text;
                    else
                        _options.Log?.Invoke("madTPG did not accept SetHdrMetadata");
                }
            }
        }

        area = Math.Clamp(area, 1, 100);
        background = Math.Clamp(background, 0, 100);
        if (_area != area || _background != background)
        {
            var config = string.Create(CultureInfo.InvariantCulture, $"{area}|{background}|0|20");
            if (!await SettledAsync(() => OkAsync("SetPatternConfig", Ascii(config), null, ct), ct).ConfigureAwait(false))
                _options.Log?.Invoke($"madTPG did not accept SetPatternConfig {area}|{background}");
            (_area, _background) = (area, background);
        }

        var rgb = string.Join("|", levels.Select(FormatNumber));
        if (!await SettledAsync(() => OkAsync("ShowRGB", Ascii(rgb), null, ct), ct).ConfigureAwait(false))
        {
            throw IsConnected
                ? new PatternGeneratorException("madTPG could not show the patch (is madVR installed and madTPG's window open?)")
                : new PatternGeneratorException(_error.Length > 0 ? $"{_error}. Check that madTPG is still running, then connect again." : "madTPG disconnected. Check that it is still running, then connect again.");
        }
    }

    private async Task<bool> SettledAsync(Func<Task<bool>> attempt, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + _options.SettleTimeout;
        while (true)
        {
            if (await attempt().ConfigureAwait(false)) return true;
            if (!IsConnected || DateTime.UtcNow >= deadline) return false;
            await Task.Delay(_options.SettleRetryDelay, ct).ConfigureAwait(false);
        }
    }

    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (IsConnected) return;
        if (!_wanted)
            throw new PatternGeneratorException($"madTPG on {_options.Host} is not connected. Connect to it first.");
        // The session was lost (madTPG closed, or ended the session): open it again.
        await ConnectCoreAsync(ct).ConfigureAwait(false);
    }

    private async Task ConnectCoreAsync(CancellationToken ct)
    {
        if (_stream is not null) Close("reconnecting");
        _error = "";
        var last = "";
        try
        {
            foreach (var port in _options.Ports)
            {
                ct.ThrowIfCancellationRequested();
                var client = new TcpClient();
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    limit.CancelAfter(_options.ConnectTimeout);
                    await client.ConnectAsync(_options.Host, port, limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    client.Dispose();
                    last = $"no answer on port {port}";
                    continue;
                }
                catch (SocketException ex)
                {
                    client.Dispose();
                    last = ex.Message;
                    continue;
                }
                catch
                {
                    client.Dispose();
                    throw;
                }

                client.NoDelay = true;
                _client = client;
                _stream = client.GetStream();
                _buffered = 0;
                _confirmed = false;
                _peer = new Dictionary<string, string>(StringComparer.Ordinal);
                _peerProcessId = null;
                _instance = new byte[8];
                Port = port;

                var os = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";
                var hello = string.Concat(new[]
                {
                    ("computerName", "TPGC"), ("userName", "tpgc"), ("os", os), ("exeFile", "TPGC"),
                    ("exeVersion", "1"), ("exeDescr", "TPGC"), ("exeIcon", ""),
                }.Select(p => $"{p.Item1}={p.Item2}\t"));
                if (await SendAsync("hello", MadTpgProtocol.Utf16(hello), "", ct).ConfigureAwait(false) == 0)
                {
                    last = _error;
                    continue;
                }

                await PumpUntilAsync(() => _peerProcessId is not null, _options.HandshakeTimeout, ct).ConfigureAwait(false);
                if (_stream is null || _peerProcessId is null)
                {
                    last = $"no madTPG hello on port {port}";
                    Close(last);
                    continue;
                }

                var local = IpNumber((client.Client.LocalEndPoint as IPEndPoint)?.Address);
                var remote = IpNumber((client.Client.RemoteEndPoint as IPEndPoint)?.Address);
                var master = local > remote || (local == remote && _peerProcessId.Value < _processId);
                if (master)
                {
                    if (await SendAsync("confirm", [], "", ct).ConfigureAwait(false) == 0)
                    {
                        last = _error;
                        continue;
                    }
                    _confirmed = true;
                }
                else
                {
                    await PumpUntilAsync(() => _confirmed, _options.HandshakeTimeout, ct).ConfigureAwait(false);
                }
                if (!_confirmed)
                {
                    last = "madTPG did not confirm the session";
                    Close(last);
                    continue;
                }

                if (!await OkAsync("StartTestPattern", null, null, ct).ConfigureAwait(false))
                {
                    last = "madTPG refused StartTestPattern";
                    Close(last);
                    continue;
                }

                ResetSentState();
                var levels = await CommandAsync("GetBlackWhiteLevel", null, null, ct).ConfigureAwait(false);
                if (levels is { Length: 8 })
                {
                    BlackLevel = BinaryPrimitives.ReadInt32LittleEndian(levels);
                    WhiteLevel = BinaryPrimitives.ReadInt32LittleEndian(levels.AsSpan(4));
                }
                // Start from madTPG's real HDR state, so HDR is only switched when it changes.
                var pressed = await CommandAsync("IsHdrButtonPressed", null, null, ct).ConfigureAwait(false);
                _hdr = pressed is { Length: 1 } && pressed[0] == (byte)'+';
                if (IsConnected)
                {
                    _error = "";
                    _options.Log?.Invoke($"madTPG: connected to {_options.Host}:{port} (madVR {MadVrVersion})");
                    return;
                }
                last = _error;
            }
        }
        catch (OperationCanceledException)
        {
            Close("connecting was cancelled");
            throw;
        }

        _error = $"Could not connect to madTPG on {_options.Host}" + (last.Length > 0 ? $" ({last})" : "") +
                 ". Start madTPG and enable LAN access in the madVR tray menu.";
        throw new PatternGeneratorException(_error);
    }

    private void ResetSentState()
    {
        _area = null;
        _background = null;
        _lut3d = null;
        _hdr = null;
        _hdrMetadata = "";
    }

    private PatternGeneratorException Failure(string message) =>
        IsConnected || _error.Length == 0
            ? new PatternGeneratorException(message)
            : new PatternGeneratorException($"{message} ({_error})");

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static uint IpNumber(IPAddress? address)
    {
        if (address is null) return 0;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return address.AddressFamily == AddressFamily.InterNetwork
            ? BinaryPrimitives.ReadUInt32BigEndian(address.GetAddressBytes())
            : 0;
    }

    private async Task<bool> OkAsync(string command, byte[]? parameters, TimeSpan? timeout, CancellationToken ct)
    {
        var reply = await CommandAsync(command, parameters, timeout, ct).ConfigureAwait(false);
        return reply is { Length: 1 } && reply[0] == (byte)'+';
    }

    /// <summary>
    /// Sends a command and waits for its reply. Returns the reply parameters, or null when
    /// madTPG did not answer in time or the connection was lost.
    /// </summary>
    private async Task<byte[]?> CommandAsync(string command, byte[]? parameters, TimeSpan? timeout, CancellationToken ct)
    {
        var number = await SendAsync(command, parameters ?? [], Component, ct).ConfigureAwait(false);
        if (number == 0) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout ?? _options.CommandTimeout);
        try
        {
            while (_stream is not null)
            {
                var packet = await ReadPacketAsync(limit.Token).ConfigureAwait(false);
                if (packet is null) return null;
                if (packet.Command == "reply" && packet.CommandNo == number) return packet.Params;
                HandleUnsolicited(packet);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _error = $"madTPG did not answer {command}";
        }
        return null;
    }

    private async Task PumpUntilAsync(Func<bool> done, TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            while (_stream is not null && !done())
            {
                var packet = await ReadPacketAsync(limit.Token).ConfigureAwait(false);
                if (packet is null) return;
                HandleUnsolicited(packet);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
        }
    }

    private void HandleUnsolicited(MadTpgPacket packet)
    {
        switch (packet.Command)
        {
            case "hello" when packet.Component == Component:
                var values = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var pair in Encoding.Unicode.GetString(packet.Params).Split('\t'))
                {
                    var split = pair.IndexOf('=');
                    if (split > 0) values[pair[..split]] = pair[(split + 1)..];
                }
                _instance = packet.Instance;
                _peer = values;
                _peerProcessId = packet.ProcessId;
                break;
            case "confirm":
                _confirmed = true;
                break;
            case "bye":
                Close("madTPG ended the session");
                break;
        }
    }

    private async Task<int> SendAsync(string command, byte[] parameters, string component, CancellationToken ct)
    {
        var stream = _stream;
        if (stream is null) return 0;
        var number = ++_commandNo;
        var instance = component == Component ? _instance : new byte[8];
        var bytes = MadTpgProtocol.Encode(new MadTpgPacket(_processId, _module, number, component, instance, command, parameters));
        try
        {
            await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            return number;
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            Close("Could not send to madTPG");
            return 0;
        }
    }

    private async Task<MadTpgPacket?> ReadPacketAsync(CancellationToken ct)
    {
        while (true)
        {
            try
            {
                if (MadTpgProtocol.TryDecode(_buffer.AsSpan(0, _buffered), out var packet, out var consumed))
                {
                    Buffer.BlockCopy(_buffer, consumed, _buffer, 0, _buffered - consumed);
                    _buffered -= consumed;
                    return packet;
                }
            }
            catch (InvalidDataException)
            {
                Close("Invalid packet from madTPG");
                return null;
            }

            var stream = _stream;
            if (stream is null) return null;
            if (_buffered == _buffer.Length) Array.Resize(ref _buffer, _buffer.Length * 2);
            int read;
            try
            {
                read = await stream.ReadAsync(_buffer.AsMemory(_buffered), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                Close("madTPG closed the connection");
                return null;
            }
            if (read == 0)
            {
                Close("madTPG closed the connection");
                return null;
            }
            _buffered += read;
        }
    }

    private void Close(string why)
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;
        _confirmed = false;
        _buffered = 0;
        Port = 0;
        _error = why;
        _options.Log?.Invoke($"madTPG: {why}");
    }
}
