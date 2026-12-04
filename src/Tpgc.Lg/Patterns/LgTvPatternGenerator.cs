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

    public const int MinWidth = 100;
    public const int MinHeight = 56;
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
    /// Turns a code value of a patch into the 10-bit code the TV takes. 10-bit codes pass
    /// through. 8-bit limited codes are multiplied by four (16 to 235 becomes 64 to 940);
    /// other codes are scaled to the full 0 to 1023 range.
    /// </summary>
    public static int ToTenBit(double code, int inputMax, SignalRange range)
    {
        if (inputMax <= 0) return 0;
        double value = inputMax switch
        {
            1023 => code,
            255 when range == SignalRange.Limited => code * 4,
            _ => code / inputMax * 1023,
        };
        return Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), 0, 1023);
    }

    private static int Even(int value) => value - value % 2;
}

/// <summary>Settings of <see cref="LgTvPatternGenerator"/>.</summary>
public sealed record LgTvPatternOptions
{
    /// <summary>Panel size in pixels. 8K models are 7680 by 4320.</summary>
    public int PanelWidth { get; init; } = 3840;
    public int PanelHeight { get; init; } = 2160;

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
    private bool _switchAsText = true;
    private bool _disposed;

    public LgTvPatternGenerator(LgSession session, LgTvPatternOptions? options = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _options = options ?? new LgTvPatternOptions();
        var name = session.ModelName.Length > 0 ? session.ModelName : "LG TV";
        Info = new GeneratorInfo("lg-internal", $"{name} (internal)",
            GeneratorCapabilities.WindowSize | GeneratorCapabilities.Hdr10 | GeneratorCapabilities.DolbyVision | GeneratorCapabilities.TenBit);
    }

    public GeneratorInfo Info { get; }

    public bool IsConnected => _connected && !_disposed;

    /// <summary>The session is opened by the caller, so there is nothing to connect here.</summary>
    public Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _connected = true;
        return Task.CompletedTask;
    }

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
    /// or one box when the patch covers the whole panel. Returns when the TV has
    /// accepted every request.
    /// </summary>
    public async Task ShowPatchAsync(PatchRequest patch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(patch);
        if (!IsConnected) throw new PatternGeneratorException("The TV's pattern generator is not connected.");
        if (patch.AplPercent is not null)
            throw new PatternGeneratorException("The TV's pattern generator cannot hold a constant average picture level. Use a window size instead.");

        var red = LgPatternCommands.ToTenBit(patch.R, patch.InputMax, patch.Range);
        var green = LgPatternCommands.ToTenBit(patch.G, patch.InputMax, patch.Range);
        var blue = LgPatternCommands.ToTenBit(patch.B, patch.InputMax, patch.Range);
        var black = LgPatternCommands.ToTenBit(patch.Range == SignalRange.Limited ? patch.InputMax * 16.0 / 255.0 : 0, patch.InputMax, patch.Range);
        var whole = new LgPatternBox(0, 0, _options.PanelWidth, _options.PanelHeight);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int boxes;
            if (patch.WindowPercent >= 100)
            {
                await SendAsync("ptn_box", LgPatternCommands.WindowBox(0, red, green, blue, whole), "set the patch", cancellationToken).ConfigureAwait(false);
                boxes = 1;
            }
            else
            {
                var box = LgPatternCommands.CenteredBox(patch.WindowPercent, _options.PanelWidth, _options.PanelHeight);
                await SendAsync("ptn_bg", LgPatternCommands.WindowBox(0, black, black, black, whole), "set the background", cancellationToken).ConfigureAwait(false);
                await SendAsync("ptn_box", LgPatternCommands.WindowBox(1, red, green, blue, box), "set the patch", cancellationToken).ConfigureAwait(false);
                boxes = 2;
            }

            // The switch is sent when the pattern is off or the number of boxes changes;
            // a colour change alone shows at once.
            if (!_enabled || boxes != _boxes)
            {
                await SwitchAsync(true, boxes, cancellationToken).ConfigureAwait(false);
                _enabled = true;
                _boxes = boxes;
            }
        }
        finally
        {
            _gate.Release();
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
        try
        {
            await SendAsync("ptn_ctrl", LgPatternCommands.Control(enable, boxes, _switchAsText), "switch the pattern", cancellationToken).ConfigureAwait(false);
        }
        catch (PatternGeneratorException) when (_switchAsText)
        {
            // Older firmware wants a JSON boolean. Remember which form the TV took.
            await SendAsync("ptn_ctrl", LgPatternCommands.Control(enable, boxes, false), "switch the pattern", cancellationToken).ConfigureAwait(false);
            _switchAsText = false;
        }
    }

    private async Task SendAsync(string id, JsonObject request, string doing, CancellationToken cancellationToken)
    {
        LgMessage? reply;
        try
        {
            reply = await _session.RequestAsync(id, LgPatternCommands.Uri, request, _options.RequestTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is LgException or IOException or System.Net.WebSockets.WebSocketException)
        {
            throw new PatternGeneratorException($"The TV could not be reached to {doing}: {error.Message}", error);
        }
        if (reply is null) throw new PatternGeneratorException($"The TV did not answer the request to {doing}.");
        var failure = LgResponses.Failure(reply);
        if (failure.Failed)
            throw new PatternGeneratorException($"The TV refused the request to {doing}: {failure.Message}. Its internal pattern generator may not be available on this model or firmware.");
    }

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
