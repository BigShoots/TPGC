using System.Globalization;
using System.Text.Json.Nodes;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Calibration.Greyscale;

/// <summary>The slot layout of the TV's 1D LUT white balance.</summary>
public enum LgDdcLayout
{
    /// <summary>The 26 SDR slots, 2.3 % to 109 %.</summary>
    Sdr26,

    /// <summary>The 20 HDR slots, 1.4 % to 100 % (HDR10 and Dolby Vision).</summary>
    Hdr20,
}

/// <summary>Per-slot white-balance offsets in menu units: red, green, blue and Brightness.</summary>
public sealed record LgDdcOffsets(double[] Red, double[] Green, double[] Blue, double[] Luminance)
{
    /// <summary>All-zero offsets for a layout.</summary>
    public static LgDdcOffsets Zero(LgDdcLayout layout)
    {
        var n = LgDdcWhiteBalance.Labels(layout).Count;
        return new LgDdcOffsets(new double[n], new double[n], new double[n], new double[n]);
    }
}

/// <summary>
/// White balance written as a 1D LUT upload in calibration mode, the way the reference does it for
/// its LG 26-point and HDR ladders and for sets that take white balance only that way (2021 and
/// older). Each slot holds an offset in menu units (±50); the upload is the baseline LUT plus the
/// offsets, interpolated between slots, with the mean RGB offset removed so R/G/B move the tint and
/// Brightness moves the level.
/// </summary>
public static class LgDdcWhiteBalance
{
    /// <summary>Smallest LUT change one menu unit makes.</summary>
    public const int MinStepUnits = 64;

    /// <summary>One menu unit as a share of the baseline value at the slot.</summary>
    public const double StepRatio = 0.018;

    /// <summary>The LUT sample of legal 100 % white in the SDR layout.</summary>
    public const int SdrLegal100Sample = 940;

    /// <summary>The most the SDR top slots may move legal white, in menu units.</summary>
    public const double SdrTopContinuityMaxDelta = 4.0;

    private static readonly double[] SdrLabels = [2.3, 3, 4, 5, 7, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60, 65, 70, 75, 80, 85, 90, 95, 99, 105, 109];
    private static readonly int[] SdrIndexes = [21, 30, 38, 47, 64, 94, 141, 188, 235, 282, 329, 375, 422, 469, 512, 559, 606, 653, 700, 747, 794, 841, 888, 926, 981, 1023];
    private static readonly double[] HdrLabels = [1.4, 2, 2.7, 4, 5, 7, 10, 15, 20, 25, 30, 35, 40, 45, 50, 60, 70, 80, 90, 100];
    private static readonly int[] HdrIndexes = [14, 19, 28, 42, 51, 70, 103, 154, 206, 257, 308, 360, 411, 462, 514, 612, 715, 817, 920, 1023];

    /// <summary>The setting keys of the four tables, in channel order (Brightness last).</summary>
    public static readonly IReadOnlyList<string> TableKeys = ["whiteBalanceRed", "whiteBalanceGreen", "whiteBalanceBlue", "adjustingLuminance"];

    /// <summary>The slot levels in percent, in table order.</summary>
    public static IReadOnlyList<double> Labels(LgDdcLayout layout) => layout == LgDdcLayout.Hdr20 ? HdrLabels : SdrLabels;

    /// <summary>The LUT sample (0..1023) each slot sits on, in table order.</summary>
    public static IReadOnlyList<int> Indexes(LgDdcLayout layout) => layout == LgDdcLayout.Hdr20 ? HdrIndexes : SdrIndexes;

    /// <summary>The layout of a signal: HDR10, HLG and Dolby Vision use the HDR slots.</summary>
    public static LgDdcLayout LayoutFor(string? signalMode) => (signalMode ?? string.Empty).ToLowerInvariant() is "hdr10" or "hlg" or "dv" or "hdr"
        ? LgDdcLayout.Hdr20
        : LgDdcLayout.Sdr26;

    /// <summary>The layout name the reference stores with the state: "sdr26" or "hdr20".</summary>
    public static string LayoutName(LgDdcLayout layout) => layout == LgDdcLayout.Hdr20 ? "hdr20" : "sdr26";

