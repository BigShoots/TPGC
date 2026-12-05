namespace Tpgc.Core.Color;

/// <summary>A MacLeod-Boynton chromaticity: relative L/(L+M), S/(L+M) and the L+M luminance.</summary>
/// <param name="L">L/(L+M) in relative cone trolands (equal-energy white at 0.66).</param>
/// <param name="S">S/(L+M) with equal-energy white at 1.</param>
/// <param name="Luminance">L+M for the XYZ given (scales with Y).</param>
public readonly record struct MbChromaticity(double L, double S, double Luminance);

/// <summary>
/// MacLeod-Boynton and cone-opponent chromaticity from CIE 170-2 cone fundamentals. XYZ given to
/// these functions is CIE 170-2 XYZ (XF, YF, ZF). CIE 1931 XYZ, such as gamut corners and patch
/// targets, has no source spectrum, so it is used as a reference projection.
/// </summary>
public static partial class ConeChromaticity
{
    // CIE 170-2 XYZ to LMS cone fundamentals.
    private static readonly Matrix3 ToLms2 = new(
        0.210575136, 0.855102038, -0.039698405,
        -0.417074188, 1.177257920, 0.078628107,
        -0.000000183, 0.000000172, 0.516833478);

    private static readonly Matrix3 ToLms10 = new(
        0.217010354, 0.835733794, -0.043510601,
        -0.429979672, 1.203889660, 0.086210852,
        -0.000000018, 0.000000018, 0.465792324);

    private static readonly Matrix3 FromLms2 = new(
        1.947354386, -1.414462149, 0.364766123,
        0.689900827, 0.348321629, 0.000000178,
        0.000000460, -0.000000617, 1.934859310);

    private static readonly Matrix3 FromLms10 = new(
        1.939864394, -1.346643543, 0.430449242,
        0.692839451, 0.349675448, 0.000000091,
        0.000000048, -0.000000066, 2.146879535);

    // Native factors use the spectral-maximum S normalisation; display factors put the
    // equal-energy S/(L+M) at 1 (relative cone trolands).
    private static readonly double[] NativeFactors2 = [0.68990078, 0.34832169, 0.03715959];
    private static readonly double[] NativeFactors10 = [0.69283938, 0.34967553, 0.05546866];
    private static readonly double[] Factors2 = [0.68990078, 0.34832169, 1.934859310];
    private static readonly double[] Factors10 = [0.69283938, 0.34967553, 2.146879535];

    // Raw L/(L+M) of the equal-energy spectrum; the relative scale maps it to 0.66.
    private const double EesRawL2 = 0.7078236164536152;
    private const double EesRawL10 = 0.6992367760459623;

    /// <summary>Threshold scaling of the cone-opponent axes, in native MB units.</summary>
    public const double OpponentLScale = 2754, OpponentSScale = 4099;

    /// <summary>D65 in display MacLeod-Boynton coordinates.</summary>
    public static MbChromaticity D65(bool tenDegree) =>
        tenDegree ? new(0.6492472717, 1.0717425460, 1) : new(0.6495102165, 1.0757493978, 1);

    private static double[] Factors(bool ten) => ten ? Factors10 : Factors2;

    private static double Ratio(bool ten)
    {
        var e = ten ? EesRawL10 : EesRawL2;
        return e * 0.34 / (0.66 * (1 - e));
    }

    /// <summary>Raw L/(L+M) to the relative cone-troland scale (equal energy at 0.66).</summary>
    public static double RelativeL(double raw, bool tenDegree)
    {
        var x = Math.Clamp(raw, 0, 1);
        return x / (x + Ratio(tenDegree) * (1 - x));
    }

    /// <summary>Inverse of <see cref="RelativeL"/>.</summary>
    public static double RawL(double relative, bool tenDegree)
    {
        var x = Math.Clamp(relative, 0, 1);
        var r = Ratio(tenDegree);
        var den = 1 - x + r * x;
        return Math.Abs(den) > 1e-12 ? r * x / den : x;
    }

    /// <summary>MacLeod-Boynton chromaticity of an XYZ, or null when L+M is not positive.</summary>
    public static MbChromaticity? FromXyz(CieXyz xyz, bool tenDegree = false)
    {
        var (lc, mc, sc) = (tenDegree ? ToLms10 : ToLms2).Transform(xyz.X, xyz.Y, xyz.Z);
        var f = Factors(tenDegree);
        double l = f[0] * lc, m = f[1] * mc, s = f[2] * sc, lm = l + m;
        if (!(lm > 0)) return null;
        return new MbChromaticity(RelativeL(l / lm, tenDegree), s / lm, lm);
    }

