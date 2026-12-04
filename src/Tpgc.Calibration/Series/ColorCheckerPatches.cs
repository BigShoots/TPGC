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
}
