namespace Tpgc.Calibration.Lut;

/// <summary>
/// The colour arithmetic the 3D LUT solver works with: 3x3 matrices, the named gamuts derived
/// from their primaries, and the target transfer curves. Every function follows the PGenerator+
/// calibration maths exactly, including evaluation order, so solved cubes match the Pi's.
/// </summary>
public static class LutMath
{
    private const double PqM1 = 2610.0 / 16384;
    private const double PqM2 = 2523.0 / 32;
    private const double PqC1 = 3424.0 / 4096;
    private const double PqC2 = 2413.0 / 128;
    private const double PqC3 = 2392.0 / 128;

    /// <summary>Returns the vector sum.</summary>
    public static double[] Add(double[] a, double[] b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];

    /// <summary>Returns the vector difference a minus b.</summary>
    public static double[] Sub(double[] a, double[] b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];

    /// <summary>Returns the vector scaled by s.</summary>
    public static double[] Scale(double[] a, double s) => [a[0] * s, a[1] * s, a[2] * s];

    /// <summary>Builds a matrix whose columns are the three vectors.</summary>
    public static double[][] FromColumns(double[] r, double[] g, double[] b) =>
    [
        [r[0], g[0], b[0]],
        [r[1], g[1], b[1]],
        [r[2], g[2], b[2]],
    ];

    /// <summary>Matrix times vector.</summary>
    public static double[] Multiply(double[][] m, double[] v) =>
    [
        m[0][0] * v[0] + m[0][1] * v[1] + m[0][2] * v[2],
        m[1][0] * v[0] + m[1][1] * v[1] + m[1][2] * v[2],
        m[2][0] * v[0] + m[2][1] * v[1] + m[2][2] * v[2],
    ];

    /// <summary>Matrix product.</summary>
    public static double[][] Multiply(double[][] left, double[][] right)
    {
        var result = new double[3][];
        for (int row = 0; row < 3; row++)
        {
            result[row] = new double[3];
            for (int column = 0; column < 3; column++)
            {
                result[row][column] = left[row][0] * right[0][column]
                    + left[row][1] * right[1][column]
                    + left[row][2] * right[2][column];
            }
        }
        return result;
    }

    /// <summary>
    /// Inverts a 3x3 matrix by cofactors, multiplying by the reciprocal determinant. Returns null
    /// when the determinant is smaller than <paramref name="tolerance"/>.
    /// </summary>
    public static double[][]? Inverse(double[][] m, double tolerance = 1e-12)
    {
        double a = m[0][0], b = m[0][1], c = m[0][2];
        double d = m[1][0], e = m[1][1], f = m[1][2];
        double g = m[2][0], h = m[2][1], i = m[2][2];
        double determinant = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
        if (Math.Abs(determinant) < tolerance) return null;
        double inverse = 1 / determinant;
        return
        [
            [(e * i - f * h) * inverse, (c * h - b * i) * inverse, (b * f - c * e) * inverse],
            [(f * g - d * i) * inverse, (a * i - c * g) * inverse, (c * d - a * f) * inverse],
            [(d * h - e * g) * inverse, (b * g - a * h) * inverse, (a * e - b * d) * inverse],
        ];
    }

    /// <summary>Clamps to a range; NaN becomes the low end.</summary>
    public static double Clamp(double v, double lo, double hi) => v < lo || double.IsNaN(v) ? lo : v > hi ? hi : v;

    /// <summary>XYZ of unit luminance for a chromaticity.</summary>
    public static double[] XyToXyzUnit(double x, double y)
    {
        if (!(y > 0)) y = 1;
        return [x / y, 1, (1 - x - y) / y];
    }

    private static readonly Dictionary<string, double[][]> GamutCache = new();
    private static readonly object GamutLock = new();

    /// <summary>Primaries and white (x, y) of the named gamuts: bt709, bt2020, p3d65, p3dci.</summary>
    public static (double[] R, double[] G, double[] B, double[] W)? GamutPrimaries(string name) => name switch
    {
        "bt709" => ([0.64, 0.33], [0.30, 0.60], [0.15, 0.06], [0.3127, 0.3290]),
        "bt2020" => ([0.708, 0.292], [0.170, 0.797], [0.131, 0.046], [0.3127, 0.3290]),
        "p3d65" => ([0.680, 0.320], [0.265, 0.690], [0.150, 0.060], [0.3127, 0.3290]),
        "p3dci" => ([0.680, 0.320], [0.265, 0.690], [0.150, 0.060], [0.3140, 0.3510]),
        _ => null,
    };