    /// <summary>
    /// The slot a level drives, or -1. In the SDR layout 100 % shares the 99 % slot, as on the
    /// reference (the top control of the full-range ladder is 100 %).
    /// </summary>
    public static int SlotFor(LgDdcLayout layout, double percent)
    {
        var labels = Labels(layout);
        for (var i = 0; i < labels.Count; i++)
        {
            if (Math.Abs(labels[i] - percent) < 0.001)
            {
                return i;
            }
        }

        if (Math.Abs(percent - 100) < 0.001)
        {
            for (var i = 0; i < labels.Count; i++)
            {
                if (Math.Abs(labels[i] - 99) < 0.001)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    /// <summary>An offset table of the layout's length: missing entries are 0, values are held to ±50 and two decimals.</summary>
    public static double[] Normalize(LgDdcLayout layout, IReadOnlyList<double>? values)
    {
        var n = Labels(layout).Count;
        var output = new double[n];
        for (var i = 0; i < n; i++)
        {
            var v = values is not null && i < values.Count && double.IsFinite(values[i]) ? values[i] : 0;
            output[i] = Round2(Math.Clamp(v, -50, 50));
        }

        return output;
    }

    /// <summary>Reads the four tables of a picture-settings object (missing tables are zero).</summary>
    public static LgDdcOffsets FromSettings(LgDdcLayout layout, JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        double[] Table(string key) => Normalize(layout, settings[key] is JsonArray array ? array.Select(Number).ToArray() : null);
        return new LgDdcOffsets(Table(TableKeys[0]), Table(TableKeys[1]), Table(TableKeys[2]), Table(TableKeys[3]));
    }

    /// <summary>
    /// The picture-settings view of a set of offsets, shaped like the TV's own white-balance
    /// tables so the RGB controls can show and edit it.
    /// </summary>
    public static JsonObject ToPicture(LgDdcLayout layout, LgDdcOffsets offsets, string pictureMode)
    {
        ArgumentNullException.ThrowIfNull(offsets);
        JsonArray Array(double[] values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
        return new JsonObject
        {
            ["pictureMode"] = pictureMode,
            ["ddc_layout"] = LayoutName(layout),
            ["whiteBalanceMethod"] = "22",
            ["whiteBalanceRed"] = Array(Normalize(layout, offsets.Red)),
            ["whiteBalanceGreen"] = Array(Normalize(layout, offsets.Green)),
            ["whiteBalanceBlue"] = Array(Normalize(layout, offsets.Blue)),
            ["adjustingLuminance"] = Array(Normalize(layout, offsets.Luminance)),
            ["ddc_1d_lut"] = true,
        };
    }

    /// <summary>True when the settings carry the method and the three RGB tables a 1D LUT white-balance write needs.</summary>
    public static bool HasRgbTables(JsonObject? settings) =>
        settings is not null
        && LgJson.Text(settings["whiteBalanceMethod"]) == "22"
        && settings["whiteBalanceRed"] is JsonArray
        && settings["whiteBalanceGreen"] is JsonArray
        && settings["whiteBalanceBlue"] is JsonArray;

    /// <summary>LUT units one menu unit moves a channel at a sample: 1.8 % of the baseline there, at least 64.</summary>
    public static int StepUnits(IReadOnlyList<int>? baseline, int channel, int sample)
    {
        double value = 0;
        if (baseline is { Count: LgLuts.Lut1dValueCount })
        {
            value = baseline[channel * 1024 + sample];
        }

        var units = (int)Math.Truncate(value * StepRatio + 0.5);
        return units < MinStepUnits ? MinStepUnits : units;
    }

    /// <summary>
    /// The 1D LUT for a set of offsets: the baseline plus, at every sample, the offsets interpolated
    /// between slots (each slot's offset scaled by its step units) with the mean RGB offset removed,
    /// plus the Brightness offset; held to 0..32767. The SDR top and HDR bottom continuity guards of
    /// the reference are applied first.
    /// </summary>
    public static int[] BuildLut(LgDdcLayout layout, IReadOnlyList<int>? baseline, LgDdcOffsets offsets)
    {
        ArgumentNullException.ThrowIfNull(offsets);
        var basis = baseline is { Count: LgLuts.Lut1dValueCount } ? baseline.ToArray() : Unity();
        var guarded = layout == LgDdcLayout.Hdr20 ? HdrLowContinuityGuard(basis, offsets) : SdrTopContinuityGuard(basis, offsets);
        var channels = new[] { Normalize(layout, guarded.Red), Normalize(layout, guarded.Green), Normalize(layout, guarded.Blue) };
        var luminance = Normalize(layout, guarded.Luminance);
        var lut = (int[])basis.Clone();
        var rgb = new double[3];
        for (var i = 0; i < 1024; i++)
        {
            for (var c = 0; c < 3; c++)
            {
                rgb[c] = InterpolatedOffset(layout, i, channels[c], basis, c);
            }

            var mean = (rgb[0] + rgb[1] + rgb[2]) / 3;
            for (var c = 0; c < 3; c++)
            {
                var pos = c * 1024 + i;
                var adjusted = basis[pos] + (rgb[c] - mean) + InterpolatedOffset(layout, i, luminance, basis, c);
                adjusted = Math.Clamp(adjusted, 0, 32767);
                lut[pos] = (int)Math.Truncate(adjusted + 0.5);
            }
        }

        return lut;
    }

    /// <summary>The identity LUT: entry i is i*32 on every channel.</summary>
    public static int[] Unity() => LgDpgCurve.Identity();

    private static double OffsetUnits(LgDdcLayout layout, int slot, double[] offsets, IReadOnlyList<int> baseline, int channel)
    {
        var indexes = Indexes(layout);
        if (slot < 0 || slot >= indexes.Count || slot >= offsets.Length)
        {
            return 0;
        }

        var offset = offsets[slot];
        return Math.Abs(offset) < 0.000001 ? 0 : offset * StepUnits(baseline, channel, indexes[slot]);
    }

    private static double InterpolatedOffset(LgDdcLayout layout, int sample, double[] offsets, IReadOnlyList<int> baseline, int channel)
    {
        var indexes = Indexes(layout);
        if (sample <= 0 || indexes.Count == 0)
        {
            return 0;
        }

        // The slot tables are already in sample order.
        var first = indexes[0];
        var firstUnits = OffsetUnits(layout, 0, offsets, baseline, channel);
        if (sample <= first)
        {
            return first <= 0 ? firstUnits : firstUnits * ((double)sample / first);
        }

        for (var pos = 0; pos < indexes.Count - 1; pos++)
        {
            var left = indexes[pos];
            var right = indexes[pos + 1];
            if (sample > right)
            {
                continue;
            }

            var leftUnits = OffsetUnits(layout, pos, offsets, baseline, channel);
            var rightUnits = OffsetUnits(layout, pos + 1, offsets, baseline, channel);
            var span = right - left;
            if (span <= 0)
            {
                return leftUnits;
            }

            var ratio = Math.Clamp((double)(sample - left) / span, 0, 1);
            return leftUnits + (rightUnits - leftUnits) * ratio;
        }

        return OffsetUnits(layout, indexes.Count - 1, offsets, baseline, channel);
    }

    // The channel each table's step units are taken from: R, G, B, and green for Brightness.
    private static readonly int[] GuardChannels = [0, 1, 2, 1];

    private static double[][] Tables(LgDdcLayout layout, LgDdcOffsets offsets) =>
        [Normalize(layout, offsets.Red), Normalize(layout, offsets.Green), Normalize(layout, offsets.Blue), Normalize(layout, offsets.Luminance)];

    /// <summary>
    /// SDR: limits how far the 105 % slot may pull legal white (sample 940, between the 99 % and
    /// 105 % slots) away from the 99 % slot, to four menu units.
    /// </summary>
    private static LgDdcOffsets SdrTopContinuityGuard(int[] baseline, LgDdcOffsets offsets)
    {
        const LgDdcLayout layout = LgDdcLayout.Sdr26;
        var slot99 = SlotFor(layout, 99);
        var slot105 = SlotFor(layout, 105);
        var sample99 = SdrIndexes[slot99];
        var sample105 = SdrIndexes[slot105];
        var ratio = (double)(SdrLegal100Sample - sample99) / (sample105 - sample99);
        var tables = Tables(layout, offsets);
        for (var t = 0; t < tables.Length; t++)
        {
            var values = tables[t];
            var channel = GuardChannels[t];
            var left = OffsetUnits(layout, slot99, values, baseline, channel);
            var right = OffsetUnits(layout, slot105, values, baseline, channel);
            var delta = (right - left) * ratio;
            var limit = StepUnits(baseline, channel, SdrLegal100Sample) * SdrTopContinuityMaxDelta;
            if (limit <= 0 || Math.Abs(delta) <= limit)
            {
                continue;
            }

            var direction = delta < 0 ? -1 : 1;
            var newRight = left + direction * limit / ratio;
            var rightStep = StepUnits(baseline, channel, sample105);
            var after = Round2(Math.Clamp(newRight / rightStep, -50, 50));
            if (Math.Abs(after - values[slot105]) >= 0.0001)
            {
                values[slot105] = after;
            }
        }

        return new LgDdcOffsets(tables[0], tables[1], tables[2], tables[3]);
    }

    /// <summary>HDR: keeps the four darkest slots within ±15 % of the baseline LUT value at their sample.</summary>
    private static LgDdcOffsets HdrLowContinuityGuard(int[] baseline, LgDdcOffsets offsets)
    {
        const LgDdcLayout layout = LgDdcLayout.Hdr20;
        var tables = Tables(layout, offsets);
        for (var slot = 0; slot < 4; slot++)
        {
            var index = HdrIndexes[slot];
            for (var t = 0; t < tables.Length; t++)
            {
                var channel = GuardChannels[t];
                double value = baseline[channel * 1024 + index];
                if (value <= 0)
                {
                    continue;
                }

                var step = StepUnits(baseline, channel, index);
                var target = value + tables[t][slot] * step;
                var min = value * 0.85;
                var max = value * 1.15;
                if (target >= min && target <= max)
                {
                    continue;
                }

                var clamped = target < min ? min : max;
                tables[t][slot] = Round2(Math.Clamp((clamped - value) / step, -50, 50));
            }
        }

        return new LgDdcOffsets(tables[0], tables[1], tables[2], tables[3]);
    }

    // Round half away from zero to two decimals, as the reference does.
    private static double Round2(double v) => Math.Truncate(v * 100 + (v < 0 ? -0.5 : 0.5)) / 100;

    private static double Number(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return 0;
        }

        if (value.TryGetValue<double>(out var d))
        {
            return d;
        }

        if (value.TryGetValue<int>(out var i))
        {
            return i;
        }

        return value.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
    }
}