    /// <summary>
    /// Native MacLeod-Boynton coordinates: raw L/(L+M) and S/(L+M) with the spectral-maximum S
    /// normalisation, in which the 2754/4099 threshold scaling is defined. Null when L+M is not positive.
    /// </summary>
    public static (double L, double S)? Native(CieXyz xyz, bool tenDegree = false)
    {
        var (lc, mc, sc) = (tenDegree ? ToLms10 : ToLms2).Transform(xyz.X, xyz.Y, xyz.Z);
        var f = tenDegree ? NativeFactors10 : NativeFactors2;
        double l = f[0] * lc, m = f[1] * mc, s = f[2] * sc, lm = l + m;
        return lm > 0 ? (l / lm, s / lm) : null;
    }

    /// <summary>MacLeod-Boynton chromaticity of a CIE xy chromaticity (unit luminance).</summary>
    public static MbChromaticity? FromXy(double x, double y, bool tenDegree = false) =>
        y > 0 ? FromXyz(new CieXyz(x / y, 1, (1 - x - y) / y), tenDegree) : null;

    /// <summary>XYZ of a display MacLeod-Boynton chromaticity with L+M = 1.</summary>
    public static CieXyz ToXyz(double l, double s, bool tenDegree = false)
    {
        var f = Factors(tenDegree);
        var raw = RawL(l, tenDegree);
        var (x, y, z) = (tenDegree ? FromLms10 : FromLms2).Transform(raw / f[0], (1 - raw) / f[1], s / f[2]);
        return new CieXyz(x, y, z);
    }

    /// <summary>The xy chromaticity of a display MacLeod-Boynton chromaticity.</summary>
    public static (double X, double Y) ToXy(double l, double s, bool tenDegree = false)
    {
        var xyz = ToXyz(l, s, tenDegree);
        var sum = xyz.X + xyz.Y + xyz.Z;
        return sum > 0 ? (xyz.X / sum, xyz.Y / sum) : (0, 0);
    }

    private static double NativeSScale(bool ten) =>
        ten ? NativeFactors10[2] / Factors10[2] : NativeFactors2[2] / Factors2[2];

    /// <summary>Threshold-scaled, white-centred cone-opponent coordinates (L−M, S−(L+M)) of an MB chromaticity.</summary>
    public static (double X, double Y) ToOpponent(double l, double s, bool tenDegree = false)
    {
        var white = D65(tenDegree);
        return ((RawL(l, tenDegree) - RawL(white.L, tenDegree)) * OpponentLScale,
            (s - white.S) * NativeSScale(tenDegree) * OpponentSScale);
    }

    /// <summary>Inverse of <see cref="ToOpponent"/>.</summary>
    public static (double L, double S) FromOpponent(double x, double y, bool tenDegree = false)
    {
        var white = D65(tenDegree);
        return (RelativeL(RawL(white.L, tenDegree) + x / OpponentLScale, tenDegree),
            white.S + y / (OpponentSScale * NativeSScale(tenDegree)));
    }

    /// <summary>
    /// The spectrum locus in display MacLeod-Boynton coordinates, closed by the purple line. The
    /// 390–400 nm hook where the purple line meets the spectral arc is rounded for display.
    /// </summary>
    public static IReadOnlyList<(double L, double S)> DisplayLocus(bool tenDegree = false)
    {
        var source = tenDegree ? NativeLocus10 : NativeLocus2;
        var scale = Factors(tenDegree)[2] / (tenDegree ? NativeFactors10[2] : NativeFactors2[2]);
        var locus = source.Select(p => (L: RelativeL(p.L, tenDegree), S: p.S * scale)).ToList();
        var violet = locus[0];
        var join = locus[3];
        var red = locus[^1];
        var purple = (L: violet.L + (red.L - violet.L) * 0.06, S: violet.S + (red.S - violet.S) * 0.06);
        var result = locus.Skip(3).ToList();
        result.Add(purple);
        for (var i = 1; i <= 5; i++)
        {
            double t = i / 5.0, u = 1 - t;
            result.Add((u * u * purple.L + 2 * u * t * violet.L + t * t * join.L,
                u * u * purple.S + 2 * u * t * violet.S + t * t * join.S));
        }
        return result;
    }

    /// <summary>The spectrum locus in cone-opponent coordinates.</summary>
    public static IReadOnlyList<(double X, double Y)> OpponentLocus(bool tenDegree = false) =>
        DisplayLocus(tenDegree).Select(p => ToOpponent(p.L, p.S, tenDegree)).ToList();
}
