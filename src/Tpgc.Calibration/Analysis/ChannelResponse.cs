using System;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Analysis;

/// <summary>
/// The response of each display channel on its own: a grey reading taken apart into linear red,
/// green and blue in the analysis gamut, each relative to the same channel of white. It drives
/// the per-channel gamma and EOTF overlays.
/// </summary>
public static class ChannelResponse
{
    /// <summary>
    /// Each channel of <paramref name="measured"/> as a fraction of the same channel of
    /// <paramref name="white"/>; null for a channel that is not positive in either.
    /// </summary>
    public static (double? R, double? G, double? B) Relative(CieXyz measured, CieXyz white, RgbColorSpace space)
    {
        ArgumentNullException.ThrowIfNull(space);
        var m = space.FromXyz(measured);
        var w = space.FromXyz(white);
        static double? Ratio(double value, double reference) => reference > 0 && value > 0 ? value / reference : null;
        return (Ratio(m.R, w.R), Ratio(m.G, w.G), Ratio(m.B, w.B));
    }

    /// <summary>
    /// The effective gamma exponent of a channel, ln(relative) / ln(stimulus); null at black, at
    /// white and wherever the channel gave no light.
    /// </summary>
    public static double? Gamma(double? relative, double stimulusPercent)
    {
        if (relative is not { } r || !(r > 0) || !(stimulusPercent > 0) || stimulusPercent >= 100) return null;
        var gamma = Math.Log(r) / Math.Log(stimulusPercent / 100);
        return double.IsFinite(gamma) ? gamma : null;
    }
}
