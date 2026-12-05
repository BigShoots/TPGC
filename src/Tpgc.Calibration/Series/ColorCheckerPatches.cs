using Tpgc.Core.Color;

namespace Tpgc.Calibration.Series;

/// <summary>A neutral patch given as linear light relative to white.</summary>
public sealed record NeutralPatch(string Name, double Level);

/// <summary>A reference colour: chromaticity and luminance relative to white, under D65.</summary>
public sealed record ReferenceColorPatch(string Name, Chromaticity Chromaticity, double Luminance);

/// <summary>A patch given as R'G'B' percentages of the legal video range.</summary>
public sealed record FixedRgbPatch(string Name, double R, double G, double B);

/// <summary>A full primary or secondary as a mix of the target gamut's channels.</summary>
public sealed record GamutCornerPatch(string Name, double R, double G, double B)
{
    /// <summary>True for red, green and blue; false for cyan, magenta and yellow.</summary>
    public bool IsPrimary => R + G + B == 1;
}

/// <summary>The reference values of the ColorChecker Classic patch sets.</summary>
public static class ColorCheckerPatches
{
    /// <summary>White of the reference values.</summary>
    public static Chromaticity ReferenceWhite => Illuminants.D65;

    /// <summary>The four neutral patches measured between white and black.</summary>
    public static IReadOnlyList<NeutralPatch> ClassicNeutrals { get; } =
    [
        new("Gray 35", 0.090),
        new("Gray 50", 0.198),
        new("Gray 65", 0.362),
        new("Gray 80", 0.591),
    ];

    /// <summary>The eighteen chromatic patches of the ColorChecker Classic.</summary>
    public static IReadOnlyList<ReferenceColorPatch> ClassicColors { get; } =
    [
        new("Dark Skin", new(0.405119, 0.36253), 0.096774),
        new("Light Skin", new(0.379756, 0.357031), 0.353705),
        new("Blue Sky", new(0.249396, 0.266854), 0.18913),
        new("Foliage", new(0.338784, 0.433265), 0.132836),
        new("Blue Flower", new(0.267688, 0.25314), 0.235775),
        new("Bluish Green", new(0.261653, 0.359045), 0.425252),
        new("Orange", new(0.512087, 0.410373), 0.287229),
        new("Purplish Blue", new(0.213095, 0.186377), 0.115692),
        new("Moderate Red", new(0.461291, 0.312073), 0.187204),
        new("Purple", new(0.288075, 0.217532), 0.064716),
        new("Yellow Green", new(0.37852, 0.496473), 0.436288),
        new("Orange Yellow", new(0.473379, 0.443246), 0.433456),
        new("Blue", new(0.186955, 0.133934), 0.060722),
        new("Green", new(0.306493, 0.495107), 0.234403),
        new("Red", new(0.547377, 0.317462), 0.114731),
        new("Yellow", new(0.44792, 0.475618), 0.597462),
        new("Magenta", new(0.371346, 0.24177), 0.187509),
        new("Cyan", new(0.19619, 0.266985), 0.193415),
    ];

    /// <summary>
    /// The same 22 patches as fixed video levels: four neutrals followed by the eighteen colours.
    /// White (100, 100, 100) and black (0, 0, 0) lead the series and are not in this list.
    /// </summary>
    public static IReadOnlyList<FixedRgbPatch> HcfrGcdClassic { get; } =
    [
        new("Gray 35", 62.10, 62.10, 62.10),
        new("Gray 50", 73.06, 73.06, 73.06),
        new("Gray 65", 82.19, 82.19, 82.19),
        new("Gray 80", 89.95, 89.95, 89.95),
        new("Dark Skin", 45.20, 31.96, 26.03),
        new("Light Skin", 75.80, 58.90, 51.14),
        new("Blue Sky", 36.99, 47.95, 61.19),
        new("Foliage", 35.16, 42.01, 26.03),
        new("Blue Flower", 51.14, 50.23, 68.95),
        new("Bluish Green", 38.81, 73.97, 66.21),
        new("Orange", 84.93, 47.03, 15.98),
        new("Purplish Blue", 29.22, 36.07, 63.93),
        new("Moderate Red", 75.80, 32.88, 37.90),
        new("Purple", 36.07, 24.20, 42.01),
        new("Yellow Green", 62.10, 73.06, 25.11),
        new("Orange Yellow", 89.95, 63.01, 17.81),
        new("Blue", 20.09, 24.20, 58.90),
        new("Green", 27.85, 57.99, 27.85),
        new("Red", 68.95, 19.18, 22.83),
        new("Yellow", 93.15, 78.08, 12.79),
        new("Magenta", 73.06, 32.88, 57.08),
        new("Cyan", 0, 52.05, 63.93),
    ];

