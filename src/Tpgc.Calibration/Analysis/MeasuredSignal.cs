using System;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Analysis;

/// <summary>
/// The measured RGB response as code values: a reading taken apart into linear red, green and
/// blue in the analysis gamut, each channel run back through the target curve and put on the same
/// code scale as the patch's own codes, so the two triplets can be compared side by side.
/// </summary>
public static class MeasuredSignal
{
    /// <summary>The signal 0..1 that gives this luminance on an increasing curve, found by halving.</summary>
    public static double Invert(Func<double, double> curve, double nits)
    {
        ArgumentNullException.ThrowIfNull(curve);
        if (!double.IsFinite(nits) || nits <= curve(0)) return 0;
        if (nits >= curve(1)) return 1;
        double lo = 0, hi = 1;
        for (var i = 0; i < 40; i++)
        {
            var mid = (lo + hi) / 2;
            if (curve(mid) < nits) lo = mid;
            else hi = mid;
        }
        return (lo + hi) / 2;
    }

    /// <summary>
    /// The code values the reading corresponds to, in the bit depth and range of the patch.
    /// PQ channels are encoded with PQ directly; HLG is inverted on the whole triplet in the
    /// BT.2020 container, because its system gamma depends on all three channels.
    /// </summary>
    /// <param name="curve">The target luminance in cd/m² for a signal 0..1 (SDR curves).</param>
    public static (int R, int G, int B)? Codes(CieXyz measured, RgbColorSpace space, SignalMode mode, Func<double, double> curve,
        double whiteNits, double blackNits, PatchRequest patch)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(patch);
        if (!(measured.Y >= 0) || measured.X + measured.Y + measured.Z <= 0) return null;
        double r, g, b;
        switch (mode)
        {
            case SignalMode.Hdr10:
            {
                var linear = space.FromXyz(measured);
                r = TransferFunctions.PqEncode(Math.Max(0, linear.R));
                g = TransferFunctions.PqEncode(Math.Max(0, linear.G));
                b = TransferFunctions.PqEncode(Math.Max(0, linear.B));
                break;
            }
            case SignalMode.Hlg:
            {
                var container = RgbColorSpace.Bt2020.FromXyz(measured);
                var signal = TransferFunctions.HlgRgbInverseEotf(container, blackNits, whiteNits);
                (r, g, b) = (signal.R, signal.G, signal.B);
                break;
            }
            default:
            {
                ArgumentNullException.ThrowIfNull(curve);
                var linear = space.FromXyz(measured);
                r = Invert(curve, Math.Max(0, linear.R));
                g = Invert(curve, Math.Max(0, linear.G));
                b = Invert(curve, Math.Max(0, linear.B));
                break;
            }
        }
        var max = patch.InputMax > 0 ? patch.InputMax : 255;
        double low = 0, span = max;
        if (patch.Range == SignalRange.Limited)
        {
            var factor = (max + 1) / 256.0;
            low = 16 * factor;
            span = 219 * factor;
        }
        int Code(double v) => (int)Math.Round(low + span * Math.Clamp(double.IsFinite(v) ? v : 0, 0, 1));
        return (Code(r), Code(g), Code(b));
    }
}
