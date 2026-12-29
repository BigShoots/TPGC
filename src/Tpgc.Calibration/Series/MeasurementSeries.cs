using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Series;

/// <summary>What a step of a series is for.</summary>
public enum SeriesStepKind
{
    Greyscale,
    Primary,
    Secondary,
    Saturation,
    ColorChecker,

    /// <summary>White or black measured ahead of the series so targets can be scaled to the display.</summary>
    Reference,
    Custom,
}

/// <summary>One patch of a series with what is expected of it.</summary>
public sealed record SeriesStep
{
    public required string Name { get; init; }

    public required PatchRequest Patch { get; init; }

    public SeriesStepKind Kind { get; init; } = SeriesStepKind.Custom;

    /// <summary>Stimulus level in percent of the signal range, for greyscale steps.</summary>
    public double? StimulusPercent { get; init; }

    /// <summary>
    /// Position of the step on the scale of its series in percent, when that is not the stimulus
    /// sent: the slot of a greyscale ladder or of a custom greyscale. Targets belong to this position.
    /// </summary>
    public double? NominalPercent { get; init; }

    /// <summary>
    /// Greyscale: the signal level the target and the measured gamma are judged at, in percent.
    /// The signal the sent code carries (8-bit 10% is code 26, 10.196%), the nominal slot for a
    /// custom greyscale, or null to use <see cref="StimulusPercent"/>.
    /// </summary>
    public double? SignalPercent { get; init; }

    /// <summary>Saturation in percent, for saturation sweep steps.</summary>
    public double? SaturationPercent { get; init; }

    /// <summary>Chromaticity the patch should measure, when the series defines one.</summary>
    public Chromaticity? TargetChromaticity { get; init; }

    /// <summary>Whether the chromaticity was supplied with the custom patch.</summary>
    public bool HasAuthoredChromaticity { get; init; }

    /// <summary>Luminance the patch should measure relative to white (0 to 1), when known.</summary>
    public double? TargetRelativeLuminance { get; init; }

    /// <summary>Luminance the patch should measure in cd/m2, when the target is absolute.</summary>
    public double? TargetLuminance { get; init; }

    /// <summary>
    /// The light in cd/m2 the code of an HDR10 or Dolby Vision Absolute grey stands for, before the display's peak
    /// limits it. It has no target of its own; this only tells which greys are dark enough for low-light reading.
    /// </summary>
    public double? ExpectedLuminance { get; init; }

    /// <summary>The same for a Dolby Vision Relative grey, as a fraction of white.</summary>
    public double? ExpectedRelativeLuminance { get; init; }

    /// <summary>Whether the supplied absolute luminance should bypass diffuse-white scaling.</summary>
    public bool HasAuthoredLuminance { get; init; }

    public double? ScaledTargetLuminance(double scale) =>
        HasAuthoredLuminance ? TargetLuminance : TargetLuminance * (scale > 0 ? scale : 1);

    /// <summary>True for the reading that later steps take as the white of the display.</summary>
    public bool IsWhiteReference { get; init; }

    /// <summary>True for the reading that later steps take as the black of the display.</summary>
    public bool IsBlackReference { get; init; }

    /// <summary>
    /// Settle time for this step when it is longer than the run's settle delay: slow-settling
    /// patches such as the near-black rungs of the LG AutoCal ladder. It replaces the run's
    /// settle delay and the first patch's extra time. Null uses the run's settle delay.
    /// </summary>
    public TimeSpan? SettleOverride { get; init; }
}

/// <summary>An ordered list of patches measured in one run.</summary>
public sealed record MeasurementSeries
{
    /// <summary>Type of the series: greyscale, colors, saturations, colorchecker or custom.</summary>
    public required string Type { get; init; }

    public required IReadOnlyList<SeriesStep> Steps { get; init; }

    public SignalMode Signal { get; init; } = SignalMode.Sdr;
    internal SignalCodePolicy? InsertionCodes { get; init; }

    public string Title { get; init; } = "";

    /// <summary>
    /// The patch set the series was built from, independent of its title: the greyscale point set
    /// ("2", "11", "21", "30", "101", "lg26"), the colour set ("classic", "classic24", "hcfr",
    /// "hcfr24", "sg96", "sgskin", "hdrcontent", "hdrcontent120", "mbhue", "mbfocal", "mbosa") or the saturation set ("sat",
    /// "satcl"). Empty for lattice and custom series.
    /// </summary>
    public string Key { get; init; } = "";
}
