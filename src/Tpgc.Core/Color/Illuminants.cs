namespace Tpgc.Core.Color;

/// <summary>Standard white points as xy chromaticities.</summary>
public static class Illuminants
{
    /// <summary>D65 (0.3127, 0.3290), the white of BT.709, BT.2020 and P3-D65.</summary>
    public static Chromaticity D65 { get; } = new(0.3127, 0.3290);

    /// <summary>D50 (0.3457, 0.3585).</summary>
    public static Chromaticity D50 { get; } = new(0.3457, 0.3585);

    /// <summary>DCI theatrical white (0.3140, 0.3510).</summary>
    public static Chromaticity Dci { get; } = new(0.3140, 0.3510);

    /// <summary>Rounded D65 XYZ (0.9505, 1, 1.0890) used when a white chromaticity is unusable.</summary>
    public static CieXyz D65FallbackXyz { get; } = new(0.9505, 1.0, 1.0890);

    /// <summary>ICC profile connection space D50 white (0.9642, 1, 0.8249).</summary>
    public static CieXyz IccD50Xyz { get; } = new(0.9642, 1.0, 0.8249);

    /// <summary>D65 XYZ at Y = 1 computed from its chromaticity.</summary>
    public static CieXyz D65Xyz => D65.ToUnitXyz();
}

/// <summary>Bradford chromatic adaptation.</summary>
public static class ChromaticAdaptation
{
    /// <summary>The Bradford cone response matrix.</summary>
    public static Matrix3 Bradford { get; } = new(
        0.8951, 0.2664, -0.1614,
        -0.7502, 1.7135, 0.0367,
        0.0389, -0.0685, 1.0296);

    /// <summary>The inverse Bradford matrix at the seven-digit precision the measurement path uses.</summary>
    public static Matrix3 BradfordInverse { get; } = new(
        0.9869929, -0.1470543, 0.1599627,
        0.4323053, 0.5183603, 0.0492912,
        -0.0085287, 0.0400428, 0.9684867);

    /// <summary>
    /// Adapts XYZ from one white chromaticity to another. The input is returned unchanged when
    /// either white has a non-positive coordinate or the two whites agree to within 1e-7.
    /// </summary>
    public static CieXyz Adapt(CieXyz xyz, Chromaticity from, Chromaticity to)
    {
        if (!(from.X > 0 && from.Y > 0 && to.X > 0 && to.Y > 0)) return xyz;
        if (Math.Abs(from.X - to.X) < 1e-7 && Math.Abs(from.Y - to.Y) < 1e-7) return xyz;
        var ws = from.ToUnitXyz();
        var wd = to.ToUnitXyz();
        var cs = Bradford.Transform(ws.X, ws.Y, ws.Z);
        var cd = Bradford.Transform(wd.X, wd.Y, wd.Z);
        var c = Bradford.Transform(xyz.X, xyz.Y, xyz.Z);
        double a = c.A * (cs.A != 0 ? cd.A / cs.A : 1);
        double b = c.B * (cs.B != 0 ? cd.B / cs.B : 1);
        double g = c.C * (cs.C != 0 ? cd.C / cs.C : 1);
        var o = BradfordInverse.Transform(a, b, g);
        return new CieXyz(o.A, o.B, o.C);
    }

    /// <summary>
    /// The 3x3 matrix that adapts XYZ from <paramref name="sourceWhite"/> to
    /// <paramref name="destinationWhite"/>. Returns null when a source cone response is at or below
    /// <paramref name="coneTolerance"/> in magnitude.
    /// </summary>
    public static Matrix3? AdaptationMatrix(CieXyz sourceWhite, CieXyz destinationWhite, double coneTolerance = 1e-12)
    {
        var cs = Bradford.Transform(sourceWhite.X, sourceWhite.Y, sourceWhite.Z);
        var cd = Bradford.Transform(destinationWhite.X, destinationWhite.Y, destinationWhite.Z);
        if (Math.Min(Math.Abs(cs.A), Math.Min(Math.Abs(cs.B), Math.Abs(cs.C))) <= coneTolerance) return null;
        var scale = new Matrix3(cd.A / cs.A, 0, 0, 0, cd.B / cs.B, 0, 0, 0, cd.C / cs.C);
        return BradfordInverse * (scale * Bradford);
    }
}
