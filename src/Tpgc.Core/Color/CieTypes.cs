namespace Tpgc.Core.Color;

/// <summary>How XYZ/white ratios below zero are treated when converting to CIELAB.</summary>
public enum LabRatioPolicy
{
    /// <summary>Negative ratios pass through the linear segment unchanged.</summary>
    SignedLinear,

    /// <summary>Ratios below 1e-9 are raised to 1e-9 first.</summary>
    RatioFloor1eMinus9,
}

/// <summary>A CIE 1931 xy chromaticity.</summary>
public readonly record struct Chromaticity(double X, double Y)
{
    /// <summary>True when x and y are positive and x + y is below 1.</summary>
    public bool IsValid => X > 0 && Y > 0 && X + Y < 1;

    /// <summary>XYZ with Y = 1: (x/y, 1, (1-x-y)/y). No validity check is made.</summary>
    public CieXyz ToUnitXyz() => new(X / Y, 1, (1 - X - Y) / Y);

    /// <summary>
    /// XYZ with Y = 1, or the rounded D65 white (0.9505, 1, 1.0890) when the chromaticity is not valid.
    /// </summary>
    public CieXyz ToUnitXyzOrD65() => IsValid ? ToUnitXyz() : Illuminants.D65FallbackXyz;

    /// <summary>XYZ at the given luminance.</summary>
    public CieXyz ToXyz(double luminance) => new(luminance * X / Y, luminance, luminance * (1 - X - Y) / Y);

    /// <summary>The CIE 1976 u'v' coordinates of this chromaticity.</summary>
    public CieUv ToUv()
    {
        double d = -2 * X + 12 * Y + 3;
        return d == 0 ? default : new CieUv(4 * X / d, 9 * Y / d);
    }
}

