using Tpgc.Core.Color;

namespace Tpgc.Lg.Calibration.Greyscale;

/// <summary>The Delta E limits of one anchor.</summary>
public readonly record struct LgDeltaELimits(double Target, double Skip, double Acceptance);

/// <summary>Targets, Delta E and the per-channel gain models of the LG greyscale Auto Cal.</summary>
public static class LgGreyscaleMath
{
    /// <summary>The noise floor of the meter in cd/m².</summary>
    public const double MeterFloor = 0.003;

    /// <summary>A LUT move at least this large (relative) should change the light.</summary>
    public const double ResponseMinLutMove = 0.10;

    /// <summary>A luminance change below this fraction counts as no response.</summary>
    public const double ResponseMaxFlatY = 0.05;

    /// <summary>
    /// Positive evidence that a patch is not receiving the code the solver adjusts: every pair of
    /// valid reads straddling a LUT move of at least 10% moved less than 5% in luminance, and at
    /// least one such pair exists. One pair that did respond clears the patch, as near black the
    /// panel's output is quantized. Returns a description, or null when the patch responded or
    /// there is too little evidence.
    /// </summary>
    public static string? Unresponsive(IReadOnlyList<(double Y, double[] Lut)> history)
    {
        if (history is null || history.Count < 2) return null;
        (int First, int Later, double YRel, double Move, int Channel)? flat = null;
        for (int i = 0; i < history.Count - 1; i++)
        {
            for (int j = i + 1; j < history.Count; j++)
            {
                var (first, later) = (history[i], history[j]);
                double move = 0;
                int channel = -1;
                for (int c = 0; c < 3; c++)
                {
                    double va = first.Lut[c], vb = later.Lut[c];
                    if (!(va > 0)) continue;
                    double rel = Math.Abs(vb - va) / va;
                    if (rel > move) (move, channel) = (rel, c);
                }
                if (move < ResponseMinLutMove) continue;
                double ymax = Math.Max(first.Y, later.Y);
                double yrel = ymax > 0 ? Math.Abs(later.Y - first.Y) / ymax : 0;
                if (yrel >= ResponseMaxFlatY) return null;
                if (flat is null || move > flat.Value.Move) flat = (i, j, yrel, move, channel);
            }
        }
        if (flat is not { } f) return null;
        var (a, b) = (history[f.First], history[f.Later]);
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "valid reads did not respond to a LUT change: Y {0:0.0000} -> {1:0.0000} cd/m2 ({2:0.0}%) while {3} moved {4:0} -> {5:0} ({6:0}%)",
            a.Y, b.Y, f.YRel * 100, "RGB"[f.Channel], a.Lut[f.Channel], b.Lut[f.Channel], f.Move * 100);
    }

    /// <summary>
    /// The target luminance of a step. SDR follows the chosen curve under the white reference
    /// (BT.1886 with zero black is a pure 2.4 power); HDR and Dolby Vision follow a relative 2.2
    /// curve under the measured peak.
    /// </summary>
    public static double TargetLuminance(LgGreyscaleOptions options, LgGreyscaleStep step, double whiteReference)
    {
        double lw = options.TargetWhiteLuminance is > 0 ? options.TargetWhiteLuminance.Value : whiteReference;
        if (!(lw > 0)) return 0;
        if (options.IsHdr) return lw * Math.Pow(Math.Max(0, step.TargetStimulus) / 100.0, 2.2);
        double peak = LgGreyscaleLadder.SignalPeak(options);
        double signal = Math.Max(0, step.TargetStimulus / peak);
        if (peak == 100) signal = Math.Min(signal, 1);
        double lb = options.TargetBlackLuminance is > 0 ? options.TargetBlackLuminance.Value : 0;
        return NormalisedGamma(options.TargetGamma) switch
        {
            "2.2" => lw * Math.Pow(signal, 2.2),
            "srgb" => lw * (signal <= 0.04045 ? signal / 12.92 : Math.Pow((signal + 0.055) / 1.055, 2.4)),
            _ => lb > 0 ? Bt1886(signal, lw, lb) : lw * Math.Pow(signal, 2.4),
        };
    }

    /// <summary>The SDR target names the solver accepts: 2.4 is BT.1886 (equal with zero black).</summary>
    public static string NormalisedGamma(string? gamma)
    {
        var g = (gamma ?? "").Trim().ToLowerInvariant();
        return g is "2.2" or "srgb" ? g : "bt1886";
    }

    private static double Bt1886(double v, double lw, double lb)
    {
        double wr = Math.Pow(lw, 1 / 2.4), br = Math.Pow(lb, 1 / 2.4);
        double a = Math.Pow(wr - br, 2.4);
        double b = br / (wr - br);
        return a * Math.Pow(Math.Max(v + b, 0), 2.4);
    }

    /// <summary>Absolute XYZ of the target white chromaticity at a luminance.</summary>
    public static CieXyz TargetXyz(double x, double y, double luminance) =>
        y > 0 ? new CieXyz(x / y * luminance, luminance, (1 - x - y) / y * luminance) : new CieXyz(0, luminance, 0);

    /// <summary>Delta E ITP of a reading against the target white at a target luminance.</summary>
    public static double DeltaE(LgGreyscaleOptions options, CieXyz measured, double targetLuminance) =>
        ColorDifference.DeltaEItp(measured, TargetXyz(options.WhiteX, options.WhiteY, targetLuminance));

    /// <summary>Chromaticity-only Delta E ITP, for the white peak: the reference is the target white at the measured luminance.</summary>
    public static double ChromaDeltaE(LgGreyscaleOptions options, CieXyz measured) =>
        ColorDifference.DeltaEItpChromaOnly(measured, TargetXyz(options.WhiteX, options.WhiteY, measured.Y));

    /// <summary>
    /// The limits of an anchor: the target is raised 1.5x in the shadows and 2x near black (SDR
    /// below 5 and 2.5, HDR at or below 5 and 2), the skip limit is a fraction of it (0.3 SDR,
    /// 0.6 HDR), and the acceptance limit is 0.3 or the target, whichever is lower.
    /// </summary>
    public static LgDeltaELimits Limits(LgGreyscaleOptions options, double ire)
    {
        double target = options.EffectiveTargetDeltaE;
        double multiplier;
        double skipFraction;
        if (options.IsHdr)
        {
            multiplier = ire <= 2 ? 2.0 : ire <= 5 ? 1.5 : 1.0;
            skipFraction = 0.6;
        }
        else
        {
            multiplier = ire < 2.5 ? 2.0 : ire < 5 ? 1.5 : 1.0;
            skipFraction = 0.3;
        }
        double eff = target * multiplier;
        return new LgDeltaELimits(eff, eff * skipFraction, Math.Min(0.3, target));
    }

    // XYZ to linear BT.709 RGB (D65).
    private static readonly double[,] M709Inverse =
    {
        { 3.2404542, -1.5371385, -0.4985314 },
        { -0.9692660, 1.8760108, 0.0415560 },
        { 0.0556434, -0.2040259, 1.0572252 },
    };

    // XYZ to linear Display P3 RGB (D65).
    private static readonly double[,] MP3Inverse =
    {
        { 2.4934969, -0.9313836, -0.4027108 },
        { -0.8294890, 1.7626641, 0.0236247 },
        { 0.0358458, -0.0761724, 0.9568845 },
    };

    /// <summary>Linear BT.709 RGB of a reading.</summary>
    public static double[] Rgb709(CieXyz xyz) => Apply(M709Inverse, xyz);

    /// <summary>Linear Display P3 RGB of a reading.</summary>
    public static double[] RgbP3(CieXyz xyz) => Apply(MP3Inverse, xyz);

    public static double[] PeakRgb(CieXyz xyz, LgGreyscaleOptions options, bool p3)
    {
        var rgb = p3 ? RgbP3(xyz) : Rgb709(xyz);
        if (options.WhiteX == .3127 && options.WhiteY == .329) return rgb;
        // The scale is relative to D65, which the matrices turn into almost, not exactly, equal channels.
        var white = TargetXyz(options.WhiteX, options.WhiteY, 1);
        var d65 = TargetXyz(.3127, .329, 1);
        var (scale, reference) = p3 ? (RgbP3(white), RgbP3(d65)) : (Rgb709(white), Rgb709(d65));
        for (int i = 0; i < 3; i++) scale[i] /= reference[i];
        if (scale.All(v => v > 0))
            for (int i = 0; i < 3; i++) rgb[i] /= scale[i];
        return rgb;
    }

    private static double[] Apply(double[,] m, CieXyz v) =>
    [
        m[0, 0] * v.X + m[0, 1] * v.Y + m[0, 2] * v.Z,
        m[1, 0] * v.X + m[1, 1] * v.Y + m[1, 2] * v.Z,
        m[2, 0] * v.X + m[2, 1] * v.Y + m[2, 2] * v.Z,
    ];

    /// <summary>
    /// The body gain: target over measured linear RGB per channel, clamped to 0.5..2; a channel
    /// that reads at or below zero while another is measurable gets 2 so it rises into range.
    /// </summary>
    public static double[] BodyGain(LgGreyscaleOptions options, CieXyz measured, double targetLuminance, bool p3)
    {
        if (!(targetLuminance > 0) || !(measured.Y > 0)) return [1, 1, 1];
        var target = TargetXyz(options.WhiteX, options.WhiteY, targetLuminance);
        var m = p3 ? RgbP3(measured) : Rgb709(measured);
        var t = p3 ? RgbP3(target) : Rgb709(target);
        bool anyMeasurable = m.Any(v => v > 0);
        var gain = new double[3];
        for (int c = 0; c < 3; c++)
        {
            double g = 1;
            if (m[c] > 0 && double.IsFinite(t[c]))
            {
                g = Math.Clamp(t[c] / m[c], 0.5, 2.0);
                if (!double.IsFinite(g)) g = 1;
            }
            else if (t[c] > 0 && anyMeasurable)
            {
                g = 2.0;
            }
            gain[c] = g;
        }
        return gain;
    }

    /// <summary>The damped step of a raw gain: g^exponent within floor..1.25.</summary>
    public static double Damp(double gain, double floor, double exponent)
    {
        if (!(gain > 0)) gain = 1;
        return Math.Clamp(Math.Pow(gain, exponent), floor, 1.25);
    }

    /// <summary>
    /// The local gamma of the PQ curve at a stimulus, (V/L)·dL/dV, from a 256-entry table, used
    /// to seed the HDR10 response model. SDR, HLG and Dolby Vision use 2.2 (HLG 2.4).
    /// </summary>
    public static double ExpectedGamma(LgGreyscaleSignal signal, double ire)
    {
        if (signal != LgGreyscaleSignal.Hdr10) return 2.2;
        double v = Math.Clamp(ire, 0, 100) * 2.55;
        int lo = Math.Clamp((int)v, 0, 255);
        int hi = Math.Min(lo + 1, 255);
        double f = v - lo;
        return PqGamma[lo] + (PqGamma[hi] - PqGamma[lo]) * f;
    }

    private static readonly double[] PqGamma = BuildPqGamma();

    private static double[] BuildPqGamma()
    {
        const double m1 = 2610.0 / 16384, m2 = 2523.0 / 32, c1 = 3424.0 / 4096, c2 = 2413.0 / 128, c3 = 2392.0 / 128;
        double m1Inv = 1 / m1, m2Inv = 1 / m2;
        var table = new double[256];
        for (int i = 0; i < 256; i++)
        {
            double v = i / 255.0;
            double vp = Math.Pow(v, m2Inv);
            double num = Math.Max(vp - c1, 0);
            double den = c2 - c3 * vp;
            double ratio = den > 0 ? num / den : 0;
            double l = ratio > 0 ? 10000 * Math.Pow(ratio, m1Inv) : 0;
            double dl = 0;
            if (l > 0 && v > 0 && vp > 0)
            {
                double dvp = m2Inv * vp / v;
                double dratio = (dvp * den - num * (-c3 * dvp)) / (den * den);
                dl = 10000 * m1Inv * Math.Pow(ratio, m1Inv - 1) * dratio;
            }
            table[i] = l > 0 && v > 0 ? v / l * dl : 0;
        }
        return table;
    }
}
