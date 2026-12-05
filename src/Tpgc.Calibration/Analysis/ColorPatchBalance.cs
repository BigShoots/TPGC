using System;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Analysis;

/// <summary>
/// RGB balance of a colour patch: how far each display channel is from the target colour, shown
/// around 100 like the greyscale balance. Every value is measured above black and taken apart into
/// linear red, green and blue in the analysis gamut, scaled by the white span.
/// <para>
/// Chroma only (the default) first scales the target to the measured strength of its dominant
/// channel, so an intended luminance difference does not show; an undriven channel centres on
/// 100 and a driven one on the white's share of that channel. With luminance included, the
/// target keeps its absolute luminance, so a perfect patch reads 100/100/100 and a luminance miss
/// moves every driven channel.
/// </para>
/// </summary>
public static class ColorPatchBalance
{
    /// <param name="measured">The patch reading.</param>
    /// <param name="target">The patch target in absolute XYZ (its chromaticity at its target luminance).</param>
    /// <param name="white">The white reading of the series.</param>
    /// <param name="black">The black reading of the series, or zero.</param>
    /// <returns>The balance in percent, or null when the readings give no basis for one.</returns>
    public static (double R, double G, double B)? Compute(CieXyz measured, CieXyz target, CieXyz white, CieXyz black,
        RgbColorSpace space, bool includeLuminance)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (!(white.Y > 0) || !(measured.Y > 0)) return null;
        var spanY = white.Y - black.Y;
        if (!(spanY > 0)) return null;
        LinearRgb Linear(CieXyz xyz) => space.FromXyz(new CieXyz((xyz.X - black.X) / spanY, (xyz.Y - black.Y) / spanY, (xyz.Z - black.Z) / spanY));
        var m = Channels(Linear(measured));
        var w = Channels(Linear(white));
        var t = Channels(Linear(target));

        var dominant = 0;
        for (var i = 1; i < 3; i++)
            if (Math.Abs(t[i]) > Math.Abs(t[dominant])) dominant = i;
        var targetDominant = t[dominant];
        var measuredDominant = m[dominant];
        if (!(Math.Abs(targetDominant) > 1e-9) || !(Math.Abs(measuredDominant) > 1e-9)) return null;

        double[] scaledTarget, baseline;
        double componentScale;
        if (includeLuminance)
        {
            scaledTarget = t;
            baseline = [100, 100, 100];
            componentScale = Math.Max(Math.Abs(targetDominant), 1e-9);
        }
        else
        {
            var targetScale = measuredDominant / targetDominant;
            scaledTarget = [t[0] * targetScale, t[1] * targetScale, t[2] * targetScale];
            var whiteScale = Math.Max(Math.Max(Math.Abs(w[0]), Math.Abs(w[1])), Math.Max(Math.Abs(w[2]), 1e-9));
            baseline = [w[0] * 100 / whiteScale, w[1] * 100 / whiteScale, w[2] * 100 / whiteScale];
            componentScale = Math.Max(Math.Abs(measuredDominant), 1e-9);
        }
        var result = new double[3];
        for (var i = 0; i < 3; i++)
        {
            if (includeLuminance)
            {
                result[i] = baseline[i] + (m[i] - scaledTarget[i]) * 100 / componentScale;
                continue;
            }
            var active = Math.Abs(scaledTarget[i]) > Math.Abs(measuredDominant) * 1e-6;
            var centre = active ? baseline[i] : 100;
            result[i] = centre + (m[i] - scaledTarget[i]) * 100 / componentScale;
        }
        return (result[0], result[1], result[2]);
    }

    /// <summary>
    /// The xyY deviation of a reading as the WebUI's xyY bars show it, each around 100: Δx and Δy
    /// times 1000, and the luminance error in percent of the target luminance.
    /// </summary>
    public static (double? X, double? Y, double? Luminance) XyyBars(CieXyz measured, Chromaticity target, double? targetLuminance)
    {
        double? x = null, y = null, lum = null;
        if (measured.Sum > 0)
        {
            var c = measured.ToChromaticity();
            x = 100 + (c.X - target.X) * 1000;
            y = 100 + (c.Y - target.Y) * 1000;
        }
        if (targetLuminance is { } t && Math.Abs(t) > 1e-9) lum = 100 + (measured.Y - t) / t * 100;
        return (x, y, lum);
    }

    private static double[] Channels(LinearRgb rgb) => [rgb.R, rgb.G, rgb.B];
}
