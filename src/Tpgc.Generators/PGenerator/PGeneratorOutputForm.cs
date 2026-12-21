using System.Globalization;
using Tpgc.Core.Patterns;

namespace Tpgc.Generators.PGenerator;

/// <summary>
/// The output settings of a PGenerator as an editable form: the values are held here until
/// they are applied, the choices offered follow what the display accepts, and choosing a
/// signal mode sets the values that mode needs, the same way the PGenerator's own web page does.
/// </summary>
public sealed class PGeneratorOutputForm
{
    /// <summary>Factory mastering peak, in cd/m2.</summary>
    public const double FactoryMaxLuma = 1000;

    /// <summary>Factory mastering black, in cd/m2.</summary>
    public const double FactoryMinLuma = 0.005;

    /// <summary>Output mode number, or null to leave the device's choice.</summary>
    public int? ModeIndex { get; set; }

    /// <summary><c>sdr</c>, <c>hdr10</c>, <c>hlg</c> or <c>dv</c>.</summary>
    public string Signal { get; set; } = "sdr";

    /// <summary>Bits per component: 8, 10 or 12.</summary>
    public int BitDepth { get; set; } = 8;

    /// <summary>0 RGB, 1 YCbCr 4:4:4, 2 YCbCr 4:2:2.</summary>
    public int ColorFormat { get; set; }

    /// <summary>2 BT.709, 9 BT.2020.</summary>
    public int Colorimetry { get; set; } = 2;

    // Keep the Standard preference across transport switches. Null identifies older firmware.
    public int? StandardDvColorimetry { get; set; } = 0;
    public int AviColorimetry => Signal != "dv" ? Colorimetry
        : DvTransport == "lldv" ? 9 : StandardDvColorimetry ?? 9;

    /// <summary>0 default, 1 limited, 2 full.</summary>
    public int Range { get; set; } = 2;

    /// <summary>0 SDR gamma, 1 HDR gamma, 2 ST.2084, 3 HLG.</summary>
    public int Eotf { get; set; }

    /// <summary>0 BT.709, 1 BT.2020, 2 DCI-P3 D65, 3 DCI-P3 DCI.</summary>
    public int Primaries { get; set; }

    /// <summary>Mastering display peak, in cd/m2.</summary>
    public double MaxLuma { get; set; } = FactoryMaxLuma;

    /// <summary>Mastering display black, in cd/m2.</summary>
    public double MinLuma { get; set; } = FactoryMinLuma;

    /// <summary>Maximum content light level, in cd/m2.</summary>
    public int MaxCll { get; set; } = 1000;

    /// <summary>Maximum frame-average light level, in cd/m2.</summary>
    public int MaxFall { get; set; } = 400;

    /// <summary><c>standard</c> or <c>lldv</c>.</summary>
    public string DvTransport { get; set; } = "standard";

    /// <summary>2 relative (calibration), 1 absolute (mastering).</summary>
    public int DvMapMode { get; set; } = 2;

    /// <summary>A copy of this form.</summary>
    public PGeneratorOutputForm Clone() => (PGeneratorOutputForm)MemberwiseClone();

    /// <summary>True when every value equals the other form's.</summary>
    public bool SameAs(PGeneratorOutputForm other) =>
        ModeIndex == other.ModeIndex && Signal == other.Signal && BitDepth == other.BitDepth && ColorFormat == other.ColorFormat
        && StandardDvColorimetry == other.StandardDvColorimetry && Colorimetry == other.Colorimetry && Range == other.Range && Eotf == other.Eotf && Primaries == other.Primaries
        && Math.Abs(MaxLuma - other.MaxLuma) < 1e-9 && Math.Abs(MinLuma - other.MinLuma) < 1e-9 && MaxCll == other.MaxCll
        && MaxFall == other.MaxFall && DvTransport == other.DvTransport && DvMapMode == other.DvMapMode;

