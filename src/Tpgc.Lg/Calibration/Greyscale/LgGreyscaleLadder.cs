using System.Globalization;

namespace Tpgc.Lg.Calibration.Greyscale;

/// <summary>The signal a greyscale Auto Cal runs in.</summary>
public enum LgGreyscaleSignal
{
    /// <summary>SDR: the 26-point ladder (24 points in Full and RGB Limited).</summary>
    Sdr,

    /// <summary>HDR10: the 20-point HDR ladder in PQ.</summary>
    Hdr10,

    /// <summary>Dolby Vision: the HDR ladder in 12-bit tunnelled codes.</summary>
    DolbyVision,
}

/// <summary>Settings for one greyscale Auto Cal run.</summary>
public sealed record LgGreyscaleOptions
{
    /// <summary>The signal being calibrated.</summary>
    public LgGreyscaleSignal Signal { get; init; } = LgGreyscaleSignal.Sdr;

    /// <summary>Link bit depth: 8 or 10 (12 is treated as 10).</summary>
    public int Bits { get; init; } = 10;

    /// <summary>True for a Limited (video) range signal.</summary>
    public bool Limited { get; init; } = true;

    /// <summary>True for a YCbCr signal, false for RGB.</summary>
    public bool Ycc { get; init; } = true;

    /// <summary>The SDR target: "bt1886", "2.2", "2.4" or "srgb". HDR always grades on a relative 2.2 curve.</summary>
    public string TargetGamma { get; init; } = "bt1886";

    /// <summary>The Delta E ITP to converge to, clamped to 0.1..10.</summary>
    public double TargetDeltaE { get; init; } = 0.5;

    /// <summary>Adds the Dark Detail filler points.</summary>
    public bool DarkDetail { get; init; }

    /// <summary>Target white chromaticity x.</summary>
    public double WhiteX { get; init; } = 0.3127;

    /// <summary>Target white chromaticity y.</summary>
    public double WhiteY { get; init; } = 0.3290;

    /// <summary>A fixed target white luminance instead of the measured peak, or null.</summary>
    public double? TargetWhiteLuminance { get; init; }

    /// <summary>A fixed target black luminance for BT.1886, or null for zero.</summary>
    public double? TargetBlackLuminance { get; init; }

    /// <summary>The white luminance to use when the first white read fails, or null.</summary>
    public double? FallbackWhiteLuminance { get; init; }

    /// <summary>True when the run is the first stage of Full Auto Cal: the low-end smoothing is left to the 3D stage.</summary>
    public bool FullWorkflow { get; init; }

    /// <summary>The bit depth codes are built for.</summary>
    public int EffectiveBits => Bits >= 10 ? 10 : 8;

    /// <summary>The target Delta E within its allowed range.</summary>
    public double EffectiveTargetDeltaE => double.IsFinite(TargetDeltaE) ? Math.Clamp(TargetDeltaE, 0.1, 10) : 0.5;

    /// <summary>True for HDR10 and Dolby Vision.</summary>
    public bool IsHdr => Signal != LgGreyscaleSignal.Sdr;

    /// <summary>YCbCr Limited SDR: the only layout with the 99/105/109 super-white anchors.</summary>
    public bool IsYccLimitedSdr => Signal == LgGreyscaleSignal.Sdr && Limited && Ycc;
}

/// <summary>One patch of a greyscale Auto Cal run.</summary>
public sealed record LgGreyscaleStep
{
    /// <summary>The ladder label in percent (109 for the YCbCr Limited super-white peak).</summary>
    public double Ire { get; init; }

    /// <summary>The stimulus the target curve is evaluated at, in percent of the target peak.</summary>
    public double TargetStimulus { get; init; }

    /// <summary>The wire code sent on all three channels.</summary>
    public int Code { get; init; }

    /// <summary>The largest code of the wire format (255, 1023 or 4095).</summary>
    public int InputMax { get; init; }

    /// <summary>The 1D DPG entry the panel samples for this patch.</summary>
    public int DpgIndex { get; init; }

    /// <summary>True for the white peak, which is graded on chromaticity only.</summary>
    public bool IsPeak { get; init; }

    /// <summary>True for the second visit to the peak that refreshes the white reference.</summary>
    public bool IsWhiteRecal { get; init; }

    /// <summary>True for the second visit to a body anchor.</summary>
    public bool IsRevisit { get; init; }