    /// <summary>The six gamut corners, in the order both colour series measure them.</summary>
    public static IReadOnlyList<GamutCornerPatch> GamutCorners { get; } =
    [
        new("Red", 1, 0, 0),
        new("Green", 0, 1, 0),
        new("Blue", 0, 0, 1),
        new("Cyan", 0, 1, 1),
        new("Magenta", 1, 0, 1),
        new("Yellow", 1, 1, 0),
    ];

    /// <summary>
    /// The X-Rite ColorChecker SG patches (charts made from November 2014), as CIE Lab under D50
    /// with the 1931 2° observer: white, the grey ramp, black and the chromatic patches, in the order
    /// they are measured. White and black stand for full-code white and black in a series.
    /// </summary>
    public static IReadOnlyList<SgPatch> Sg { get; } =
    [
        new("White", 96.78, -0.66, 2.01),
        new("6J", 88.85, -0.59, 0.25),
        new("5F", 79.65, -0.08, 0.62),
        new("6I", 75.36, 0.35, 0.26),
        new("6K", 70.60, -0.24, 0.07),
        new("5G", 65.22, -0.27, 0.16),
        new("6H", 60.04, 0.09, 0.05),
        new("5H", 49.71, 0.12, 0.69),
        new("7K", 45.14, -0.04, 0.86),
        new("6G", 39.55, -0.37, -0.09),
        new("5I", 34.85, -0.21, 0.73),
        new("6F", 30.32, -0.10, 0.22),
        new("8K", 20.33, 0.40, -0.21),
        new("5J", 15.43, -0.24, -0.25),
        new("Black", 8.07, 0.12, -0.93),
        new("2B", 33.02, 52.00, -10.30),
        new("2C", 19.65, 20.42, -18.82),
        new("2D", 84.00, -1.70, -8.37),
        new("2E", 32.77, 19.91, 22.33),
        new("2F", 63.88, 20.34, 19.93),
        new("2G", 45.84, -3.74, -25.32),
        new("2H", 38.29, -17.44, 30.22),
        new("2I", 51.36, 9.52, -26.98),
        new("2J", 68.71, -35.41, -1.11),
        new("2K", 85.68, 10.75, 18.39),
        new("2L", 23.03, 33.95, 8.88),
        new("2M", 42.52, 63.55, 11.43),
        new("3B", 61.40, 27.14, -18.42),
        new("3C", 41.70, 18.90, -37.42),
        new("3D", 85.48, 15.15, 0.79),
        new("3E", 62.28, 37.56, 68.87),
        new("3F", 35.28, 12.93, -51.17),
        new("3G", 47.60, 53.66, 22.15),
        new("3H", 20.76, 31.66, -28.04),
        new("3I", 71.62, -24.77, 64.10),
        new("3J", 70.39, 19.37, 79.73),
        new("3K", 89.35, -16.38, 6.41),
        new("3L", 44.35, 67.94, 50.62),
        new("3M", 18.09, 32.61, -5.90),
        new("4B", 30.54, 50.39, -41.79),
        new("4C", 20.25, 0.26, -36.44),
        new("4D", 84.56, -19.74, -1.13),
        new("4E", 19.92, 25.07, -61.05),
        new("4F", 52.75, -44.12, 38.68),
        new("4G", 36.88, 65.72, 41.63),
        new("4H", 81.43, 2.41, 88.98),
        new("4I", 48.75, 57.24, -14.45),
        new("4J", 47.42, -30.91, -32.27),
        new("4K", 84.59, 5.21, -5.87),
        new("4L", 60.91, 36.55, 4.15),
        new("4M", 40.66, 65.54, 31.98),
        new("5B", 49.56, -13.90, -49.65),
        new("5C", 60.13, -17.88, -32.08),
        new("5D", 85.26, 13.37, 7.95),
        new("5K", 83.63, -12.47, -8.89),
        new("5L", 62.20, 37.45, 18.18),
        new("5M", 53.13, 68.44, 49.57),
        new("6B", 60.62, -29.91, -27.54),
        new("6C", 19.75, -17.79, -22.37),
        new("6D", 84.38, -11.97, 27.16),
        new("6L", 63.33, 51.30, 81.88),
        new("6M", 82.08, 23.39, 87.24),
        new("7B", 20.13, -24.81, -7.50),
        new("7C", 60.43, -5.12, -32.79),
        new("7D", 62.35, 29.94, 36.89),
        new("7E", 77.37, 20.28, 24.27),
        new("7F", 63.46, 13.53, 26.37),
        new("7G", 44.49, 16.06, 26.79),
        new("7H", 67.60, 14.47, 17.12),
        new("7I", 45.14, 26.38, 41.24),
        new("7J", 64.00, 25.09, 27.14),
        new("7L", 73.74, -11.45, 85.07),
        new("7M", 82.50, 5.29, 96.68),
        new("8B", 60.32, -40.29, -13.25),
        new("8C", 50.46, -47.90, -11.56),
        new("8D", 64.17, 21.34, 19.36),
        new("8E", 74.01, 29.00, 25.80),
        new("8F", 64.44, 14.31, 17.63),
        new("8G", 64.97, 15.89, 16.79),
        new("8H", 64.75, 17.30, 18.88),
        new("8I", 36.20, 16.70, 27.06),
        new("8J", 66.65, 22.21, 28.81),
        new("8L", 62.35, 1.96, 57.52),
        new("8M", 71.90, -17.32, 77.72),
        new("9B", 19.62, 1.77, 11.99),
        new("9C", 60.53, -40.75, 19.37),
        new("9D", 50.48, -53.21, 12.65),
        new("9E", 20.33, -23.98, 7.20),
        new("9F", 60.05, -44.00, 7.27),
        new("9G", 60.77, -30.19, 40.76),
        new("9H", 51.26, -50.65, 43.80),
        new("9I", 61.65, -54.33, 46.18),
        new("9J", 62.05, 16.45, 51.74),
        new("9K", 62.33, -14.54, 54.58),
        new("9L", 72.77, -29.09, 71.26),
        new("9M", 21.95, 13.41, 16.36),
    ];