    /// <summary>Fills the form from the device's settings.</summary>
    public static PGeneratorOutputForm FromConfig(PGeneratorConfig config)
    {
        var raw = config.Raw;
        int Int(string key, int fallback) =>
            raw.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;
        return new PGeneratorOutputForm
        {
            ModeIndex = config.ModeIndex,
            Signal = SignalToken(config.Signal),
            BitDepth = config.BitDepth is 8 or 10 or 12 ? config.BitDepth : 8,
            ColorFormat = (int)config.ColorFormat,
            Colorimetry = Int("colorimetry", 2),
            StandardDvColorimetry = config.StandardDvColorimetry,
            Range = Int("rgb_quant_range", 2),
            Eotf = Int("eotf", 0),
            Primaries = Int("primaries", 0),
            MaxLuma = config.MaxLuminance > 0 ? config.MaxLuminance : FactoryMaxLuma,
            MinLuma = raw.ContainsKey("min_luma") ? config.MinLuminance : FactoryMinLuma,
            MaxCll = raw.ContainsKey("max_cll") ? config.MaxCll : 1000,
            MaxFall = raw.ContainsKey("max_fall") ? config.MaxFall : 400,
            DvTransport = config.DolbyVisionTransport == "lldv" ? "lldv" : "standard",
            DvMapMode = Int("dv_map_mode", 2) == 1 ? 1 : 2,
        };
    }

    /// <summary>The signal mode token for a <see cref="SignalMode"/>.</summary>
    public static string SignalToken(SignalMode mode) => mode switch
    {
        SignalMode.Hdr10 => "hdr10",
        SignalMode.Hlg => "hlg",
        SignalMode.DolbyVision => "dv",
        _ => "sdr",
    };

    /// <summary>Loads the factory defaults; <paramref name="preferredMode"/> is the display's preferred mode.</summary>
    public void ResetDefaults(int? preferredMode)
    {
        if (preferredMode is not null) ModeIndex = preferredMode;
        Signal = "sdr";
        BitDepth = 8;
        ColorFormat = 0;
        Colorimetry = 2;
        Range = 2;
        Eotf = 0;
        Primaries = 0;
        MaxLuma = FactoryMaxLuma;
        MinLuma = FactoryMinLuma;
        MaxCll = 1000;
        MaxFall = 400;
        DvTransport = "standard";
        DvMapMode = 2;
    }

    /// <summary>True for the signal modes whose last output profile is remembered (Dolby Vision keeps its transport's).</summary>
    public static bool RemembersProfile(string signal) => signal is "sdr" or "hdr10" or "hlg";

    /// <summary>The remembered part of the output: bit depth, colour format, range and colorimetry.</summary>
    public int[] Profile() => [BitDepth, ColorFormat, Range, Colorimetry];

