using System.Globalization;
using System.Net;
using Tpgc.Core.Patterns;

namespace Tpgc.Generators.PGenerator;

/// <summary>How to reach a PGenerator on the network and how long to wait for it.</summary>
public sealed record PGeneratorRemoteOptions
{
    /// <summary>Host name or IP address of the device, for example <c>pgenerator.local</c>.</summary>
    public required string Host { get; init; }

    /// <summary>TCP port of the device's web interface.</summary>
    public int Port { get; init; } = 80;

    /// <summary>Longest wait for the answer to one request.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long a patch is sent again when the device cannot be reached, so a short network drop does not
    /// end a calibration.
    /// </summary>
    public TimeSpan PatchRetryTime { get; init; } = TimeSpan.FromSeconds(60);

    // Generating a full-resolution diagnostic image can take longer than a measurement patch.
    public TimeSpan DiagnosticTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Longest wait for the renderer to come back after a settings change that restarts it.</summary>
    public TimeSpan RendererRestartTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Pause between two checks of the renderer restart progress.</summary>
    public TimeSpan RestartPollInterval { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Quantisation range of the HDMI output while patches are shown. When left empty the
    /// range configured on the device is kept, so a patch whose code values use another
    /// range does not change the output signal.
    /// </summary>
    public SignalRange? TransportRange { get; init; }
}

/// <summary>What a PGenerator reports about itself.</summary>
/// <param name="Hostname">Host name of the device.</param>
/// <param name="Version">Software version of the device.</param>
/// <param name="Model">Board identifier (pi4, pi5, pi400, pi500 or other); empty when not reported.</param>
/// <param name="Resolution">Current output mode, for example <c>3840x2160@60Hz</c>, or "No display".</param>
/// <param name="UiBuild">Build identifier of the device's web interface, from the liveness probe.</param>
public sealed record PGeneratorDeviceInfo(string Hostname, string Version, string Model, string Resolution, string UiBuild)
{
    /// <summary>IPv4 addresses by interface. One interface can have multiple addresses.</summary>
    public IReadOnlyDictionary<string, string> Interfaces { get; init; } = new Dictionary<string, string>();
    /// <summary>connected, unplugged, absent, or empty for older firmware.</summary>
    public string Ethernet { get; init; } = "";
}

/// <summary>What the device's own update check found: its version, the latest release and whether that is newer.</summary>
public sealed record PGeneratorUpdateInfo(string Current, string Latest, bool Available, string Published);

/// <summary>Pixel encoding on the HDMI output.</summary>
public enum PGeneratorColorFormat
{
    /// <summary>RGB.</summary>
    Rgb = 0,
    /// <summary>YCbCr 4:4:4.</summary>
    YCbCr444 = 1,
    /// <summary>YCbCr 4:2:2.</summary>
    YCbCr422 = 2,
}

/// <summary>One output mode the connected display offers.</summary>
/// <param name="Index">Mode number to pass as <see cref="PGeneratorConfigChange.ModeIndex"/>.</param>
/// <param name="Resolution">Width and height, for example <c>3840x2160</c>.</param>
/// <param name="RefreshHz">Refresh rate in hertz.</param>
/// <param name="ClockKhz">Pixel clock in kilohertz.</param>
/// <param name="Flags">Sync flags as reported by the device.</param>
public sealed record PGeneratorDisplayMode(int Index, string Resolution, double RefreshHz, int ClockKhz, string Flags)
{
    /// <summary>The timing as the device names it, for example "1920x1080@24.00/pp".</summary>
    public string Name => FormattableString.Invariant($"{Resolution}@{RefreshHz:0.00}/{(Flags.Contains("nhsync", StringComparison.Ordinal) ? 'n' : 'p')}{(Flags.Contains("nvsync", StringComparison.Ordinal) ? 'n' : 'p')}");

    /// <summary>The mode with that timing, in the same polarity when the display has it, or null.</summary>
    public static PGeneratorDisplayMode? Named(IReadOnlyList<PGeneratorDisplayMode> modes, string? name)
    {
        ArgumentNullException.ThrowIfNull(modes);
        if (string.IsNullOrEmpty(name)) return null;
        return modes.FirstOrDefault(m => m.Name == name) ?? modes.FirstOrDefault(m => m.Name.Split('/')[0] == name.Split('/')[0]);
    }

    private int Height => int.TryParse(Resolution.Split('x')[^1], out var height) ? height : 0;

