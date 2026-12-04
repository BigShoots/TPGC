using Tpgc.Core.Color;

namespace Tpgc.Calibration.Analysis;

/// <summary>One measured grey level going into the analysis.</summary>
public readonly record struct GreyscaleInput(double StimulusPercent, CieXyz Measured);

/// <summary>What the analysis says about one grey level.</summary>
public sealed record GreyscalePoint
{
    public double StimulusPercent { get; init; }
    public CieXyz Measured { get; init; }

    /// <summary>Luminance the level should have, in cd/m2.</summary>
    public double TargetLuminance { get; init; }

    /// <summary>Gamma of this level against measured white and black; null at 0 and 100 percent.</summary>
    public double? Gamma { get; init; }

    /// <summary>Linear red, green and blue in percent of a neutral grey of the same luminance; null without light.</summary>
    public double? Red { get; init; }
    public double? Green { get; init; }
    public double? Blue { get; init; }

    /// <summary>Correlated colour temperature in kelvin; null when it has no meaning for the reading.</summary>
    public double? Cct { get; init; }

    /// <summary>CIEDE2000 against the target, luminance included.</summary>
    public double? DeltaE { get; init; }
}

/// <summary>The whole greyscale: every level and the summary figures.</summary>
public sealed record GreyscaleReport
{
    public IReadOnlyList<GreyscalePoint> Points { get; init; } = [];
    public double WhiteLuminance { get; init; }
    public double BlackLuminance { get; init; }

    /// <summary>White over black; null when black measured zero.</summary>
    public double? Contrast { get; init; }

    public double? AverageGamma { get; init; }
    public double? AverageDeltaE { get; init; }
    public double? MaxDeltaE { get; init; }
    public double TargetGamma { get; init; }
}

/// <summary>
/// Analyses an SDR greyscale against a power-law target. The target of a level is
/// black + (white - black) * stimulus ^ gamma, using the measured white and black,
/// at the chromaticity of the target white point.
/// </summary>
public static class GreyscaleAnalysis
{
    public static GreyscaleReport Analyze(
        IEnumerable<GreyscaleInput> readings,
        double targetGamma = 2.2,
        RgbColorSpace? gamut = null,
        Chromaticity? whitePoint = null)
    {
        ArgumentNullException.ThrowIfNull(readings);
        gamut ??= RgbColorSpace.Bt709;
        var white = whitePoint ?? gamut.White;
        var ordered = readings.OrderBy(r => r.StimulusPercent).ToList();
        if (ordered.Count == 0) return new GreyscaleReport { TargetGamma = targetGamma };

        var top = ordered[^1];
        var whiteXyz = top.Measured;
        var whiteY = whiteXyz.Y;
        var blackY = ordered[0].StimulusPercent <= 0 ? Math.Max(0, ordered[0].Measured.Y) : 0;
        // Colour differences are judged against the target white at the measured peak luminance.
        var referenceWhite = white.ToXyz(whiteY);

        var points = new List<GreyscalePoint>(ordered.Count);
        foreach (var reading in ordered)
        {
            var level = Math.Clamp(reading.StimulusPercent / 100.0, 0, 1);
            var targetY = blackY + (whiteY - blackY) * Math.Pow(level, targetGamma);
            var measured = reading.Measured;
            var lit = measured.Y > 0 && measured.X + measured.Y + measured.Z > 0;

            double? gamma = null;
            if (level is > 0 and < 1 && whiteY > blackY)
            {
                var relative = (measured.Y - blackY) / (whiteY - blackY);
                if (relative > 0) gamma = Math.Log(relative) / Math.Log(level);
            }

            double? red = null, green = null, blue = null, cct = null, deltaE = null;
            if (lit && whiteY > 0)
            {
                var balance = RgbBalance.UnitLuminance(measured, whiteXyz, null, BalanceReference.ChromaOnly, gamut);
                if (balance.HasChroma)
                {
                    // The balance is against a neutral grey at the target white point.
                    var neutral = gamut.FromXyz(white.ToUnitXyz());
                    red = balance.R / neutral.R;
                    green = balance.G / neutral.G;
                    blue = balance.B / neutral.B;
                }
                var chromaticity = measured.ToChromaticity();
                if (ColorTemperature.McCamy(chromaticity) is { } kelvin && kelvin is > 1000 and < 25000) cct = kelvin;
                deltaE = ColorDifference.DeltaE2000(measured, white.ToXyz(targetY), referenceWhite);
            }

            points.Add(new GreyscalePoint
            {
                StimulusPercent = reading.StimulusPercent,
                Measured = measured,
                TargetLuminance = targetY,
                Gamma = gamma,
                Red = red,
                Green = green,
                Blue = blue,
                Cct = cct,
                DeltaE = deltaE,
            });
        }

        var gammas = points.Where(p => p.Gamma is not null).Select(p => p.Gamma!.Value).ToList();
        var errors = points.Where(p => p.DeltaE is not null && p.StimulusPercent > 0).Select(p => p.DeltaE!.Value).ToList();
        return new GreyscaleReport
        {
            Points = points,
            WhiteLuminance = whiteY,
            BlackLuminance = blackY,
            Contrast = blackY > 0 ? whiteY / blackY : null,
            AverageGamma = gammas.Count > 0 ? gammas.Average() : null,
            AverageDeltaE = errors.Count > 0 ? errors.Average() : null,
            MaxDeltaE = errors.Count > 0 ? errors.Max() : null,
            TargetGamma = targetGamma,
        };
    }
}