/// <summary>CIE 1931 tristimulus values, in cd/m2 or relative to white as the caller chooses.</summary>
public readonly record struct CieXyz(double X, double Y, double Z)
{
    /// <summary>Sum X + Y + Z.</summary>
    public double Sum => X + Y + Z;

    /// <summary>The xy chromaticity, or (0, 0) when the sum is not positive.</summary>
    public Chromaticity ToChromaticity()
    {
        double s = X + Y + Z;
        return s > 0 ? new Chromaticity(X / s, Y / s) : default;
    }

    /// <summary>The xyY form; chromaticity is (0, 0) when the sum is not positive.</summary>
    public CieXyY ToXyY()
    {
        var c = ToChromaticity();
        return new CieXyY(c.X, c.Y, Y);
    }

    /// <summary>The CIE 1976 u'v' chromaticity, or (0, 0) when X + 15Y + 3Z is not positive.</summary>
    public CieUv ToUv()
    {
        double d = X + 15 * Y + 3 * Z;
        return d > 0 ? new CieUv(4 * X / d, 9 * Y / d) : default;
    }

    /// <summary>
    /// Converts to CIELAB relative to <paramref name="white"/>, using epsilon = 216/24389 and
    /// kappa = 24389/27. Throws when a white component is zero or not finite.
    /// </summary>
    public CieLab ToLab(CieXyz white, LabRatioPolicy policy = LabRatioPolicy.SignedLinear)
    {
        if (!double.IsFinite(white.X) || !double.IsFinite(white.Y) || !double.IsFinite(white.Z)
            || white.X == 0 || white.Y == 0 || white.Z == 0)
            throw new ArgumentException("The white point must be finite and non-zero.", nameof(white));
        double fx = LabF(X / white.X, policy), fy = LabF(Y / white.Y, policy), fz = LabF(Z / white.Z, policy);
        return new CieLab(116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));
    }

    /// <summary>Scales all three components.</summary>
    public CieXyz Scale(double factor) => new(X * factor, Y * factor, Z * factor);

    /// <summary>Component-wise sum.</summary>
    public static CieXyz operator +(CieXyz a, CieXyz b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    /// <summary>Component-wise difference.</summary>
    public static CieXyz operator -(CieXyz a, CieXyz b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    private static double LabF(double ratio, LabRatioPolicy policy)
    {
        const double Epsilon = 216.0 / 24389.0;
        const double Kappa = 24389.0 / 27.0;
        if (policy == LabRatioPolicy.RatioFloor1eMinus9 && ratio < 1e-9) ratio = 1e-9;
        return ratio > Epsilon ? Math.Cbrt(ratio) : (Kappa * ratio + 16) / 116;
    }
}

/// <summary>CIE xyY: chromaticity plus luminance.</summary>
public readonly record struct CieXyY(double X, double Y, double Luminance)
{
    /// <summary>The chromaticity part.</summary>
    public Chromaticity Chromaticity => new(X, Y);

    /// <summary>Converts to XYZ; returns black when y is not positive.</summary>
    public CieXyz ToXyz() => Y > 0
        ? new CieXyz(Luminance * X / Y, Luminance, Luminance * (1 - X - Y) / Y)
        : default;
}

/// <summary>CIE 1976 L*a*b*.</summary>
public readonly record struct CieLab(double L, double A, double B)
{
    /// <summary>Chroma C*ab.</summary>
    public double Chroma => Math.Sqrt(A * A + B * B);

    /// <summary>Cylindrical form with hue in degrees, 0 to 360.</summary>
    public CieLch ToLch()
    {
        double h = Math.Atan2(B, A) * 180 / Math.PI;
        if (h < 0) h += 360;
        return new CieLch(L, Chroma, h);
    }

    /// <summary>Converts back to XYZ relative to <paramref name="white"/>.</summary>
    public CieXyz ToXyz(CieXyz white)
    {
        const double Epsilon = 216.0 / 24389.0;
        const double Kappa = 24389.0 / 27.0;
        double fy = (L + 16) / 116, fx = fy + A / 500, fz = fy - B / 200;
        static double Inv(double f) => f * f * f > Epsilon ? f * f * f : (116 * f - 16) / Kappa;
        return new CieXyz(Inv(fx) * white.X, Inv(fy) * white.Y, Inv(fz) * white.Z);
    }
}

/// <summary>CIE L*C*h: lightness, chroma and hue angle in degrees.</summary>
public readonly record struct CieLch(double L, double C, double H)
{
    /// <summary>Converts back to L*a*b*.</summary>
    public CieLab ToLab()
    {
        double r = H * Math.PI / 180;
        return new CieLab(L, C * Math.Cos(r), C * Math.Sin(r));
    }
}

/// <summary>CIE 1976 u'v' chromaticity.</summary>
public readonly record struct CieUv(double U, double V)
{
    /// <summary>Converts to xy.</summary>
    public Chromaticity ToChromaticity()
    {
        double d = 6 * U - 16 * V + 12;
        return d == 0 ? default : new Chromaticity(9 * U / d, 4 * V / d);
    }
}

/// <summary>Linear-light RGB in some RGB colour space.</summary>
public readonly record struct LinearRgb(double R, double G, double B);

/// <summary>ICtCp components (BT.2100), computed from absolute XYZ in cd/m2.</summary>
public readonly record struct ICtCp(double I, double T, double P);

/// <summary>Lightness helpers.</summary>
public static class Lightness
{
    /// <summary>
    /// CIE L* of a luminance ratio Y/Yn. Negative ratios return the negated L* of their magnitude.
    /// Uses the rounded constants 0.008856451679 and 903.2963.
    /// </summary>
    public static double FromRatio(double ratio)
    {
        double a = Math.Abs(ratio);
        double f = a > 0.008856451679 ? Math.Pow(a, 1.0 / 3.0) : (903.2963 * a + 16) / 116;
        double l = 116 * f - 16;
        return ratio >= 0 ? l : -l;
    }

    /// <summary>
    /// CIE L* of Y against white Yn with the short constants 0.008856 and 903.3. Returns 0 when Yn is
    /// not positive.
    /// </summary>
    public static double FromLuminanceShort(double y, double yn)
    {
        if (yn <= 0) return 0;
        double r = y / yn;
        return r > 0.008856 ? 116 * Math.Cbrt(r) - 16 : 903.3 * r;
    }

    /// <summary>
    /// CIE L* of Y against white Yn with epsilon = 216/24389 and kappa = 24389/27. Returns 0 when
    /// either value is not positive.
    /// </summary>
    public static double FromLuminance(double y, double yn)
    {
        const double Epsilon = 216.0 / 24389.0;
        const double Kappa = 24389.0 / 27.0;
        if (yn <= 0 || y <= 0) return 0;
        double v = y / yn;
        return v > Epsilon ? 116 * Math.Cbrt(v) - 16 : (Kappa * v + 16) / 116 * 116 - 16;
    }
}
