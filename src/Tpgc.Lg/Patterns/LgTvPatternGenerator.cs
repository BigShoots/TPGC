using System.Text.Json.Nodes;
using Tpgc.Core.Patterns;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Patterns;

/// <summary>A rectangle on the panel, in panel pixels.</summary>
public readonly record struct LgPatternBox(int X, int Y, int Width, int Height);

/// <summary>
/// The requests that drive the pattern generator inside 2019 and later LG TVs.
/// The format follows the open-source bscpylgtv library (MIT licence). It has not
/// yet been confirmed on a TV by this project.
/// </summary>
public static class LgPatternCommands
{
    /// <summary>The service path the requests are sent to.</summary>
    public const string Uri = "externalpq/setExternalPqData";

    /// <summary>Smallest box the TV draws, in pixels.</summary>
    public const int MinWidth = 100;
    /// <summary>Smallest box height the TV draws, in pixels.</summary>
    public const int MinHeight = 56;
    /// <summary>Most boxes the TV draws at once.</summary>
    public const int MaxBoxes = 10;

    /// <summary>Sets the colour and place of one box. Colour components are 10-bit codes, 0 to 1023.</summary>
    public static JsonObject WindowBox(int boxId, int red, int green, int blue, LgPatternBox box) => new()
    {
        ["command"] = "PTN_SINGLE_WINBOX_ATTR",
        ["fillR"] = Math.Clamp(red, 0, 1023),
        ["fillG"] = Math.Clamp(green, 0, 1023),
        ["fillB"] = Math.Clamp(blue, 0, 1023),
        ["winId"] = Math.Clamp(boxId, 0, MaxBoxes - 1),
        ["width"] = box.Width,
        ["height"] = box.Height,
        ["startX"] = box.X,
        ["startY"] = box.Y,
        ["programID"] = 1,
    };

    /// <summary>
    /// Turns the pattern on with the given number of boxes, or off. Newer firmware takes
    /// the switch as the text "true" or "false"; older firmware takes a JSON boolean.
    /// </summary>
    public static JsonObject Control(bool enable, int boxCount, bool switchAsText)
    {
        var request = new JsonObject
        {
            ["command"] = "PTN_CTRL",
            ["numOfBox"] = Math.Clamp(boxCount, 0, MaxBoxes),
            ["ptnType"] = 0,
            ["programID"] = 1,
        };
        request["enable"] = switchAsText ? (enable ? "true" : "false") : enable;
        return request;
    }

    /// <summary>
    /// The centred box that covers the given share of the panel area and keeps the
    /// shape of the panel. Sizes are even numbers, no smaller than the TV accepts.
    /// </summary>
    public static LgPatternBox CenteredBox(double windowPercent, int panelWidth, int panelHeight)
    {
        var share = Math.Clamp(windowPercent, 0.01, 100) / 100.0;
        var scale = Math.Sqrt(share);
        var width = Even(Math.Clamp((int)Math.Round(panelWidth * scale), MinWidth, panelWidth));
        var height = Even(Math.Clamp((int)Math.Round(panelHeight * scale), MinHeight, panelHeight));
        return new LgPatternBox((panelWidth - width) / 2, (panelHeight - height) / 2, width, height);
    }