    /// <summary>
    /// The mode for a short visit to the other class of resolution: 1080p from 4K, 4K from anything lower. 4K
    /// stays at 30 Hz or less, which every bit depth and format fits. The nearest refresh rate wins.
    /// </summary>
    /// <returns>Its number, or null when the display has none.</returns>
    public static int? OtherResolution(IReadOnlyList<PGeneratorDisplayMode> modes, int current)
    {
        ArgumentNullException.ThrowIfNull(modes);
        if (modes.FirstOrDefault(m => m.Index == current) is not { } now) return null;
        var (resolution, limit) = now.Height > 1200 ? ("1920x1080", 61) : ("3840x2160", 30.5);
        return modes.Where(m => m.Resolution == resolution && m.RefreshHz <= limit)
            .OrderBy(m => Math.Abs(m.RefreshHz - now.RefreshHz)).ThenBy(m => m.Flags.Contains("nhsync", StringComparison.Ordinal) ? 1 : 0).ThenBy(m => m.Index)
            .FirstOrDefault()?.Index;
    }
}

/// <summary>The signal settings of a PGenerator, read from the device.</summary>
public sealed record PGeneratorConfig
{
    /// <summary>Signal mode the output is in.</summary>
    public SignalMode Signal { get; init; }

    /// <summary>Bits per colour component on the output (8, 10 or 12); 0 when not reported.</summary>
    public int BitDepth { get; init; }

    /// <summary>Pixel encoding on the output.</summary>
    public PGeneratorColorFormat ColorFormat { get; init; }

    /// <summary>Quantisation range of the output; empty when the device leaves it to the display.</summary>
    public SignalRange? Range { get; init; }

    /// <summary>The device's colorimetry code (2 is BT.709, 9 is BT.2020).</summary>
    public int Colorimetry { get; init; }

    /// <summary>Standard DV uses a separate AVI flag. Earlier firmware always sent BT.2020.</summary>
    public int? StandardDvColorimetry => Raw.TryGetValue("dv_std_colorimetry", out var v) && v is "0" or "9"
        ? v == "9" ? 9 : 0 : null;
    public int AviColorimetry => Signal != SignalMode.DolbyVision ? Colorimetry
        : DolbyVisionTransport == "lldv" ? 9 : StandardDvColorimetry ?? 9;

    /// <summary>HDR mastering display peak luminance in cd/m2.</summary>
    public double MaxLuminance { get; init; }

    /// <summary>HDR mastering display minimum luminance in cd/m2.</summary>
    public double MinLuminance { get; init; }

    /// <summary>HDR maximum content light level in cd/m2.</summary>
    public int MaxCll { get; init; }

    /// <summary>HDR maximum frame-average light level in cd/m2.</summary>
    public int MaxFall { get; init; }

    /// <summary>Dolby Vision transport: <c>standard</c> or <c>lldv</c>.</summary>
    public string DolbyVisionTransport { get; init; } = "";

    /// <summary>Selected output mode number; empty when the device chooses the mode itself.</summary>
    public int? ModeIndex { get; init; }

    /// <summary>Every setting exactly as the device reported it.</summary>
    public IReadOnlyDictionary<string, string> Raw { get; init; } = new Dictionary<string, string>();

    /// <summary>Builds the typed view from the flat key/value settings the device returns.</summary>
    public static PGeneratorConfig FromRaw(IReadOnlyDictionary<string, string> raw)
    {
        static int Int(IReadOnlyDictionary<string, string> d, string key) =>
            d.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
        static double Number(IReadOnlyDictionary<string, string> d, string key) =>
            d.TryGetValue(key, out var v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : 0;

        SignalMode signal;
        if (Int(raw, "dv_status") == 1 || Int(raw, "is_ll_dovi") == 1 || Int(raw, "is_std_dovi") == 1)
            signal = SignalMode.DolbyVision;
        else if (Int(raw, "is_hdr") == 1)
            signal = Int(raw, "eotf") == 3 ? SignalMode.Hlg : SignalMode.Hdr10;
        else
            signal = SignalMode.Sdr;

        // The device stores the minimum luminance in units of 0.0001 cd/m2; older
        // settings hold a value below one that is already in cd/m2.
        var minLuma = Number(raw, "min_luma");
        if (minLuma >= 1) minLuma /= 10000.0;

        var colorFormat = Int(raw, "color_format");
        var mode = raw.TryGetValue("mode_idx", out var modeText)
                   && int.TryParse(modeText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var modeIndex)
                   && modeIndex >= 0
            ? modeIndex
            : (int?)null;

        return new PGeneratorConfig
        {
            Signal = signal,
            BitDepth = Int(raw, "max_bpc"),
            ColorFormat = colorFormat is 1 or 2 ? (PGeneratorColorFormat)colorFormat : PGeneratorColorFormat.Rgb,
            Range = Int(raw, "rgb_quant_range") switch
            {
                1 => SignalRange.Limited,
                2 => SignalRange.Full,
                _ => null,
            },
            Colorimetry = Int(raw, "colorimetry"),
            MaxLuminance = Number(raw, "max_luma"),
            MinLuminance = minLuma,
            MaxCll = Int(raw, "max_cll"),
            MaxFall = Int(raw, "max_fall"),
            DolbyVisionTransport = raw.TryGetValue("dv_transport", out var transport) ? transport : "",
            ModeIndex = mode,
            Raw = raw,
        };
    }
}

/// <summary>
/// Signal settings to change on a PGenerator. Only the properties that are set are sent;
/// everything else keeps its value on the device.
/// </summary>
public sealed record PGeneratorConfigChange
{
    /// <summary>Signal mode to switch to. Switching restarts the device's renderer.</summary>
    public SignalMode? Signal { get; init; }