    /// <summary>
    /// Restores a remembered output profile after <see cref="ChangeSignal"/>, keeping only what the
    /// display offers: colour format and bit depth together (4:2:2 only allows 10-bit), then range
    /// and colorimetry.
    /// </summary>
    public void ApplyProfile(IReadOnlyList<int> profile, PGeneratorCapabilities caps, int clockKhz)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Count < 4) return;
        int depth = profile[0], format = profile[1], range = profile[2], colorimetry = profile[3];
        if (ValidBitDepths(caps, clockKhz).Contains(depth) && ValidFormats(caps, clockKhz, depth).Contains(format))
        {
            ColorFormat = format;
            BitDepth = depth;
        }
        if (range is 0 or 1 or 2) Range = range;
        if (colorimetry is 2 or 9) Colorimetry = colorimetry;
    }

    /// <summary>
    /// Switches the signal mode and sets the values that mode needs. Returns true when the
    /// Dolby Vision peak and black were taken from the display's EDID.
    /// </summary>
    public bool ChangeSignal(string signal, PGeneratorCapabilities caps)
    {
        Signal = signal;
        var lumaFromDisplay = false;
        switch (signal)
        {
            case "sdr":
                Eotf = 0;
                Colorimetry = 2;
                ColorFormat = 0;
                BitDepth = 8;
                Primaries = 0;
                break;
            case "hdr10":
                Eotf = 2;
                Colorimetry = 9;
                // HDR10 is mastered to P3 inside the BT.2020 container.
                Primaries = 2;
                BitDepth = 10;
                break;
            case "hlg":
                Eotf = 3;
                Colorimetry = 9;
                Primaries = 1;
                BitDepth = 10;
                break;
            case "dv":
                ApplyDvTransport();
                // The transport's own depth; 10-bit can be chosen afterwards for the RGB tunnel.
                BitDepth = DvTransport == "lldv" ? 12 : 8;
                Eotf = 2;
                Colorimetry = 9;
                Primaries = 1;
                if (caps.DvDisplay is { } display && LumaIsFactory)
                {
                    UseDisplayLuma(display);
                    lumaFromDisplay = true;
                }
                break;
        }
        return lumaFromDisplay;
    }

    /// <summary>True while Max and Min Luma hold the factory values.</summary>
    public bool LumaIsFactory => MaxLuma == FactoryMaxLuma && MinLuma == FactoryMinLuma;

    /// <summary>Copies the display's Dolby Vision peak and black into Max and Min Luma.</summary>
    public void UseDisplayLuma(PGeneratorDvDisplay display)
    {
        MaxLuma = display.MaxNits;
        MinLuma = Math.Round(display.MinNits * 10000) / 10000;
    }

    /// <summary>True when Max and Min Luma already equal the display's peak and black.</summary>
    public bool LumaMatches(PGeneratorDvDisplay display) =>
        Math.Abs(MaxLuma - display.MaxNits) < 1 && Math.Abs(MinLuma - Math.Round(display.MinNits * 10000) / 10000) < 0.00005;

    /// <summary>Warnings about the Dolby Vision settings against the display's EDID.</summary>
    public IReadOnlyList<string> DvWarnings(PGeneratorDvDisplay display)
    {
        var list = new List<string>();
        if (DvTransport == "lldv" && !display.LowLatency) list.Add("The display declares no Low Latency Dolby Vision. Use the Standard transport.");
        if (DvTransport == "standard" && !display.Standard) list.Add("The display declares Low Latency Dolby Vision only. Use the Low Latency transport.");
        if (MaxLuma > 0 && Math.Abs(MaxLuma - display.MaxNits) >= 1)
            list.Add($"Max Luma ({MaxLuma:0}) is not the display's peak ({display.MaxNits:0} cd/m²). Calibrate with the peak; a different value tests the display's tone mapping"
                     + (DvTransport == "lldv" ? ", and Low Latency codes above the peak are clipped." : "."));
        return list;
    }

    private void ApplyDvTransport()
    {
        if (DvTransport == "lldv")
        {
            ColorFormat = 2;
            BitDepth = 12;
            Range = 1;
        }
        else
        {
            DvTransport = "standard";
            ColorFormat = 0;
            BitDepth = BitDepth == 10 ? 10 : 8;
            Range = 2;
        }
    }

    /// <summary>Signal modes the display accepts.</summary>
    public static IReadOnlyList<string> AllowedSignals(PGeneratorCapabilities caps)
    {
        if (!caps.Known) return ["sdr", "hdr10", "hlg"];
        var list = new List<string> { "sdr" };
        if (caps.Hdr10) list.Add("hdr10");
        if (caps.Hlg) list.Add("hlg");
        if (caps.DolbyVision && caps.DolbyVisionOutput) list.Add("dv");
        return list;
    }

    /// <summary>Pixel encodings the display and link carry at this mode clock and bit depth.</summary>
    public static IReadOnlyList<int> ValidFormats(PGeneratorCapabilities caps, int clockKhz, int bitDepth)
    {
        if (!caps.Known) return [0, 1, 2];
        var maxTmds = caps.MaxTmdsMhz * 1000.0;
        var clock = clockKhz > 0 ? clockKhz : 148500;
        var tmds = bitDepth == 8 ? clock : clock * bitDepth / 8.0;
        var list = new List<int>();
        var rgb = bitDepth == 8 || (bitDepth == 10 && caps.DeepColor30) || (bitDepth == 12 && caps.DeepColor36);
        if (rgb && tmds <= maxTmds) list.Add(0);
        var y444 = caps.Ycbcr444 && (bitDepth == 8 || (bitDepth == 10 && caps.DeepColor30 && caps.DeepColorYcbcr444) || (bitDepth == 12 && caps.DeepColor36 && caps.DeepColorYcbcr444));
        if (y444 && tmds <= maxTmds) list.Add(1);
        // YCbCr 4:2:2 is carried at 10-bit only.
        if (caps.Ycbcr422 && bitDepth == 10 && clock <= maxTmds) list.Add(2);
        return list;
    }

    /// <summary>Bit depths that have at least one valid pixel encoding at this mode clock.</summary>
    public static IReadOnlyList<int> ValidBitDepths(PGeneratorCapabilities caps, int clockKhz) =>
        caps.Known ? new[] { 8, 10, 12 }.Where(b => ValidFormats(caps, clockKhz, b).Count > 0).ToList() : [8, 10, 12];

    /// <summary>The bit depths offered for the current choices.</summary>
    public IReadOnlyList<int> OfferedBitDepths(PGeneratorCapabilities caps, int clockKhz) =>
        Signal != "dv" ? ValidBitDepths(caps, clockKhz) : DvTransport == "lldv" ? [12] : [8, 10];

    /// <summary>The pixel encodings offered for the current choices.</summary>
    public IReadOnlyList<int> OfferedFormats(PGeneratorCapabilities caps, int clockKhz) =>
        Signal != "dv" ? ValidFormats(caps, clockKhz, BitDepth) : DvTransport == "lldv" ? [2] : [0];

    /// <summary>
    /// The pixel clock limit, in kHz, for Dolby Vision modes: the display's TMDS limit when its EDID was read,
    /// else 600 MHz, the transport's own bandwidth (as the device's web page does).
    /// </summary>
    public static int DvModeClockLimitKhz(PGeneratorCapabilities caps) =>
        caps is { Known: true, MaxTmdsMhz: > 0 } ? caps.MaxTmdsMhz * 1000 : 600_000;

    /// <summary>
    /// The label of an output mode: "1920x1080 @ 60 Hz", with the vertical sync polarity added when the mode
    /// reports one, so two timings that differ only in it can be told apart.
    /// </summary>
    public static string ModeLabel(PGeneratorDisplayMode mode)
    {
        ArgumentNullException.ThrowIfNull(mode);
        var rounded = Math.Round(mode.RefreshHz, 3);
        var hz = Math.Abs(rounded - Math.Round(rounded)) < 0.005
            ? Math.Round(rounded).ToString(CultureInfo.InvariantCulture)
            : rounded.ToString("0.###", CultureInfo.InvariantCulture);
        var label = $"{mode.Resolution} @ {hz} Hz";
        var flags = System.Text.RegularExpressions.Regex.Split(mode.Flags ?? "", @"[^A-Za-z0-9]+");
        var vsync = flags.Contains("pvsync", StringComparer.OrdinalIgnoreCase) ? "pvsync"
            : flags.Contains("nvsync", StringComparer.OrdinalIgnoreCase) ? "nvsync" : "";
        return vsync.Length > 0 ? $"{label} ({vsync})" : label;
    }

    /// <summary>
    /// The label of a range choice. The codes follow the bit depth: Limited is 16-235, 64-940 or 256-3760 and
    /// Full 0-255, 0-1023 or 0-4095 at 8, 10 and 12 bits; the stored values stay 0, 1 and 2.
    /// </summary>
    public static string RangeLabel(int range, int bitDepth, bool ycbcr)
    {
        var (limited, full) = bitDepth switch
        {
            10 => ("64-940", "0-1023"),
            12 => ("256-3760", "0-4095"),
            _ => ("16-235", "0-255"),
        };
        return range switch
        {
            0 => ycbcr ? "Default (Limited)" : "Default",
            1 => $"Limited ({limited})",
            _ => $"Full ({full})",
        };
    }

    /// <summary>The ranges offered: Full is not used with YCbCr, and Dolby Vision fixes the range.</summary>
    public IReadOnlyList<int> OfferedRanges() =>
        Signal == "dv" ? [DvTransport == "lldv" ? 1 : 2] : ColorFormat is 1 or 2 ? [0, 1] : [0, 1, 2];

    /// <summary>
    /// Moves the choices to ones the display accepts after a change: the transport fixes
    /// Dolby Vision's encoding, depth and range; otherwise an encoding the bit depth cannot
    /// carry moves to the first that it can, and YCbCr is limited range.
    /// </summary>
    public void Normalise(PGeneratorCapabilities caps, int clockKhz)
    {
        if (Signal == "dv")
        {
            ApplyDvTransport();
            return;
        }
        var depths = ValidBitDepths(caps, clockKhz);
        if (!depths.Contains(BitDepth) && depths.Count > 0) BitDepth = depths[0];
        var formats = ValidFormats(caps, clockKhz, BitDepth);
        if (!formats.Contains(ColorFormat) && formats.Count > 0) ColorFormat = formats[0];
        if (ColorFormat is 1 or 2 && Range == 2) Range = 1;
    }

    /// <summary>A message for each field that is out of range; nothing is applied while there are any.</summary>
    public IReadOnlyList<string> Problems()
    {
        var list = new List<string>();
        if (MaxLuma is < 0 or > 10000) list.Add("Max Luma must be between 0 and 10000 cd/m².");
        if (MinLuma is < 0 or > 100) list.Add("Min Luma must be between 0 and 100 cd/m².");
        if (MaxCll is < 0 or > 10000) list.Add("MaxCLL must be between 0 and 10000 cd/m².");
        if (MaxFall is < 0 or > 10000) list.Add("MaxFALL must be between 0 and 10000 cd/m².");
        return list;
    }

    /// <summary>The settings to send, keyed and valued as the device stores them.</summary>
    public PGeneratorConfigChange ToChange()
    {
        static string S(int v) => v.ToString(CultureInfo.InvariantCulture);
        static string D(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        var extra = new Dictionary<string, string>();
        if (ModeIndex is { } mode) extra["mode_idx"] = S(mode);
        extra["max_bpc"] = S(BitDepth);
        extra["color_format"] = S(ColorFormat);
        extra["colorimetry"] = S(Colorimetry);
        extra["rgb_quant_range"] = S(Range);
        var luma = new Dictionary<string, string>
        {
            ["max_luma"] = D(MaxLuma),
            ["min_luma"] = D(MinLuma),
            ["max_cll"] = S(MaxCll),
            ["max_fall"] = S(MaxFall),
        };
        switch (Signal)
        {
            case "hdr10" or "hlg":
                foreach (var p in luma) extra[p.Key] = p.Value;
                extra["dv_transport"] = DvTransport;
                extra["dv_map_mode"] = S(DvMapMode);
                extra["is_sdr"] = "0";
                extra["is_hdr"] = "1";
                extra["is_ll_dovi"] = "0";
                extra["is_std_dovi"] = "0";
                extra["dv_status"] = "0";
                extra["dv_interface"] = "0";
                extra["dv_metadata"] = "0";
                extra["eotf"] = S(Eotf);
                extra["primaries"] = S(Primaries);
                break;
            case "dv":
            {
                var ll = DvTransport == "lldv";
                foreach (var p in luma) extra[p.Key] = p.Value;
                extra["is_sdr"] = "0";
                extra["is_hdr"] = "1";
                extra["dv_transport"] = ll ? "lldv" : "standard";
                extra["is_ll_dovi"] = ll ? "1" : "0";
                extra["is_std_dovi"] = ll ? "0" : "1";
                if (StandardDvColorimetry is 0 or 9) extra["dv_std_colorimetry"] = S(StandardDvColorimetry.Value);
                extra["dv_status"] = "1";
                extra["primaries"] = "1";
                extra["color_format"] = ll ? "2" : "0";
                extra["colorimetry"] = "9";
                extra["max_bpc"] = ll ? "12" : BitDepth == 10 ? "10" : "8";
                extra["rgb_quant_range"] = ll ? "1" : "2";
                extra["eotf"] = "2";
                extra["dv_interface"] = ll ? "1" : "0";
                extra["dv_map_mode"] = S(DvMapMode);
                extra["dv_color_space"] = "0";
                extra["dv_metadata"] = DvMapMode == 1 ? "3" : "4";
                break;
            }
            default:
                // SDR keeps the HDR and Dolby Vision values for the next switch.
                foreach (var p in luma) extra[p.Key] = p.Value;
                extra["dv_transport"] = DvTransport;
                extra["dv_map_mode"] = S(DvMapMode);
                extra["is_sdr"] = "1";
                extra["is_hdr"] = "0";
                extra["eotf"] = "0";
                extra["primaries"] = "0";
                extra["is_ll_dovi"] = "0";
                extra["is_std_dovi"] = "0";
                extra["dv_status"] = "0";
                extra["dv_interface"] = "0";
                extra["dv_metadata"] = "0";
                break;
        }
        return new PGeneratorConfigChange { Extra = extra };
    }
}