    /// <summary>
    /// Turns a code value of a patch into the full-range 10-bit code the TV takes in HDR
    /// (0 is black, 1023 is the top of the signal). A 2022 C2 in HDR10 was measured
    /// to take full-range codes: 520 gave 99 cd/m2, as PQ code 520 should.
    /// Full-range codes are scaled to 0 to 1023; limited-range codes are expanded
    /// from their legal range (16 to 235 per 8 bits) to 0 to 1023.
    /// </summary>
    public static int ToTenBit(double code, int inputMax, SignalRange range)
    {
        if (inputMax <= 0) return 0;
        double value;
        if (range == SignalRange.Limited)
        {
            var scale = (inputMax + 1) / 256.0;
            var low = 16 * scale;
            var high = 235 * scale;
            value = (code - low) / (high - low) * 1023;
        }
        else
        {
            value = code / inputMax * 1023;
        }
        return Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), 0, 1023);
    }

    /// <summary>
    /// The code to send for a patch in the TV's signal mode. In HDR the TV reads full-range codes, in SDR
    /// video levels: 64 is black, 940 is 100 % white and 1023 the 109 % super-white peak. Measured on a
    /// 2022 C2, where SDR stayed at video levels whatever format and range its HDMI input carried.
    /// </summary>
    public static int ToTvCode(double code, int inputMax, SignalRange range, SignalMode signal)
    {
        if (signal != SignalMode.Sdr) return ToTenBit(code, inputMax, range);
        if (inputMax <= 0) return 64;
        double value = range == SignalRange.Limited
            ? code * 1024 / (inputMax + 1)
            : 64 + code / inputMax * 876;
        return Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), 0, 1023);
    }

    // Some sets read their own SDR patterns from 0 instead of as video levels. The two lists hold
    // the same levels, so both land on the same 1D LUT entry: 504 and 474 are both 50 %.
    private static readonly int[] VideoLevels = [64, 84, 92, 100, 108, 124, 152, 196, 240, 284, 328, 372, 416, 460, 504, 544, 588, 632, 676, 720, 764, 808, 852, 896, 932, 940, 984, 1023];
    private static readonly int[] FromZero = [0, 21, 29, 38, 46, 64, 94, 141, 189, 236, 284, 331, 379, 426, 474, 517, 564, 612, 659, 707, 754, 802, 849, 897, 935, 944, 991, 1023];

    /// <summary>The code of a video level on a TV that reads its own SDR patterns from 0.</summary>
    public static int VideoLevelFromZero(int code)
    {
        if (code <= VideoLevels[0]) return 0;
        for (var i = 1; i < VideoLevels.Length; i++)
        {
            if (code > VideoLevels[i]) continue;
            var share = (code - VideoLevels[i - 1]) / (double)(VideoLevels[i] - VideoLevels[i - 1]);
            return (int)Math.Round(FromZero[i - 1] + share * (FromZero[i] - FromZero[i - 1]), MidpointRounding.AwayFromZero);
        }

        return 1023;
    }

    internal static int Even(int value) => value - value % 2;
}

/// <summary>Settings of <see cref="LgTvPatternGenerator"/>.</summary>
public sealed record LgTvPatternOptions
{
    /// <summary>Panel size in pixels. 8K models are 7680 by 4320.</summary>
    public int PanelWidth { get; init; } = 3840;
    /// <summary>Panel height in pixels.</summary>
    public int PanelHeight { get; init; } = 2160;

    /// <summary>How long to wait for the TV to answer one request.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>Closes the connection to the TV when the generator is disposed.</summary>
    public bool OwnsSession { get; init; }
}

/// <summary>
/// Shows patches with the pattern generator inside the TV, over the connection the
/// application already has to it. No video cable is involved, so the TV decides the
/// signal mode: it must already be playing SDR, HDR10 or Dolby Vision content of the
/// kind being calibrated.
/// </summary>
public sealed class LgTvPatternGenerator : IPatternGenerator
{
    private readonly LgSession _session;
    private readonly LgTvPatternOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _connected;
    private bool _enabled;
    private int _boxes;
    private bool? _switchAsText;
    private bool _disposed;

    /// <summary>Uses an open connection to the TV.</summary>
    public LgTvPatternGenerator(LgSession session, LgTvPatternOptions? options = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _options = options ?? new LgTvPatternOptions();
        var name = session.ModelName.Length > 0 ? session.ModelName : "LG TV";
        Info = new GeneratorInfo("lg-internal", $"{name} (internal)",
            GeneratorCapabilities.WindowSize | GeneratorCapabilities.Hdr10 | GeneratorCapabilities.DolbyVision | GeneratorCapabilities.TenBit);
    }

    /// <summary>Name and abilities of this generator.</summary>
    public GeneratorInfo Info { get; }

    /// <summary>True when the patterns come from an LG projector.</summary>
    public bool IsProjector => _session.Capabilities.IsProjector;

    // The code this TV takes: its SDR patterns may start from 0 instead of from video black.
    private int TvCode(double code, int inputMax, SignalRange range, SignalMode signal)
    {
        var tv = LgPatternCommands.ToTvCode(code, inputMax, range, signal);
        return signal == SignalMode.Sdr && _session.Capabilities.OwnSdrPatternsFromZero ? LgPatternCommands.VideoLevelFromZero(tv) : tv;
    }

    /// <summary>True between connecting and disconnecting.</summary>
    public bool IsConnected => _connected && !_disposed;

