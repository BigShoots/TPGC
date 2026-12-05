namespace Tpgc.Core.Color;

/// <summary>Whether a balance figure includes luminance error.</summary>
public enum BalanceReference
{
    /// <summary>Chromaticity only: the target is rescaled to the measured luminance.</summary>
    ChromaOnly,

    /// <summary>Against the target curve: luminance error moves all three channels together.</summary>
    TargetCurve,
}

/// <summary>How the greyscale RGB balance is shown.</summary>
public enum RgbBalanceFormula
{
    /// <summary>Unweighted L* difference per channel (the default).</summary>
    Absolute,

    /// <summary>L* difference with the shadow gain: up to 20 times near black, 1 at 100 %.</summary>
    Perceptual,

    /// <summary>Linear RGB of a unit-luminance colour with the measured chromaticity, against the target white.</summary>
    Chromaticity,
}

/// <summary>
/// Per-channel balance figures. 100 means on target. <see cref="HasChroma"/> is false when the
/// reading carries no usable chromaticity, in which case the channels are 100 or NaN placeholders.
/// </summary>
/// <param name="R">Red figure.</param>
/// <param name="G">Green figure.</param>
/// <param name="B">Blue figure.</param>
/// <param name="Gain">Shadow gain that was applied to the deviations (1 when none).</param>
/// <param name="HasChroma">False when no balance could be computed.</param>
public readonly record struct RgbBalanceResult(double R, double G, double B, double Gain, bool HasChroma)
{
    /// <summary>The neutral placeholder for a reading with no light or no white reference.</summary>
    public static RgbBalanceResult NoChroma { get; } = new(100, 100, 100, 1, false);

    /// <summary>The placeholder for a colour patch with no usable components.</summary>
    public static RgbBalanceResult Undefined { get; } = new(double.NaN, double.NaN, double.NaN, 1, false);
}

/// <summary>RGB balance: how far each channel of a measurement sits from its target.</summary>
public static class RgbBalance
{
    /// <summary>
    /// Shadow emphasis for the perceptual view: 1 + 19 * (1 - ire/100)^4, with ire limited to 0..100.
    /// It is 20 at black and exactly 1 at 100 %. A non-finite ire gives 1.
    /// </summary>
    public static double ShadowGain(double irePercent)
    {
        if (!double.IsFinite(irePercent)) return 1;
        double n = Math.Max(0, Math.Min(100, irePercent)) / 100;
        return 1 + 19 * Math.Pow(1 - n, 4);
    }

    /// <summary>
    /// Greyscale balance as signed L* differences per channel, offset to 100.
    /// </summary>
    /// <remarks>
    /// The measurement is divided by the measured white luminance and converted to linear RGB in the
    /// analysis gamut. The target is the white point at the target luminance, divided by
    /// <paramref name="targetPeakNits"/> (chroma-only) or by the measured white (target-curve mode).
    /// In chroma-only mode the target is rescaled to the measured luminance. Each channel reports
    /// (L*(measured) - L*(target)) * gain + 100.
    /// </remarks>
    /// <param name="measured">Measured XYZ of the patch.</param>
    /// <param name="measuredWhite">Measured XYZ of 100 % white.</param>
    /// <param name="targetLuminance">Target luminance of the patch in cd/m2; null scales the white point to the measured luminance.</param>
    /// <param name="targetPeakNits">Target white luminance in cd/m2.</param>
    /// <param name="reference">Chroma-only or against the target curve.</param>
    /// <param name="gamut">Analysis gamut.</param>
    /// <param name="whitePoint">Target white chromaticity; defaults to the gamut white.</param>
    /// <param name="shadowGain">Gain on the deviations, from <see cref="ShadowGain"/>; 1 for the unweighted view.</param>
    public static RgbBalanceResult Lstar(CieXyz measured, CieXyz measuredWhite, double? targetLuminance,
        double targetPeakNits, BalanceReference reference, RgbColorSpace gamut, Chromaticity? whitePoint = null,
        double shadowGain = 1)
    {
        ArgumentNullException.ThrowIfNull(gamut);
        if (!(measuredWhite.Y > 0) || !(measured.Y > 0)) return RgbBalanceResult.NoChroma;
        var wp = (whitePoint ?? gamut.White).ToUnitXyzOrD65();
        double mx = measured.X / measuredWhite.Y, my = measured.Y / measuredWhite.Y, mz = measured.Z / measuredWhite.Y;
        double tx, ty, tz;
        if (targetLuminance is { } tgt)
        {
            double norm = reference == BalanceReference.TargetCurve ? measuredWhite.Y : targetPeakNits;
            double tyn = norm > 0 ? tgt / norm : 0;
            if (reference == BalanceReference.TargetCurve)
            {
                tx = wp.X * tyn; ty = tyn; tz = wp.Z * tyn;
            }
            else
            {
                double ratio = tyn > 0 ? Math.Max(0, my) / tyn : 1;
                tx = wp.X * tyn * ratio; ty = my; tz = wp.Z * tyn * ratio;
            }
        }
        else
        {
            tx = wp.X * my; ty = my; tz = wp.Z * my;
        }
        var m = gamut.FromXyz(new CieXyz(mx, my, mz));
        var t = gamut.FromXyz(new CieXyz(tx, ty, tz));
        return new RgbBalanceResult(
            (Lightness.FromRatio(m.R) - Lightness.FromRatio(t.R)) * shadowGain + 100,
            (Lightness.FromRatio(m.G) - Lightness.FromRatio(t.G)) * shadowGain + 100,
            (Lightness.FromRatio(m.B) - Lightness.FromRatio(t.B)) * shadowGain + 100,
            shadowGain, true);
    }

