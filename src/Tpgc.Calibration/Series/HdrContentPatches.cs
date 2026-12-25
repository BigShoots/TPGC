namespace Tpgc.Calibration.Series;

/// <summary>
/// Colours that fill HDR pictures, at the light level they have there: skin, sky, water, plants and
/// objects in shade, indoors and in sunlight, then light sources. Chromaticities are for a D65 white
/// and lie inside P3; luminances are in cd/m². The brightest channel runs from about 20% to 65% PQ,
/// so the series also shows how a display handles dim and bright colours, not only one fixed level.
/// </summary>
public static class HdrContentPatches
{
    /// <summary>The luminance that a relative level of 1 stands for.</summary>
    public const double ReferenceNits = 1000;

    public static IReadOnlyList<ReferenceColorPatch> Colors { get; } =
    [
        new("Light Skin Shade", new(0.390, 0.352), 6), new("Light Skin", new(0.378, 0.349), 38), new("Light Skin Sunlit", new(0.372, 0.350), 125),
        new("Medium Skin Shade", new(0.412, 0.366), 3.5), new("Medium Skin", new(0.400, 0.364), 22), new("Medium Skin Sunlit", new(0.392, 0.366), 80),
        new("Dark Skin Shade", new(0.425, 0.366), 1.5), new("Dark Skin", new(0.412, 0.362), 9), new("Dark Skin Sunlit", new(0.402, 0.363), 35),
        new("Lips", new(0.445, 0.318), 16), new("Clear Sky", new(0.243, 0.258), 95), new("Deep Sky", new(0.222, 0.222), 32),
        new("Horizon Sky", new(0.284, 0.303), 210), new("Dusk Sky", new(0.252, 0.218), 7), new("Night Sky", new(0.212, 0.190), 1.6),
        new("Sea", new(0.224, 0.262), 12), new("Turquoise Water", new(0.232, 0.335), 58), new("Snow in Shade", new(0.288, 0.304), 120),
        new("Grass Sunlit", new(0.348, 0.478), 62), new("Grass", new(0.338, 0.452), 18), new("Leaf Shade", new(0.325, 0.430), 3),
        new("Spring Leaf", new(0.366, 0.515), 95), new("Pine", new(0.305, 0.400), 5), new("Dry Grass", new(0.402, 0.424), 48),
        new("Wood", new(0.436, 0.392), 15), new("Leather", new(0.452, 0.380), 3), new("Brick", new(0.480, 0.350), 11),
        new("Sand", new(0.366, 0.374), 130), new("Terracotta", new(0.500, 0.372), 28), new("Denim", new(0.246, 0.246), 10),
        new("Red Car", new(0.622, 0.326), 20), new("Red Cloth Shade", new(0.580, 0.322), 3), new("Rose", new(0.440, 0.272), 24),
        new("Violet Flower", new(0.268, 0.172), 9), new("Lemon", new(0.438, 0.492), 115), new("Orange Fruit", new(0.538, 0.404), 48),
        new("Teal Cloth", new(0.226, 0.318), 14), new("Emerald", new(0.248, 0.520), 16), new("Candle Light", new(0.492, 0.418), 60),
        new("Tungsten Lamp", new(0.446, 0.408), 250), new("Fire", new(0.522, 0.422), 180), new("Embers", new(0.632, 0.348), 32),
        new("Sunset", new(0.500, 0.392), 140), new("Gold Glint", new(0.424, 0.432), 300), new("Sun on Water", new(0.336, 0.350), 380),
        new("Neon Magenta", new(0.372, 0.176), 42), new("Neon Green", new(0.286, 0.624), 105), new("Blue LED", new(0.156, 0.082), 11),
    ];

