using Tpgc.Calibration.Series;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Analysis;

/// <summary>One measured colour patch going into the analysis.</summary>
public readonly record struct ColorInput(SeriesStep Step, CieXyz Measured);

/// <summary>What the analysis says about one colour patch.</summary>
public sealed record ColorPoint
{
    public required string Name { get; init; }
    public SeriesStepKind Kind { get; init; }
    public double? SaturationPercent { get; init; }
    public CieXyz Measured { get; init; }
    public Chromaticity? MeasuredChromaticity { get; init; }

    /// <summary>Chromaticity the patch should have.</summary>
    public Chromaticity Target { get; init; }

    /// <summary>Luminance the patch should have in cd/m2; null without a white to scale from.</summary>
    public double? TargetLuminance { get; init; }

    /// <summary>Measured luminance against the target, in percent.</summary>
    public double? LuminanceErrorPercent { get; init; }

    /// <summary>Colour error, luminance included; null without a white to scale from.</summary>
    public double? DeltaE { get; init; }

    /// <summary>Colour error with the luminance difference left out.</summary>
    public double? DeltaEChroma { get; init; }
}

/// <summary>Every colour patch of a run with the summary figures.</summary>
public sealed record ColorReport
{
    public IReadOnlyList<ColorPoint> Points { get; init; } = [];

    /// <summary>The white the targets are scaled to; null when none was measured.</summary>
    public CieXyz? White { get; init; }

    public double? AverageDeltaE { get; init; }
    public double? MaxDeltaE { get; init; }
    public bool Hdr { get; init; }

    public string DeltaEName => Hdr ? "ΔE ITP" : "ΔE 2000";
}

/// <summary>
/// Compares measured colour patches with the chromaticity and luminance each step asks for.
/// A step with an absolute target (PQ) is judged against it; otherwise the relative target is
/// scaled to the measured white: the step marked as white reference, else the brightest neutral
/// reading. The white and black reference patches themselves are not listed.
/// </summary>
public static class ColorAnalysis
{
    public static ColorReport Analyze(IEnumerable<ColorInput> readings, bool hdr, CieXyz? white = null)
    {
        ArgumentNullException.ThrowIfNull(readings);
        var all = readings.ToList();
        white ??= FindWhite(all);
        var whiteY = white?.Y ?? 0;

        var points = new List<ColorPoint>();
        foreach (var (step, measured) in all)
        {
            if (!IsColor(step) || step.IsWhiteReference || step.IsBlackReference || step.TargetChromaticity is not { } target) continue;
            double? targetY = step.TargetLuminance ?? (whiteY > 0 && step.TargetRelativeLuminance is { } relative ? relative * whiteY : null);
            var lit = measured.Y > 0 && measured.X + measured.Y + measured.Z > 0;
            double? deltaE = null, chroma = null;
            if (lit && targetY is > 0 && white is { } w)
            {
                var targetXyz = target.ToXyz(targetY.Value);
                if (hdr)
                {
                    deltaE = ColorDifference.DeltaEItp(measured, targetXyz);
                    chroma = ColorDifference.DeltaEItpChromaOnly(measured, targetXyz);
                }
                else
                {
                    deltaE = ColorDifference.DeltaE2000(measured, targetXyz, w);
                    // Same comparison at the measured luminance: only the colour is left.
                    chroma = ColorDifference.DeltaE2000(measured, target.ToXyz(measured.Y), w);
                }
            }
            points.Add(new ColorPoint
            {
                Name = step.Name,
                Kind = step.Kind,
                SaturationPercent = step.SaturationPercent,
                Measured = measured,
                MeasuredChromaticity = lit ? measured.ToChromaticity() : null,
                Target = target,
                TargetLuminance = targetY,
                LuminanceErrorPercent = targetY is > 0 ? (measured.Y - targetY.Value) / targetY.Value * 100 : null,
                DeltaE = deltaE,
                DeltaEChroma = chroma,
            });
        }

        var errors = points.Where(p => p.DeltaE is not null).Select(p => p.DeltaE!.Value).ToList();
        return new ColorReport
        {
            Points = points,
            White = white,
            Hdr = hdr,
            AverageDeltaE = errors.Count > 0 ? errors.Average() : null,
            MaxDeltaE = errors.Count > 0 ? errors.Max() : null,
        };
    }

    /// <summary>True for the steps this analysis looks at: primaries, secondaries, saturations and ColorChecker patches.</summary>
    public static bool IsColor(SeriesStep step) =>
        step.Kind is SeriesStepKind.Primary or SeriesStepKind.Secondary or SeriesStepKind.Saturation or SeriesStepKind.ColorChecker;

    private static CieXyz? FindWhite(List<ColorInput> readings)
    {
        foreach (var reading in readings)
        {
            if (reading.Step.IsWhiteReference && reading.Measured.Y > 0) return reading.Measured;
        }
        var neutral = readings
            .Where(r => r.Step.Kind is SeriesStepKind.Greyscale or SeriesStepKind.Reference && !r.Step.IsBlackReference && r.Measured.Y > 0)
            .OrderByDescending(r => r.Measured.Y)
            .Select(r => (CieXyz?)r.Measured)
            .FirstOrDefault();
        return neutral;
    }
}