    /// <summary>
    /// Greyscale balance as linear RGB percentages of a unit-luminance colour with the measured
    /// chromaticity. In target-curve mode the result is scaled by measured / target luminance.
    /// </summary>
    /// <param name="measured">Measured XYZ of the patch.</param>
    /// <param name="measuredWhite">Measured XYZ of 100 % white.</param>
    /// <param name="targetLuminance">Target luminance in cd/m2; used in target-curve mode only.</param>
    /// <param name="reference">Chroma-only or against the target curve.</param>
    /// <param name="gamut">Analysis gamut.</param>
    public static RgbBalanceResult UnitLuminance(CieXyz measured, CieXyz measuredWhite, double? targetLuminance,
        BalanceReference reference, RgbColorSpace gamut)
    {
        ArgumentNullException.ThrowIfNull(gamut);
        if (!(measuredWhite.Y > 0) || !(measured.Y > 0)) return RgbBalanceResult.NoChroma;
        double s = measured.X + measured.Y + measured.Z;
        if (!(s > 0)) return RgbBalanceResult.NoChroma;
        double x = measured.X / s, y = measured.Y / s;
        if (!(y > 0)) return RgbBalanceResult.NoChroma;
        double fact = 1;
        if (reference == BalanceReference.TargetCurve && targetLuminance is { } tgt)
            fact = tgt > 0 && measured.Y >= 0 ? measured.Y / tgt : 1;
        var rgb = gamut.FromXyz(new CieXyz(x / y * fact, fact, (1 - x - y) / y * fact));
        return new RgbBalanceResult(rgb.R * 100, rgb.G * 100, rgb.B * 100, 1, true);
    }

    /// <summary>
    /// Balance of a coloured patch: measured against target linear RGB, component by component, after
    /// removing the measured black and scaling to the white-minus-black luminance span.
    /// </summary>
    /// <remarks>
    /// With luminance included, each channel is 100 + (measured - target) * 100 / |dominant target
    /// channel|. Without it, the target is first rescaled so its dominant channel matches the
    /// measurement, driven channels are centred on the measured white balance and idle channels on 100.
    /// </remarks>
    /// <param name="measured">Measured XYZ of the patch.</param>
    /// <param name="target">Target XYZ of the patch, same units.</param>
    /// <param name="measuredWhite">Measured XYZ of white.</param>
    /// <param name="measuredBlack">Measured XYZ of black, or null for none.</param>
    /// <param name="gamut">Analysis gamut.</param>
    /// <param name="includeLuminance">True to keep luminance error in the figures.</param>
    public static RgbBalanceResult ColorPatch(CieXyz measured, CieXyz target, CieXyz measuredWhite,
        CieXyz? measuredBlack, RgbColorSpace gamut, bool includeLuminance)
    {
        ArgumentNullException.ThrowIfNull(gamut);
        if (!(measuredWhite.Y > 0) || !(measured.Y > 0)) return RgbBalanceResult.Undefined;
        var black = measuredBlack ?? default;
        double span = measuredWhite.Y - black.Y;
        if (!(span > 0)) return RgbBalanceResult.Undefined;
        double[] Rgb(CieXyz v)
        {
            var d = v - black;
            var c = gamut.FromXyz(new CieXyz(d.X / span, d.Y / span, d.Z / span));
            return [c.R, c.G, c.B];
        }
        double[] m = Rgb(measured), w = Rgb(measuredWhite), t = Rgb(target);
        int dominant = 0;
        for (int i = 1; i < 3; i++)
        {
            if (Math.Abs(t[i]) > Math.Abs(t[dominant])) dominant = i;
        }
        double targetDominant = t[dominant], measuredDominant = m[dominant];
        if (!(Math.Abs(targetDominant) > 1e-9) || !(Math.Abs(measuredDominant) > 1e-9)) return RgbBalanceResult.Undefined;
        var o = new double[3];
        if (includeLuminance)
        {
            double scale = Math.Max(Math.Abs(targetDominant), 1e-9);
            for (int i = 0; i < 3; i++) o[i] = 100 + (m[i] - t[i]) * 100 / scale;
        }
        else
        {
            double targetScale = measuredDominant / targetDominant;
            double whiteScale = Math.Max(Math.Max(Math.Abs(w[0]), Math.Abs(w[1])), Math.Max(Math.Abs(w[2]), 1e-9));
            double scale = Math.Max(Math.Abs(measuredDominant), 1e-9);
            for (int i = 0; i < 3; i++)
            {
                double scaled = t[i] * targetScale;
                bool active = Math.Abs(scaled) > Math.Abs(measuredDominant) * 1e-6;
                double center = active ? w[i] * 100 / whiteScale : 100;
                o[i] = center + (m[i] - scaled) * 100 / scale;
            }
        }
        return new RgbBalanceResult(o[0], o[1], o[2], 1, true);
    }
}
