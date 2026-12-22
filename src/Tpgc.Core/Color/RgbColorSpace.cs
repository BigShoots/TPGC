namespace Tpgc.Core.Color;

/// <summary>
/// An RGB colour space: three primaries and a white point, with the matrices between linear RGB
/// and XYZ (Y of white = 1).
/// </summary>
public sealed class RgbColorSpace
{
    private RgbColorSpace(string key, string label, Chromaticity red, Chromaticity green, Chromaticity blue,
        Chromaticity white, Matrix3 rgbToXyz, Matrix3 xyzToRgb, bool tabulated)
    {
        Key = key;
        Label = label;
        Red = red;
        Green = green;
        Blue = blue;
        White = white;
        RgbToXyz = rgbToXyz;
        XyzToRgb = xyzToRgb;
        UsesTabulatedMatrices = tabulated;
    }

    /// <summary>Rescale the existing matrix pair, preserving the tabulated primary ratios.</summary>
    public RgbColorSpace WithWhite(Chromaticity white)
    {
        if (White == white || !white.IsValid) return this;
        var xyz = white.ToUnitXyz();
        var (r, g, b) = XyzToRgb.Transform(xyz.X, 1, xyz.Z);
        if (Math.Min(r, Math.Min(g, b)) <= 1e-6) return this;
        var scale = new Matrix3(r, 0, 0, 0, g, 0, 0, 0, b);
        var inverse = new Matrix3(1/r, 0, 0, 0, 1/g, 0, 0, 0, 1/b);
        return new RgbColorSpace(Key, Label, Red, Green, Blue, white, RgbToXyz * scale, inverse * XyzToRgb, false);
    }

    /// <summary>Short identifier, for example "bt709".</summary>
    public string Key { get; }

    /// <summary>Display name, for example "BT.709 / D65".</summary>
    public string Label { get; }

    /// <summary>Red primary.</summary>
    public Chromaticity Red { get; }

    /// <summary>Green primary.</summary>
    public Chromaticity Green { get; }

    /// <summary>Blue primary.</summary>
    public Chromaticity Blue { get; }

    /// <summary>White point.</summary>
    public Chromaticity White { get; }

    /// <summary>Linear RGB to XYZ. For the standard spaces this is the tabulated ten-digit matrix.</summary>
    public Matrix3 RgbToXyz { get; }

    /// <summary>XYZ to linear RGB. For the standard spaces this is the tabulated ten-digit matrix.</summary>
    public Matrix3 XyzToRgb { get; }

    /// <summary>True when the matrices come from the published tables instead of the primaries.</summary>
    public bool UsesTabulatedMatrices { get; }

    /// <summary>White point as XYZ with Y = 1.</summary>
    public CieXyz WhiteXyz => White.ToUnitXyz();

    /// <summary>True when the white point is D65.</summary>
    public bool IsD65 => White == Illuminants.D65;

    /// <summary>RGB to XYZ derived from the primaries and white at full double precision.</summary>
    public Matrix3 DerivedRgbToXyz =>
        DeriveRgbToXyz(Red, Green, Blue, White) ?? throw new InvalidOperationException("Degenerate primaries.");

    /// <summary>Converts linear RGB to XYZ.</summary>
    public CieXyz ToXyz(LinearRgb rgb)
    {
        var v = RgbToXyz.Transform(rgb.R, rgb.G, rgb.B);
        return new CieXyz(v.A, v.B, v.C);
    }

    /// <summary>Converts XYZ to linear RGB. Out-of-gamut colours give components outside 0..1.</summary>
    public LinearRgb FromXyz(CieXyz xyz)
    {
        var v = XyzToRgb.Transform(xyz.X, xyz.Y, xyz.Z);
        return new LinearRgb(v.A, v.B, v.C);
    }

    /// <summary>BT.709 / sRGB primaries, D65.</summary>
    public static RgbColorSpace Bt709 { get; } = new("bt709", "BT.709 / D65",
        new(0.64, 0.33), new(0.30, 0.60), new(0.15, 0.06), Illuminants.D65,
        new Matrix3(0.4124564, 0.3575761, 0.1804375, 0.2126729, 0.7151522, 0.0721750, 0.0193339, 0.1191920, 0.9503041),
        new Matrix3(3.2404548360, -1.5371388501, -0.4985315469, -0.9692663899, 1.8760109288, 0.0415560823, 0.0556434196, -0.2040258543, 1.0572251625),
        true);

    /// <summary>BT.2020 primaries, D65.</summary>
    public static RgbColorSpace Bt2020 { get; } = new("bt2020", "BT.2020 / D65",
        new(0.708, 0.292), new(0.170, 0.797), new(0.131, 0.046), Illuminants.D65,
        new Matrix3(0.6369580483, 0.1446169036, 0.1688809752, 0.2627002120, 0.6779980715, 0.0593017165, 0.0000000000, 0.0280726930, 1.0609850577),
        new Matrix3(1.7166511880, -0.3556707838, -0.2533662814, -0.6666843518, 1.6164812366, 0.0157685458, 0.0176398574, -0.0427706133, 0.9421031212),
        true);