    /// <summary>The session is opened by the caller, so there is nothing to connect here.</summary>
    public Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_connected) _switchAsText = null;
        _connected = true;
        return Task.CompletedTask;
    }

    /// <summary>Switches the pattern off; closes the connection too when the generator owns it.</summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (!_connected) return;
        try
        {
            await ClearAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _connected = false;
        }
    }

    /// <summary>
    /// Shows a patch: a black box over the whole panel with the patch box centred on it,
    /// or one box when the patch covers the whole panel. A set <see cref="PatchRequest.Background"/>
    /// colours the full-panel box instead of black (a constant-APL patch with a background is a 10%
    /// window on it). Returns when the TV has accepted every request.
    /// </summary>
    public async Task ShowPatchAsync(PatchRequest patch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(patch);
        if (!IsConnected) throw new PatternGeneratorException("The TV's pattern generator is not connected.");
        var background = PatchBackground.Visible(patch);
        // An average picture level of zero is a 10% window on black, as on the other generators.
        if (patch.AplPercent is > 0 && background is null)
            throw new PatternGeneratorException("The TV's pattern generator cannot hold a constant average picture level. Use a window size instead.");

        var red = TvCode(patch.R, patch.InputMax, patch.Range, patch.Signal);
        var green = TvCode(patch.G, patch.InputMax, patch.Range, patch.Signal);
        var blue = TvCode(patch.B, patch.InputMax, patch.Range, patch.Signal);
        var whole = new LgPatternBox(0, 0, _options.PanelWidth, _options.PanelHeight);
        var window = patch.AplPercent is not null ? PatchBackground.SurroundWindowPercent : patch.WindowPercent;
        var fullField = window >= 100;
        var box = fullField ? whole : LgPatternCommands.CenteredBox(window, _options.PanelWidth, _options.PanelHeight);
        int boxes = fullField ? 1 : 2;
        var surround = background is { } bg
            ? LgPatternCommands.WindowBox(0,
                TvCode(bg.R, patch.InputMax, patch.Range, patch.Signal),
                TvCode(bg.G, patch.InputMax, patch.Range, patch.Signal),
                TvCode(bg.B, patch.InputMax, patch.Range, patch.Signal), whole)
            : LgPatternCommands.WindowBox(0, 0, 0, 0, whole);

        async Task ProgramBoxesAsync()
        {
            if (!fullField)
                await SendAsync("ptn_bg", surround, "set the background", cancellationToken).ConfigureAwait(false);
            await SendAsync("ptn_box", LgPatternCommands.WindowBox(boxes - 1, red, green, blue, box), "set the patch", cancellationToken).ConfigureAwait(false);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ProgramBoxesAsync().ConfigureAwait(false);
            var wasEnabled = _enabled;
            // A rejected switch can leave an earlier pattern visible. Keep Clear available.
            _enabled = true;
            try
            {
                // Changed box colours are only applied after this switch (checked on a 2022 C2).
                await SwitchAsync(true, boxes, cancellationToken).ConfigureAwait(false);
            }
            catch (PatternGeneratorException first) when (wasEnabled &&
                first.Message.Contains("Driver error while executing the command", StringComparison.OrdinalIgnoreCase))
            {
                // Restart just the pattern generator. Require an accepted switch before measuring.
                try
                {
                    await SwitchAsync(false, 0, cancellationToken).ConfigureAwait(false);
                    _enabled = false;
                    await ProgramBoxesAsync().ConfigureAwait(false);
                    _enabled = true;
                    await SwitchAsync(true, boxes, cancellationToken).ConfigureAwait(false);
                }
                catch (PatternGeneratorException recovery)
                {
                    throw new PatternGeneratorException($"{first.Message}. Pattern restart failed: {recovery.Message}", recovery);
                }
            }
            _boxes = boxes;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Shows up to ten flat boxes, the first usually a full-screen background. Positions are
    /// fractions of the panel and colours full-range 8-bit codes, shown in the TV's signal mode; each box is made at least as
    /// large as the TV draws.
    /// </summary>
    public async Task ShowBoxesAsync(IReadOnlyList<PatternBox> boxes, SignalMode signal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        if (!IsConnected) throw new PatternGeneratorException("The TV's pattern generator is not connected.");
        if (boxes.Count is 0 or > LgPatternCommands.MaxBoxes)
            throw new PatternGeneratorException($"The TV's pattern generator draws 1 to {LgPatternCommands.MaxBoxes} boxes.");
        var requests = boxes.Select((b, i) => LgPatternCommands.WindowBox(i,
            TvCode(b.R, 255, SignalRange.Full, signal),
            TvCode(b.G, 255, SignalRange.Full, signal),
            TvCode(b.B, 255, SignalRange.Full, signal),
            PanelBox(b))).ToList();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (var i = 0; i < requests.Count; i++)
                await SendAsync($"ptn_box{i}", requests[i], $"set box {i + 1} of {requests.Count}", cancellationToken).ConfigureAwait(false);
            await SwitchAsync(true, requests.Count, cancellationToken).ConfigureAwait(false);
            _enabled = true;
            _boxes = requests.Count;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// A box in panel pixels, no smaller than the TV draws and inside the panel. Its edges are even
    /// numbers, as in <see cref="LgPatternCommands.CenteredBox"/>, and boxes side by side still touch.
    /// </summary>
    private LgPatternBox PanelBox(PatternBox box)
    {
        int pw = _options.PanelWidth, ph = _options.PanelHeight;
        var (x, width) = Span(box.X, box.Width, LgPatternCommands.MinWidth, pw);
        var (y, height) = Span(box.Y, box.Height, LgPatternCommands.MinHeight, ph);
        return new LgPatternBox(x, y, width, height);

        static (int Start, int Size) Span(double start, double size, int least, int whole)
        {
            var from = LgPatternCommands.Even((int)Math.Round(start * whole));
            var to = LgPatternCommands.Even((int)Math.Round((start + size) * whole));
            var length = Math.Clamp(to - from, least, whole);
            return (Math.Clamp(from, 0, whole - length), length);
        }
    }

    /// <summary>Turns the pattern off; the TV shows its input again.</summary>
    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConnected) return;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_enabled) return;
            await SwitchAsync(false, 0, cancellationToken).ConfigureAwait(false);
            _enabled = false;
            _boxes = 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task SwitchAsync(bool enable, int boxes, CancellationToken cancellationToken)
    {
        const string action = "switch the pattern";
        Task<LgFailure> SwitchWithAsync(bool text) =>
            RequestAsync("ptn_ctrl", LgPatternCommands.Control(enable, boxes, text), action, cancellationToken);

        bool asText = _switchAsText ?? true;
        var failure = await SwitchWithAsync(asText).ConfigureAwait(false);
        if (!failure.Failed)
        {
            _switchAsText = asText;
            return;
        }

        // Only negotiate on an input-type rejection before the TV has accepted either form.
        if (_switchAsText is null && (failure.Message.Contains("boolean", StringComparison.OrdinalIgnoreCase)
            || failure.Message.Contains("invalid parameter", StringComparison.OrdinalIgnoreCase)))
        {
            LgFailure alternate;
            try
            {
                alternate = await SwitchWithAsync(false).ConfigureAwait(false);
            }
            catch (PatternGeneratorException error)
            {
                throw new PatternGeneratorException(
                    $"The TV refused the request to {action}: {failure.Message}. Boolean fallback: {error.Message}", error);
            }
            if (!alternate.Failed)
            {
                _switchAsText = false;
                return;
            }
            throw Rejected(action, $"{failure.Message}. Boolean fallback: {alternate.Message}");
        }
        throw Rejected(action, failure.Message);
    }

    private async Task SendAsync(string id, JsonObject request, string doing, CancellationToken cancellationToken)
    {
        var failure = await RequestAsync(id, request, doing, cancellationToken).ConfigureAwait(false);
        if (failure.Failed) throw Rejected(doing, failure.Message);
    }

    private static PatternGeneratorException Rejected(string doing, string reason) =>
        new($"The TV refused the request to {doing}: {reason}");

    private const int Attempts = 3;

    private async Task<LgFailure> RequestAsync(string id, JsonObject request, string doing, CancellationToken cancellationToken)
    {
        LgMessage? reply = null;
        try
        {
            // The TV now and then leaves one request unanswered (a C2 did, seven minutes into a calibration).
            // Setting the same pattern again is harmless, so a missed answer is asked for again.
            for (var attempt = 1; attempt <= Attempts && reply is null; attempt++)
            {
                // Two misses in a row can be a connection that looks open and carries nothing; use a new one.
                if (attempt == Attempts) await _session.DropConnectionAsync().ConfigureAwait(false);
                reply = await _session.RequestAsync(id, LgPatternCommands.Uri, (JsonObject)request.DeepClone(), _options.RequestTimeout, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is LgException or IOException or System.Net.WebSockets.WebSocketException)
        {
            throw new PatternGeneratorException($"The TV could not be reached to {doing}: {error.Message}", error);
        }
        if (reply is null) throw new PatternGeneratorException($"The TV did not answer the request to {doing}.");
        return LgResponses.Failure(reply);
    }

    /// <summary>Disconnects.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        try
        {
            await DisconnectAsync().ConfigureAwait(false);
        }
        catch (PatternGeneratorException)
        {
            // The TV is unreachable; there is nothing left to switch off.
        }
        _disposed = true;
        if (_options.OwnsSession) await _session.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }
}