    /// <summary>True for a Dark Detail filler point.</summary>
    public bool IsFiller { get; init; }

    /// <summary>True for the 0 % black reference read.</summary>
    public bool IsBlack { get; init; }

    /// <summary>A label for the operator, for example "50%" or "50% (revisit)".</summary>
    public string Label
    {
        get
        {
            var ire = LgGreyscaleLadder.Format(Ire) + "%";
            if (IsWhiteRecal) return ire + " (recal)";
            if (IsRevisit) return ire + " (revisit)";
            return ire;
        }
    }
}

/// <summary>
/// The patch ladders of the LG greyscale Auto Cal: the wire codes, the 1D DPG entries the panel
/// samples for them, the target stimuli and the calibration order.
/// </summary>
public static class LgGreyscaleLadder
{
    private static readonly double[] SdrYccLabels = [2.3, 3, 4, 5, 7, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60, 65, 70, 75, 80, 85, 90, 95, 99, 105, 109];
    private static readonly int[] SdrYccCodes = [84, 92, 100, 108, 124, 152, 196, 240, 284, 328, 372, 416, 460, 504, 544, 588, 632, 676, 720, 764, 808, 852, 896, 932, 984, 1023];

    // The empirical ladder: Limited-domain 10-bit codes and the DPG entries the panel samples for them.
    private static readonly int[] LimitedLadderCodes = SdrYccCodes;
    private static readonly int[] LimitedLadderIndexes = [21, 30, 38, 47, 64, 94, 141, 188, 235, 282, 329, 375, 422, 469, 512, 559, 606, 653, 700, 747, 794, 841, 888, 926, 981, 1023];

    private static readonly double[] SdrFullLabels = [2.3, 3, 4, 5, 7, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60, 65, 70, 75, 80, 85, 90, 95, 100];

    private static readonly double[] HdrLabels = [1.4, 2, 2.7, 4, 5, 7, 10, 15, 20, 25, 30, 35, 40, 45, 50, 60, 70, 80, 90, 100];
    private static readonly int[] HdrIndexes = [14, 19, 28, 42, 51, 70, 103, 154, 206, 257, 308, 360, 411, 462, 514, 612, 715, 817, 920, 1023];
    private static readonly int[] HdrLimitedCodes = [76, 80, 88, 100, 108, 124, 152, 196, 240, 284, 328, 372, 416, 460, 504, 588, 676, 764, 852, 940];

    private static readonly double[] SdrFillers = [2, 2.7, 3.7, 6, 8, 9];
    private static readonly double[] HdrFillers = [1, 2.3, 3, 3.7, 6, 8, 55, 65, 75, 85, 95];

    /// <summary>The HDR spine anchors, calibrated first after white.</summary>
    public static IReadOnlyList<double> HdrSpine { get; } = [100, 5, 20, 40, 60, 80];

    /// <summary>Formats a ladder label: 2.3, 50, 109.</summary>
    public static string Format(double ire) => ire.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The peak label: 109 for YCbCr Limited SDR, otherwise 100.</summary>
    public static double PeakIre(LgGreyscaleOptions options) => options.IsYccLimitedSdr ? 109 : 100;

    /// <summary>The SDR signal divisor: the target curve's 100 % (109 for YCbCr Limited).</summary>
    public static double SignalPeak(LgGreyscaleOptions options) => options.IsYccLimitedSdr ? 109 : 100;

    /// <summary>The wire format's largest code.</summary>
    public static int InputMax(LgGreyscaleOptions options) => options.Signal == LgGreyscaleSignal.DolbyVision ? 4095 : options.EffectiveBits == 10 ? 1023 : 255;

    /// <summary>The anchors of a run, lowest first, including Dark Detail fillers when enabled.</summary>
    public static IReadOnlyList<LgGreyscaleStep> Anchors(LgGreyscaleOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.IsHdr ? HdrAnchors(options) : SdrAnchors(options);
    }

    /// <summary>The 0 % black reference patch.</summary>
    public static LgGreyscaleStep Black(LgGreyscaleOptions options)
    {
        int max = InputMax(options);
        int code = options.Signal == LgGreyscaleSignal.DolbyVision ? (options.Limited ? 256 : 0)
            : !options.Limited ? 0
            : options.EffectiveBits == 10 ? 64 : 16;
        return new LgGreyscaleStep { Ire = 0, TargetStimulus = 0, Code = code, InputMax = max, DpgIndex = 0, IsBlack = true };
    }