    /// <summary>P3 primaries with D65 white (also known as Display P3 primaries).</summary>
    public static RgbColorSpace P3D65 { get; } = new("p3d65", "P3 / D65",
        new(0.680, 0.320), new(0.265, 0.690), new(0.150, 0.060), Illuminants.D65,
        new Matrix3(0.4865709486, 0.2656676932, 0.1982172852, 0.2289745641, 0.6917385218, 0.0792869141, 0.0000000000, 0.0451133819, 1.0439443689),
        new Matrix3(2.4934969119, -0.9313836179, -0.4027107845, -0.8294889696, 1.7626640603, 0.0236246858, 0.0358458302, -0.0761723893, 0.9568845240),
        true);

    /// <summary>P3 primaries with the DCI theatrical white.</summary>
    public static RgbColorSpace P3Dci { get; } = new("p3dci", "P3 / DCI",
        new(0.680, 0.320), new(0.265, 0.690), new(0.150, 0.060), Illuminants.Dci,
        new Matrix3(0.4451698156, 0.2771344092, 0.1722826698, 0.2094916779, 0.7215952542, 0.0689130679, 0.0000000000, 0.0470605601, 0.9073553944),
        new Matrix3(2.7253940305, -1.0180030062, -0.4401631952, -0.7951680258, 1.6897320548, 0.0226471906, 0.0412418914, -0.0876390192, 1.1009293786),
        true);

    /// <summary>sRGB shares the BT.709 primaries and white.</summary>
    public static RgbColorSpace Srgb => Bt709;

    /// <summary>Display P3 shares the P3-D65 primaries and white.</summary>
    public static RgbColorSpace DisplayP3 => P3D65;

    /// <summary>The four standard spaces in a fixed order.</summary>
    public static IReadOnlyList<RgbColorSpace> Standard { get; } = [Bt709, Bt2020, P3D65, P3Dci];

    /// <summary>Looks up a standard space by key (case-insensitive). Returns null when unknown.</summary>
    public static RgbColorSpace? FromKey(string? key) => (key ?? string.Empty).ToLowerInvariant() switch
    {
        "bt709" or "srgb" => Bt709,
        "bt2020" => Bt2020,
        "p3d65" or "displayp3" => P3D65,
        "p3dci" => P3Dci,
        _ => null,
    };

    /// <summary>
    /// Builds a colour space from primaries and white, with matrices derived at full precision.
    /// Throws when the primaries are degenerate.
    /// </summary>
    public static RgbColorSpace Create(string key, string label, Chromaticity red, Chromaticity green,
        Chromaticity blue, Chromaticity white)
    {
        var m = DeriveRgbToXyz(red, green, blue, white)
            ?? throw new ArgumentException("The primaries and white do not define a colour space.");
        var inverse = m.Inverse() ?? throw new ArgumentException("The primaries are collinear.");
        return new RgbColorSpace(key, label, red, green, blue, white, m, inverse, false);
    }

    /// <summary>A copy of this space whose matrices are derived from the primaries.</summary>
    public RgbColorSpace WithDerivedMatrices() => Create(Key, Label, Red, Green, Blue, White);

    /// <summary>
    /// Derives the RGB to XYZ matrix from xy primaries and white. Each chromaticity must lie in 0..1
    /// with y above zero, otherwise null is returned.
    /// </summary>
    /// <param name="red">Red primary.</param>
    /// <param name="green">Green primary.</param>
    /// <param name="blue">Blue primary.</param>
    /// <param name="white">White point.</param>
    /// <param name="unitScaleWhenSingular">
    /// When the primaries are collinear, use a scale of 1 for each primary instead of returning null.
    /// </param>
    /// <param name="directDivision">Inverse arithmetic variant; see <see cref="Matrix3.Inverse"/>.</param>
    /// <param name="tolerance">Determinant tolerance for the inverse.</param>
    public static Matrix3? DeriveRgbToXyz(Chromaticity red, Chromaticity green, Chromaticity blue,
        Chromaticity white, bool unitScaleWhenSingular = false, bool directDivision = false, double tolerance = 1e-12)
    {
        var r = Unit(red);
        var g = Unit(green);
        var b = Unit(blue);
        var w = Unit(white);
        if (r is null || g is null || b is null || w is null) return null;
        var basis = new Matrix3(
            r.Value.X, g.Value.X, b.Value.X,
            1, 1, 1,
            r.Value.Z, g.Value.Z, b.Value.Z);
        var inverse = basis.Inverse(tolerance, directDivision);
        (double A, double B, double C) s;
        if (inverse is { } inv) s = inv.Transform(w.Value.X, w.Value.Y, w.Value.Z);
        else if (unitScaleWhenSingular) s = (1, 1, 1);
        else return null;
        return new Matrix3(
            basis.M00 * s.A, basis.M01 * s.B, basis.M02 * s.C,
            s.A, s.B, s.C,
            basis.M20 * s.A, basis.M21 * s.B, basis.M22 * s.C);
    }

    private static CieXyz? Unit(Chromaticity c)
    {
        if (!double.IsFinite(c.X) || !double.IsFinite(c.Y)) return null;
        if (c.X < 0 || c.X > 1 || c.Y <= 0 || c.Y > 1) return null;
        return c.ToUnitXyz();
    }

    /// <inheritdoc />
    public override string ToString() => Label;
}