    /// <summary>The skin-tone subset of <see cref="Sg"/>, with white and black.</summary>
    public static IReadOnlyList<string> SgSkinNames { get; } =
        ["White", "Black", "2E", "2F", "2K", "5D", "7E", "7F", "7G", "7H", "7I", "7J", "8D", "8E", "8F", "8G", "8H", "8I", "8J"];

    /// <summary>White of the SG reference values (D50).</summary>
    public static Chromaticity SgReferenceWhite { get; } = new(0.3457, 0.3585);
}

/// <summary>A ColorChecker SG patch as D50 Lab.</summary>
public sealed record SgPatch(string Name, double L, double A, double B)
{
    /// <summary>The patch as D65 XYZ (white Y = 1): Lab to XYZ under D50, then Bradford to D65.</summary>
    public CieXyz ToD65Xyz()
    {
        double fy = (L + 16) / 116, fx = fy + A / 500, fz = fy - B / 200;
        const double d = 6.0 / 29;
        static double Inv(double t) => t > d ? t * t * t : 3 * d * d * (t - 4.0 / 29);
        var w = ColorCheckerPatches.SgReferenceWhite;
        var white = new CieXyz(w.X / w.Y, 1, (1 - w.X - w.Y) / w.Y);
        return ChromaticAdaptation.Adapt(new CieXyz(white.X * Inv(fx), Inv(fy), white.Z * Inv(fz)), w, Illuminants.D65);
    }
}