    /// <summary>
    /// The calibration order. SDR: the peak, then 50, 25 and 75, then every anchor top-down with
    /// 50, 25 and 75 revisited in place (Full and RGB Limited recalibrate the peak after the
    /// first 75). HDR: white, the spine (5, 20, 40, 60, 80), a white recalibration, then every
    /// slot top-down with the spine points revisited.
    /// </summary>
    public static IReadOnlyList<LgGreyscaleStep> Order(LgGreyscaleOptions options, IReadOnlyList<LgGreyscaleStep> anchors)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(anchors);
        return options.IsHdr ? HdrOrder(anchors) : SdrOrder(options, anchors);
    }

    /// <summary>
    /// The 100 % white of video levels, which the super-white ladder passes between its 99 and 105 %
    /// points; null for a ladder that already ends at 100 %.
    /// </summary>
    public static LgGreyscaleStep? LegalWhite(LgGreyscaleOptions options)
    {
        if (!options.IsYccLimitedSdr) return null;
        var (code, black, peak) = options.EffectiveBits == 10 ? (940, 64, 1023) : (235, 16, 255);
        double fraction = (code - black) / (double)(peak - black);
        return new LgGreyscaleStep
        {
            Ire = 100, Code = code, InputMax = peak, TargetStimulus = 109.0 * fraction,
            DpgIndex = PerlInt(fraction * 1023.0 + 0.5),
        };
    }

    /// <summary>The DPG entry the panel samples for a Limited-domain 10-bit code.</summary>
    public static int SampleIndexForLimitedCode(double limitedCode)
    {
        if (limitedCode <= 0) return 0;
        var lc = LimitedLadderCodes;
        var li = LimitedLadderIndexes;
        if (limitedCode < lc[0])
        {
            // Below the ladder, extend the first segment so a filler never shares the 2.3 % entry.
            double slope = (li[1] - li[0]) / (double)(lc[1] - lc[0]);
            int idx = PerlInt(li[0] + (limitedCode - lc[0]) * slope + 0.5);
            return Math.Max(idx, 1);
        }
        if (limitedCode >= lc[^1]) return li[^1];
        for (int k = 0; k < lc.Length - 1; k++)
        {
            if (limitedCode >= lc[k] && limitedCode <= lc[k + 1])
            {
                double f = (limitedCode - lc[k]) / (lc[k + 1] - lc[k]);
                return Math.Clamp(PerlInt(li[k] + (li[k + 1] - li[k]) * f + 0.5), 0, 1023);
            }
        }
        return 1023;
    }

    /// <summary>The 10-bit Full wire code for a level: the 8-bit code shifted left by two, 1023 at the peak.</summary>
    public static int FullCode10(double ire)
    {
        if (ire <= 0) return 0;
        if (ire >= 99.95) return 1023;
        int b8 = Math.Clamp(PerlInt(ire / 100.0 * 255.0 + 0.5), 0, 255);
        return Math.Min(b8 << 2, 1023);
    }

    private static List<LgGreyscaleStep> SdrAnchors(LgGreyscaleOptions options)
    {
        int bits = options.EffectiveBits;
        int max = bits == 10 ? 1023 : 255;
        var steps = new List<LgGreyscaleStep>();
        if (options.IsYccLimitedSdr)
        {
            var labels = Merge(SdrYccLabels, options.DarkDetail ? SdrFillers : []);
            foreach (var ire in labels)
            {
                int k = Array.FindIndex(SdrYccLabels, l => Math.Abs(l - ire) < 0.001);
                int code10 = k >= 0 ? SdrYccCodes[k] : Math.Clamp(PerlInt(64 + ire / 100.0 * 876.0 + 0.5), 64, 1023);
                int code = bits == 10 ? code10 : Ycc8BitCode(ire);
                var (black, peak) = bits == 10 ? (64, 1023) : (16, 255);
                double fraction = Math.Clamp((code - black) / (double)(peak - black), 0, 1);
                int index = Math.Clamp(PerlInt((code - black) * 1023.0 / (peak - black) + 0.5), 0, 1023);
                steps.Add(new LgGreyscaleStep
                {
                    Ire = ire,
                    Code = code,
                    InputMax = max,
                    DpgIndex = index,
                    TargetStimulus = 109.0 * fraction,
                    IsPeak = Math.Abs(ire - 109) < 0.05,
                    IsFiller = k < 0,
                });
            }
            return steps;
        }

        bool rgbLimited = options.Limited;
        foreach (var ire in Merge(SdrFullLabels, options.DarkDetail ? SdrFillers : []))
        {
            int code;
            int index;
            double stimulus;
            if (rgbLimited)
            {
                if (bits == 10)
                {
                    code = Math.Min(PerlInt(64 + ire / 100.0 * 876.0 + 0.5), 940);
                    index = SampleIndexForLimitedCode(code);
                    stimulus = (code - 64.0) / 876.0 * 100.0;
                }
                else
                {
                    code = Math.Min(PerlInt(16 + ire / 100.0 * 219.0 + 0.5), 235);
                    int code10 = Math.Min(PerlInt(64 + (code - 16) * (940 - 64) / (double)(235 - 16) + 0.5), 940);
                    index = SampleIndexForLimitedCode(code10);
                    stimulus = (code - 16.0) / 219.0 * 100.0;
                }
            }
            else
            {
                code = bits == 10 ? FullCode10(ire) : Math.Clamp(PerlInt(ire / 100 * max + 0.5), 0, max);
                int full10 = FullCode10(ire);
                index = ire <= 0 ? 0 : SampleIndexForLimitedCode(64.0 + full10 * 876.0 / 1023.0);
                stimulus = code / (double)max * 100.0;
            }
            steps.Add(new LgGreyscaleStep
            {
                Ire = ire,
                Code = code,
                InputMax = max,
                DpgIndex = index,
                TargetStimulus = stimulus,
                IsPeak = Math.Abs(ire - 100) < 0.05,
                IsFiller = Array.IndexOf(SdrFullLabels, ire) < 0,
            });
        }
        return steps;
    }

    // 8-bit YCbCr Limited (PGenerator+ autocal_26_codes): 16..235 for 0..100%, then 235..255 for
    // 100..109%. Rounding the 10-bit code to 8 bits instead puts the 2% Dark Detail filler on the
    // 2.3% anchor's code and DPG index, and the later anchor overwrites it.
    private static int Ycc8BitCode(double ire)
    {
        double v = Math.Clamp(ire, 0, 109);
        double code = v <= 100 ? 16 + v / 100 * 219 : 235 + (v - 100) / 9 * 20;
        return Math.Clamp(PerlInt(code + 0.5), 16, 255);
    }

    private static double SentLevel(int code, int max, bool limited, double label)
    {
        if (max is not (255 or 1023)) return label;
        int scale = max == 255 ? 1 : 4;
        double sent = limited ? (code - 16 * scale) * 100.0 / (219 * scale) : code * 100.0 / max;
        return Math.Abs(sent - label) <= 0.6 ? Math.Clamp(sent, 0, 100) : label;
    }

    private static List<LgGreyscaleStep> HdrAnchors(LgGreyscaleOptions options)
    {
        bool dv = options.Signal == LgGreyscaleSignal.DolbyVision;
        int bits = options.EffectiveBits;
        int max = InputMax(options);
        var steps = new List<LgGreyscaleStep>();
        foreach (var ire in Merge(HdrLabels, options.DarkDetail ? HdrFillers : []))
        {
            int k = Array.FindIndex(HdrLabels, l => Math.Abs(l - ire) < 0.001);
            int code;
            if (dv) code = PerlInt((options.Limited ? 256 + ire / 100.0 * 3504 : ire / 100.0 * 4095) + 0.5);
            else if (options.Limited && bits == 10) code = k >= 0 ? HdrLimitedCodes[k] : PerlInt(64 + ire / 100.0 * 876.0 + 0.5);
            else if (options.Limited) code = PerlInt(16 + ire / 100.0 * 219.0 + 0.5);
            else code = PerlInt(ire / 100.0 * max + 0.5);
            steps.Add(new LgGreyscaleStep
            {
                Ire = ire,
                Code = Math.Clamp(code, 0, max),
                InputMax = max,
                DpgIndex = k >= 0 ? HdrIndexes[k] : HdrIndexFor(ire),
                // The HDR table is indexed by the transmitted code, not the rounded IRE label.
                TargetStimulus = dv ? ire : SentLevel(code, max, options.Limited, ire),
                IsPeak = ire >= 99.95,
                IsFiller = k < 0,
            });
        }
        return steps;
    }

    private static int HdrIndexFor(double ire)
    {
        if (ire < HdrLabels[0])
        {
            double slope = (HdrIndexes[1] - HdrIndexes[0]) / (HdrLabels[1] - HdrLabels[0]);
            return Math.Max(1, PerlInt(HdrIndexes[0] + (ire - HdrLabels[0]) * slope + 0.5));
        }
        for (int k = 0; k < HdrLabels.Length - 1; k++)
        {
            if (ire >= HdrLabels[k] && ire <= HdrLabels[k + 1])
            {
                double f = (ire - HdrLabels[k]) / (HdrLabels[k + 1] - HdrLabels[k]);
                return Math.Clamp(PerlInt(HdrIndexes[k] + (HdrIndexes[k + 1] - HdrIndexes[k]) * f + 0.5), 0, 1023);
            }
        }
        return 1023;
    }

    private static List<LgGreyscaleStep> SdrOrder(LgGreyscaleOptions options, IReadOnlyList<LgGreyscaleStep> anchors)
    {
        double peakIre = PeakIre(options);
        var peak = anchors.FirstOrDefault(a => Math.Abs(a.Ire - peakIre) < 0.05);
        var rest = anchors.Where(a => Math.Abs(a.Ire - peakIre) >= 0.05).ToList();
        var byIre = rest.ToDictionary(a => Math.Round(a.Ire, 4));
        var descend = rest.Select(a => a.Ire).OrderByDescending(i => i).ToList();
        var bodyOrder = new List<double> { 50, 25, 75 };
        bodyOrder.AddRange(descend);
        var seen = new HashSet<double>();
        var ordered = new List<LgGreyscaleStep>();
        foreach (var ire in bodyOrder)
        {
            if (!byIre.TryGetValue(Math.Round(ire, 4), out var step)) continue;
            ordered.Add(seen.Add(Math.Round(ire, 4)) ? step : step with { IsRevisit = true });
        }

        if (!options.IsYccLimitedSdr && peak is not null)
        {
            var recal = peak with { IsWhiteRecal = true };
            int at = ordered.FindIndex(s => Math.Abs(s.Ire - 75) < 0.05);
            if (at >= 0) ordered.Insert(at + 1, recal);
            else
            {
                int hi = ordered.FindIndex(s => s.Ire >= 94.5);
                ordered.Insert(hi >= 0 ? hi : ordered.Count, recal);
            }
        }
        if (peak is not null) ordered.Insert(0, peak);
        return ordered;
    }

    private static List<LgGreyscaleStep> HdrOrder(IReadOnlyList<LgGreyscaleStep> anchors)
    {
        var byIre = anchors.ToDictionary(a => Math.Round(a.Ire, 4));
        var ordered = new List<LgGreyscaleStep>();
        var seen = new HashSet<double>();
        foreach (var ire in HdrSpine)
        {
            if (byIre.TryGetValue(Math.Round(ire, 4), out var s) && seen.Add(Math.Round(ire, 4))) ordered.Add(s);
        }
        foreach (var s in anchors.OrderByDescending(a => a.Ire))
        {
            var key = Math.Round(s.Ire, 4);
            if (seen.Add(key)) ordered.Add(s);
            else if (s.Ire > 0 && s.Ire < 99.9) ordered.Add(s with { IsRevisit = true });
        }

        // White recalibration after the step closest to 80 % (within 5 points).
        var white = ordered.FirstOrDefault(s => s.IsPeak);
        if (white is not null)
        {
            int best = -1;
            double bestDistance = double.MaxValue;
            for (int i = 0; i < ordered.Count; i++)
            {
                if (ordered[i].IsPeak) continue;
                double d = Math.Abs(ordered[i].Ire - 80);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = i;
                }
            }
            if (best >= 0 && bestDistance <= 5) ordered.Insert(best + 1, white with { IsWhiteRecal = true });
        }
        return ordered;
    }

    private static List<double> Merge(double[] ladder, double[] fillers)
    {
        var list = ladder.Concat(fillers).Distinct().OrderBy(v => v).ToList();
        var result = new List<double>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var v in list)
        {
            if (keys.Add(v.ToString("F4", CultureInfo.InvariantCulture))) result.Add(v);
        }
        return result;
    }

    /// <summary>Perl int(): truncation toward zero.</summary>
    internal static int PerlInt(double v) => (int)Math.Truncate(v);
}
