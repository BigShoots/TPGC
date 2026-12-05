using System;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Analysis;

/// <summary>
/// HDR diffuse white: the reference white PQ chart targets are scaled to. Auto is the luminance of
/// the 50 % PQ patch at the bit depth and range it is sent in (about 92.25 cd/m² for 10-bit
/// limited, about 94.38 for 8-bit limited); a set value scales every PQ target by its ratio to that.
/// </summary>
public static class HdrDiffuseWhite
{
    /// <summary>The value used when the native one cannot be worked out.</summary>
    public const double Default = 92.2457;

    public const double Minimum = 1;
    public const double Maximum = 200;

    /// <summary>The luminance of the midpoint code at this depth and range.</summary>
    public static double Native(int bitDepth, bool limited)
    {
        int min, max;
        if (bitDepth >= 12)
        {
            (min, max) = (256, 3760);
        }
        else if (limited)
        {
            (min, max) = bitDepth == 8 ? (16, 235) : (64, 940);
        }
        else
        {
            (min, max) = (0, bitDepth == 8 ? 255 : 1023);
        }
        var span = max - min;
        var signal = span > 0 ? (Math.Round(min + span * 0.5, MidpointRounding.AwayFromZero) - min) / span : 0.5;
        if (!(signal is > 0 and < 1)) signal = 0.5;
        var nits = TransferFunctions.PqDecode(signal);
        return double.IsFinite(nits) && nits is >= 70 and <= 130 ? nits : Default;
    }

    /// <summary>The gain on PQ targets: 1 in Auto, otherwise the set value over the native one.</summary>
    public static double Scale(bool auto, double? value, int bitDepth, bool limited)
    {
        if (auto || value is not { } v || !(v > 0)) return 1;
        var native = Native(bitDepth, limited);
        return Math.Clamp(v, Minimum, Maximum) / native;
    }
}