    /// <summary>Bits per colour component: 8, 10 or 12.</summary>
    public int? BitDepth { get; init; }

    /// <summary>Pixel encoding on the output.</summary>
    public PGeneratorColorFormat? ColorFormat { get; init; }

    /// <summary>Quantisation range of the output.</summary>
    public SignalRange? Range { get; init; }

    /// <summary>The device's colorimetry code (2 is BT.709, 9 is BT.2020).</summary>
    public int? Colorimetry { get; init; }

    /// <summary>HDR mastering display peak luminance in cd/m2.</summary>
    public double? MaxLuminance { get; init; }

    /// <summary>HDR mastering display minimum luminance in cd/m2.</summary>
    public double? MinLuminance { get; init; }

    /// <summary>HDR maximum content light level in cd/m2.</summary>
    public int? MaxCll { get; init; }

    /// <summary>HDR maximum frame-average light level in cd/m2.</summary>
    public int? MaxFall { get; init; }

    /// <summary>Dolby Vision transport: <c>standard</c> or <c>lldv</c>.</summary>
    public string? DolbyVisionTransport { get; init; }

    /// <summary>Output mode number from <see cref="PGeneratorRemoteGenerator.GetModesAsync"/>.</summary>
    public int? ModeIndex { get; init; }

    /// <summary>Further device settings by their raw key, for settings without a typed property.</summary>
    public IReadOnlyDictionary<string, string>? Extra { get; init; }

    /// <summary>The key/value pairs this change sends to the device, in sending order.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> ToWireValues()
    {
        var list = new List<KeyValuePair<string, string>>();
        void Add(string key, string value) => list.Add(new KeyValuePair<string, string>(key, value));
        static string Text(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
        static string Whole(int value) => value.ToString(CultureInfo.InvariantCulture);

        if (Signal is { } signal) Add("signal_mode", PGeneratorRemoteGenerator.SignalModeToken(signal));
        if (BitDepth is { } bits)
        {
            if (bits is not (8 or 10 or 12))
                throw new PatternGeneratorException($"Bit depth {bits} is not supported by PGenerator. Use 8, 10 or 12.");
            Add("max_bpc", Whole(bits));
        }
        if (ColorFormat is { } format) Add("color_format", Whole((int)format));
        if (Range is { } range) Add("rgb_quant_range", range == SignalRange.Limited ? "1" : "2");
        if (Colorimetry is { } colorimetry) Add("colorimetry", Whole(colorimetry));
        if (MaxLuminance is { } maxLuma) Add("max_luma", Text(maxLuma));
        // Stored on the device in units of 0.0001 cd/m2.
        if (MinLuminance is { } minLuma) Add("min_luma", Whole((int)Math.Round(Math.Max(0, minLuma) * 10000.0)));
        if (MaxCll is { } cll) Add("max_cll", Whole(cll));
        if (MaxFall is { } fall) Add("max_fall", Whole(fall));
        if (DolbyVisionTransport is { } transport) Add("dv_transport", transport);
        if (ModeIndex is { } mode) Add("mode_idx", Whole(mode));
        if (Extra is not null)
        {
            foreach (var pair in Extra) Add(pair.Key, pair.Value);
        }

        foreach (var pair in list)
        {
            if (pair.Key.Length == 0 || pair.Key.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_')))
                throw new PatternGeneratorException($"\"{pair.Key}\" is not a valid PGenerator setting name.");
            if (pair.Value.Any(c => c is '"' or '\\' or '\r' or '\n' or '\0'))
                throw new PatternGeneratorException($"The value for PGenerator setting \"{pair.Key}\" contains characters the device does not accept.");
        }
        return list;
    }
}

/// <summary>A PGenerator found on the local network.</summary>
/// <param name="Name">The name the device announces.</param>
/// <param name="Address">The address the answer came from.</param>
public sealed record PGeneratorDevice(string Name, IPAddress Address);

public sealed class DiagnosticTimeoutException(string message) : PatternGeneratorException(message);