    /// <summary>
    /// The extended series adds greys, twelve surface hues as pale and strong, light and dark pairs,
    /// more skin and the six strongest colours. They lie between the hues and levels a 3D LUT fine
    /// tune measures, so the series checks what it did not see.
    /// </summary>
    public static IReadOnlyList<ReferenceColorPatch> Extra { get; } =
    [
        new("Pale Scarlet Light", new(0.432, 0.334), 33), new("Pale Scarlet Dark", new(0.432, 0.334), 7.6),
        new("Strong Scarlet Light", new(0.552, 0.339), 23), new("Strong Scarlet Dark", new(0.552, 0.339), 5.5),
        new("Pale Amber Light", new(0.379, 0.381), 46), new("Pale Amber Dark", new(0.379, 0.381), 11),
        new("Strong Amber Light", new(0.446, 0.433), 41), new("Strong Amber Dark", new(0.446, 0.433), 9.6),
        new("Pale Lime Light", new(0.336, 0.420), 51), new("Pale Lime Dark", new(0.336, 0.420), 12), new("Strong Lime Light", new(0.359, 0.511), 48),
        new("Strong Lime Dark", new(0.359, 0.511), 11), new("Pale Leaf Green Light", new(0.301, 0.451), 47),
        new("Pale Leaf Green Dark", new(0.301, 0.451), 11), new("Strong Leaf Green Light", new(0.289, 0.573), 43),
        new("Strong Leaf Green Dark", new(0.289, 0.573), 10), new("Pale Jade Light", new(0.294, 0.442), 47),
        new("Pale Jade Dark", new(0.294, 0.442), 11), new("Strong Jade Light", new(0.275, 0.556), 43), new("Strong Jade Dark", new(0.275, 0.556), 10),
        new("Pale Aqua Light", new(0.279, 0.365), 49), new("Pale Aqua Dark", new(0.279, 0.365), 11), new("Strong Aqua Light", new(0.246, 0.400), 45),
        new("Strong Aqua Dark", new(0.246, 0.400), 11), new("Pale Sky Blue Light", new(0.267, 0.298), 41),
        new("Pale Sky Blue Dark", new(0.267, 0.298), 9.6), new("Strong Sky Blue Light", new(0.222, 0.267), 31),
        new("Strong Sky Blue Dark", new(0.222, 0.267), 7.3), new("Pale Cobalt Light", new(0.257, 0.242), 29),
        new("Pale Cobalt Dark", new(0.257, 0.242), 6.7), new("Strong Cobalt Light", new(0.202, 0.156), 14),
        new("Strong Cobalt Dark", new(0.202, 0.156), 3.3), new("Pale Indigo Light", new(0.260, 0.237), 28),
        new("Pale Indigo Dark", new(0.260, 0.237), 6.5), new("Strong Indigo Light", new(0.208, 0.145), 13),
        new("Strong Indigo Dark", new(0.208, 0.145), 3.1), new("Pale Purple Light", new(0.297, 0.255), 34),
        new("Pale Purple Dark", new(0.297, 0.255), 7.9), new("Strong Purple Light", new(0.282, 0.181), 20),
        new("Strong Purple Dark", new(0.282, 0.181), 4.6), new("Pale Fuchsia Light", new(0.349, 0.281), 38),
        new("Pale Fuchsia Dark", new(0.349, 0.281), 8.9), new("Strong Fuchsia Light", new(0.386, 0.233), 27),
        new("Strong Fuchsia Dark", new(0.386, 0.233), 6.2), new("Pale Crimson Light", new(0.426, 0.319), 32),
        new("Pale Crimson Dark", new(0.426, 0.319), 7.4), new("Strong Crimson Light", new(0.540, 0.308), 22),
        new("Strong Crimson Dark", new(0.540, 0.308), 5.1), new("Fair Skin", new(0.362, 0.345), 52), new("Fair Skin Shade", new(0.374, 0.348), 10),
        new("Olive Skin", new(0.394, 0.374), 30), new("Olive Skin Shade", new(0.406, 0.374), 6.5), new("Brown Skin", new(0.418, 0.371), 14),
        new("Brown Skin Shade", new(0.432, 0.370), 2.4), new("Deep Red", new(0.651, 0.321), 22), new("Deep Green", new(0.269, 0.661), 51),
        new("Deep Blue", new(0.163, 0.082), 7.8), new("Deep Cyan", new(0.209, 0.332), 53), new("Deep Magenta", new(0.334, 0.166), 24),
        new("Deep Yellow", new(0.428, 0.519), 64),
    ];

    /// <summary>Greys of the extended series in cd/m².</summary>
    public static IReadOnlyList<double> Greys { get; } = [1.2, 2.5, 5, 9, 16, 27, 42, 62, 90, 130];
}
