using System.Globalization;

namespace Tpgc.Calibration.Profiling;

/// <summary>
/// The test chart settings handed to ArgyllCMS targen: total patches, white, black, grey and
/// single-channel coverage, cubes and the distribution emphasis.
/// </summary>
public sealed record PatchSetSettings
{
    /// <summary>Total patches (targen -f), 34 to 11106.</summary>
    public int PatchCount { get; init; } = 425;

    /// <summary>White test patches (targen -e), 1 to 32.</summary>
    public int WhitePatches { get; init; } = 4;

    /// <summary>Black test patches (targen -B), 1 to 32.</summary>
    public int BlackPatches { get; init; } = 4;

    /// <summary>Grey axis steps including black and white (targen -g), 2 to 257.</summary>
    public int GreySteps { get; init; } = 49;

    /// <summary>Single channel steps (targen -s), 0 to 129.</summary>
    public int SingleChannelSteps { get; init; } = 17;

    /// <summary>Full device cube steps (targen -m), 0 to 21; 0 is off.</summary>
    public int CubeSteps { get; init; }

    /// <summary>Cube surface steps (targen -M), 0 to 21.</summary>
    public int CubeSurfaceSteps { get; init; }

    /// <summary>Body centred cubic steps (targen -b), 0 to 21.</summary>
    public int BccSteps { get; init; }

    /// <summary>Neutral axis concentration, 0 to 1 (targen -N).</summary>
    public double NeutralEmphasis { get; init; } = 0.5;

    /// <summary>Dark region concentration, 0 to 1; sent as 1 + 3 times the value (targen -V, colprof -V).</summary>
    public double DarkEmphasis { get; init; } = 0.2;

    /// <summary>Good optimised points rather than fast (targen -G).</summary>
    public bool GoodOptimization { get; init; } = true;

    /// <summary>File name of a stored profile used as targen's pre-conditioning profile, or empty.</summary>
    public string PreconditionProfile { get; init; } = "";

    /// <summary>Measure a 34-patch pre-read first and optimise the final chart for the measured display.</summary>
    public bool AutoPrecondition { get; init; } = true;

    /// <summary>True when the run starts with a pre-read.</summary>
    public bool UsesPreRead => AutoPrecondition && string.IsNullOrEmpty(PreconditionProfile);

    /// <summary>The settings kept in range, as the WebUI clamps them.</summary>
    public PatchSetSettings Clamped() => this with
    {
        PatchCount = Math.Clamp(PatchCount, 34, 11106),
        WhitePatches = Math.Clamp(WhitePatches, 1, 32),
        BlackPatches = Math.Clamp(BlackPatches, 1, 32),
        GreySteps = Math.Clamp(GreySteps, 2, 257),
        SingleChannelSteps = Math.Clamp(SingleChannelSteps, 0, 129),
        CubeSteps = Math.Clamp(CubeSteps, 0, 21),
        CubeSurfaceSteps = Math.Clamp(CubeSurfaceSteps, 0, 21),
        BccSteps = Math.Clamp(BccSteps, 0, 21),
        NeutralEmphasis = double.IsFinite(NeutralEmphasis) ? Math.Clamp(NeutralEmphasis, 0, 1) : 0.5,
        DarkEmphasis = double.IsFinite(DarkEmphasis) ? Math.Clamp(DarkEmphasis, 0, 1) : 0.2,
        PreconditionProfile = PreconditionProfile ?? "",
    };

    /// <summary>
    /// Patches the structured part of the chart needs: white, black, grey, the single-channel ramps
    /// (black and full drive are shared with the grey axis) and any cubes. The total must not be lower.
    /// </summary>
    public int StructuredMinimum
    {
        get
        {
            int total = Math.Max(0, WhitePatches) + Math.Max(0, BlackPatches) + Math.Max(0, GreySteps) + Math.Max(0, SingleChannelSteps - 2) * 3;
            if (CubeSteps >= 2) total += CubeSteps * CubeSteps * CubeSteps;
            if (CubeSurfaceSteps >= 2)
            {
                int inner = Math.Max(0, CubeSurfaceSteps - 2);
                total += CubeSurfaceSteps * CubeSurfaceSteps * CubeSurfaceSteps - inner * inner * inner;
            }
            if (BccSteps >= 2)
            {
                int small = Math.Max(0, BccSteps - 1);
                total += BccSteps * BccSteps * BccSteps + small * small * small;
            }
            return total;
        }
    }