    /// <summary>
    /// RGB to XYZ matrix of a named gamut (white Y = 1), derived from its primaries and white.
    /// Unknown names give BT.709.
    /// </summary>
    public static double[][] GamutRgbToXyz(string name, Tpgc.Core.Color.Chromaticity? white = null)
    {
        lock (GamutLock)
        {
            if (white is null && GamutCache.TryGetValue(name, out var cached)) return cached;
            var p = GamutPrimaries(name) ?? GamutPrimaries("bt709")!.Value;
            var r = XyToXyzUnit(p.R[0], p.R[1]);
            var g = XyToXyzUnit(p.G[0], p.G[1]);
            var b = XyToXyzUnit(p.B[0], p.B[1]);
            var w = XyToXyzUnit(white?.X ?? p.W[0], white?.Y ?? p.W[1]);
            double[][] baseMatrix = [[r[0], g[0], b[0]], [1, 1, 1], [r[2], g[2], b[2]]];
            var inverse = Inverse(baseMatrix);
            var s = inverse is null ? [1.0, 1, 1] : Multiply(inverse, w);
            double[][] m =
            [
                [baseMatrix[0][0] * s[0], baseMatrix[0][1] * s[1], baseMatrix[0][2] * s[2]],
                [s[0], s[1], s[2]],
                [baseMatrix[2][0] * s[0], baseMatrix[2][1] * s[1], baseMatrix[2][2] * s[2]],
            ];
            if (white is null) GamutCache[name] = m;
            return m;
        }
    }

    /// <summary>ST 2084 signal (0 to 1) to linear light relative to 10000 cd/m2.</summary>
    public static double PqDecodeNormalized(double signal)
    {
        if (double.IsNaN(signal) || signal < 0) signal = 0;
        if (signal > 1) signal = 1;
        if (signal <= 0) return 0;
        double powered = Math.Pow(signal, 1 / PqM2);
        double denominator = PqC2 - PqC3 * powered;
        if (denominator <= 0) return 0;
        double linear = (powered - PqC1) / denominator;
        if (linear < 0) linear = 0;
        linear = Math.Pow(linear, 1 / PqM1);
        if (linear < 0) return 0;
        return linear > 1 ? 1 : linear;
    }

    private static double ClampUnit(double v) => !(v > 0) ? 0 : v > 1 ? 1 : v;

    /// <summary>BT.1886 relative luminance with the display black removed (the 3D AutoCal form).</summary>
    public static double Bt1886Relative(double signal, double whiteY, double blackY)
    {
        if (!(whiteY > 0)) whiteY = 100;
        if (!(blackY >= 0)) blackY = 0;
        double range = whiteY - blackY;
        if (range <= 1e-9) return Math.Pow(ClampUnit(signal), 2.4);
        signal = ClampUnit(signal);
        double w = whiteY, bk = blackY >= w ? 0 : blackY;
        const double gamma = 2.4;
        double absolute = Math.Pow((Math.Pow(w, 1 / gamma) - Math.Pow(bk, 1 / gamma)) * signal + Math.Pow(bk, 1 / gamma), gamma);
        return ClampUnit((absolute - blackY) / range);
    }

    /// <summary>
    /// Linear light for a signal on the target curve: "srgb", "2.2", "st2084", and the 2.4 power
    /// for everything else (BT.1886 included, without its black term).
    /// </summary>
    public static double TargetLinear(string gamma, double signal)
    {
        signal = ClampUnit(signal);
        return gamma switch
        {
            "srgb" => signal <= 0.04045 ? signal / 12.92 : Math.Pow((signal + 0.055) / 1.055, 2.4),
            "2.2" => Math.Pow(signal, 2.2),
            "st2084" => PqDecodeNormalized(signal),
            _ => Math.Pow(signal, 2.4),
        };
    }

    /// <summary>Relative luminance on the target curve; BT.1886 uses the display white and black.</summary>
    public static double TargetRelativeLuminance(string gamma, double signal, double whiteY, double blackY)
        => gamma == "bt1886" ? Bt1886Relative(signal, whiteY, blackY) : TargetLinear(gamma, signal);
}
