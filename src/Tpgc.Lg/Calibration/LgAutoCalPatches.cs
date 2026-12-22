namespace Tpgc.Lg.Calibration;

/// <summary>A patch an LG Auto Cal pass measures: codes in a code range of <see cref="InputMax"/>.</summary>
public sealed record LgAutoCalPatch(string Name, string Kind, int R, int G, int B, int InputMax, double Stimulus);

/// <summary>A reading of an Auto Cal patch: chromaticity and luminance in cd/m2.</summary>
public readonly record struct LgAutoCalReading(double X, double Y, double Luminance);

/// <summary>The fixed patches and measurement maths of the LG Dolby Vision profile and HDR tone-map passes.</summary>
public static class LgAutoCalPatches
{
    /// <summary>Black and white of the 12-bit legal source range the Dolby Vision profile is measured in.</summary>
    public const int DvBlackCode = 256;

    /// <summary>Nominal white of the 12-bit legal source range.</summary>
    public const int DvWhiteCode = 3760;

    /// <summary>
    /// The five Dolby Vision profile patches, in measuring order: black, white, red, green and blue,
    /// as 12-bit legal codes. Measure them at the greyscale window size, never full field (panel
    /// power limiting lowers a full-field white).
    /// </summary>
    public static IReadOnlyList<LgAutoCalPatch> DvProfile { get; } =
    [
        new("Black", "black", DvBlackCode, DvBlackCode, DvBlackCode, 4095, 0),
        new("White", "white", DvWhiteCode, DvWhiteCode, DvWhiteCode, 4095, 100),
        new("Red", "red", DvWhiteCode, DvBlackCode, DvBlackCode, 4095, 0),
        new("Green", "green", DvBlackCode, DvWhiteCode, DvBlackCode, 4095, 0),
        new("Blue", "blue", DvBlackCode, DvBlackCode, DvWhiteCode, 4095, 0),
    ];

    public static IReadOnlyList<LgAutoCalPatch> DvFullProfile { get; } = DvProfile.Select(p => p with
    {
        R = p.R == DvBlackCode ? 0 : p.InputMax,
        G = p.G == DvBlackCode ? 0 : p.InputMax,
        B = p.B == DvBlackCode ? 0 : p.InputMax,
    }).ToArray();

    /// <summary>The settle before the white read of the profile: at least 3 s so the panel reaches its level.</summary>
    public static int DvWhiteDelayMilliseconds(int delayMilliseconds) => Math.Max(delayMilliseconds, 3000);

    /// <summary>
    /// The measurements uploaded as the Dolby Vision configuration: the fresh white read is Tmax,
    /// black is Tmin and the primaries are the measured chromaticities. The white chromaticity is
    /// not used (the configuration always states D65).
    /// </summary>
    /// <exception cref="ArgumentException">A reading is missing or unusable.</exception>
    public static LgDolbyVisionMeasurements DvMeasurements(IReadOnlyDictionary<string, LgAutoCalReading> readings, string model = "")
    {
        LgAutoCalReading Get(string kind) => readings.TryGetValue(kind, out var r)
            ? r : throw new ArgumentException($"The Dolby Vision profile has no {kind} reading.");
        var white = Get("white");
        var black = Get("black");
        if (!(white.Luminance > 0)) throw new ArgumentException("Dolby Vision profile measurement did not return usable readings.");
        var red = Get("red");
        var green = Get("green");
        var blue = Get("blue");
        foreach (var p in new[] { red, green, blue })
        {
            if (!(p.X > 0 && p.Y > 0 && p.X < 1 && p.Y < 1))
                throw new ArgumentException("Dolby Vision profile upload requires measured black/white luminance and R/G/B chromaticity.");
        }
        return new LgDolbyVisionMeasurements
        {
            WhiteLuminance = white.Luminance,
            BlackLuminance = Math.Max(0, black.Luminance),
            RedX = red.X,
            RedY = red.Y,
            GreenX = green.X,
            GreenY = green.Y,
            BlueX = blue.X,
            BlueY = blue.Y,
            ModelInfo = model,
        };
    }

    /// <summary>The 100 % white patch of the HDR10 tone-map peak read: 940 (limited) or 1023 (full) of 1023.</summary>
    public static LgAutoCalPatch HdrPeakWhite(bool limited) =>
        new("100% HDR white", "white", limited ? 940 : 1023, limited ? 940 : 1023, limited ? 940 : 1023, 1023, 100);

    /// <summary>The settle of the short peak flash: the operator's delay, capped at 350 ms so the panel does not heat-soak.</summary>
    public static int PeakFlashDelayMilliseconds(int delayMilliseconds) => Math.Clamp(delayMilliseconds, 0, 350);
}