    /// <summary>True when the total is below <see cref="StructuredMinimum"/>.</summary>
    public bool IsBelowMinimum => PatchCount < StructuredMinimum;

    /// <summary>
    /// Neutral patches in the final chart. targen's grey count includes black and white; the
    /// separate black and white repeats replace those two endpoints.
    /// </summary>
    public int NeutralPatchCount => Math.Max(0, Math.Max(2, GreySteps) - 2) + Math.Max(0, BlackPatches) + Math.Max(0, WhitePatches);

    /// <summary>The 34-patch chart measured before an optimised chart.</summary>
    public static PatchSetSettings PreRead { get; } = new()
    {
        PatchCount = 34,
        WhitePatches = 2,
        BlackPatches = 2,
        GreySteps = 8,
        SingleChannelSteps = 5,
        NeutralEmphasis = 0.5,
        DarkEmphasis = 0.2,
        GoodOptimization = true,
        AutoPrecondition = false,
    };

    /// <summary>The preset names in the drop-down order.</summary>
    public static IReadOnlyList<string> PresetNames { get; } = ["small", "medium", "large", "custom"];

    /// <summary>The preset of a model family ("clut" or "matrix"), or null for "custom".</summary>
    public static PatchSetSettings? Preset(string family, string preset)
    {
        bool clut = family != "matrix";
        return (clut, preset) switch
        {
            (false, "small") => new() { PatchCount = 55, WhitePatches = 1, BlackPatches = 1, GreySteps = 17, SingleChannelSteps = 9, NeutralEmphasis = 0.5, DarkEmphasis = 0, AutoPrecondition = false },
            (false, "medium") => new() { PatchCount = 95, WhitePatches = 2, BlackPatches = 2, GreySteps = 25, SingleChannelSteps = 13, NeutralEmphasis = 0.5, DarkEmphasis = 0.1, AutoPrecondition = false },
            (false, "large") => new() { PatchCount = 225, WhitePatches = 4, BlackPatches = 4, GreySteps = 51, SingleChannelSteps = 17, NeutralEmphasis = 0.5, DarkEmphasis = 0.2, AutoPrecondition = false },
            (true, "small") => new() { PatchCount = 175, WhitePatches = 4, BlackPatches = 4, GreySteps = 38, SingleChannelSteps = 9, NeutralEmphasis = 0.5, DarkEmphasis = 0.2, AutoPrecondition = true },
            (true, "medium") => new() { PatchCount = 425, WhitePatches = 4, BlackPatches = 4, GreySteps = 101, SingleChannelSteps = 17, NeutralEmphasis = 0.5, DarkEmphasis = 0.2, AutoPrecondition = true },
            (true, "large") => new() { PatchCount = 1000, WhitePatches = 4, BlackPatches = 4, GreySteps = 257, SingleChannelSteps = 25, NeutralEmphasis = 0.5, DarkEmphasis = 0.2, AutoPrecondition = true },
            _ => null,
        };
    }

    /// <summary>The table resolution a preset suggests: small is medium, medium and large are high.</summary>
    public static string PresetTableResolution(string family, string preset) =>
        preset == "small" ? "medium" : "high";

    /// <summary>The preset these settings match exactly, or "custom".</summary>
    public string MatchingPreset(string family)
    {
        foreach (var name in new[] { "small", "medium", "large" })
        {
            var preset = Preset(family, name)!;
            if (preset with { PreconditionProfile = PreconditionProfile } == this) return name;
        }
        return "custom";
    }

    /// <summary>The preset label in the WebUI style: "Medium, 425 patches, 104 neutral".</summary>
    public static string PresetLabel(string family, string preset, int extraPatches, int customCount)
    {
        string title = char.ToUpperInvariant(preset[0]) + preset[1..];
        if (Preset(family, preset) is { } p)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0}, {1} patches, {2} neutral", title, p.PatchCount + extraPatches, p.NeutralPatchCount);
        }
        return string.Format(CultureInfo.InvariantCulture, "{0}, {1} patches", title, customCount);
    }
}
