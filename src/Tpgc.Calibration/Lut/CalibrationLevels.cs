using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Lut;

/// <summary>
/// The calibration level of an LG Auto Cal: one choice that sets Dark Detail, the Tone Mapping
/// Shadow Fix and how the 3D LUT is made. "advanced" shows those settings instead. Dolby Vision has
/// no 3D LUT: Fast is the greyscale and the profile, Standard adds the Shadow Fix, and Thorough adds
/// the Shadow Fix and Dark Detail.
/// </summary>
public static class CalibrationLevels
{
    public const string Fast = "fast", Standard = "standard", Thorough = "thorough", Advanced = "advanced";

    /// <param name="Lut">"matrix", "finetune" or "thorough"; empty in Dolby Vision.</param>
    public sealed record Preset(string Lut, bool DarkDetail, bool ShadowFix);

    /// <param name="Method">The profiling method that is measured first.</param>
    /// <param name="Tune">Fine tune the LUT after it is on the TV.</param>
    /// <param name="IsThorough">Use the thorough fine tune set.</param>
    public sealed record LutPlan(string Method, bool Tune, bool IsThorough);

    public static IReadOnlyList<(string Key, string Label)> For(SignalMode signal) => signal == SignalMode.DolbyVision
        ? [(Fast, "Fast"), (Standard, "Standard"), (Thorough, "Thorough")]
        : [(Fast, "Fast"), (Standard, "Standard"), (Thorough, "Thorough"), (Advanced, "Advanced")];

    /// <summary>A level the signal does not have becomes Standard.</summary>
    public static string Normalize(string? level, SignalMode signal) =>
        For(signal).Any(l => l.Key == level) ? level! : Standard;

    /// <summary>The settings of a level, or null for Advanced.</summary>
    public static Preset? For(SignalMode signal, string level) => (signal, Normalize(level, signal)) switch
    {
        (_, Advanced) => null,
        (SignalMode.DolbyVision, var l) => new("", l == Thorough, l != Fast),
        (_, Fast) => new("matrix", false, false),
        (var s, Standard) => new("finetune", false, s == SignalMode.Hdr10),
        (var s, _) => new("thorough", true, s == SignalMode.Hdr10),
    };

    /// <summary>What a 3D LUT choice measures; <paramref name="tuneAfter"/> applies to the larger profiles.</summary>
    public static LutPlan Plan(string? choice, bool tuneAfter) => choice switch
    {
        null or "" or "finetune" => new("matrix", true, false),
        "thorough" => new("matrix", true, true),
        "matrix" or "imported" => new(choice, false, false),
        _ => new(choice, tuneAfter, false),
    };

    /// <summary>True for the profiles that can be followed by a fine tune of their own.</summary>
    public static bool CanTuneAfter(string? choice) => choice is not (null or "" or "finetune" or "thorough" or "matrix" or "imported");

    /// <summary>How long an OLED cools on black before the after readings. It reads high near black after bright patches; this halves about every 100 s. HDR shows brighter colours, so it gets longer.</summary>
    public static int RestSeconds(bool hdr) => hdr ? 120 : 90;

    public static string Describe(SignalMode signal, string level) => (signal, Normalize(level, signal)) switch
    {
        (_, Advanced) => "Choose each setting yourself.",
        (SignalMode.DolbyVision, Fast) => "Greyscale, then the Dolby Vision profile. The shortest run.",
        (SignalMode.DolbyVision, Standard) => "Greyscale, the Dolby Vision profile, then the Tone Mapping Shadow Fix. About 7 minutes longer than Fast.",
        (SignalMode.DolbyVision, _) => "The same as Standard with Dark Detail. About 20 minutes longer.",
        (_, Fast) => "Greyscale, then a matrix 3D LUT from 5 patches. The shortest run.",
        (SignalMode.Hdr10, Standard) => "Greyscale, the Tone Mapping Shadow Fix, then a matrix 3D LUT that is fine tuned with 53 colours measured on the TV. About 20 minutes longer than Fast.",
        (SignalMode.Hdr10, _) => "Greyscale with Dark Detail, the Tone Mapping Shadow Fix, then a 3D LUT fine tuned with 98 colours at 25%, 38%, 50% and 75% stimulus. The brightest patches stop at what the TV can show. About 45 minutes longer than Standard.",
        (_, Standard) => "Greyscale, then a matrix 3D LUT that is fine tuned with 36 colours measured on the TV. About 5 minutes longer than Fast.",
        _ => "Greyscale with Dark Detail, then a 3D LUT fine tuned with 96 colours at 25%, 50% and 75% stimulus. About 30 minutes longer than Standard.",
    };

    /// <summary>What a 3D LUT choice does, for the hint under the list.</summary>
    public static string DescribeLut(SignalMode signal, string? choice)
    {
        bool hdr = signal == SignalMode.Hdr10;
        return choice switch
        {
            "matrix" => hdr
                ? "Builds the LUT from white, red, green, blue and black. The fastest choice, but bright saturated colours come out too dim."
                : "Builds the LUT from white, red, green, blue and black.",
            "thorough" => $"Builds the matrix LUT, then measures {LutFineTune.ColourCount(hdr, true)} colours through it on the TV, including dim ones, and corrects each part of it, up to twice. Takes about 40 minutes.",
            null or "" or "finetune" => $"Builds the matrix LUT, then measures {LutFineTune.ColourCount(hdr, false)} colours through it on the TV and corrects each part of it, up to twice. A correction is kept only if the average error goes down and the highest does not go up. Takes about {(hdr ? "10 to 20" : "6")} minutes.",
            _ => "",
        };
    }
}
